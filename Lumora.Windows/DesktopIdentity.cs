using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Lumora.Windows.Server;
using Microsoft.AspNetCore.WebUtilities;

namespace Lumora.Windows;

internal sealed record DesktopIdentity(string Name, string Server)
{
    public static DesktopIdentity Current { get; } = Load();
    public bool Pinned => Server.Length > 0;
    public string Label => Name == "拾光 · Lumora" ? "拾光" : Name;
    public string Describe(Uri uri) => Pinned ? Label : uri.Host;

    private static DesktopIdentity Load()
    {
        using var stream = typeof(DesktopIdentity).Assembly.GetManifestResourceStream("Lumora.Brand.json")!;
        return JsonSerializer.Deserialize<DesktopIdentity>(stream)!;
    }

    public Uri Endpoint(string? input) => LibraryClient.ParseAddress(Pinned ? Server : input);

    public (Uri Address, string Code) Activation(string url)
    {
        if (url.Length > 8192 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != "lumora" || uri.Host != "login" || uri.AbsolutePath is not ("" or "/") ||
            uri.Port != -1 || uri.Fragment != "" || uri.UserInfo != "" || url.Any(char.IsControl))
            throw new LibraryException("授权链接无效，请在网页重新发起登录。");
        var query = QueryHelpers.ParseQuery(uri.Query);
        if (query.Count != 2 || !query.TryGetValue("code", out var code) || code.Count != 1 ||
            !Regex.IsMatch(code.ToString(), @"\A[A-Za-z0-9_-]{43}\z") ||
            !query.TryGetValue("server", out var server) || server.Count != 1)
            throw new LibraryException("授权参数不完整，请返回网页重试。");
        var address = LibraryClient.ParseAddress(server.ToString());
        if (Pinned && Endpoint(null).AbsoluteUri != address.AbsoluteUri)
            throw new LibraryException("该授权来自其他站点，请使用与本客户端匹配的网页。");
        return (address, code.ToString());
    }
}

public partial class MainWindow
{
    private static DesktopIdentity Identity => DesktopIdentity.Current;
    private TextBox FirstField => Identity.Pinned ? NameBox : ServerBox;

    private void ApplyBrand()
    {
        Title = Identity.Name;
        BrandText.Text = Welcome.BrandText.Text = Identity.Label;
        if (Identity.Name != "拾光 · Lumora")
            Welcome.Subtitle.Visibility = BrandSubtitle.Visibility = Visibility.Collapsed;
        if (Identity.Pinned)
            Welcome.AddressTitle.Visibility = Welcome.AddressRow.Visibility = Visibility.Collapsed;
    }

    private async Task AuthorizeAsync(string link)
    {
        try
        {
            var (address, code) = Identity.Activation(link);
            // 通用包允许任意站点，从外部协议进入时先核对来源，避免恶意网页静默连接内网。
            if (!Identity.Pinned && MessageBox.Show(this,
                    $"确认通过以下站点授权登录？\n{address.AbsoluteUri}\n请仅允许你刚刚操作的站点。",
                    Identity.Name, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
                    != MessageBoxResult.Yes) return;
            await ConnectAsync(address.AbsoluteUri, code: code);
        }
        catch (Exception ex) { LoginError.Text = LibraryClient.Error(ex); }
    }
}
