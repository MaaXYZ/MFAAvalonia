using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Threading;
using MFAAvalonia.Helper;
using MFAAvalonia.Utilities;
using SukiUI;
using SukiUI.Models;
using SukiUI.Controls;

namespace MFAAvalonia.Extensions.MfaUI;

internal sealed class ExtensionMenu
{
    private readonly SukiSideMenu _menu;
    private readonly string? _fallbackLanguage;
    private IReadOnlyDictionary<string, string> _messages = new Dictionary<string, string>();
    private readonly Dictionary<SukiSideMenuItem, ExtensionPage> _items = new();

    public ExtensionMenu(SukiSideMenu menu)
    {
        _menu = menu;
        var pages = ExtensionPage.Load(AppPaths.DataRoot, msg => LoggerHelper.Warning($"mfa.json: {msg}"));
        if (pages.Count == 0) return;
        _fallbackLanguage = pages[0].FallbackLanguage;
        _messages = LanguageHelper.ProjectMessages(_fallbackLanguage);
        SukiSideMenuItem? home = null;
        foreach (var page in pages)
        {
            var item = new SukiSideMenuItem { IsContentMovable = false };
            // An in-window overlay would be hidden behind the WebView child HWND.
            ToolTip.SetShouldUseOverlayLayer(item, false);
            ToolTip.SetPlacement(item, PlacementMode.Right);
            ToolTip.SetHorizontalOffset(item, 4);
            ToolTip.SetVerticalOffset(item, 0);
            if (page.Type != "link") item.PageContent = new PageHost(page, () => menu.SelectedItem == item);
            _items.Add(item, page);
            Update(item, page);
            if (page.IsHome)
            {
                home = item;
                _menu.Items.Insert(0, item);
            }
            else _menu.Items.Add(item);
        }
        if (home != null) menu.SelectedItem = home;
        menu.PropertyChanged += SelectionChanged;
        menu.ActualThemeVariantChanged += Refresh;
        menu.Loaded += (_, _) => Attach();
        menu.Unloaded += (_, _) => Detach();
        if (menu.IsLoaded) Attach();
    }

    private void Attach()
    {
        SukiTheme.GetInstance().OnColorThemeChanged += RefreshColor;
        LanguageHelper.LanguageChanged += Refresh;
        Refresh(this, EventArgs.Empty);
    }

    private void Detach()
    {
        SukiTheme.GetInstance().OnColorThemeChanged -= RefreshColor;
        LanguageHelper.LanguageChanged -= Refresh;
        // Don't change selection here: the transition control is already unloaded.
        foreach (var item in _items.Keys)
            (item.PageContent as PageHost)?.ClearPage();
    }

    private void SelectionChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != TreeView.SelectedItemProperty) return;
        if (e.OldValue is SukiSideMenuItem old && _items.TryGetValue(old, out var previous))
            UpdateIcon(old, previous);
        if (e.NewValue is not SukiSideMenuItem item || !_items.TryGetValue(item, out var page)) return;
        UpdateIcon(item, page);
        if (page.Type != "link") return;
        var back = e.OldValue;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_menu.IsLoaded || _menu.SelectedItem != item) return;
            _menu.SelectedItem = back ?? _menu.Items[0];
            try { UrlUtilities.OpenUrl(page.Source); }
            catch (Exception ex) { LoggerHelper.Warning($"{page.Name}: {ex.Message}"); }
        });
    }

    private void RefreshColor(SukiColorTheme theme) => Refresh(this, EventArgs.Empty);

    private void Refresh(object? sender, EventArgs e)
    {
        _messages = LanguageHelper.ProjectMessages(_fallbackLanguage);
        foreach (var (item, page) in _items) Update(item, page);
    }

    private void Update(SukiSideMenuItem item, ExtensionPage page)
    {
        item.Header = ExtensionPage.Text(_messages, page.Label, page.Name);
        var description = ExtensionPage.Text(_messages, page.Description, "");
        ToolTip.SetTip(item, string.IsNullOrWhiteSpace(description) ? item.Header : description);
        UpdateIcon(item, page);
        (item.PageContent as PageHost)?.Refresh();
    }

    private void UpdateIcon(SukiSideMenuItem item, ExtensionPage page)
    {
        var source = page.Icon.Choose(_menu.ActualThemeVariant == ThemeVariant.Dark, item == _menu.SelectedItem);
        if (source?.StartsWith('$') == true) source = ExtensionPage.Text(_messages, source, "");
        var cacheKey = (source, source?.Contains("{locale}") == true ? LanguageHelper.CurrentLanguage : null);
        if (item.Icon != null && Equals(item.Tag, cacheKey)) return;
        item.Tag = cacheKey;
        item.Icon = PageIconFactory.Create(source, page);
    }
}
