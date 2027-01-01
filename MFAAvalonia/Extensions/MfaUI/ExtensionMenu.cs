using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MFAAvalonia.Helper.ValueType;
using MFAAvalonia.ViewModels.Pages;
using MFAAvalonia.Views.Pages;
using MFAAvalonia.Views.Mobile;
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
        PageHistory.Enabled = pages.Any(p => p.Allows("history.list"));
        if (pages.Count == 0) return;
        _fallbackLanguage = pages[0].FallbackLanguage;
        _messages = LanguageHelper.ProjectMessages(_fallbackLanguage);
        SukiSideMenuItem? home = null;
        foreach (var page in pages)
        {
            var item = new SukiSideMenuItem { IsContentMovable = false };
            // An in-window overlay would be hidden behind the WebView child HWND.
            ToolTip.SetShouldUseOverlayLayer(item, false);
            // The collapsed rail clips the label, but the row still measures at the expanded width.
            ToolTip.SetPlacement(item, PlacementMode.Custom);
            ToolTip.SetCustomPopupPlacementCallback(item, placement =>
            {
                // AnchorRectangle is already relative to the popup parent, not the menu item.
                // Keep its vertical center (including title bar and scroll offset) intact.
                var rect = placement.AnchorRectangle;
                if (!menu.IsMenuExpanded && item.Icon is Control icon && icon.TranslatePoint(default, item) is { } origin)
                    placement.AnchorRectangle = rect.WithWidth(origin.X + icon.Bounds.Width + 12);
                placement.Anchor = PopupAnchor.Right;
                placement.Gravity = PopupGravity.Right;
            });
            ToolTip.SetHorizontalOffset(item, 0);
            ToolTip.SetVerticalOffset(item, 0);
            if (page.Type != "link") item.PageContent = new PageHost(page, () => menu.SelectedItem == item, this);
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

    private IEnumerable<(string Id, SukiSideMenuItem Item)> Tabs()
    {
        foreach (var item in _menu.Items.OfType<SukiSideMenuItem>().Concat(_menu.FooterMenuItems))
        {
            if (!item.IsVisible || !item.IsEnabled) continue;
            if (_items.TryGetValue(item, out var page))
            {
                if (page.Type != "link") yield return ("page:" + page.Name, item);
                continue;
            }
            var id = item.Name switch
            {
                "TaskHomeItem" => "tasks",
                "MonitorItem" => "monitor",
                "ScreenshotPageItem" => "screenshot",
                "SettingsItem" => "settings",
                _ => null
            };
            if (id != null) yield return (id, item);
        }
    }

    internal object ListTabs() => Tabs().Select(tab => new
    {
        id = tab.Id, label = tab.Item.Header?.ToString(), selected = tab.Item == _menu.SelectedItem
    }).ToArray();

    internal string? CurrentTab => Tabs().FirstOrDefault(t => t.Item == _menu.SelectedItem).Id;
    internal string? HomeTab => Tabs().FirstOrDefault().Id;

    internal Action? PrepareNavigation(string? id)
    {
        var target = Tabs().FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)).Item;
        if (target == null) return null;
        var source = _menu.SelectedItem;
        return () =>
        {
            if (_menu.IsLoaded && _menu.SelectedItem == source && Tabs().Any(t => t.Item == target))
                _menu.SelectedItem = target;
        };
    }

    private readonly Dictionary<string, Queue<object>> _inbox = new();
    private readonly Dictionary<string, int> _badges = new();

    internal bool Send(ExtensionPage from, string? id, System.Text.Json.JsonElement data)
    {
        var target = Tabs().FirstOrDefault(t => t.Id == id).Item;
        if (target == null || !_items.TryGetValue(target, out var page) || page == from || !page.Allows("tabs.send"))
            return false;
        if (!_inbox.TryGetValue(page.Name, out var messages)) _inbox[page.Name] = messages = new();
        if (messages.Count >= 16) throw new PageError("inbox_full");
        messages.Enqueue(new { from = "page:" + from.Name, data = data.Clone() });
        return true;
    }

    internal void Deliver(ExtensionPage page, Action<object> send)
    {
        if (_inbox.Remove(page.Name, out var messages))
            foreach (var message in messages) send(message);
    }

    internal bool SetBadge(ExtensionPage page, int count)
    {
        if (count < 0) throw new PageError("invalid_arguments");
        var item = _items.Single(pair => pair.Value == page).Key;
        _badges[page.Name] = count;
        UpdateIcon(item, page);
        return true;
    }

    private static string OptionPath(Control control) => "/" + string.Join("/",
        control.GetVisualAncestors().Prepend(control).OfType<Control>()
            .Select(c => c.GetValue(TaskOptionGenerator.OptionTargetProperty)).OfType<string>()
            .Reverse().Select(name => name.Replace("~", "~0").Replace("/", "~1")));

    internal Action? PrepareTask(TaskQueueViewModel vm, DragItemViewModel row, string? option)
    {
        var navigate = PrepareNavigation("tasks");
        if (navigate == null || !row.IsTaskSupported) return null;
        return () =>
        {
            navigate();
            _ = RevealAsync();
        };

        async System.Threading.Tasks.Task RevealAsync()
        {
            try
            {
                // The side menu transitions asynchronously and the desktop panel builds rows in batches.
                Control? view = null;
                for (var attempt = 0; attempt < 40; attempt++)
                {
                    await System.Threading.Tasks.Task.Delay(50);
                    if (!_menu.IsLoaded || CurrentTab != "tasks" || !vm.TaskItemViewModels.Contains(row)
                        || Instances.InstanceTabBarViewModel.ActiveTab?.TaskQueueViewModel != vm) return;
                    if (view == null)
                    {
                        view = _menu.GetVisualDescendants().OfType<Control>().FirstOrDefault(v =>
                            v is TaskQueueView or MobileTaskQueueView && v.DataContext == vm && v.IsEffectivelyVisible);
                        if (view is TaskQueueView desktop) desktop.RevealTask(row);
                        else if (view is MobileTaskQueueView mobile) mobile.RevealTask(row);
                        else continue;
                        if (option == null) return;
                    }
                    var control = view.GetVisualDescendants().OfType<Control>().FirstOrDefault(c =>
                        c.IsEffectivelyVisible && c.GetValue(TaskOptionGenerator.OptionTargetProperty) != null && OptionPath(c) == option);
                    if (control == null) continue;
                    control.BringIntoView();
                    return;
                }
            }
            catch (Exception ex) { LoggerHelper.Warning($"MFA task navigation: {ex.Message}"); }
        }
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
        var count = _badges.GetValueOrDefault(page.Name);
        var cacheKey = (count, source, source?.Contains("{locale}") == true ? LanguageHelper.CurrentLanguage : null);
        if (item.Icon != null && Equals(item.Tag, cacheKey)) return;
        item.Tag = cacheKey;
        var icon = PageIconFactory.Create(source, page);
        if (count == 0) { item.Icon = icon; return; }
        var badge = new Border
        {
            Background = Avalonia.Media.Brushes.Crimson, CornerRadius = new CornerRadius(8),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
            Padding = new Thickness(3, 0), Margin = new Thickness(0, -4, -5, 0),
            Child = new TextBlock { Text = count > 99 ? "99+" : count.ToString(), FontSize = 10,
                Foreground = Avalonia.Media.Brushes.White }
        };
        item.Icon = new Grid { Width = 24, Height = 24, Children = { icon, badge } };
    }
}
