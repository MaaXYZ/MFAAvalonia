using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace SukiUI.Controls;

public class SukiSideMenuItem : TreeViewItem
{
    public static readonly StyledProperty<object?> IconProperty =
        AvaloniaProperty.Register<SukiSideMenuItem, object?>(nameof(Icon));

    private Border? _border;
    private INameScope? _parts;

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

    public static readonly StyledProperty<IDataTemplate?> SideDisplayTemplateProperty =
        AvaloniaProperty.Register<SukiSideMenuItem, IDataTemplate?>(nameof(SideDisplayTemplate));

    public IDataTemplate? SideDisplayTemplate
    {
        get => GetValue(SideDisplayTemplateProperty);
        set => SetValue(SideDisplayTemplateProperty, value);
    }

    public void Show() => IsFiltered = false;

    public void Hide() => IsFiltered = true;

    // ---- state the motion reads (SukiSideMenuItemMotion) -----------------------------------

    /// <summary>Whether the selection plate is filled. Follows <c>IsSelected</c>, one frame late and
    /// in step with its neighbours: the menu hands the plate over (see <see cref="SukiSideMenu"/>).</summary>
    internal static readonly StyledProperty<bool> IsPlateActiveProperty =
        AvaloniaProperty.Register<SukiSideMenuItem, bool>(nameof(IsPlateActive));

    /// <summary>The direction the selection travelled when this row was chosen or left: 1 downwards,
    /// -1 upwards, 0 unknown (first selection, or a hand-off between rows that cannot be placed).</summary>
    internal static readonly StyledProperty<int> SelectionFlowProperty =
        AvaloniaProperty.Register<SukiSideMenuItem, int>(nameof(SelectionFlow));

    /// <summary>The pointer is over the row itself — not over its sub-items.</summary>
    internal static readonly StyledProperty<bool> IsHeaderPointerOverProperty =
        AvaloniaProperty.Register<SukiSideMenuItem, bool>(nameof(IsHeaderPointerOver));

    internal static readonly StyledProperty<bool> IsHeaderPressedProperty =
        AvaloniaProperty.Register<SukiSideMenuItem, bool>(nameof(IsHeaderPressed));

    /// <summary>Folded away by the menu's search.</summary>
    internal static readonly StyledProperty<bool> IsFilteredProperty =
        AvaloniaProperty.Register<SukiSideMenuItem, bool>(nameof(IsFiltered));

    internal bool IsPlateActive
    {
        get => GetValue(IsPlateActiveProperty);
        set => SetValue(IsPlateActiveProperty, value);
    }

    internal int SelectionFlow
    {
        get => GetValue(SelectionFlowProperty);
        set => SetValue(SelectionFlowProperty, value);
    }

    internal bool IsHeaderPointerOver
    {
        get => GetValue(IsHeaderPointerOverProperty);
        private set => SetValue(IsHeaderPointerOverProperty, value);
    }

    internal bool IsHeaderPressed
    {
        get => GetValue(IsHeaderPressedProperty);
        private set => SetValue(IsHeaderPressedProperty, value);
    }

    internal bool IsFiltered
    {
        get => GetValue(IsFilteredProperty);
        private set => SetValue(IsFilteredProperty, value);
    }

    /// <summary>The row (icon, title, plates).</summary>
    internal Border? Row => _border;

    /// <summary>A named part of the applied template (the motion animates them).</summary>
    internal Control? Part(string name) => _parts?.Find<Control>(name);

    internal void ApplyFilter(string? search) => IsFiltered = !string.IsNullOrEmpty(search) &&
        Header?.ToString()?.Contains(search, StringComparison.CurrentCultureIgnoreCase) != true;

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

        if (_border is not null)
        {
            _border.PointerEntered -= BorderOnPointerEntered;
            _border.PointerExited -= BorderOnPointerExited;
            _border.PointerPressed -= BorderOnPointerPressed;
            _border.PointerReleased -= BorderOnPointerReleased;
            _border.PointerCaptureLost -= BorderOnPointerCaptureLost;
        }

        _border = e.NameScope.Get<Border>("PART_Border");
        _parts = e.NameScope;

        // The row has its own pointer state: the item as a whole also covers its sub-items, which
        // must not light the row of their parent.
        _border.PointerEntered += BorderOnPointerEntered;
        _border.PointerExited += BorderOnPointerExited;
        _border.AddHandler(PointerPressedEvent, BorderOnPointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        _border.AddHandler(PointerReleasedEvent, BorderOnPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        _border.PointerCaptureLost += BorderOnPointerCaptureLost;
    }

    private void BorderOnPointerEntered(object? sender, PointerEventArgs e) => IsHeaderPointerOver = true;

    private void BorderOnPointerExited(object? sender, PointerEventArgs e)
    {
        IsHeaderPointerOver = false;
        IsHeaderPressed = false;
    }

    private void BorderOnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(_border).Properties.IsLeftButtonPressed)
            IsHeaderPressed = true;
    }

    private void BorderOnPointerReleased(object? sender, PointerReleasedEventArgs e) => IsHeaderPressed = false;

    private void BorderOnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e) => IsHeaderPressed = false;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IsSelectedProperty)
        {
            // The plate follows the selection through the menu, which hands it from the row that
            // is left to the row that is chosen. Outside a menu, it simply follows.
            if (this.FindAncestorOfType<SukiSideMenu>() is { } menu)
                menu.QueuePlateSync(this);
            else
                IsPlateActive = IsSelected;
        }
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
