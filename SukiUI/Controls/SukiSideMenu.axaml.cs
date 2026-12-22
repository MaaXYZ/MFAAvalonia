using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Interactivity;
using Avalonia.Data.Converters;
using Avalonia.Threading;
using SukiUI.Enums;

namespace SukiUI.Controls;

public class SukiSideMenu : TreeView
{
    public static readonly StyledProperty<string?> SearchTextProperty =
        AvaloniaProperty.Register<SukiSideMenu, string?>(nameof(SearchText));

    public static readonly StyledProperty<bool> IsSearchEnabledProperty =
        AvaloniaProperty.Register<SukiSideMenu, bool>(nameof(IsSearchEnabled), defaultValue: false);

    public static readonly StyledProperty<bool> IsContentVisibleProperty =
        AvaloniaProperty.Register<SukiSideMenu, bool>(nameof(IsContentVisible), defaultValue: true);

    public static readonly StyledProperty<bool> SidebarToggleEnabledProperty = AvaloniaProperty.Register<SukiSideMenu, bool>(nameof(SidebarToggleEnabled), defaultValue: true);

    public bool IsContentVisible
    {
        get => GetValue(IsContentVisibleProperty);
        set => SetValue(IsContentVisibleProperty, value);
    }

    public bool SidebarToggleEnabled
    {
        get => GetValue(SidebarToggleEnabledProperty);
        set => SetValue(SidebarToggleEnabledProperty, value);
    }

    public string? SearchText
    {
        get => GetValue(SearchTextProperty);
        set => SetValue(SearchTextProperty, value);
    }

    public bool IsSearchEnabled
    {
        get => GetValue(IsSearchEnabledProperty);
        set => SetValue(IsSearchEnabledProperty, value);
    }

    public static readonly StyledProperty<bool> IsToggleButtonVisibleProperty =
        AvaloniaProperty.Register<SukiSideMenu, bool>(nameof(IsToggleButtonVisible), defaultValue: true);

    public bool IsToggleButtonVisible
    {
        get => GetValue(IsToggleButtonVisibleProperty);
        set => SetValue(IsToggleButtonVisibleProperty, value);
    }

    public static readonly StyledProperty<bool> IsMenuExpandedProperty =
        AvaloniaProperty.Register<SukiSideMenu, bool>(nameof(IsMenuExpanded), defaultValue: true);

    public bool IsMenuExpanded
    {
        get => GetValue(IsMenuExpandedProperty);
        set => SetValue(IsMenuExpandedProperty, value);
    }

    // The pane and its rows use the same width, including overrides and density changes.
    public static readonly StyledProperty<double> ClosePaneLengthProperty =
        AvaloniaProperty.Register<SukiSideMenu, double>(nameof(ClosePaneLength), 48, inherits: true,
            validate: value => double.IsFinite(value) && value > 0);

    public double ClosePaneLength
    {
        get => GetValue(ClosePaneLengthProperty);
        set => SetValue(ClosePaneLengthProperty, value >= 48 ? value : throw new ArgumentOutOfRangeException(nameof(value)));
    }

    public static readonly StyledProperty<int> OpenPaneLengthProperty =
        AvaloniaProperty.Register<SukiSideMenu, int>(nameof(OpenPaneLength), defaultValue: 220,
            coerce: (_, value) => Math.Max(150, value));

    public int OpenPaneLength
    {
        get => GetValue(OpenPaneLengthProperty);
        set => SetValue(OpenPaneLengthProperty, value);
    }

    public static readonly StyledProperty<SideMenuTogglePaneButtonPositionOptions> TogglePaneButtonPositionProperty =
        AvaloniaProperty.Register<SukiSideMenu, SideMenuTogglePaneButtonPositionOptions>(
            nameof(TogglePaneButtonPosition),
            defaultValue: SideMenuTogglePaneButtonPositionOptions.Right);

    public SideMenuTogglePaneButtonPositionOptions TogglePaneButtonPosition
    {
        get => GetValue(TogglePaneButtonPositionProperty);
        set => SetValue(TogglePaneButtonPositionProperty, value);
    }

    public static readonly StyledProperty<bool> IsSelectedItemContentMovableProperty =
        AvaloniaProperty.Register<SukiSideMenu, bool>(nameof(IsSelectedItemContentMovable), defaultValue: true);

    public bool IsSelectedItemContentMovable
    {
        get => GetValue(IsSelectedItemContentMovableProperty);
        set => SetValue(IsSelectedItemContentMovableProperty, value);
    }

    public static readonly StyledProperty<double> HeaderMinHeightProperty =
        AvaloniaProperty.Register<SukiSideMenu, double>(nameof(HeaderMinHeight));

    public double HeaderMinHeight
    {
        get => GetValue(HeaderMinHeightProperty);
        set => SetValue(HeaderMinHeightProperty, value);
    }

    public static readonly StyledProperty<object?> HeaderContentProperty =
        AvaloniaProperty.Register<SukiSideMenu, object?>(nameof(HeaderContent));

    public object? HeaderContent
    {
        get => GetValue(HeaderContentProperty);
        set => SetValue(HeaderContentProperty, value);
    }

    public static readonly StyledProperty<object?> FooterContentProperty =
        AvaloniaProperty.Register<SukiSideMenu, object?>(nameof(FooterContent));

    public object? FooterContent
    {
        get => GetValue(FooterContentProperty);
        set => SetValue(FooterContentProperty, value);
    }

    public static readonly StyledProperty<object?> FooterActionsContentProperty =
        AvaloniaProperty.Register<SukiSideMenu, object?>(nameof(FooterActionsContent));

    public object? FooterActionsContent
    {
        get => GetValue(FooterActionsContentProperty);
        set => SetValue(FooterActionsContentProperty, value);
    }

    public static readonly StyledProperty<ObservableCollection<SukiSideMenuItem>> FooterMenuItemsProperty =
        AvaloniaProperty.Register<SukiSideMenu, ObservableCollection<SukiSideMenuItem>>(
            nameof(FooterMenuItems));
    public IList<SukiSideMenuItem> FooterMenuItems => GetValue(FooterMenuItemsProperty);

    public static readonly StyledProperty<IEnumerable<SukiSideMenuItem>?> FooterMenuItemsSourceProperty =
        AvaloniaProperty.Register<SukiSideMenu, IEnumerable<SukiSideMenuItem>?>(nameof(FooterMenuItemsSource));

    public IEnumerable<SukiSideMenuItem>? FooterMenuItemsSource
    {
        get => GetValue(FooterMenuItemsSourceProperty);
        set => SetValue(FooterMenuItemsSourceProperty, value);
    }

    public static readonly StyledProperty<object?> ContentProperty =
        AvaloniaProperty.Register<SukiSideMenu, object?>(nameof(Content));

    public object? Content
    {
        get => GetValue(ContentProperty);
        set => SetValue(ContentProperty, value);
    }

    public static readonly StyledProperty<bool> UseCustomContentProperty =
        AvaloniaProperty.Register<SukiSideMenu, bool>(nameof(UseCustomContent), defaultValue: false);

    public bool UseCustomContent
    {
        get => GetValue(UseCustomContentProperty);
        set => SetValue(UseCustomContentProperty, value);
    }

    private bool IsSpacerVisible => !IsMenuExpanded;

    private INameScope? _parts;
    private SukiTransitioningContentControl? _contentControl;
    private Grid? _spacer;
    private Button? _toggleButton;

    public SukiSideMenu()
    {
        SelectionMode = SelectionMode.Single | SelectionMode.AlwaysSelected;
        SetCurrentValue(FooterMenuItemsProperty, new ObservableCollection<SukiSideMenuItem>());
    }

    /// <summary>A named part of the applied template (the motion animates them).</summary>
    internal Control? Part(string name) => _parts?.Find<Control>(name);

    private void UpdateMenuItemsExpansion()
    {
        foreach (var item in GetMenuItems())
            item.IsTopMenuExpanded = IsMenuExpanded;
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _parts = e.NameScope;

        if (SelectedItem is null)
            SelectedItem = Items.FirstOrDefault() ?? FooterMenuItems.FirstOrDefault();

        if (_toggleButton is not null)
            _toggleButton.Click -= ToggleButtonOnClick;
        _toggleButton = e.NameScope.Get<Button>("PART_SidebarToggleButton");
        _toggleButton.Click += ToggleButtonOnClick;
        _contentControl = e.NameScope.Get<SukiTransitioningContentControl>("PART_TransitioningContentControl");
        SetContentControlContent();
        _spacer = e.NameScope.Get<Grid>("PART_Spacer");
        _spacer.IsVisible = IsSpacerVisible;
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        SetContentControlContent();
        UpdateMenuItemsExpansion();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == SearchTextProperty)
        {
            FilterItems(change.GetNewValue<string?>());
        }

        if (change.Property == FooterMenuItemsSourceProperty)
        {
            var items = FooterMenuItemsSource?.ToArray() ?? [];
            var selected = SelectedItem as SukiSideMenuItem;
            var removedSelection = selected != null && FooterMenuItems.Contains(selected) && !items.Contains(selected);
            if (removedSelection)
                selected!.IsSelected = false;
            FooterMenuItems.Clear();
            foreach (var item in items)
                FooterMenuItems.Add(item);
            if (removedSelection || (SelectedItem == null && IsLoaded))
                SelectedItem = Items.FirstOrDefault() ?? items.FirstOrDefault();
        }
        if (change.Property == SelectedItemProperty)
        {
            // Footer items are rendered by a separate ItemsControl, outside TreeView's containers.
            if (change.OldValue is SukiSideMenuItem previous && FooterMenuItems.Contains(previous))
                previous.IsSelected = false;
            if (change.NewValue is SukiSideMenuItem current && FooterMenuItems.Contains(current))
                current.IsSelected = true;
        }
        if (change.Property == SelectedItemProperty && !UseCustomContent)
            SetContentControlContent(change.NewValue);
        else if (change.Property == ContentProperty && UseCustomContent)
            SetContentControlContent(change.NewValue);
        else if (change.Property == UseCustomContentProperty)
            SetContentControlContent();
        else if (change.Property == IsMenuExpandedProperty)
        {
            if (_spacer != null)
                _spacer.IsVisible = IsSpacerVisible;
            UpdateMenuItemsExpansion();
        }
    }

    protected virtual void FilterItems(string? search)
    {
        search = search?.Trim();
        foreach (var item in GetMenuItems())
            item.ApplyFilter(search);
    }

    protected virtual void SetContentControlContent(object? newContent)
    {
        if (_contentControl == null) return;
        _contentControl.Content = newContent switch
        {
            SukiSideMenuItem item => item.PageContent,
            _ => newContent
        };
    }

    protected virtual void SetContentControlContent()
    {
        if (UseCustomContent)
            SetContentControlContent(Content);
        else
            SetContentControlContent(SelectedItem);
    }

    public bool UpdateSelectionFromPointerEvent(SukiSideMenuItem? item)
    {
        if (item == null || SelectedItem == item) return false;

        SelectedItem = item;
        return true;
    }

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey)
    {
        var menuItem = (ItemTemplate != null && ItemTemplate.Match(item) &&
                        ItemTemplate.Build(item) is SukiSideMenuItem sukiMenuItem)
                ? sukiMenuItem
                : new SukiSideMenuItem();
        menuItem.IsTopMenuExpanded = IsMenuExpanded;
        _sideMenuItems.Add(menuItem);
        return menuItem;
    }

    protected override void ClearContainerForItemOverride(Control element)
    {
        if (element is SukiSideMenuItem menuItem)
            _sideMenuItems.Remove(menuItem);
        base.ClearContainerForItemOverride(element);
    }

    private IEnumerable<SukiSideMenuItem> GetMenuItems() =>
        _sideMenuItems.Concat(Items.OfType<SukiSideMenuItem>()).Concat(FooterMenuItems).Distinct();

    private void ToggleButtonOnClick(object? sender, RoutedEventArgs e) =>
        SetCurrentValue(IsMenuExpandedProperty, !IsMenuExpanded);

    // ---- the selection plate's hand-off ----------------------------------------------------
    // Rows learn that they are selected or left one after the other, in an order the menu does
    // not control. The plate must go from one to the other as a single gesture, so rows queue
    // here and the menu settles them together, once everything has landed: it can then tell
    // which way the selection travelled.

    private readonly List<SukiSideMenuItem> _plateQueue = new();

    internal void QueuePlateSync(SukiSideMenuItem item)
    {
        if (!_plateQueue.Contains(item))
            _plateQueue.Add(item);
        if (_plateQueue.Count == 1)
            Dispatcher.UIThread.Post(SyncPlates, DispatcherPriority.Render);
    }

    private void SyncPlates()
    {
        var changed = _plateQueue.Where(i => i.IsPlateActive != i.IsSelected).ToList();
        _plateQueue.Clear();
        if (changed.Count == 0)
            return;

        var chosen = changed.FirstOrDefault(i => i.IsSelected);
        var left = changed.FirstOrDefault(i => !i.IsSelected);
        var flow = 0;
        if (chosen is not null && left is not null &&
            CenterY(chosen) is { } chosenY && CenterY(left) is { } leftY)
            flow = Math.Sign(chosenY - leftY);

        foreach (var item in changed)
        {
            item.SelectionFlow = flow;
            item.IsPlateActive = item.IsSelected;
        }
    }

    private double? CenterY(SukiSideMenuItem item) =>
        item.Row is { } row && row.TranslatePoint(new Point(0, row.Bounds.Height / 2), this) is { } p ? p.Y : null;

    private readonly List<SukiSideMenuItem> _sideMenuItems = new();

    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
    {
        return NeedsContainer<SukiSideMenuItem>(item, out recycleKey);
    }
}

public class WindowBackgroundToCornerRadiusConverter : IValueConverter
{
    public static readonly WindowBackgroundToCornerRadiusConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value == null)
            return new CornerRadius(0);

        if((bool)value == false)
            return new CornerRadius(17);

        return new CornerRadius(0);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}

public class WindowBackgroundToMarginConverter : IValueConverter
{
    public static readonly WindowBackgroundToMarginConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value == null)
            return new Thickness(0);

        if((bool)value == false)
            return new Thickness(10,5,0,10);

        return new Thickness(0);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
