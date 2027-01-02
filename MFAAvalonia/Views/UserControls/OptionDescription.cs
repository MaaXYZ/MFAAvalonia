using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MFAAvalonia.Assets.Localization;
using MFAAvalonia.Helper;
using MFAAvalonia.Extensions;
using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace MFAAvalonia.Views.UserControls;

internal sealed class OptionDescription : StackPanel
{
    internal static readonly StyledProperty<string?> DescriptionProperty =
        AvaloniaProperty.Register<OptionDescription, string?>(nameof(Description));

    public string? Description
    {
        get => GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    // The help icon shares the title row, even when there is no inline summary.
    internal TooltipBlock Help { get; } = new() { Margin = new Thickness(4, 0, 0, 0), IsVisible = false };
    private readonly TextBlock _body = new()
    {
        FontSize = 12, FontWeight = FontWeight.Normal, LineHeight = 18, MaxLines = 2,
        TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis
    };
    private readonly Button _toggle = new()
    {
        FontSize = 12, Padding = new Thickness(0, 2), MinHeight = 24, MinWidth = 0,
        BorderThickness = new Thickness(0), Background = Brushes.Transparent,
        HorizontalAlignment = HorizontalAlignment.Left, IsVisible = false
    };
    private static readonly Regex Markup = new(
        @"(?m)^\s*(?:#{1,6}\s|[-*+]\s|\d+\.\s|>|\|)|`|\*\*|__|!?\[[^\]\n]*\]\(|</?[a-zA-Z][^>\n]*>|https?://|~~|(?<!\w)\*[^*\n]+\*",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));

    public OptionDescription()
    {
        IsVisible = false;
        Margin = new Thickness(0, 3, 0, 0);
        _body.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("SukiLowText"));
        _toggle.Bind(Button.ForegroundProperty, new DynamicResourceExtension("SukiPrimaryColor"));
        _toggle.Click += (_, _) => SetExpanded(_body.MaxLines != 0);
        AttachedToVisualTree += (_, _) =>
        {
            UpdateToggleText();
            LanguageHelper.LanguageChanged += OnLanguageChanged;
        };
        DetachedFromVisualTree += (_, _) => LanguageHelper.LanguageChanged -= OnLanguageChanged;
        Children.Add(_body);
        Children.Add(_toggle);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != DescriptionProperty) return;
        var text = (Description ?? string.Empty).Trim();
        var rich = HasMarkup(text);
        Help.IsVisible = rich;
        Help.TooltipText = rich ? text : string.Empty;
        if (rich)
        {
            // Only expose a complete plain first line; never show raw Markdown.
            var first = text.Split('\n', 2)[0].Trim();
            text = HasMarkup(first) ? string.Empty : first;
        }
        _body.Text = text;
        IsVisible = text.Length != 0;
        SetExpanded(false);
    }

    private static bool HasMarkup(string text)
    {
        try { return Markup.IsMatch(text); }
        catch (RegexMatchTimeoutException) { return true; }
    }

    private void SetExpanded(bool expanded)
    {
        _body.MaxLines = expanded ? 0 : 2;
        UpdateToggleText();
    }

    private void OnLanguageChanged(object? sender, LanguageHelper.LanguageEventArgs e) => UpdateToggleText();

    private void UpdateToggleText()
    {
        var key = _body.MaxLines == 0 ? LangKeys.CollapseDescription : LangKeys.ExpandDescription;
        var text = key.ToLocalization();
        // Standalone previews can render before the application registers its language plugin.
        _toggle.Content = text == key
            ? Strings.ResourceManager.GetString(key, CultureInfo.GetCultureInfo(LanguageHelper.CurrentLanguage))
            : text;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _body.Measure(availableSize.WithHeight(double.PositiveInfinity));
        var overflow = _body.TextLayout.TextLines.Any(line => line.HasCollapsed);
        _toggle.IsVisible = overflow || (_body.MaxLines == 0 && _body.TextLayout.TextLines.Count > 2);
        return base.MeasureOverride(availableSize);
    }
}
