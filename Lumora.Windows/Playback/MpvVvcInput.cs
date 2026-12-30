using System.Buffers;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;

namespace Lumora.Windows.Playback;

internal sealed partial class MpvEngine
{
    // 原生回调不访问播放器、界面和路径。每个内核只接受为本次打开预留的一条只读流。
    // 弃用时释放尚未打开的文件。打开后只有内核的 Close 回调可以释放它。
    private sealed class VvcInput(FileStream file, LegacyVvcHeader header)
    {
        private const string Protocol = "lumoravvc";
        private static long _serial;
        private static readonly ConcurrentDictionary<nint, VvcInput> Pending = new();
        private static readonly ConcurrentDictionary<nint, VvcInput> Opened = new();
        internal static int Count => Pending.Count + Opened.Count;
        internal string Address { get; } = $"{Protocol}://{Guid.NewGuid():N}.mkv";
        private nint _registration;
        private volatile bool _cancelled;
        private readonly byte[] _buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);

        internal static VvcInput? Prepare(nint handle, string? path, ref nint registration)
        {
            if (path == null || !string.Equals(Path.GetExtension(path), ".mkv", StringComparison.OrdinalIgnoreCase) ||
                !LocalFiles.OnFixedDisk(path)) return null;
            FileStream? stream = null;
            try
            {
                stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var bytes = ArrayPool<byte>.Shared.Rent(LegacyVvcHeader.Limit);
                LegacyVvcHeader? header;
                try
                {
                    var slice = bytes.AsSpan(0, (int)Math.Min(stream.Length, LegacyVvcHeader.Limit));
                    stream.ReadExactly(slice);
                    header = LegacyVvcHeader.Read(slice, stream.Length);
                }
                finally { ArrayPool<byte>.Shared.Return(bytes); }
                if (header == null) return null;
                stream.Position = 0;
                // 注册在同一视频输出交接时依旧有效，注册号与本次流的编号相互独立。
                if (registration == 0)
                {
                    var key = (nint)Interlocked.Increment(ref _serial);
                    if (mpv_stream_cb_add_ro(handle, Protocol, key, OpenCallback) < 0) return null;
                    registration = key;
                }
                var source = new VvcInput(stream, header) { _registration = registration };
                stream = null;
                if (Pending.TryAdd(registration, source)) return source;
                source.Release();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException
                or ArgumentException or EntryPointNotFoundException) { }
            finally { stream?.Dispose(); }
            return null;
        }

        internal void Discard()
        {
            if (Pending.TryRemove(new KeyValuePair<nint, VvcInput>(_registration, this))) Release();
        }

        private void Release()
        {
            try { file.Dispose(); }
            finally { ArrayPool<byte>.Shared.Return(_buffer); }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StreamInfo
        {
            public nint Cookie, Read, Seek, Size, Close, Cancel;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int OpenFn(nint key, nint uri, out StreamInfo info);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate long ReadFn(nint cookie, nint buffer, ulong bytes);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate long SeekFn(nint cookie, long position);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate long SizeFn(nint cookie);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void NotifyFn(nint cookie);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        private static extern int mpv_stream_cb_add_ro(nint ctx, string protocol, nint key, OpenFn open);

        // 内核可能在原客户端销毁后才关闭文件。静态委托在整个进程生命周期内保持有效。
        private static readonly OpenFn OpenCallback = Open;
        private static readonly ReadFn ReadCallback = Read;
        private static readonly SeekFn SeekCallback = Seek;
        private static readonly SizeFn SizeCallback = Size;
        private static readonly NotifyFn CloseCallback = Close, CancelCallback = Cancel;
        private static readonly StreamInfo Callbacks = new()
        {
            Read = Marshal.GetFunctionPointerForDelegate(ReadCallback),
            Seek = Marshal.GetFunctionPointerForDelegate(SeekCallback),
            Size = Marshal.GetFunctionPointerForDelegate(SizeCallback),
            Close = Marshal.GetFunctionPointerForDelegate(CloseCallback),
            Cancel = Marshal.GetFunctionPointerForDelegate(CancelCallback)
        };

        private static int Open(nint key, nint uri, out StreamInfo info)
        {
            const int failed = -13;
            info = default;
            try
            {
                if (!Pending.TryGetValue(key, out var input) || Marshal.PtrToStringUTF8(uri) != input.Address ||
                    !Pending.TryRemove(new KeyValuePair<nint, VvcInput>(key, input))) return failed;
                var cookie = (nint)Interlocked.Increment(ref _serial);
                if (!Opened.TryAdd(cookie, input)) { input.Release(); return failed; }
                info = Callbacks;
                info.Cookie = cookie;
                return 0;
            }
            catch { return failed; }
        }

        private static long Read(nint cookie, nint buffer, ulong bytes)
        {
            try
            {
                if (buffer == 0 || !Opened.TryGetValue(cookie, out var input) || input._cancelled) return -1;
                return input.ReadBytes(buffer, (int)Math.Min((ulong)input._buffer.Length, bytes));
            }
            catch { return -1; }
        }

        private int ReadBytes(nint destination, int length)
        {
            long position = file.Position;
            int count = file.Read(_buffer, 0, length);
            header.Apply(position, _buffer.AsSpan(0, count));
            if (_cancelled) return -1;
            Marshal.Copy(_buffer, 0, destination, count);
            return count;
        }

        private static long Seek(nint cookie, long position)
        {
            try
            {
                if (!Opened.TryGetValue(cookie, out var input) || input._cancelled || position < 0) return -1;
                return input.Reposition(position);
            }
            catch { return -1; }
        }

        private long Reposition(long position) => position > file.Length ? -1 : file.Seek(position, SeekOrigin.Begin);
        private long Length => file.Length;

        private static long Size(nint cookie)
        {
            try { return Opened.TryGetValue(cookie, out var input) && !input._cancelled ? input.Length : -1; }
            catch { return -1; }
        }

        private static void Cancel(nint cookie)
        {
            if (Opened.TryGetValue(cookie, out var input)) input._cancelled = true;
        }

        private static void Close(nint cookie)
        {
            try { if (Opened.TryRemove(cookie, out var input)) input.Release(); }
            catch { /* 原生回调不能向内核抛出托管异常。 */ }
        }
    }
}
