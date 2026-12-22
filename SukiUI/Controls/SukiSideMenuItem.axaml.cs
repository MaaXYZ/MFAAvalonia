using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using System;

namespace SukiUI.Controls;

public class SukiSideMenuItem : TreeViewItem
{
    public static readonly StyledProperty<object?> IconProperty =
        AvaloniaProperty.Register<SukiSideMenuItem, object?>(nameof(Icon));

    private Border? _border;
    private bool _isFiltered;

    private Point? _footerPress;

    public object? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public static readonly StyledProperty<object> PageContentProperty =
        AvaloniaProperty.Register<SukiSideMenuItem, object>(nameof(PageContent));

    public object PageContent
    {
        get => GetValue(PageContentProperty);
        set => SetValue(PageContentProperty, value);
    }

    public void Show() => SetFiltered(false);

    public void Hide() => SetFiltered(true);

    internal void ApplyFilter(string? search) => SetFiltered(!string.IsNullOrEmpty(search) &&
        Header?.ToString()?.Contains(search, StringComparison.CurrentCultureIgnoreCase) != true);

    private void SetFiltered(bool filtered)
    {
        _isFiltered = filtered;
        if (_border != null)
            _border.MaxHeight = filtered ? 0 : 200;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (this.FindAncestorOfType<SukiSideMenu>() is { } menu)
        {
            IsTopMenuExpanded = menu.IsMenuExpanded;
            ApplyFilter(menu.SearchText?.Trim());
        }
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _border = e.NameScope.Find<Border>("PART_Border");
        SetFiltered(_isFiltered);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        _footerPress = null;
        var owner = this.FindAncestorOfType<SukiSideMenu>();
        if (owner == null || !owner.FooterMenuItems.Contains(this))
        {
            base.OnPointerPressed(e);
            return;
        }

        // TreeViewItem would consume the press, but the footer isn't in TreeView.Items.
        var point = e.GetCurrentPoint(this);
        if (e.Handled || point.Properties.PointerUpdateKind is not
            (PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.RightButtonPressed))
            return;

        if (point.Pointer.Type == PointerType.Mouse)
            e.Handled = owner.UpdateSelectionFromPointerEvent(this);
        else
            _footerPress = point.Position; // Wait for release to distinguish a tap from scrolling.
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_footerPress is not { } press)
        {
            base.OnPointerReleased(e);
            return;
        }
        _footerPress = null;
        if (e.Handled || e.InitialPressMouseButton is not (MouseButton.Left or MouseButton.Right))
            return;

        var point = e.GetCurrentPoint(this);
        var tapSize = this.GetPlatformSettings()?.GetTapSize(point.Pointer.Type) ?? new Size(4, 4);
        var tapRect = new Rect(press, new Size()).Inflate(new Thickness(tapSize.Width, tapSize.Height));
        if (new Rect(Bounds.Size).ContainsExclusive(point.Position) && tapRect.ContainsExclusive(point.Position) &&
            this.FindAncestorOfType<SukiSideMenu>() is { } owner)
            e.Handled = owner.UpdateSelectionFromPointerEvent(this);
    }

    public static readonly StyledProperty<bool> IsContentMovableProperty =
        AvaloniaProperty.Register<SukiSideMenuItem, bool>(nameof(IsContentMovable), defaultValue: true);

    public bool IsContentMovable
    {
        get => GetValue(IsContentMovableProperty);
        set => SetValue(IsContentMovableProperty, value);
    }
    
    public static readonly StyledProperty<bool> IsTopMenuExpandedProperty =
        AvaloniaProperty.Register<SukiSideMenuItem, bool>(nameof(IsTopMenuExpanded), defaultValue: true);

    public bool IsTopMenuExpanded
    {
        get => GetValue(IsTopMenuExpandedProperty);
        set => SetValue(IsTopMenuExpandedProperty, value);
    }

}
