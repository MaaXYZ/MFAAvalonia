using System;
using System.IO;
using System.Linq;
using MFAAvalonia.Controls;
using SukiUI.Controls;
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
    private readonly ExtensionMenu? _menu;
    private readonly Func<bool>? _selected;
    private string? _path;
    private IDisposable? _reparenting;
    private PageBridge? _bridge;
    private PageEvents? _events;
    private PageActions? _actions;
    private static readonly Lazy<string?> FrameworkVersion = new(() =>
    {
        try { return MaaFramework.Binding.Interop.Native.MaaUtility.MaaVersion(); }
        catch (Exception) { return null; }
    });
    private static readonly Lazy<string> Script = new(() =>
    {
        using var reader = new StreamReader(typeof(PageHost).Assembly.GetManifestResourceStream("MfaUI.page.js")!);
        return reader.ReadToEnd();
    });

    public PageHost(ExtensionPage page, Func<bool>? selected = null, ExtensionMenu? menu = null)
    {
        _page = page;
        _menu = menu;
        _selected = selected;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Loaded += (_, _) =>
        {
            _reparenting?.Dispose();
            _reparenting = null;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            if (_page.KeepAlive) StopEvents();
            else ClearPage();
        };
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_page.KeepAlive && Content is NativeWebView web) _reparenting ??= web.BeginReparenting();
        base.OnDetachedFromVisualTree(e);
    }

    private void StopEvents()
    {
        _actions?.StopPreview();
        if (_events == null) return;
        _events.Dispose();
        _events = null;
        if (_bridge != null && Content is NativeWebView web) SendEvent(web, _bridge, "page.hide", null);
    }

    private async void SendEvent(NativeWebView web, PageBridge document, string type, object? data)
    {
        if (_bridge != document || Content != web) return;
        if (type != "page.hide" && (!IsLoaded || !IsEffectivelyVisible || _selected?.Invoke() == false)) return;
        try
        {
            await web.InvokeScript($"window.mfa?.event('{document.Token[..12]}', '{type}', {JsonSerializer.Serialize(data)})");
        }
        catch (Exception ex) { LoggerHelper.Warning($"MFA Pages {_page.Name}: {ex.Message}"); }
    }

    public void ClearPage()
    {
        StopEvents();
        _reparenting?.Dispose();
        _reparenting = null;
        _bridge = null;
        _actions = null;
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
            web.AttachedToVisualTree += (_, _) =>
            {
                if (TopLevel.GetTopLevel(web) is SukiWindow window)
                    window.Hosts.OfType<DesktopToastLayer>().FirstOrDefault()?.Track(web);
            };
            web.NewWindowRequested += (_, e) => e.Handled = true;
            if (!_page.IsRemote && _page.Permissions.Count > 0)
            {
                web.WebMessageReceived += async (_, e) =>
                {
                    if (Content != web || _bridge is not { } document) return;
                    var body = e.Body;
                    // Leave the native message callback before opening dialogs or changing tabs.
                    await System.Threading.Tasks.Task.Yield();
                    if (_bridge != document) return;
                    Action? navigate = null;
                    var reply = await document.ReceiveAsync(body, action => navigate = action);
                    if (reply == null || _bridge != document) return;
                    try
                    {
                        await web.InvokeScript($"window.mfa?.receive({reply})");
                        if (_bridge == document && IsLoaded && IsEffectivelyVisible) navigate?.Invoke();
                    }
                    catch (Exception ex) { LoggerHelper.Warning($"MFA Pages {_page.Name}: {ex.Message}"); }
                };
            }
            web.NavigationStarted += (_, e) =>
            {
                e.Cancel = !_page.AllowsNavigation(uri, e.Request);
                if (!e.Cancel && Content == web) { StopEvents(); _bridge = null; }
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
                _actions = new PageActions(_page, Active, _menu);
                document = new PageBridge(_page, Active, _actions.ExecuteAsync);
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

    // Reports are not PageHost documents. No bridge, initialization script or page events.
    internal static Window OpenReport(Window owner, PageData.HtmlReport report)
    {
        var web = CreateWebView(reportProfile: true);
        var window = new Window
        {
            Title = Path.GetFileName(report.Source.LocalPath), Content = web,
            Width = 1000, Height = 720, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        web.NewWindowRequested += (_, e) => e.Handled = true;
        web.NavigationStarted += (_, e) => e.Cancel = e.Request != report.Source;
        web.AdapterCreated += (_, _) =>
        {
            try { web.Navigate(report.Source); }
            catch (Exception ex) { LoggerHelper.Warning(ex.Message); window.Close(); }
        };
        window.Closed += (_, _) => (web as IDisposable)?.Dispose();
        window.Show(owner);
        return window;
    }

    internal static NativeWebView CreateWebView(bool reportProfile = false)
    {
        var web = new NativeWebView();
        if (OperatingSystem.IsWindows())
        {
            // EdgeHTML (WebView1) aborts file: navigation. Do not silently fall back to it.
            web.AdapterPreference = [WebViewAdapterType.WebView2];
            var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MFAAvalonia", reportProfile ? "ReportWebView2" : "WebView2", ProjectProfileId());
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
            if (_bridge is not { } document) return;
            var dark = ActualThemeVariant == ThemeVariant.Dark;
            var state = JsonSerializer.Serialize(new
            {
                token = document.Token, permissions = _page.Permissions.Where(ExtensionPage.Capabilities.ContainsKey),
                capabilities = ExtensionPage.Capabilities,
                app = new { version = ViewModels.Windows.RootViewModel.Version, frameworkVersion = FrameworkVersion.Value,
                    platform = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                    architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString() },
                project = new { name = MaaFW.MaaProcessor.Interface?.Name, version = MaaFW.MaaProcessor.Interface?.Version },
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
            if (_bridge != document || !IsLoaded || _events != null) return;
            _events = new PageEvents(_page, (type, data) => SendEvent(web, document, type, data), () => _actions?.StopPreview(), name => _actions?.AcceptNode(name) == true);
            _events.Start();
            SendEvent(web, document, "page.show", null);
            if (_selected?.Invoke() != false && IsEffectivelyVisible)
                _menu?.Deliver(_page, data => SendEvent(web, document, "tabs.message", data));
        }
        catch (Exception ex) { FailWeb(web, ex.Message); }
    }
}
