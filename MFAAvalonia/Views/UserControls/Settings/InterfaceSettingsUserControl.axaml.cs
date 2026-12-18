using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MFAAvalonia.Helper;
using MFAAvalonia.ViewModels.UsersControls.Settings;
using SukiUI.Controls;
using System;
using System.Collections.Generic;
using System.IO;

namespace MFAAvalonia.Views.UserControls.Settings;

public partial class InterfaceSettingsUserControl : UserControl
{
    private readonly InterfaceSettingsUserControlModel _viewModel;
    private readonly Dictionary<string, bool> _expandedStates = new(StringComparer.Ordinal);

    public InterfaceSettingsUserControl()
    {
        _viewModel = Instances.InterfaceSettingsUserControlModel;
        DataContext = _viewModel;
        InitializeComponent();

        AttachedToVisualTree += OnAttachedToVisualTree;
        DetachedFromVisualTree += OnDetachedFromVisualTree;
        RebuildSections();
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _viewModel.SectionsChanged -= OnSectionsChanged;
        _viewModel.SectionsChanged += OnSectionsChanged;
        RebuildSections();
    }

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _viewModel.SectionsChanged -= OnSectionsChanged;
    }

    private void OnSectionsChanged()
    {
        DispatcherHelper.PostOnMainThread(RebuildSections);
    }

    private void RebuildSections()
    {
        if (SectionsPanel == null)
            return;

        SectionsPanel.Children.Clear();

        var activeVm = _viewModel.ActiveTaskQueueViewModel
            ?? Instances.InstanceTabBarViewModel.ActiveTab?.TaskQueueViewModel;
        if (activeVm == null || _viewModel.Sections.Count == 0)
            return;

        var generator = new TaskOptionGenerator(activeVm, () => activeVm.TrySaveTaskItems());

        foreach (var section in _viewModel.Sections)
        {
            var isExpanded = _expandedStates.TryGetValue(section.Key, out var savedExpanded)
                ? savedExpanded
                : section.DefaultExpand;

            var headerPanel = new StackPanel
            {
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center
            };

            var titleRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center
            };

            if (!string.IsNullOrWhiteSpace(section.IconPath) && File.Exists(section.IconPath))
            {
                try
                {
                    using var stream = File.OpenRead(section.IconPath);
                    titleRow.Children.Add(new Image
                    {
                        Source = new Bitmap(stream),
                        Width = 20,
                        Height = 20,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }
                catch (Exception ex)
                {
                    LoggerHelper.Warning($"加载设置分区图标失败：{section.IconPath}，原因={ex.Message}");
                }
            }

            titleRow.Children.Add(new TextBlock
            {
                Text = section.Title,
                FontSize = 16,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            });
            headerPanel.Children.Add(titleRow);

            if (!string.IsNullOrWhiteSpace(section.Description))
            {
                headerPanel.Children.Add(new TextBlock
                {
                    Text = section.Description,
                    FontSize = 12,
                    Opacity = 0.75,
                    TextWrapping = TextWrapping.Wrap
                });
            }

            var optionsPanel = new StackPanel
            {
                Spacing = 4,
                Margin = new Thickness(0, 8, 0, 0)
            };
            generator.GenerateOptionsPanelContent(optionsPanel, section.Options);

            if (optionsPanel.Children.Count == 0)
                continue;

            var expander = new Expander
            {
                Header = headerPanel,
                Content = optionsPanel,
                IsExpanded = isExpanded,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0)
            };

            var sectionKey = section.Key;
            expander.Expanded += (_, _) => _expandedStates[sectionKey] = true;
            expander.Collapsed += (_, _) => _expandedStates[sectionKey] = false;

            var card = new GlassCard
            {
                Classes = { "ScenicPanel" },
                Padding = new Thickness(20, 12, 20, 12),
                Content = expander
            };

            SectionsPanel.Children.Add(card);
        }
    }
}
