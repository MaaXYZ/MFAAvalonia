using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml;
using Avalonia.Metadata;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SukiUI.Controls;

public partial class SettingsLayout : ItemsControl, ISukiStackPageTitleProvider
{
    static SettingsLayout()
    {
        ItemsSourceProperty.OverrideMetadata<SettingsLayout>(new StyledPropertyMetadata<IEnumerable>
            (new List<SettingsLayout>(), BindingMode.TwoWay, EnforceItemType));
    }

    private static IEnumerable EnforceItemType(AvaloniaObject instance, IEnumerable value)
    {
        if (value is IEnumerable items)
        {
            var validItems = items.OfType<SettingsLayoutItem>().ToList();
            if (validItems.Count != items.Cast<object>().Count())
                throw new InvalidOperationException("The type of item must be SettingsLayoutItem");
            return validItems;
        }
        return value;
    }

    public static readonly StyledProperty<string> TitleProperty =
        AvaloniaProperty.Register<SettingsLayout, string>(nameof(Title), string.Empty);

    public string Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public static readonly DirectProperty<SettingsLayout, double> MinWidthWhetherStackShowProperty =
        AvaloniaProperty.RegisterDirect<SettingsLayout, double>(
            nameof(MinWidthWhetherStackSummaryShow), o => o.MinWidthWhetherStackSummaryShow,
            (o, v) => o.MinWidthWhetherStackSummaryShow = v, 1100);

    public static readonly StyledProperty<double> StackSummaryWidthProperty =
        AvaloniaProperty.Register<SettingsLayout, double>(nameof(StackSummaryWidth), 400);

    private ScrollViewer? _stackSummaryScrollTop;
    private Button? _stackSummaryTopScrollLeftButton;
    private Button? _stackSummaryTopScrollRightButton;
    private Control? _stackSummaryTopContainer;
    private Control? _stackSummaryPanel;
    private ScrollViewer? _stackSummaryScroll;
    private TextBox? _settingsSearchBox;
    private TextBox? _settingsSearchBoxTop;
    private Control? _compactSearch;
    private string _query = string.Empty;
    private readonly List<(SettingsLayoutItem Item, RadioButton Main, RadioButton Top, Border Section)> _summaryEntries = new();
    private readonly List<IDisposable> _searchOverrides = new();

    public SettingsLayout()
    {
        InitializeComponent();
    }

    public static readonly StyledProperty<double> ScrollAnimationSpeedProperty =
        AvaloniaProperty.Register<SettingsLayout, double>(
            nameof(ScrollAnimationSpeed),
            1.0,
            validate: ValidateSpeed);

    private static bool ValidateSpeed(double speed) => speed > 0;

    public double ScrollAnimationSpeed
    {
        get => GetValue(ScrollAnimationSpeedProperty);
        set => SetValue(ScrollAnimationSpeedProperty, Math.Max(value, 0.1));
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private double _minWidthWhetherStackSummaryShow = 1100;

    /// <summary>
    /// Get or set a value that represents the minimum width for displaying the StackSummary in the SettingsLayout.
    /// If the width of the SettingsLayout is less than this value, the StackSummary will not be displayed.
    /// The default value is 1100, and the minimum configurable value is 1.
    /// </summary>
    public double MinWidthWhetherStackSummaryShow
    {
        get => _minWidthWhetherStackSummaryShow;
        set
        {
            if (value < 1)
            {
                return;
            }
            SetAndRaise(MinWidthWhetherStackShowProperty, ref _minWidthWhetherStackSummaryShow, value);
        }
    }

    /// <summary>
    /// Get or set the width of the StackSummary. The default value is 400, and the minimum configurable value is 0.
    /// </summary>
    public double StackSummaryWidth
    {
        get => GetValue(StackSummaryWidthProperty);
        set
        {
            if (value < 0)
            {
                return;
            }
            SetValue(StackSummaryWidthProperty, value);
        }
    }

    protected override void OnDetachedFromLogicalTree(LogicalTreeAttachmentEventArgs e)
    {
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (_settingsSearchBox != null)
        {
            _settingsSearchBox.TextChanged -= OnSettingsSearchTextChanged;
        }
        if (_settingsSearchBoxTop != null)
        {
            _settingsSearchBoxTop.TextChanged -= OnSettingsSearchTextChanged;
        }

        _stackSummaryScrollTop = e.NameScope.Find<ScrollViewer>("StackSummaryScrollTop");
        _stackSummaryTopScrollLeftButton = e.NameScope.Find<Button>("StackSummaryTopScrollLeftButton");
        _stackSummaryTopScrollRightButton = e.NameScope.Find<Button>("StackSummaryTopScrollRightButton");
        _stackSummaryTopContainer = e.NameScope.Find<Control>("StackSummaryTopContainer");
        _stackSummaryPanel = e.NameScope.Find<Control>("StackSummaryPanel");
        _stackSummaryScroll = e.NameScope.Find<ScrollViewer>("StackSummaryScroll");
        _settingsSearchBox = e.NameScope.Find<TextBox>("SettingsSearchBox");
        _compactSearch = e.NameScope.Find<Control>("CompactSearch");
        _settingsSearchBoxTop = e.NameScope.Find<TextBox>("SettingsSearchBoxTop");
        if (_settingsSearchBox != null)
        {
            _settingsSearchBox.TextChanged += OnSettingsSearchTextChanged;
        }
        if (_settingsSearchBoxTop != null)
        {
            _settingsSearchBoxTop.TextChanged += OnSettingsSearchTextChanged;
        }

        UpdateItems();

        if (_stackSummaryScrollTop != null)
        {
            _stackSummaryScrollTop.PointerWheelChanged -= OnTopSummaryWheelChanged;
            _stackSummaryScrollTop.ScrollChanged -= OnTopSummaryScrollChanged;
        }

        if (_stackSummaryTopScrollLeftButton != null)
        {
            _stackSummaryTopScrollLeftButton.Click -= OnTopSummaryScrollLeftClick;
        }

        if (_stackSummaryTopScrollRightButton != null)
        {
            _stackSummaryTopScrollRightButton.Click -= OnTopSummaryScrollRightClick;
        }

        if (_stackSummaryScrollTop != null)
        {
            _stackSummaryScrollTop.PointerWheelChanged += OnTopSummaryWheelChanged;
            _stackSummaryScrollTop.ScrollChanged += OnTopSummaryScrollChanged;
        }

        if (_stackSummaryTopScrollLeftButton != null)
        {
            _stackSummaryTopScrollLeftButton.Click += OnTopSummaryScrollLeftClick;
        }

        if (_stackSummaryTopScrollRightButton != null)
        {
            _stackSummaryTopScrollRightButton.Click += OnTopSummaryScrollRightClick;
        }

        UpdateTopSummaryFade();
    }

    private static Control NavigationLabel(SettingsLayoutItem item, TextBlock label, bool compact)
    {
        if (item.NavigationIcon == null) return label;
        label.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        var icon = new Avalonia.Controls.Shapes.Path
        {
            Data = item.NavigationIcon, Width = 24, Height = 24,
            StrokeThickness = 1.8, StrokeLineCap = Avalonia.Media.PenLineCap.Round,
            StrokeJoin = Avalonia.Media.PenLineJoin.Round, Classes = { "SettingsGlyph" }
        };
        var glyph = new Viewbox { Child = icon, Width = 20, Height = 20, Margin = new Thickness(0, 0, compact ? 0 : 10, 0) };
        if (compact)
        {
            label.FontSize = 12;
            label.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
            return new StackPanel { Spacing = 3, Children = { glyph, label } };
        }
        return new DockPanel { Children = { glyph, label } };
    }

    private void UpdateItems()
    {
        if (Items is null || !Items.Any()) return;

        _summaryEntries.Clear();
        ClearSearchOverrides();

        var stackSummaryScroll = _stackSummaryScroll;
        var stackSummaryScrollTop = this.GetTemplateChildren().First(n => n.Name == "StackSummaryScrollTop") as ScrollViewer;
        if (stackSummaryScroll is not ScrollViewer || stackSummaryScrollTop is not ScrollViewer)
            return;
        var stackSummary = stackSummaryScroll.Content as StackPanel;
        var stackSummaryTop = stackSummaryScrollTop.Content as StackPanel;
        var myScroll = this.GetTemplateChildren().First(n => n.Name == "MyScroll") as ScrollViewer;

        if (myScroll?.Content is not StackPanel stackItems)
            return;

        if (stackSummary is not StackPanel || stackSummaryTop is not StackPanel)
            return;

        var radios = new List<RadioButton>();
        var borders = new List<Border>();
        var hasAttachedContent = false;

        stackItems.Children.Add(new Border()
        {
            Height = 8
        });

        foreach (var item in Items.OfType<SettingsLayoutItem>().Where(x => x.Header != null))
        {
            var header = new TextBlock
            {
                FontSize = 16,
                FontWeight = Avalonia.Media.FontWeight.SemiBold,
                Margin = new Thickness(10, 0, 4, 8)
            };
            var content = new TextBlock
            {
                FontSize = 14, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis
            };
            var contentTop = new TextBlock
            {
                FontSize = 14
            };
            header.Bind(TextBlock.TextProperty, new Binding(nameof(SettingsLayoutItem.Header))
            {
                Source = item
            });
            content.Bind(TextBlock.TextProperty, new Binding(nameof(SettingsLayoutItem.Header))
            {
                Source = item
            });
            contentTop.Bind(TextBlock.TextProperty, new Binding(nameof(SettingsLayoutItem.Header))
            {
                Source = item
            });
            var contentHost = new Border
            {
                Classes = { "SettingsSurface" }
            };

            // Attach the first visible category synchronously so the page becomes
            // interactive immediately. The remaining settings controls are often
            // expensive to measure, so attach them after the first render pass.
            if (!hasAttachedContent && item.IsVisible)
            {
                contentHost.Child = item.Content;
                hasAttachedContent = true;
            }
            else
            {
                Dispatcher.UIThread.Post(() =>
                {
                    contentHost.Child = item.Content;
                    if (_query.Length > 0) ApplySearch();
                }, DispatcherPriority.Background);
            }

            var border = new Border
            {
                Margin = new Thickness(0, 10, 0, 14),
                Child = new StackPanel { Children = { header, contentHost } }
            };
            border.Bind(Visual.IsVisibleProperty, new Binding(nameof(Visual.IsVisible))
            {
                Source = item
            });

            borders.Add(border);
            stackItems.Children.Add(border);

            var summaryButton = new RadioButton
            {
                Content = NavigationLabel(item, content, false),
                Classes =
                {
                    "MenuChip"
                }
            };
            summaryButton.Bind(Visual.IsVisibleProperty, new Binding(nameof(Visual.IsVisible))
            {
                Source = item
            });

            var summaryButtonTop = new RadioButton
            {
                Content = NavigationLabel(item, contentTop, true),
                Classes =
                {
                    "MenuChipTop"
                }
            };
            summaryButtonTop.Bind(Visual.IsVisibleProperty, new Binding(nameof(Visual.IsVisible))
            {
                Source = item
            });

            summaryButton.Click += async (sender, args) =>
            {
                if (isAnimatingScroll)
                    return;
                var x = border.TranslatePoint(new Point(), stackItems);

                if (x.HasValue)
                    await AnimateScroll(x.Value.Y);
            };

            summaryButtonTop.Click += async (sender, args) =>
            {
                if (isAnimatingScroll)
                    return;
                var x = border.TranslatePoint(new Point(), stackItems);

                if (x.HasValue)
                    await AnimateScroll(x.Value.Y);
            };

            radios.Add(summaryButton);
            if (item.StartsGroup)
                stackSummary.Children.Add(new Border { Classes = { "SettingsDivider" } });
            stackSummary.Children.Add(summaryButton);
            stackSummaryTop.Children.Add(summaryButtonTop);
            _summaryEntries.Add((item, summaryButton, summaryButtonTop, border));
        }

        myScroll.ScrollChanged += (sender, args) =>
        {
            if (isAnimatingScroll)
                return;

            if (borders.Count == 0 || radios.Count == 0)
                return;

            var OffsetY = myScroll.Offset.Y;

            var l = borders.Select(b =>
            {
                if (!b.IsVisible)
                    return double.MaxValue;
                var point = b.TranslatePoint(new Point(), stackItems);
                return point.HasValue ? Math.Abs(point.Value.Y - OffsetY) : double.MaxValue;
            }).ToList();

            var minValue = l.Min();
            if (minValue >= double.MaxValue)
                return;
            var minIndex = l.IndexOf(minValue);

            if (minIndex >= 0 && minIndex < radios.Count)
            {
                var changed = radios[minIndex].IsChecked != true;
                radios[minIndex].IsChecked = true;
                if (changed && _stackSummaryPanel?.IsVisible == true) radios[minIndex].BringIntoView();
                if (stackSummaryTop.Children.Count > minIndex && stackSummaryTop.Children[minIndex] is RadioButton topRadio)
                {
                    topRadio.IsChecked = true;
                    if (changed && _stackSummaryTopContainer?.IsVisible == true) topRadio.BringIntoView();
                }
            }
        };
    }

    private void OnSettingsSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (sender is not TextBox source) return;
        var other = ReferenceEquals(source, _settingsSearchBox) ? _settingsSearchBoxTop : _settingsSearchBox;
        if (other != null && other.Text != source.Text) other.Text = source.Text;
        var query = source.Text?.Trim() ?? string.Empty;
        if (_query == query) return;
        _query = query;
        ApplySearch();
        if (this.GetTemplateChildren().OfType<ScrollViewer>().FirstOrDefault(x => x.Name == "MyScroll") is { } scroll)
            scroll.Offset = default;
    }

    private void ClearSearchOverrides()
    {
        foreach (var handle in _searchOverrides) handle.Dispose();
        _searchOverrides.Clear();
    }

    // A temporary override preserves the original binding, including changes during search.
    private void HideForSearch(Control control)
    {
        if (control.SetValue(IsVisibleProperty, false, BindingPriority.Animation) is { } handle)
            _searchOverrides.Add(handle);
    }

    private void ApplySearch()
    {
        ClearSearchOverrides();
        if (_stackSummaryScroll?.Content is StackPanel navigation)
            foreach (var divider in navigation.Children.OfType<Border>())
                divider.IsVisible = _query.Length == 0;
        if (_query.Length == 0) return;
        foreach (var entry in _summaryEntries)
        {
            if (Contains(entry.Item.Header, _query)) continue;
            if (entry.Item.Content is Control root && FilterBranch(root)) continue;
            HideForSearch(entry.Section);
            HideForSearch(entry.Main);
            HideForSearch(entry.Top);
        }
    }

    private bool FilterBranch(Control control)
    {
        if (!control.IsVisible) return false;
        var matches = control switch
        {
            TextBlock text => Contains(text.Text, _query),
            TextBox input => Contains(input.Watermark, _query),
            HeaderedContentControl header => Contains(header.Header as string, _query),
            ContentControl content => Contains(content.Content as string, _query),
            _ => false
        };
        // Skip template visuals and user-entered values. Visit every sibling to filter rows.
        if (control is not TextBox)
            foreach (var child in control.GetLogicalChildren().OfType<Control>())
                matches |= FilterBranch(child);
        if (!matches && (control is GlassCard or SettingsRow || control.Classes.Contains("SettingsLine")))
            HideForSearch(control);
        return matches;
    }

    private static bool Contains(string? value, string query) =>
        value?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true;

    private void OnTopSummaryWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_stackSummaryScrollTop == null)
        {
            return;
        }

        var delta = e.Delta.Y;
        if (Math.Abs(delta) < 0.01)
        {
            return;
        }

        ScrollTopSummaryBy(-Math.Sign(delta) * 30.0);
        e.Handled = true;
    }

    private void OnTopSummaryScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        UpdateTopSummaryFade();
    }

    private void OnTopSummaryScrollLeftClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ScrollTopSummaryBy(-120.0);
    }

    private void OnTopSummaryScrollRightClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ScrollTopSummaryBy(120.0);
    }

    private void ScrollTopSummaryBy(double delta)
    {
        if (_stackSummaryScrollTop == null)
        {
            return;
        }

        var offset = _stackSummaryScrollTop.Offset;
        var maxX = _stackSummaryScrollTop.ScrollBarMaximum.X;
        var nextX = Math.Clamp(offset.X + delta, 0, maxX);
        _stackSummaryScrollTop.Offset = offset.WithX(nextX);
        UpdateTopSummaryFade();
    }

    private void UpdateTopSummaryFade()
    {
        if (_stackSummaryScrollTop == null || _stackSummaryTopScrollLeftButton == null || _stackSummaryTopScrollRightButton == null)
        {
            return;
        }

        if (_stackSummaryTopContainer is { IsVisible: false })
        {
            _stackSummaryTopScrollLeftButton.IsVisible = false;
            _stackSummaryTopScrollRightButton.IsVisible = false;
            return;
        }

        var maxX = _stackSummaryScrollTop.ScrollBarMaximum.X;
        var offsetX = _stackSummaryScrollTop.Offset.X;

        _stackSummaryTopScrollLeftButton.IsVisible = maxX > 0.5 && offsetX > 0.5;
        _stackSummaryTopScrollRightButton.IsVisible = maxX > 0.5 && offsetX < maxX - 0.5;
    }

    private void DockPanel_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var compact = e.NewSize.Width <= MinWidthWhetherStackSummaryShow || StackSummaryWidth <= 0;
        if (_stackSummaryPanel != null) _stackSummaryPanel.IsVisible = !compact;
        if (_compactSearch != null) _compactSearch.IsVisible = compact;
        if (_stackSummaryTopContainer != null) _stackSummaryTopContainer.IsVisible = compact;
        if (this.GetTemplateChildren().OfType<StackPanel>().FirstOrDefault(p => p.Name == "StackItems") is { } items)
            items.Margin = compact ? new Thickness(4, 0) : new Thickness(16, 0);
        if (compact) UpdateTopSummaryFade();
    }

    private bool isAnimatingScroll = false;

    private async Task AnimateScroll(double desiredScroll)
    {
        isAnimatingScroll = true;
        var myscroll = (ScrollViewer)this.GetTemplateChildren().First(n => n.Name == "MyScroll");

        var validatedSpeed = Math.Max(0.1, Math.Min(ScrollAnimationSpeed, 10.0));

        var startOffset = myscroll.Offset;
        var endOffset = new Vector(startOffset.X, Math.Max(desiredScroll - 30, 0));

        var animationTask = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(800 / validatedSpeed),
            FillMode = FillMode.Forward,
            Easing = new CubicEaseInOut(),
            IterationCount = new IterationCount(1),
            PlaybackDirection = PlaybackDirection.Normal,
            Children =
            {
                new KeyFrame
                {
                    KeyTime = TimeSpan.FromMilliseconds(0),
                    Setters =
                    {
                        new Setter(ScrollViewer.OffsetProperty, startOffset)
                    }
                },
                new KeyFrame
                {
                    KeyTime = TimeSpan.FromMilliseconds(800 / validatedSpeed),
                    Setters =
                    {
                        new Setter(ScrollViewer.OffsetProperty, endOffset)
                    }
                }
            }
        }.RunAsync(myscroll);

        var abortTask = Task.Run(async () =>
        {
            await Task.Delay(Convert.ToInt32(850 / validatedSpeed));
            isAnimatingScroll = false;
        });

        await Task.WhenAll(animationTask, abortTask);
    }
}
