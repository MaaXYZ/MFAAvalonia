using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using MFAAvalonia.Extensions.MfaUI;
using Xunit;

namespace MFAAvalonia.Controller.Tests;

[Collection("Processor settings")]
public sealed class ExtensionPageTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mfa-pages-").FullName;
    private readonly List<string> _warnings = [];

    private List<ExtensionPage> Load(string json)
    {
        File.WriteAllText(Path.Combine(_root, "mfa.json"), json);
        return ExtensionPage.Load(_root, _warnings.Add);
    }

    [Fact]
    public async System.Threading.Tasks.Task WindowsLocalPagesNeverFallBackToEdgeHtml()
    {
        if (!OperatingSystem.IsWindows()) return;
        await using var session = new ControllerTestSession();
        await session.Session.Dispatch(() =>
        {
            var web = PageHost.CreateWebView();
            Assert.Equal(Avalonia.Platform.WebViewAdapterType.WebView2, Assert.Single(web.AdapterPreference!));
        }, System.Threading.CancellationToken.None);
    }

    [Fact]
    public void NoManifestOrBadManifestDoesNotBreakNavigation()
    {
        Assert.Empty(ExtensionPage.Load(_root, _warnings.Add));
        Assert.Empty(_warnings);
        Assert.Empty(Load("{"));
        Assert.Empty(Load("""{"version":2,"pages":[]}"""));
        Assert.Equal(2, _warnings.Count);
    }

    [Fact]
    public void BadOrDuplicatePagesDoNotHideValidSiblings()
    {
        var pages = Load("""
            {"version":1,"pages":[
                {"name":"Guide","source":"guide.md","icon":"test.ico"},
                {"name":"guide","source":"duplicate.html"},
                {"name":"Bad","source":"https://example.org","type":"markdown"},
                {"name":"Missing"},
                {"name":"Stats","source":"stats/index.html","keep_alive":true},
                {"name":"External","source":"https://example.org","type":"link"}
            ]}
            """);
        Assert.Equal(new[] { "markdown", "webview", "link" }, pages.Select(p => p.Type));
        Assert.Equal("test.ico", pages[0].Icon.Source);
        Assert.True(pages[1].KeepAlive);
        Assert.Equal(3, _warnings.Count);
    }

    [Fact]
    public void UrlsEmbedByDefaultAndOnlyExplicitLinksLeaveTheApp()
    {
        var pages = Load("""
            {"version":1,"pages":[
                {"name":"Default","source":"https://example.org"},
                {"name":"Explicit","source":"http://example.org","type":"webview"},
                {"name":"External","source":"https://example.org","type":"link"},
                {"name":"Local","source":"index.html"}
            ]}
            """);
        Assert.Empty(_warnings);
        Assert.Equal(new[] { "webview", "webview", "link", "webview" }, pages.Select(p => p.Type));
        var url = new Uri(pages[0].Source);
        var local = new Uri("file:///index.html");
        Assert.True(pages[0].IsRemote);
        Assert.True(pages[0].AllowsNavigation(url, new Uri("https://example.org/redirect")));
        Assert.False(pages[0].AllowsNavigation(url, local));
        Assert.False(pages[3].AllowsNavigation(local, url));
    }

    [Theory]
    [InlineData("overview", true)]
    [InlineData("Missing", false)]
    [InlineData("Link", false)]
    public void OnlyEmbeddedPagesCanBeHome(string home, bool expected)
    {
        var pages = Load($$"""
            {"version":1,"home":"{{home}}","pages":[
                {"name":"Link","source":"https://example.org","type":"link"},
                {"name":"Overview","source":"index.html"}
            ]}
            """);
        Assert.False(pages[0].IsHome);
        Assert.Equal(expected, pages[1].IsHome);
    }

    [Fact]
    public void OnlyLocalHtmlReceivesExplicitCapabilities()
    {
        var pages = Load("""
            {"version":1,"pages":[
                {"name":"Read","source":"read.html","permissions":["task.read","unknown"]},
                {"name":"Control","source":"control.html","permissions":["task.control","screenshot"]},
                {"name":"Default","source":"index.html"},
                {"name":"Remote","source":"https://example.org","permissions":["task.control"]},
                {"name":"Guide","source":"guide.md","permissions":["task.read"]}
            ]}
            """);
        Assert.True(pages[0].Allows("status"));
        Assert.True(pages[0].Allows("task.list"));
        Assert.False(pages[0].Allows("unknown"));
        Assert.False(pages[1].Allows("task.list"));
        foreach (var method in new[] { "task.start", "task.stop", "task.run", "screenshot" })
        {
            Assert.False(pages[0].Allows(method));
            Assert.True(pages[1].Allows(method));
        }
        Assert.All(pages.Skip(2), p => Assert.Empty(p.Permissions));
    }

    [Fact]
    public async Task BridgeChecksDocumentPermissionAndVisibilityBeforeReturningData()
    {
        var page = Assert.Single(Load("""
            {"version":1,"pages":[{"name":"Test","source":"index.html","permissions":["task.read"]}]}
            """));
        var active = true;
        var calls = 0;
        var pending = new TaskCompletionSource<object>();
        var bridge = new PageBridge(page, () => active, (method, _) =>
        {
            calls++;
            return pending.Task;
        });
        string Request(string method) => JsonSerializer.Serialize(new { id = 1, token = bridge.Token, method });
        Assert.Null(await bridge.ReceiveAsync(Request("status").Replace(bridge.Token, "previous")));
        Assert.Contains("permission_denied", await bridge.ReceiveAsync(Request("task.start")));
        Assert.Equal(0, calls);
        var first = bridge.ReceiveAsync(Request("status"));
        Assert.Contains("busy", await bridge.ReceiveAsync(Request("status")));
        active = false;
        pending.SetResult(new { instance = "Demo" });
        var reply = await first;
        Assert.Contains("inactive_page", reply);
        Assert.DoesNotContain("Demo", reply);
        Assert.Contains("inactive_page", await bridge.ReceiveAsync(Request("status")));
        Assert.Equal(1, calls);
        active = true;
        using var response = JsonDocument.Parse((await bridge.ReceiveAsync(Request("status")))!);
        Assert.Equal("Demo", response.RootElement.GetProperty("result").GetProperty("instance").GetString());
    }

    [Fact]
    public void InvalidIconDoesNotDiscardPage()
    {
        var page = Assert.Single(Load("""
            {"version":1,"pages":[{"name":"Help","source":"test.md","icon":{"tint":"not-a-bool"}}]}
            """));
        Assert.Null(page.Icon.Source);
        Assert.Single(_warnings);
    }

    [Fact]
    public void ThemeSelectionAndLocaleFallback()
    {
        var page = Assert.Single(Load("""
            {"version":1,"fallback_language":"en-US","pages":[{
                "name":"Guide","label":"$guide","source":"{PROJECT_DIR}/{locale}.md",
                "icon":{"light":"light.svg","dark":"dark.png","selected":"selected.ico","tint":true}
            }]}
            """));
        Assert.Equal("light.svg", page.Icon.Choose(false, false));
        Assert.Equal("dark.png", page.Icon.Choose(true, false));
        Assert.Equal("selected.ico", page.Icon.Choose(true, true));
        Assert.True(page.Icon.Tint);
        var en = Path.Combine(_root, "en-US.md");
        File.WriteAllText(en, "# Test");
        Assert.Equal(en, page.ResolveFile(_root, page.Source, "ja-JP"));
        var messages = new Dictionary<string, string> { ["guide"] = "Test" };
        Assert.Equal("Test", ExtensionPage.Text(messages, page.Label, page.Name));
        Assert.Equal("Guide", ExtensionPage.Text(messages, "$unknown", page.Name));
        Assert.Equal("guide", ExtensionPage.Text(messages, "guide", page.Name));
    }

    [Theory]
    [InlineData("../other.md")]
    [InlineData("..\\other.html")]
    [InlineData("/outside.svg")]
    [InlineData("file:///outside.md")]
    [InlineData("https://example.org/other.svg")]
    public void RejectsNonProjectFiles(string source) =>
        Assert.Throws<InvalidDataException>(() => ExtensionPage.LocalFile(_root, source, "en-US"));

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
