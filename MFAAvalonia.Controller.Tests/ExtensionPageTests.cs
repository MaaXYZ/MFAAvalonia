using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using MFAAvalonia.Extensions.MfaUI;
using MFAAvalonia.Extensions.MaaFW;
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
    public async Task NavigationRequiresSeparatePermissionAndWaitsForTheReply()
    {
        var pages = Load("""
            {"version":1,"pages":[
                {"name":"Panel","source":"index.html","permissions":["navigation"]},
                {"name":"Remote","source":"https://example.org","permissions":["navigation"]},
                {"name":"Read","source":"read.html","permissions":["task.read"]}
            ]}
            """);
        Assert.False(pages[0].Allows("screenshot"));
        Assert.False(pages[0].Allows("task.run"));
        foreach (var method in new[] { "tabs.list", "tabs.open" })
        {
            Assert.True(pages[0].Allows(method));
            Assert.False(pages[1].Allows(method));
            Assert.False(pages[2].Allows(method));
        }
        string? selected = null;
        Action? afterReply = null;
        var bridge = new PageBridge(pages[0], () => true, (_, id) =>
            Task.FromResult<object>((Action)(() => selected = id)));
        var request = JsonSerializer.Serialize(new { id = 1, token = bridge.Token, method = "tabs.open", name = "tasks" });
        var reply = await bridge.ReceiveAsync(request, action => afterReply = action);
        Assert.Null(selected);
        using var response = JsonDocument.Parse(reply!);
        Assert.True(response.RootElement.GetProperty("result").GetBoolean());
        Assert.NotNull(afterReply);
        afterReply();
        Assert.Equal("tasks", selected);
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
    public void PageStorageIsScopedAndNeverUsesKeysAsPaths()
    {
        var args = JsonSerializer.SerializeToElement(new { key = "../task.json", value = new { count = 7 } });
        object Read(string page) => PageStorage.Execute(_root, page, "storage.get", args);
        Assert.True((bool)PageStorage.Execute(_root, "A", "storage.set", args));
        Assert.Null(Read("B"));
        Assert.Equal(7, ((JsonElement)Read("a")).GetProperty("count").GetInt32());
        Assert.False(File.Exists(Path.Combine(_root, "task.json")));
        var huge = JsonSerializer.SerializeToElement(new { key = "../task.json", value = new string('X', 262144) });
        Assert.Throws<PageError>(() => PageStorage.Execute(_root, "A", "storage.set", huge));
        Assert.Equal(7, ((JsonElement)Read("A")).GetProperty("count").GetInt32());
        Assert.True((bool)PageStorage.Execute(_root, "A", "storage.remove", args));
        Assert.Null(Read("A"));
    }

    [Fact]
    public void OptionValuesRejectInvalidChoicesAndResetToProjectDefaults()
    {
        var def = new MaaInterface.MaaInterfaceOption { Type = "switch", Cases = [new() { Name = "No" }, new() { Name = "Yes" }] };
        var selection = new MaaInterface.MaaInterfaceSelectOption();
        Assert.Equal("No", PageOptions.Value(def, selection));
        PageOptions.Set(def, selection, JsonSerializer.SerializeToElement(true));
        Assert.Equal("Yes", PageOptions.Value(def, selection));
        Assert.Throws<PageError>(() => PageOptions.Set(def, selection, JsonSerializer.SerializeToElement("unknown")));
        PageOptions.Set(def, selection, JsonSerializer.SerializeToElement<string?>(null));
        Assert.Equal("No", PageOptions.Value(def, selection));
        def.Type = "checkbox";
        PageOptions.Set(def, selection, JsonSerializer.SerializeToElement(new[] { "Yes" }));
        Assert.Equal("Yes", Assert.Single(selection.SelectedCases!));
        Assert.Throws<PageError>(() => PageOptions.Set(def, selection, JsonSerializer.SerializeToElement(new[] { "No", "No" })));
    }

    [Fact]
    public void PageInputOnlyExposesDeclaredNonSensitiveFields()
    {
        var def = new MaaInterface.MaaInterfaceOption { Type = "input", Inputs = [new() { Name = "count", Default = "1" }] };
        var selection = new MaaInterface.MaaInterfaceSelectOption { Data = new() { ["stale"] = "hidden" } };
        PageOptions.Set(def, selection, JsonSerializer.SerializeToElement(3));
        var fields = Assert.IsType<Dictionary<string, string>>(PageOptions.Value(def, selection));
        Assert.Equal("3", Assert.Single(fields).Value);
        def.Inputs[0].Password = true;
        Assert.Throws<PageError>(() => PageOptions.Value(def, selection));
        Assert.Throws<PageError>(() => PageOptions.Set(def, selection, JsonSerializer.SerializeToElement(5)));
        def.Inputs[0].Password = false;
        def.Inputs[0].InputType = "file";
        Assert.False(PageOptions.Safe(def));
    }

    [Fact]
    public void EachSdkMethodRequiresItsOwnDeclaredCapability()
    {
        var page = Assert.Single(Load("""{"version":1,"pages":[{"name":"Local","source":"local.html"}]}"""));
        var all = ExtensionPage.Capabilities.SelectMany(group => group.Value).ToArray();
        Assert.Equal(all.Length, all.Distinct().Count());
        foreach (var (key, methods) in ExtensionPage.Capabilities)
        {
            var granted = page with { Permissions = new HashSet<string> { key } };
            Assert.Equal(methods, all.Where(granted.Allows));
            Assert.DoesNotContain(all, (granted with { Source = "https://example.org" }).Allows);
        }
    }

    [Fact]
    public void PageNodesNeedLocalPermissionAndExactEntry()
    {
        var pages = Load("""
            {"version":1,"pages":[
              {"name":"Panel","source":"a.html","permissions":["recognition","pipeline"],"recognition_nodes":["Read"],"pipeline_entries":["Run"]},
              {"name":"Untrusted","source":"https://example.org","permissions":["pipeline"],"pipeline_entries":["Run"]},
              {"name":"Missing","source":"b.html","pipeline_entries":["Run"]}]}
            """);
        Assert.True(pages[0].CanInvoke("recognition.run", "Read"));
        Assert.True(pages[0].CanInvoke("pipeline.run", "Run"));
        Assert.False(pages[0].CanInvoke("pipeline.run", "Read"));
        Assert.False(pages[0].CanInvoke("pipeline.run", "run"));
        Assert.False(pages[0].CanInvoke("recognition.run", null));
        Assert.False(pages[1].CanInvoke("pipeline.run", "Run"));
        Assert.False(pages[2].CanInvoke("pipeline.run", "Run"));
    }

    [Fact]
    public async Task PageHistoryIsBoundedNewestFirstAndCountsOutcomes()
    {
        var path = Path.Combine(_root, "history.json");
        var row = new PageHistory.Entry("Demo", "task", "succeeded", DateTimeOffset.UtcNow, 42);
        File.WriteAllText(path, JsonSerializer.Serialize(Enumerable.Repeat(row, 500)));
        PageHistory.Append(path, row with { status = "failed" });
        PageHistory.Append(path, row with { status = "stopped" });
        var rows = await PageHistory.Read(path);
        Assert.Equal(500, rows.Length);
        Assert.Equal("stopped", rows[0].status);
        var stats = JsonSerializer.SerializeToElement(PageHistory.Stats(rows));
        Assert.Equal(498, stats.GetProperty("succeeded").GetInt32());
        Assert.Equal(21000, stats.GetProperty("durationMs").GetInt32());
    }

    [Fact]
    public void PageDataUsesDeclaredRootsAndTypedFilesOnly()
    {
        var page = Assert.Single(Load("""
          {"version":1,"pages":[{"name":"Panel","source":"a.html","permissions":["data.read"],
            "data_roots":{"stats":"{PI_USER_DATA_DIR}/stats","assets":"{PROJECT_DIR}/resource/demo","bad":"{PI_USER_DATA_DIR}/config"}}]}
          """));
        var stats = Directory.CreateDirectory(Path.Combine(_root, "stats"));
        File.WriteAllText(Path.Combine(stats.FullName, "result.json"), "{\"ok\":true}");
        File.WriteAllText(Path.Combine(stats.FullName, "private.ini"), "secret");
        File.WriteAllText(Path.Combine(stats.FullName, "report.md"), "report");
        Directory.CreateDirectory(Path.Combine(_root, "resource", "demo"));
        object Read(string method, string root, string path) => PageData.Read(_root, page, method,
            JsonSerializer.SerializeToElement(new { root, path }));
        Assert.Equal(2, JsonSerializer.SerializeToElement(Read("data.list", "stats", "")).GetArrayLength());
        Assert.Equal(0, JsonSerializer.SerializeToElement(Read("data.list", "assets", "")).GetArrayLength());
        File.WriteAllBytes(Path.Combine(_root, "resource", "demo", "item.png"), [137, 80, 78, 71]);
        Assert.Equal("data:image/png;base64,iVBORw==", Read("data.image", "assets", "item.png"));
        Assert.True(((JsonElement)Read("data.readJson", "stats", "result.json")).GetProperty("ok").GetBoolean());
        Assert.Equal("report", Read("data.openReport", "stats", "report.md"));
        foreach (var path in new[] { "../mfa.json", @"..\\mfa.json", "/mfa.json", "private.ini", "report.md", "result.json:other" })
            Assert.Throws<PageError>(() => Read("data.readJson", "stats", path));
        Assert.Throws<PageError>(() => Read("data.list", "bad", ""));
        Assert.Throws<PageError>(() => Read("data.list", "unknown", ""));
    }

    [Fact]
    public void DataPagesKeepLegacyArraysAndExposeStableMetadata()
    {
        var page = Assert.Single(Load("""
            {"version":1,"pages":[{"name":"Test","source":"a.html","permissions":["data.read"],
             "data_roots":{"reports":"{PI_USER_DATA_DIR}/reports"}}]}
            """));
        var dir = Directory.CreateDirectory(Path.Combine(_root, "reports"));
        var time = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (var name in new[] { "c.htm", "b.html", "a.json" })
        {
            var file = Path.Combine(dir.FullName, name);
            File.WriteAllText(file, "{}");
            File.SetLastWriteTimeUtc(file, time);
        }
        File.SetLastWriteTimeUtc(Path.Combine(dir.FullName, "c.htm"), time.AddHours(1));
        JsonElement List(int pageNo, int size) => JsonSerializer.SerializeToElement(PageData.Read(_root, page, "data.list",
            JsonSerializer.SerializeToElement(new { root = "reports", path = "", pagination = new { page = pageNo, pageSize = size } })));
        var first = List(1, 2);
        Assert.Equal(3, first.GetProperty("total").GetInt32());
        Assert.True(first.GetProperty("hasMore").GetBoolean());
        var items = first.GetProperty("items");
        Assert.Equal("c.htm", items[0].GetProperty("name").GetString());
        Assert.Equal("a.json", items[1].GetProperty("name").GetString());
        Assert.Equal(time, items[1].GetProperty("modifiedAt").GetDateTime());
        Assert.Equal(2, items[1].GetProperty("size").GetInt64());
        Assert.False(List(2, 2).GetProperty("hasMore").GetBoolean());
        Assert.Equal(0, List(int.MaxValue, 500).GetProperty("items").GetArrayLength());
        Assert.Throws<PageError>(() => List(0, 1));
        Assert.Throws<PageError>(() => List(1, 501));
        object Read(string method, string path) => PageData.Read(_root, page, method,
            JsonSerializer.SerializeToElement(new { root = "reports", path }));
        Assert.Equal(3, JsonSerializer.SerializeToElement(Read("data.list", "")).GetArrayLength());
        Assert.IsType<PageData.HtmlReport>(Read("data.openReport", "b.html"));
        Assert.IsType<PageData.HtmlReport>(Read("data.openReport", "c.htm"));
        Assert.Throws<PageError>(() => Read("data.openReport", "../b.html"));
        Assert.Throws<PageError>(() => Read("data.readJson", "b.html"));
        var large = Path.Combine(dir.FullName, "a.json");
        File.WriteAllText(large, "{}" + new string(' ', 8 * 1024 * 1024 - 2));
        Assert.IsType<JsonElement>(Read("data.readJson", "a.json"));
        File.AppendAllText(large, " ");
        Assert.Equal("file_too_large", Assert.Throws<PageError>(() => Read("data.readJson", "a.json")).Message);
    }

    [Fact]
    public async Task NodeFilterCanNarrowOrSuspendEvents()
    {
        var page = Assert.Single(Load("""{"version":1,"pages":[{"name":"Test","source":"a.html","permissions":["node.read"]}]}"""));
        var actions = new PageActions(page, () => true, null);
        await actions.ExecuteAsync("node.subscribe", "[\"Demo\"]");
        Assert.True(actions.AcceptNode("Demo"));
        Assert.False(actions.AcceptNode("demo"));
        await actions.ExecuteAsync("node.subscribe", "[]");
        Assert.False(actions.AcceptNode("Demo"));
        await actions.ExecuteAsync("node.subscribe", "null");
        Assert.True(actions.AcceptNode("Demo"));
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
