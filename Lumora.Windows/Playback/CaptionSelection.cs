using System.IO;
using Lumora.Windows.Server;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    // 内嵌或已载入字幕有内核轨道，未载入的服务器字幕只持有当前片源声明的流信息。
    private sealed record Caption(Track? Track, MediaTrack? Remote = null, string? LocalFile = null)
    {
        internal TrackHint Hint => Remote != null ? TrackHint.From(Remote) :
            Track != null ? TrackHint.From(Track) : new TrackHint(null);
        internal string Text => Remote != null
            ? $"服务器 · {Remote.DisplayTitle ?? Remote.Title ?? Remote.Codec ?? $"字幕 {Remote.Index}"}"
            : Track is { ExternalFile: { } path } && Path.IsPathFullyQualified(path)
                ? $"{LocalFiles.SubtitleSource(path)} · {Track.Title}"
                : Track?.Title ?? Path.GetFileName(LocalFile) ?? "本地字幕";
    }

    private sealed record CaptionPin(int? ServerIndex, string? LocalFile, string? Id);
    private sealed record CaptionLoad(string Path, bool Remember, long Deadline);
    private readonly Dictionary<bool, CaptionLoad> _captionLoads = [];
    private readonly HashSet<string> _openingCaptions = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _localFiles = new(StringComparer.OrdinalIgnoreCase);
    private CaptionPin? _lastMain, _lastSecondary;
    private string? _secondaryId;
    private Caption? _afterPrimary;

    private void ResetCaptions()
    {
        _captionLoads.Clear();
        _openingCaptions.Clear();
        _localFiles.Clear();
        _lastMain = _lastSecondary = null;
        _secondaryId = null;
        _afterPrimary = null;
        SubtitleButton.Content = "字幕";
    }

    private CaptionPin? PinCaption(Track? track)
    {
        if (track == null) return null;
        if (track.ExternalFile is not { } path) return new CaptionPin(null, null, track.Id);
        if (_external.TryGetValue(path, out int index)) return new CaptionPin(index, null, null);
        // 不把内核报告的任意路径当作用户授权过的本地文件，也不复用上一次会话的代理 URL。
        return _localFiles.Contains(path) ? new CaptionPin(null, path, null) : new CaptionPin(null, null, track.Id);
    }

    private List<Caption> Captions(MpvEngine mpv)
    {
        var remote = (_target?.ExternalSubtitles ?? []).Take(512).DistinctBy(s => s.Index).ToDictionary(s => s.Index);
        List<Caption> all = [];
        foreach (var track in mpv.Tracks("sub"))
        {
            MediaTrack? source = null;
            if (track.ExternalFile is { } path && _external.TryGetValue(path, out var index))
                remote.Remove(index, out source);
            all.Add(new Caption(track, source));
        }
        foreach (var source in remote.Values) all.Add(new Caption(null, source));
        return all;
    }

    private static Caption? RestorePin(List<Caption> all, CaptionPin? pin)
    {
        if (pin == null) return null;
        if (pin.ServerIndex is int index) return all.FirstOrDefault(c => c.Remote?.Index == index);
        if (pin.LocalFile is { } file) return File.Exists(file) ? new Caption(null, null, file) : null;
        return all.FirstOrDefault(c => c.Track?.Id == pin.Id);
    }

    private void ChooseInitialCaptions(MpvEngine mpv)
    {
        var all = Captions(mpv);
        var main = RestorePin(all, _retryTracks?.Main);
        if (_initialSubtitle is { } picked)
        {
            main = all.FirstOrDefault(c => picked.IsExternal ? c.Remote?.Index == picked.Index : c.Track?.Index == picked.Index);
            if (main == null) Notify("未找到预选字幕，请在播放栏选择");
        }
        main ??= LanguagePreference.Match(all, _mainChoice, c => c.Hint, c => c.Track?.Selected == true)
                 ?? all.FirstOrDefault(c => c.Track?.Selected == true);
        if (main == null)
        {
            // 只有一条无语言标签的本地轨道时也可用，不为猜测语言而请求服务器字幕。
            if (_mainChoice.Language != "auto" || all is not [{ Track: not null } only] ||
                only.Hint is not { Language: null, Forced: false }) return;
            main = only;
        }
        var second = RestorePin(all, _retryTracks?.Secondary) ??
            LanguagePreference.Match(all.Where(c => c != main), _secondChoice, c => c.Hint, _ => false);
        if (second != main) _afterPrimary = second;
        ChooseCaption(main, false, _initialSubtitle != null);
    }

    private void ChooseCaption(Caption caption, bool secondary, bool remember)
    {
        if (Engine is not { } mpv || _stopping || _failed) return;
        _captionLoads.Remove(secondary);
        if (caption.Track is { } loaded)
        {
            var key = secondary ? "secondary-sid" : "sid";
            if (remember && (secondary ? loaded.Selected : loaded.Secondary))
            {
                Notify("同一条字幕不能同时用于主字幕和副字幕");
                return;
            }
            if (mpv.Get(key) != loaded.Id && !mpv.Command("set", key, loaded.Id)) return;
            if (remember) RememberCaption(caption, secondary);
            if (!secondary)
            {
                _subtitlesOff = false;
                if (_afterPrimary is { } next)
                {
                    _afterPrimary = null;
                    if (next.Track?.Id != loaded.Id) ChooseCaption(next, true, false);
                }
            }
            return;
        }
        var remote = caption.Remote;
        string path;
        if (remote != null && _relay != null)
        {
            path = _relay.Subtitle(remote.Index);
            _external[path] = remote.Index;
        }
        else if (caption.LocalFile is { } file)
        {
            path = file;
            _localFiles.Add(file);
        }
        else return;
        if (_captionLoads.Values.Any(s => SameFile(s.Path, path))) { Notify("正在载入这条字幕"); return; }
        if (_openingCaptions.Count >= 4 && !_openingCaptions.Contains(path)) { Notify("请等待已有字幕载入"); return; }
        _captionLoads[secondary] = new CaptionLoad(path, remember, Environment.TickCount64 + 30000);
        if (!_openingCaptions.Add(path)) return;
        // 先只载入，等轨道列表出现对应文件后再选中。关闭、切换和较慢的旧请求不会抢回选择。
        mpv.CommandWithReply(ok =>
        {
            _openingCaptions.Remove(path);
            if (!ok) CaptionFailure(path);
        }, "sub-add", path, "auto", remote?.DisplayTitle ?? remote?.Title ?? (remote == null ? Path.GetFileName(path) : "服务器字幕"),
            remote?.Language ?? "");
    }

    private static bool SameFile(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private void CaptionFailure(string path)
    {
        foreach (var (secondary, load) in _captionLoads.ToArray())
        {
            if (!SameFile(load.Path, path)) continue;
            _captionLoads.Remove(secondary);
            if (!secondary) _afterPrimary = null;
            Notify(secondary ? "副字幕载入失败，请换一条字幕" : "字幕载入失败，请检查文件或换一条字幕");
        }
    }

    private void FinishCaptionLoads(MpvEngine mpv)
    {
        if (_captionLoads.Count == 0) return;
        foreach (var (secondary, load) in _captionLoads.ToArray())
        {
            if (Environment.TickCount64 >= load.Deadline) { CaptionFailure(load.Path); continue; }
            if (_openingCaptions.Contains(load.Path)) continue;
            var loaded = Captions(mpv).FirstOrDefault(c => SameFile(c.Track?.ExternalFile, load.Path));
            if (loaded != null) ChooseCaption(loaded, secondary, load.Remember);
        }
    }

    internal bool AddLocalSubtitle(string file, bool secondary = false)
    {
        if (!LocalFiles.IsSubtitle(file)) return false;
        if (!_ready || _switching || _stopping || Engine is not { } mpv) return true;
        if (!File.Exists(file)) { Notify("找不到此字幕文件"); return true; }
        var path = Path.GetFullPath(file);
        var loaded = Captions(mpv).FirstOrDefault(c => SameFile(c.Track?.ExternalFile, path));
        SelectCaption(loaded ?? new Caption(null, null, path), secondary);
        return true;
    }
}
