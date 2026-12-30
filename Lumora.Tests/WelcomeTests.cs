using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Lumora.Windows;

internal static partial class Program
{
    private static async Task CheckLoginAddressAsync(string address, string folder)
    {
        var root = Directory.CreateDirectory(Path.Combine(folder, "登录地址")).FullName;
        var path = Path.Combine(root, "windows.json");
        var legacy = new Preferences(Guid.NewGuid().ToString("N"), address);
        File.WriteAllText(path, JsonSerializer.Serialize(legacy));
        var main = new MainWindow(path);
        Show(main);
        try
        {
            await Until(() => main.Welcome.IsVisible, "未显示登录页");
            Check(main.ServerBox.Text == "" && main.LoginError.Text == "" && main.Remember.IsChecked != true,
                "旧配置只有地址时不回填域名");
            Click(main.LoginButton);
            Check(main.Client == null && main.LoginError.Text == "请输入服务器地址。", "空地址不使用历史服务器");
            main.ServerBox.Text = address;
            Click(main.LoginButton);
            Check(main.LoginError.Text == "请输入用户名。" && main.ServerBox.Text == address,
                "手动登录校验失败保留刚填写的地址");
            main.NameBox.Text = "admin";
            main.Password.Password = Environment.GetEnvironmentVariable("LUMORA_TEST_PASSWORD")!;
            Click(main.LoginButton);
            await Until(() => main.Cards.Children.Count > 0, "手动登录失败");
            Check(JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path)) == (legacy with { Address = "" }),
                "未保持登录时只保留设备标识");
            Click(main.SignOut);
            await Until(() => main.Client == null, "手动登录后退出超时");
            Check(main.Welcome.IsVisible && main.ServerBox.Text == "", "主动退出后清空手动输入的地址");
        }
        finally { main.Close(); }

        var restart = new MainWindow(path);
        Show(restart);
        try
        {
            await Until(() => restart.Welcome.IsVisible, "重启后未显示登录页");
            Check(restart.ServerBox.Text == "" && restart.LoginError.Text == "", "未保持登录时重启不填地址也不报错");
        }
        finally { restart.Close(); }

        File.WriteAllText(path, JsonSerializer.Serialize(legacy with { Login = "无效凭据" }));
        var failed = new MainWindow(path);
        Show(failed);
        try
        {
            await Until(() => failed.LoginError.Text.Contains("未能恢复"), "未提示自动登录失败");
            Check(failed.Client == null && failed.ServerBox.Text == "" && failed.ServerBox.IsEnabled,
                "恢复失败后地址框留空并允许手动输入");
        }
        finally { failed.Close(); }
    }

    private static void CheckBlankAddress(WelcomePane page)
    {
        Check(page.ServerBox.Text == "" && !page.AddressRow.Children.OfType<TextBlock>()
            .Any(label => label.IsVisible && label.Text.Contains('.')), "首次启动不显示默认地址或示例域名");
    }

    private static async Task CheckWelcomeAsync(string clips)
    {
        var temp = Directory.CreateTempSubdirectory("lumora-welcome-");
        new ViewerSettings(Volume: 0).Write(Path.Combine(temp.FullName, "viewer.json"));
        var main = new MainWindow(Path.Combine(temp.FullName, "windows.json"));
        var page = main.Welcome;
        Show(main);
        try
        {
            foreach (int width in new[] { 820, 1019, 1020, 1143, 1150, 1320, 1540 })
            {
                main.Width = width;
                main.Height = width < 1020 ? main.MinHeight : width < 1150 ? 670 : 850;
                await Task.Delay(80);
                main.UpdateLayout();
                Rect Bounds(FrameworkElement e) => e.TransformToAncestor(page).TransformBounds(new Rect(e.RenderSize));
                var surface = new Rect(page.RenderSize);
                var local = Bounds(page.LocalActions);
                Check(local.Left > Bounds(page.Form).Right && surface.Contains(local) &&
                    surface.Contains(Bounds(page.LoginButton)) && surface.Contains(Bounds(page.Wordmark)) &&
                    Bounds(page.OpenLocal).Right < Bounds(page.OpenFolder).Left &&
                    Bounds((FrameworkElement)page.OpenFolder.Content).Width < page.OpenFolder.ActualWidth &&
                    local.Contains(Bounds(page.LocalSettings)), $"登录区和本地播放入口在 {width} 宽度下完整可用");
                if (width == 820) Capture(main, "welcome-small");
                if (width == 1320) Capture(main, "welcome");
            }
            page.DragHint(true);
            Capture(main, "welcome-drop");
            Check(page.FileCue.IsVisible && !page.FileCue.IsHitTestVisible, "拖放提示不拦截打开视频和文件夹");
            page.DragHint(false);
            main.Width = main.MinWidth;
            main.Height = main.MinHeight;
            main.NameBox.Text = "验收用户";
            main.LoginError.Text = "测试登录提示";
            Click(page.LocalSettings);
            Check(main.GuestSettings.IsVisible && !page.FileCue.IsVisible, "从新入口打开本地播放设置");
            await GuestSearchAsync(main);
            Click(main.GuestBack);
            var empty = Directory.CreateDirectory(Path.Combine(temp.FullName, "尚无视频")).FullName;
            await main.OpenLocalAsync([empty]);
            Check(main.ActivePlayer == null && page.LocalHint.Text.Contains("没有找到") &&
                main.LoginError.Text == "测试登录提示" && main.NameBox.Text == "验收用户",
                "空目录错误留在本地操作区，不覆盖登录提示和输入");
            Capture(main, "welcome-retry");
            var file = Path.Combine(clips, "回看练习.mp4");
            await main.OpenLocalAsync([file]);
            var player = main.ActivePlayer!;
            await Ready(player);
            Check(player.IsLocal && main.Client == null && player.Engine!.Number("volume") == 0 &&
                !page.LocalHint.Text.Contains("没有找到"), "未登录直接实播，上一条出错提示清除，沿用播放偏好");
            await Close(player);
            Check(main.NameBox.Text == "验收用户" && page.IsVisible && page.IsHitTestVisible, "关闭视频后返回原登录输入");
        }
        finally
        {
            main.Close();
            await main.DrainPlayersAsync();
            temp.Delete(true);
        }
    }
}
