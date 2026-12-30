using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Lumora.Windows.Playback;

internal partial class PlayerView
{
    private void Subtitles(object sender, RoutedEventArgs e) => ShowCaptionMenu(false);

    private void ShowCaptionMenu(bool secondary)
    {
        if (Engine == null || !_ready || _switching || _stopping) return;
        if (secondary && !HasPrimary())
        {
            ShowAction("请先开启一条主字幕");
            return;
        }
        WakeControls();
        ShowMenu(SubtitleButton, CaptionMenu(secondary));
    }

    private bool HasPrimary() => !_subtitlesOff && !_captionLoads.ContainsKey(false) &&
        Engine?.Tracks("sub").Any(t => t.Selected) == true;

    internal ContextMenu CaptionMenu(bool secondary)
    {
        var mpv = Engine!;
        var menu = new ContextMenu();
        var list = Captions(mpv);
        var second = list.FirstOrDefault(c => c.Track?.Secondary == true);
        if (!secondary)
        {
            AddChoice(menu, "台词本…　Ctrl+F", Dialogue != null, ShowDialogue);
            AddChoice(menu, "关闭字幕", _subtitlesOff || !list.Any(c => c.Track?.Selected == true), DisableSubtitles);
            AddChoice(menu, second == null ? "选择副字幕…　Shift+S" : $"副字幕　{second.Text}  ›",
                false, () => ShowCaptionMenu(true));
        }
        else
        {
            AddChoice(menu, "关闭副字幕", second == null, DisableSecondary);
            if (second != null) AddChoice(menu, "主副互换", false, SwapCaptions);
        }
        AddChoice(menu, secondary ? "载入本地副字幕…" : "载入本地字幕…", false, () => PickLocalSubtitle(secondary));
        AddChoice(menu, "字幕设置…", false, () => ShowOptions(CaptionTab));
        if (!secondary) AddChoice(menu, "弹幕设置…　Shift+D", CommentsVisible, () => ShowOptions(DanmakuTab));
        if (list.Count != 0) menu.Items.Add(new Separator());
        foreach (var c in list)
        {
            bool taken = (secondary ? c.Track?.Selected : c.Track?.Secondary) == true;
            string label = taken ? $"{c.Text}　·　已用作{(secondary ? "主" : "副")}字幕" : c.Text;
            var entry = new MenuItem
            {
                Header = label, ToolTip = label, IsEnabled = !taken,
                IsChecked = (secondary ? c.Track?.Secondary : c.Track?.Selected) == true
            };
            entry.Click += (_, _) => { if (mpv == Engine) SelectCaption(c, secondary); };
            menu.Items.Add(entry);
        }
        return menu;
    }

    private void SelectCaption(Caption caption, bool secondary)
    {
        if (!_ready || _switching || _stopping || Engine == null) return;
        if (secondary && !HasPrimary()) { ShowAction("请先开启一条主字幕"); return; }
        _afterPrimary = null;
        if (caption.Track == null) ShowAction(secondary ? "正在载入副字幕" : "正在载入字幕");
        ChooseCaption(caption, secondary, true);
    }

    private void PickLocalSubtitle(bool secondary)
    {
        var mpv = Engine;
        var picker = new OpenFileDialog
        {
            Title = secondary ? "载入副字幕" : "载入主字幕",
            Filter = "字幕文件|*.srt;*.ass;*.ssa;*.vtt;*.sub;*.idx;*.sup"
        };
        if (picker.ShowDialog(Window.GetWindow(this)) == true && Engine == mpv)
            AddLocalSubtitle(picker.FileName, secondary);
    }

    internal void DisableSecondary()
    {
        _afterPrimary = null;
        _captionLoads.Remove(true);
        _secondChoice = new("off");
        RememberTracks(saved => saved with { Secondary = _secondChoice });
        _lastSecondary = null;
        Engine?.Command("set", "secondary-sid", "no");
    }

    internal void DisableSubtitles()
    {
        _captionLoads.Clear();
        _afterPrimary = null;
        _lastMain = _lastSecondary = null;
        Engine?.Command("set", "secondary-sid", "no");
        if (Engine?.Command("set", "sid", "no") == true)
        {
            _subtitlesOff = true;
            _secondChoice = new("off");
            RememberTracks(saved => saved with { Main = new("off"), Secondary = _secondChoice });
        }
    }

    internal void SwapCaptions()
    {
        if (Engine is not { } mpv || !_ready || _switching || _stopping) return;
        var all = Captions(mpv);
        var main = all.FirstOrDefault(c => c.Track?.Selected == true);
        var second = all.FirstOrDefault(c => c.Track?.Secondary == true);
        if (main?.Track == null || second?.Track == null) { ShowAction("请先选择主字幕和副字幕"); return; }
        _captionLoads.Clear();
        _afterPrimary = null;
        var firstDelay = Adjusted("sub-delay", 0);
        var secondDelay = Adjusted("secondary-sub-delay", 0);
        // mpv 不允许同一轨道同时占用两个位置，先释放副字幕。校时跟随内容，屏幕位置保持不变。
        mpv.Command("set", "secondary-sid", "no");
        mpv.Command("set", "sid", second.Track.Id);
        mpv.Command("set", "secondary-sid", main.Track.Id);
        mpv.SetNumber("secondary-sub-delay", firstDelay);
        mpv.SetNumber("sub-delay", secondDelay);
        _adjustments.Remove("sub-delay");
        _adjustments.Remove("secondary-sub-delay");
        RememberCaption(second, false);
        RememberCaption(main, true);
        ShowAction("已互换主副字幕");
    }
}
