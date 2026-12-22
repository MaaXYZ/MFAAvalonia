using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SukiUI.Enums;

namespace SukiUI.Controls;

[TemplatePart("PART_Root", typeof(Panel))]
[TemplatePart("PART_VisualLayerManager", typeof(VisualLayerManager))]
[TemplatePart("PART_Background", typeof(SukiBackground))]
[TemplatePart("PART_BackgroundImage", typeof(Image))]
public class SukiMainHost : ContentControl
{
    // Background properties
    public static readonly StyledProperty<bool> BackgroundAnimationEnabledProperty =
        AvaloniaProperty.Register<SukiMainHost, bool>(nameof(BackgroundAnimationEnabled), defaultValue: false);

    /// <inheritdoc cref="SukiBackground.AnimationEnabled"/>
    public bool BackgroundAnimationEnabled
    {
        get => GetValue(BackgroundAnimationEnabledProperty);
        set => SetValue(BackgroundAnimationEnabledProperty, value);
    }

    public static readonly StyledProperty<SukiBackgroundStyle> BackgroundStyleProperty =
        AvaloniaProperty.Register<SukiMainHost, SukiBackgroundStyle>(nameof(BackgroundStyle),
            defaultValue: SukiBackgroundStyle.GradientSoft);

    /// <inheritdoc cref="SukiBackground.Style"/>
    public SukiBackgroundStyle BackgroundStyle
    {
        get => GetValue(BackgroundStyleProperty);
        set => SetValue(BackgroundStyleProperty, value);
    }

    public static readonly StyledProperty<string?> BackgroundShaderFileProperty =
        AvaloniaProperty.Register<SukiMainHost, string?>(nameof(BackgroundShaderFile));

    /// <inheritdoc cref="SukiBackground.ShaderFile"/>
    public string? BackgroundShaderFile
    {
        get => GetValue(BackgroundShaderFileProperty);
        set => SetValue(BackgroundShaderFileProperty, value);
    }

    public static readonly StyledProperty<string?> BackgroundShaderCodeProperty =
        AvaloniaProperty.Register<SukiMainHost, string?>(nameof(BackgroundShaderCode));

    /// <inheritdoc cref="SukiBackground.ShaderCode"/>
    public string? BackgroundShaderCode
    {
        get => GetValue(BackgroundShaderCodeProperty);
        set => SetValue(BackgroundShaderCodeProperty, value);
    }

    public static readonly StyledProperty<bool> BackgroundTransitionsEnabledProperty =
        AvaloniaProperty.Register<SukiMainHost, bool>(nameof(BackgroundTransitionsEnabled), defaultValue: false);

    /// <inheritdoc cref="SukiBackground.TransitionsEnabled"/>
    public bool BackgroundTransitionsEnabled
    {
        get => GetValue(BackgroundTransitionsEnabledProperty);
        set => SetValue(BackgroundTransitionsEnabledProperty, value);
    }

    public static readonly StyledProperty<double> BackgroundTransitionTimeProperty =
        AvaloniaProperty.Register<SukiMainHost, double>(nameof(BackgroundTransitionTime), defaultValue: 1.0);

    /// <inheritdoc cref="SukiBackground.TransitionTime"/>
    public double BackgroundTransitionTime
    {
        get => GetValue(BackgroundTransitionTimeProperty);
        set => SetValue(BackgroundTransitionTimeProperty, value);
    }

    public static readonly StyledProperty<bool> BackgroundForceSoftwareRenderingProperty =
        AvaloniaProperty.Register<SukiMainHost, bool>(nameof(BackgroundForceSoftwareRendering));

    /// <summary>
    /// Forces the background of the window to utilise software rendering.
    /// This prevents use of any advanced effects or animations and provides only a flat background colour that changes with the theme.
    /// </summary>
    public bool BackgroundForceSoftwareRendering
    {
        get => GetValue(BackgroundForceSoftwareRenderingProperty);
        set => SetValue(BackgroundForceSoftwareRenderingProperty, value);
    }

    public static readonly StyledProperty<Control?> BackgroundContentProperty =
        AvaloniaProperty.Register<SukiMainHost, Control?>(nameof(BackgroundContent));

    /// <summary>
    /// Gets or sets a decorative layer above the built-in background and below the content.
    /// This layer does not receive input.
    /// </summary>
    public Control? BackgroundContent
    {
        get => GetValue(BackgroundContentProperty);
        set => SetValue(BackgroundContentProperty, value);
    }

    public static readonly StyledProperty<IImage?> BackgroundImageProperty =
        AvaloniaProperty.Register<SukiMainHost, IImage?>(nameof(BackgroundImage));

    /// <summary>
    /// Gets or sets the background image to display behind the content.
    /// When set, this image will be displayed instead of the shader background.
    /// </summary>
    public IImage? BackgroundImage
    {
        get => GetValue(BackgroundImageProperty);
        set => SetValue(BackgroundImageProperty, value);
    }

    public static readonly StyledProperty<Stretch> BackgroundImageStretchProperty =
        AvaloniaProperty.Register<SukiMainHost, Stretch>(nameof(BackgroundImageStretch), defaultValue: Stretch.UniformToFill);

    /// <summary>
    /// Gets or sets how the background image should be stretched to fill the available space.
    /// </summary>
    public Stretch BackgroundImageStretch
    {
        get => GetValue(BackgroundImageStretchProperty);
        set => SetValue(BackgroundImageStretchProperty, value);
    }

    public static readonly StyledProperty<double> BackgroundImageOpacityProperty =
        AvaloniaProperty.Register<SukiMainHost, double>(nameof(BackgroundImageOpacity), defaultValue: 1.0);

    /// <summary>
    /// Gets or sets the opacity of the background image.
    /// </summary>
    public double BackgroundImageOpacity
    {
        get => GetValue(BackgroundImageOpacityProperty);
        set => SetValue(BackgroundImageOpacityProperty, value);
    }

    public static readonly StyledProperty<double> RenderScaleXProperty =
        AvaloniaProperty.Register<SukiMainHost, double>(nameof(RenderScaleX), 1.0, coerce: CoerceRenderScale);

    public double RenderScaleX
    {
        get => GetValue(RenderScaleXProperty);
        set => SetValue(RenderScaleXProperty, value);
    }

    public static readonly StyledProperty<double> RenderScaleYProperty =
        AvaloniaProperty.Register<SukiMainHost, double>(nameof(RenderScaleY), 1.0, coerce: CoerceRenderScale);

    public double RenderScaleY
    {
        get => GetValue(RenderScaleYProperty);
        set => SetValue(RenderScaleYProperty, value);
    }

    internal static double CoerceRenderScale(AvaloniaObject owner, double scale) =>
        double.IsNaN(scale) ? 1.0 : Math.Clamp(scale, 0.1, 5.0);

    public static readonly StyledProperty<Avalonia.Controls.Controls> HostsProperty =
        AvaloniaProperty.Register<SukiMainHost, Avalonia.Controls.Controls>(nameof(Hosts));

    /// <summary>
    /// These controls are displayed above all others and fill the entire window.
    /// You can include <see cref="SukiDialogHost"/> and <see cref="SukiToastHost"/> or create your own custom implementations.
    /// </summary>
    public Avalonia.Controls.Controls Hosts
    {
        get => GetValue(HostsProperty);
        set => SetValue(HostsProperty, value);
    }

    public SukiMainHost()
    {
        Hosts = [];
    }
}
