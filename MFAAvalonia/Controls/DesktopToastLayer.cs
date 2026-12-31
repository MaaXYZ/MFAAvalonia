using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using SukiUI.Controls;
using SukiUI.Toasts;

namespace MFAAvalonia.Controls;

// Keep the same host, manager and interactive toast controls when a native child covers the window.
public sealed class DesktopToastLayer : Panel
{
    private readonly SukiToastHost _host = new();
    private readonly Popup _popup;
    private Control? _web;

    public ISukiToastManager Manager
    {
        get => _host.Manager;
        set => _host.Manager = value;
    }

    public DesktopToastLayer()
    {
        _popup = new Popup
        {
            PlacementTarget = this,
            Placement = PlacementMode.AnchorAndGravity,
            PlacementAnchor = PopupAnchor.BottomRight,
            PlacementGravity = PopupGravity.TopLeft,
            ShouldUseOverlayLayer = false,
            WindowManagerAddShadowHint = false
        };
        Children.Add(_host);
        Children.Add(_popup);
        _host.Items.CollectionChanged += (_, _) => UpdateLayer();
        Loaded += (_, _) => UpdateLayer();
        Unloaded += (_, _) => Track(null);
    }

    internal void Track(Control? web)
    {
        if (_web != null) _web.DetachedFromVisualTree -= WebDetached;
        _web = web;
        if (_web != null) _web.DetachedFromVisualTree += WebDetached;
        UpdateLayer();
    }

    private void WebDetached(object? sender, VisualTreeAttachmentEventArgs e) => Track(null);

    private void UpdateLayer()
    {
        if (_web != null && IsLoaded && _host.Items.Count > 0)
        {
            if (_popup.Child == null)
            {
                Children.Remove(_host);
                _popup.Child = _host;
            }
            _popup.IsOpen = true;
        }
        else if (_popup.Child != null)
        {
            _popup.IsOpen = false;
            _popup.Child = null;
            Children.Add(_host);
        }
    }
}
