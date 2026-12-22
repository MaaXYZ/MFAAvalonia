using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Interactivity;
using Avalonia.Layout;
using SukiUI.Enums;
using Avalonia.Controls.Templates;
using Avalonia.Data.Converters;
using SukiUI.Theme;
using System.Collections;
using System.Collections.ObjectModel;

namespace SukiUI.Controls;

public class SukiSideMenu : TreeView
{
    public static readonly StyledProperty<string?> SearchTextProperty =
        AvaloniaProperty.Register<SukiSideMenu, string?>(nameof(SearchText));

    public static readonly StyledProperty<bool> IsSearchEnabledProperty =
        AvaloniaProperty.Register<SukiSideMenu, bool>(nameof(IsSearchEnabled), defaultValue: false);

    public static readonly StyledProperty<bool> IsContentVisibleProperty =
        AvaloniaProperty.Register<SukiSideMenu, bool>(nameof(IsContentVisible), defaultValue: true);
    
    public static readonly StyledProperty<bool> SidebarToggleEnabledProperty =
        AvaloniaProperty.Register<SukiSideMenu, bool>(nameof(SidebarToggleEnabled), defaultValue: true);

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

    public static readonly StyledProperty<double> ClosePaneLengthProperty =
        AvaloniaProperty.Register<SukiSideMenu, double>(nameof(ClosePaneLength), defaultValue: 48.0);

    public double ClosePaneLength
    {
        get => GetValue(ClosePaneLengthProperty);
        set => SetValue(ClosePaneLengthProperty, value switch
        {
            >= 48.0 => value,
            _ => throw new ArgumentOutOfRangeException($"OpenPaneLength must be greater than or equal to 150, but was {value}")
        });
    }

    public static readonly StyledProperty<int> OpenPaneLengthProperty =
        AvaloniaProperty.Register<SukiSideMenu, int>(nameof(OpenPaneLength), defaultValue: 220);

    public int OpenPaneLength
    {
        get => GetValue(OpenPaneLengthProperty);
        set => SetValue(OpenPaneLengthProperty, value switch
        {
            >= 150 => value,
            _ => throw new ArgumentOutOfRangeException($"OpenPaneLength must be greater than or equal to 150, but was {value}")
        });
    }

    public static readonly StyledProperty<HorizontalAlignment> TogglePaneButtonPositionProperty =
        AvaloniaProperty.Register<SukiSideMenu, HorizontalAlignment>(nameof(TogglePaneButtonPosition), defaultValue: HorizontalAlignment.Right);

    public SideMenuTogglePaneButtonPositionOptions TogglePaneButtonPosition
    {
        get => GetValue(TogglePaneButtonPositionProperty) switch
        {
            HorizontalAlignment.Right => SideMenuTogglePaneButtonPositionOptions.Right,
            HorizontalAlignment.Left => SideMenuTogglePaneButtonPositionOptions.Left,
            _ => SideMenuTogglePaneButtonPositionOptions.Right
        };
        set => SetValue(TogglePaneButtonPositionProperty, value switch
        {
            SideMenuTogglePaneButtonPositionOptions.Right => HorizontalAlignment.Right,
            SideMenuTogglePaneButtonPositionOptions.Left => HorizontalAlignment.Left,
            _ => HorizontalAlignment.Right
        });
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

    public IEnumerable<SukiSideMenuItem> FooterMenuItemsSource
    {
        get => GetValue(FooterMenuItemsSourceProperty);
        set
        {
            if (value is null)
            {
                ClearValue(FooterMenuItemsSourceProperty);
            }
            else
            {
                SetValue(FooterMenuItemsSourceProperty, value);
            }
        }
    }

    // TreeView processes pointer and keyboard selection itself. Use the same property
    // for navigation so the highlighted item and the displayed page cannot diverge.
    public new SukiSideMenuItem? SelectedItem
    {
        get => base.SelectedItem as SukiSideMenuItem;
        set => base.SelectedItem = value;
    }

    private static void OnFooterMenuItemsSourceChanged(object? sender, IEnumerable<SukiSideMenuItem>? newValue)
    {
        if (sender is SukiSideMenu menu)
        {
            menu.FooterMenuItems.Clear();
            if (newValue is IEnumerable<SukiSideMenuItem> newItemsSource)
            {
                foreach (var item in newItemsSource)
                {
                    menu.FooterMenuItems.Add(item);
                }
            }

        }
    }

    /// <summary>Identifies the <see cref="FooterMenuItemsSource"/> dependency property.</summary>
    public static readonly StyledProperty<IEnumerable<SukiSideMenuItem>> FooterMenuItemsSourceProperty =
        AvaloniaProperty.Register<SukiSideMenu, IEnumerable<SukiSideMenuItem>>(nameof(FooterMenuItemsSource));

    private ObservableCollection<SukiSideMenuItem> _allItems = new();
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


    private SukiTransitioningContentControl? _contentControl;
    private Grid? _spacer;
    private Button? _toggleButton;


    public SukiSideMenu()
    {
        // Desktop and mobile hosts cannot share the same logical menu children.
        SetCurrentValue(FooterMenuItemsProperty, new ObservableCollection<SukiSideMenuItem>());
    }

    private void MenuExpandedClicked(object? sender, RoutedEventArgs e)
    {
        IsMenuExpanded = !IsMenuExpanded;

        UpdateMenuItemsExpansion();
    }

    private void UpdateMenuItemsExpansion()
    {
        if (_sideMenuItems.Any())
            foreach (var item in _sideMenuItems)
                item.IsTopMenuExpanded = IsMenuExpanded;

        else
        {
            if (Items.FirstOrDefault() is SukiSideMenuItem)
                foreach (SukiSideMenuItem? item in Items)
                    item!.IsTopMenuExpanded = IsMenuExpanded;
            foreach (var item in FooterMenuItems)
                item!.IsTopMenuExpanded = IsMenuExpanded;
        }
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);

        _sideMenuItems.Clear();
        if (SelectedItem is null && (Items.Any() || FooterMenuItems.Any()))
        {
            SelectedItem = Items.FirstOrDefault() as SukiSideMenuItem ?? FooterMenuItems.First();
        }
        foreach (SukiSideMenuItem? item in Items)
        {
            if (item != null)
                _sideMenuItems.Add(item);
        }
        foreach (var item in FooterMenuItems)
            _sideMenuItems.Add(item);
        if (_toggleButton is not null)
            _toggleButton.Click -= MenuExpandedClicked;
        _toggleButton = e.NameScope.Get<Button>("PART_SidebarToggleButton");
        _toggleButton.Click += MenuExpandedClicked;
        _contentControl = e.NameScope.Get<SukiTransitioningContentControl>("PART_TransitioningContentControl");
        UpdateContent();
        _spacer = e.NameScope.Get<Grid>("PART_Spacer");
        if (_spacer != null) _spacer.IsVisible = IsSpacerVisible;


    }

    public bool UpdateSelectionFromPointerEvent(SukiSideMenuItem? item)
    {
        if (item == null || SelectedItem == item) return false;

        SelectedItem = item;
        return true;
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        UpdateContent();
        UpdateMenuItemsExpansion();
        if (!string.IsNullOrEmpty(SearchText)) FilterItems(SearchText);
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
            OnFooterMenuItemsSourceChanged(this, change.NewValue as IEnumerable<SukiSideMenuItem>);
        }
        if (change.Property == SelectedItemProperty)
        {
            // Footer items are rendered by a separate ItemsControl, outside TreeView's containers.
            if (change.OldValue is SukiSideMenuItem previous && FooterMenuItems.Contains(previous))
                previous.IsSelected = false;
            if (change.NewValue is SukiSideMenuItem current && FooterMenuItems.Contains(current))
                current.IsSelected = true;
        }
        if (change.Property == UseCustomContentProperty ||
            (change.Property == ContentProperty && UseCustomContent) ||
            (change.Property == SelectedItemProperty && !UseCustomContent))
            UpdateContent();
        if (change.Property == IsMenuExpandedProperty && _spacer != null)
            _spacer.IsVisible = IsSpacerVisible;
    }

    private void FilterItems(string? search)
    {
        foreach (var item in _sideMenuItems)
        {
            if (string.IsNullOrEmpty(search) || item.Header?.Contains(search, StringComparison.CurrentCultureIgnoreCase) == true)
            {
                item.Show();
            }
            else
            {
                item.Hide();
            }
        }
    }

    private void UpdateContent()
    {
        if (_contentControl is not null)
            _contentControl.Content = UseCustomContent ? Content : SelectedItem?.PageContent;
    }

    // public bool UpdateSelectionFromPointerEvent(Control source) => UpdateSelectionFromEventSource(source);

    // 容器管理
    private readonly List<SukiSideMenuItem> _mainContainers = new();
    private readonly List<SukiSideMenuItem> _footerContainers = new();


    // 处理点击事件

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

        if ((bool)value == false)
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

        if ((bool)value == false)
            return new Thickness(10, 5, 0, 10);

        return new Thickness(0);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
