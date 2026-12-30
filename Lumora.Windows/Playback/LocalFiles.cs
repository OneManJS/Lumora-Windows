using System.Globalization;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace Lumora.Windows.Playback;

internal sealed record LocalSelection(string[] Paths, string? Notice = null);

internal static class LocalFiles
{
    internal const int Capacity = 500;
    private const int ScanLimit = 8192;
    private static readonly string[] Extensions =
    [
        ".mkv", ".mp4", ".mov", ".m4v", ".avi", ".webm", ".ts", ".m2ts", ".mts", ".wmv", ".flv",
        ".mpg", ".mpeg", ".mxf", ".vob", ".ogv", ".rmvb", ".rm", ".asf", ".divx", ".f4v", ".3gp",
        ".h264", ".264", ".h265", ".265", ".hevc", ".h266", ".266", ".vvc", ".ivf", ".av1", ".m2v"
    ];
    private static readonly string Filter = "视频文件|" + string.Join(';', Extensions.Select(s => "*" + s)) + "|所有文件|*.*";
    private static readonly CompareInfo Order = CultureInfo.GetCultureInfo("zh-CN").CompareInfo;

    internal static int Compare(string left, string right)
    {
        var order = Order.Compare(Path.GetFileName(left), Path.GetFileName(right),
            CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
        return order != 0 ? order : StringComparer.OrdinalIgnoreCase.Compare(left, right);
    }

    internal static string[] Pick(Window owner, bool folder)
    {
        if (folder)
        {
            var folders = new OpenFolderDialog { Title = "添加本层视频，不含子文件夹", Multiselect = true };
            return folders.ShowDialog(owner) == true ? folders.FolderNames : [];
        }
        var files = new OpenFileDialog { Filter = Filter, Multiselect = true, Title = "打开视频，可多选" };
        return files.ShowDialog(owner) == true ? files.FileNames : [];
    }

    internal static bool IsSubtitle(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".srt" or ".ass" or ".ssa" or ".vtt" or ".sub" or ".idx" or ".sup";

    internal static bool CanPreview(string file) =>
        Path.GetExtension(file).ToLowerInvariant() is ".mp4" or ".m4v" or ".mkv" or ".mov" or ".webm" or ".avi" or
            ".ts" or ".m2ts" or ".mts" or ".mpeg" or ".mpg" or ".vob" or ".wmv" or ".asf" or ".flv" or
            ".f4v" or ".3gp" or ".divx" or ".mxf" or ".ogv" or ".rm" or ".rmvb" && OnFixedDisk(file);

    internal static bool OnFixedDisk(string file)
    {
        if (file.Length < 4 || !char.IsAsciiLetter(file[0]) || file[1] != ':' || file[2] is not ('\\' or '/') ||
            file.AsSpan(2).Contains(':') || !Path.IsPathFullyQualified(file)) return false;
        try
        {
            // 不额外读取网络盘、占位文件或由符号链接、目录联接引向其他设备的文件。
            if (new DriveInfo(file[..3]).DriveType != DriveType.Fixed) return false;
            const FileAttributes skip = FileAttributes.Offline | FileAttributes.ReparsePoint | FileAttributes.Device;
            var info = new FileInfo(file);
            var parents = new Stack<DirectoryInfo>();
            for (var dir = info.Directory; dir != null; dir = dir.Parent) parents.Push(dir);
            while (parents.TryPop(out var parent))
                if ((parent.Attributes & skip) != 0) return false;
            return info.Exists && (info.Attributes & skip) == 0 && info.Length > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    // Shift 在资源管理器中通常代表移动。这里只引用原文件，绝不向拖放来源返回移动成功。
    internal static DragDropEffects FileEffect(DragDropEffects allowed, bool locked = false) =>
        locked ? DragDropEffects.None : allowed.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy :
        allowed.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : DragDropEffects.None;

    internal static void DragFiles(DragEventArgs e, bool locked)
    {
        if (!locked && !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Handled = true;
        e.Effects = FileEffect(e.AllowedEffects, locked);
    }

    internal static string[]? Drop(DragEventArgs e, bool locked)
    {
        DragFiles(e, locked);
        return e.Handled && e.Effects != DragDropEffects.None &&
            e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files
            ? files : null;
    }

    private static readonly string[] SubtitleLocations = ["Subs", "Subtitles", "字幕"];

    internal static bool IsSubtitleFolder(string name) => SubtitleLocations.Contains(name, StringComparer.OrdinalIgnoreCase);

    internal static string SubtitleSource(string path)
    {
        var name = Path.GetFileName(Path.GetDirectoryName(path));
        return SubtitleLocations.Contains(name, StringComparer.OrdinalIgnoreCase) ? $"本地 / {name}" : "本地";
    }

    internal static string SubtitleFolders(string path)
    {
        if (Path.GetDirectoryName(path) is not { Length: > 0 } folder) return "";
        // 只把存在的常用相对目录交给内核。跳过链接目录，保持按文件名精确匹配，避免跨集误选。
        var available = new List<string>();
        foreach (var name in SubtitleLocations)
        {
            try
            {
                var dir = new DirectoryInfo(Path.Combine(folder, name));
                const FileAttributes skip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System;
                if (dir.Exists && (dir.Attributes & skip) == 0) available.Add(name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return string.Join(Path.PathSeparator, available);
    }

    internal static Task<LocalSelection> ResolveAsync(string[] input, CancellationToken ct) =>
        Task.Run(() => Resolve(input, ct), ct).WaitAsync(ct);

    private static LocalSelection Resolve(string[] input, CancellationToken ct)
    {
        // 只处理用户选中的文件和目录本层。目录不跟随链接，不探测视频或递归扫描整个磁盘。
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<string>();
        int scanned = 0;
        bool capped = false, unavailable = false;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
        };
        bool IsVideo(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
        void Include(string path)
        {
            if (found.Add(path)) files.Add(path);
        }
        foreach (var entry in input)
        {
            ct.ThrowIfCancellationRequested();
            if (++scanned > ScanLimit) { capped = true; break; }
            try
            {
                var path = Path.GetFullPath(entry);
                if (File.Exists(path))
                {
                    if (input.Length == 1 && (IsSubtitle(path) || Path.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase)))
                        return new LocalSelection([], "请先播放视频，再拖入字幕或 XML 弹幕。");
                    if (input.Length == 1 || IsVideo(path)) Include(path);
                    continue;
                }
                if (!Directory.Exists(path)) { unavailable = true; continue; }
                foreach (var child in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
                {
                    ct.ThrowIfCancellationRequested();
                    if (++scanned > ScanLimit) { capped = true; break; }
                    if (child is FileInfo file && IsVideo(file.Name)) Include(file.FullName);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                unavailable = true;
            }
        }
        ct.ThrowIfCancellationRequested();
        files.Sort(Compare);
        if (files.Count > Capacity)
        {
            capped = true;
            files.RemoveRange(Capacity, files.Count - Capacity);
        }
        return new LocalSelection([.. files], files.Count == 0 ? "没有找到可读取的视频，请选择文件或视频所在的文件夹。" :
            capped ? $"仅扫描前 {ScanLimit} 项，队列最多 {Capacity} 个视频" :
            unavailable ? "部分文件无法访问，已跳过" : null);
    }
}
