using System;
using System.IO;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Markdown.Avalonia.Full;
using MFAAvalonia.Helper;

namespace MFAAvalonia.Extensions.MfaUI;

internal sealed class PageHost : ContentControl
{
    private readonly ExtensionPage _page;
    private readonly Func<bool>? _selected;
    private string? _path;
    private IDisposable? _reparenting;
    private PageBridge? _bridge;
    private static readonly Lazy<string> Script = new(() =>
    {
        using var reader = new StreamReader(typeof(PageHost).Assembly.GetManifestResourceStream("MfaUI.page.js")!);
        return reader.ReadToEnd();
    });

    public PageHost(ExtensionPage page, Func<bool>? selected = null)
    {
        _page = page;
        _selected = selected;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Loaded += (_, _) =>
        {
            _reparenting?.Dispose();
            _reparenting = null;
            Refresh();
        };
        Unloaded += (_, _) => { if (!_page.KeepAlive) ClearPage(); };
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_page.KeepAlive && Content is NativeWebView web) _reparenting ??= web.BeginReparenting();
        base.OnDetachedFromVisualTree(e);
    }

    public void ClearPage()
    {
        _reparenting?.Dispose();
        _reparenting = null;
        _bridge = null;
        _path = null;
        var previous = Content;
        Content = null;
        (previous as IDisposable)?.Dispose();
    }

    public void Refresh()
    {
        if (!IsLoaded) return;
        try
        {
            var file = _page.IsRemote ? _page.Source : _page.ResolveFile(AppPaths.DataRoot, _page.Source, LanguageHelper.CurrentLanguage);
            if (_path == file)
            {
                if (_bridge != null && Content is NativeWebView current) UpdateWeb(current);
                return;
            }
            ClearPage();
            _path = file;
            if (_page.Type == "markdown")
            {
                Content = new MarkdownScrollViewer
                {
                    AssetPathRoot = Path.GetDirectoryName(file), Markdown = File.ReadAllText(file), Margin = new Thickness(16)
                };
                return;
            }
            var uri = new Uri(file);
            var web = CreateWebView();
            web.NewWindowRequested += (_, e) => e.Handled = true;
            if (!_page.IsRemote && _page.Permissions.Count > 0)
            {
                web.WebMessageReceived += async (_, e) =>
                {
                    if (Content != web || _bridge is not { } document) return;
                    var reply = await document.ReceiveAsync(e.Body);
                    if (reply == null || _bridge != document) return;
                    try { await web.InvokeScript($"window.mfa?.receive({reply})"); }
                    catch (Exception ex) { LoggerHelper.Warning($"MFA Pages {_page.Name}: {ex.Message}"); }
                };
            }
            web.NavigationStarted += (_, e) =>
            {
                e.Cancel = !_page.AllowsNavigation(uri, e.Request);
                if (!e.Cancel && Content == web) _bridge = null;
            };
            web.NavigationCompleted += (_, e) =>
            {
                if (Content != web || !_page.AllowsNavigation(uri, e.Request)) return;
                if (!e.IsSuccess) { FailWeb(web, "WebView: " + _page.Source); return; }
                // Remote sites never receive the project dictionary or the local page SDK.
                if (_page.IsRemote) return;
                PageBridge? document = null;
                bool Active() => _bridge == document && Content == web && IsLoaded && IsEffectivelyVisible
                    && (_selected?.Invoke() ?? true);
                document = new PageBridge(_page, Active, new PageActions(_page, Active).ExecuteAsync);
                _bridge = document;
                UpdateWeb(web);
            };
            web.ProcessTerminated += (_, e) => FailWeb(web, e.Reason.ToString());
            web.PropertyChanged += (_, e) =>
            {
                if (e.Property == NativeWebView.AdapterInfoProperty &&
                    web.AdapterInfo is DetailedWebViewAdapterInfo { UnavailableReason: { Length: > 0 } reason } info)
                    FailWeb(web, $"{info.Type}: {reason}");
            };
            // Assigning Source before attachment defers navigation to an async native callback,
            // outside Refresh's try/catch. Navigate explicitly once the adapter is ready instead.
            web.AdapterCreated += (_, _) =>
            {
                if (Content != web) return;
                try
                {
                    LoggerHelper.Info($"mfa.json {_page.Name}: {web.AdapterInfo}");
                    web.Navigate(uri);
                }
                catch (Exception ex) { FailWeb(web, ex.Message); }
            };
            Content = web;
        }
        catch (Exception ex) { Fail(ex.Message); }
    }

    internal static NativeWebView CreateWebView()
    {
        var web = new NativeWebView();
        if (OperatingSystem.IsWindows())
        {
            // EdgeHTML (WebView1) aborts file: navigation. Do not silently fall back to it.
            web.AdapterPreference = [WebViewAdapterType.WebView2];
            var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MFAAvalonia", "WebView2", ProjectProfileId());
            web.EnvironmentRequested += (_, args) =>
            {
                if (args is WindowsWebView2EnvironmentRequestedEventArgs options)
                    options.UserDataFolder = profile;
            };
        }
        return web;
    }

    // Isolate WebView2 data between projects without writing alongside the executable.
    private static string ProjectProfileId() => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(AppPaths.DataRoot)))[..24];

    private void FailWeb(NativeWebView web, string message) => Dispatcher.UIThread.Post(() =>
    {
        if (Content == web) Fail(message);
    });

    private void Fail(string message)
    {
        ClearPage();
        LoggerHelper.Warning($"mfa.json {_page.Name}: {message}");
        Content = new TextBlock { Text = $"{_page.Name}: {message}", Margin = new Thickness(24), TextWrapping = TextWrapping.Wrap };
    }

    private string CssColor(string key, string fallback)
    {
        if (!this.TryFindResource(key, ActualThemeVariant, out var resource)) return fallback;
        if (resource is ISolidColorBrush brush) resource = brush.Color;
        return resource is Color c ? $"#{c.R:x2}{c.G:x2}{c.B:x2}{c.A:x2}" : fallback;
    }

    private async void UpdateWeb(NativeWebView web)
    {
        try
        {
            var dark = ActualThemeVariant == ThemeVariant.Dark;
            var state = JsonSerializer.Serialize(new
            {
                token = _bridge?.Token, permissions = _page.Permissions,
                locale = LanguageHelper.CurrentLanguage, messages = LanguageHelper.ProjectMessages(_page.FallbackLanguage),
                theme = new
                {
                    mode = dark ? "dark" : "light",
                    colors = new System.Collections.Generic.Dictionary<string, string>
                    {
                        ["primary"] = CssColor("SukiPrimaryColor", "#6174dc"),
                        ["background"] = dark ? "#202124" : "#f6f7fa",
                        ["foreground"] = CssColor("SukiText", dark ? "#ffffff" : "#111111"),
                        ["card-background"] = CssColor("SukiCardBackground", dark ? "#323232" : "#ffffff")
                    }
                }
            });
            await web.InvokeScript($"{Script.Value}(JSON.parse({JsonSerializer.Serialize(state)}))");
        }
        catch (Exception ex) { FailWeb(web, ex.Message); }
    }
}
