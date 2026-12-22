using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Reactive;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System;
using System.Linq;

namespace SukiUI.Extensions;

public static class ComboBoxExtensions
{
    #region DisableNavigationOnLostFocus Property

    public static readonly AttachedProperty<bool> DisableNavigationOnLostFocusProperty =
        AvaloniaProperty.RegisterAttached<ComboBox, bool>(
            "DisableNavigationOnLostFocus",
            typeof(ComboBoxExtensions),
            defaultValue: false);

    public static bool GetDisableNavigationOnLostFocus(ComboBox box) =>
        box.GetValue(DisableNavigationOnLostFocusProperty);

    public static void SetDisableNavigationOnLostFocus(ComboBox box, bool value) =>
        box.SetValue(DisableNavigationOnLostFocusProperty, value);

    private static void OnDisableNavigationOnLostFocusChanged(AvaloniaPropertyChangedEventArgs<bool> args)
    {
        if (args.Sender is ComboBox comboBox)
        {

            if (args.NewValue.Value)
            {
                comboBox.AddHandler(
                    InputElement.KeyDownEvent,
                    (EventHandler<KeyEventArgs>)HandleKeyDown,
                    RoutingStrategies.Tunnel);
                comboBox.AddHandler(
                    InputElement.PointerWheelChangedEvent,
                    (EventHandler<PointerWheelEventArgs>)HandlePointerWheel,
                    RoutingStrategies.Tunnel);
            }
            else
            {
                comboBox.RemoveHandler(InputElement.KeyDownEvent, (EventHandler<KeyEventArgs>)HandleKeyDown);
                comboBox.RemoveHandler(InputElement.PointerWheelChangedEvent, (EventHandler<PointerWheelEventArgs>)HandlePointerWheel);
            }
        }
    }


    private static bool IsInputAllowed(ComboBox comboBox) =>
        comboBox.IsDropDownOpen;

    private static void HandleKeyDown(object sender, KeyEventArgs e)
    {
        var comboBox = (ComboBox)sender;
        if (!IsInputAllowed(comboBox) && (e.Key == Key.Up || e.Key == Key.Down))
        {
            e.Handled = true;
        }
    }

    private static void HandlePointerWheel(object sender, PointerWheelEventArgs e)
    {
        var comboBox = (ComboBox)sender;
        if (!IsInputAllowed(comboBox))
        {
            e.Handled = true;
        }
    }


    #endregion

    #region CanSearch Property

    /// <summary>
    /// 附加属性：是否启用搜索功能
    /// </summary>
    public static readonly AttachedProperty<bool> CanSearchProperty =
        AvaloniaProperty.RegisterAttached<ComboBox, bool>(
            "CanSearch",
            typeof(ComboBoxExtensions),
            defaultValue: false);

    /// <summary>
    /// 附加属性：搜索框的水印文本
    /// </summary>
    public static readonly AttachedProperty<string> SearchWatermarkProperty =
        AvaloniaProperty.RegisterAttached<ComboBox, string>(
            "SearchWatermark",
            typeof(ComboBoxExtensions),
            defaultValue: "搜索...");

    /// <summary>
    /// 附加属性：用于搜索的属性路径，类似于DisplayMemberBinding
    /// </summary>
    public static readonly AttachedProperty<string?> SearchMemberPathProperty =
        AvaloniaProperty.RegisterAttached<ComboBox, string?>(
            "SearchMemberPath",
            typeof(ComboBoxExtensions),
            defaultValue: null);

    public static bool GetCanSearch(ComboBox box) => box.GetValue(CanSearchProperty);
    public static void SetCanSearch(ComboBox box, bool value) => box.SetValue(CanSearchProperty, value);

    public static string GetSearchWatermark(ComboBox box) => box.GetValue(SearchWatermarkProperty);
    public static void SetSearchWatermark(ComboBox box, string value) => box.SetValue(SearchWatermarkProperty, value);

    public static string? GetSearchMemberPath(ComboBox box) => box.GetValue(SearchMemberPathProperty);
    public static void SetSearchMemberPath(ComboBox box, string? value) => box.SetValue(SearchMemberPathProperty, value);

    private static void OnCanSearchChanged(AvaloniaPropertyChangedEventArgs<bool> args)
    {
        if (args.Sender is ComboBox combo && combo.IsDropDownOpen)
            UpdateSearch(combo, args.NewValue.Value);
    }

    private static void UpdateSearch(ComboBox combo, bool open)
    {
        if (open)
        {
            // Wait for the overlay and its item containers, not the empty PART_Popup.
            Dispatcher.UIThread.Post(() =>
            {
                if (!combo.IsDropDownOpen || !GetCanSearch(combo) || FindSearchBox(combo) is not { } search)
                    return;
                search.TextChanged -= OnSearchTextChanged;
                search.TextChanged += OnSearchTextChanged;
                FilterItems(combo, search.Text);
                search.Focus();
            }, DispatcherPriority.Loaded);
        }
        else
        {
            if (FindSearchBox(combo) is { } search)
            {
                search.TextChanged -= OnSearchTextChanged;
                search.Text = string.Empty;
            }
            FilterItems(combo, null);
        }
    }

    private static TextBox? FindSearchBox(ComboBox combo) => combo.GetVisualDescendants().OfType<Popup>()
        .FirstOrDefault(p => p.TemplatedParent == combo && p.Name == "PART_SukiPopup")?
        .Child?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "PART_SearchBox");

    private static void OnSearchTextChanged(object? sender, TextChangedEventArgs args)
    {
        if (sender is TextBox { TemplatedParent: ComboBox combo } search)
            FilterItems(combo, search.Text);
    }

    private static void FilterItems(ComboBox combo, string? query)
    {
        query = query?.Trim();
        foreach (var container in combo.GetRealizedContainers().OfType<ComboBoxItem>())
        {
            var hidden = !string.IsNullOrEmpty(query) &&
                !GetItemDisplayText(combo, combo.ItemFromContainer(container))
                    .Contains(query, StringComparison.OrdinalIgnoreCase);
            // A class preserves the caller's visibility binding when the search is cleared.
            container.Classes.Set("SukiSearchHidden", hidden);
        }
    }

    private static string GetItemDisplayText(ComboBox comboBox, object? item)
    {
        if (item == null)
            return string.Empty;

        // 首先尝试使用SearchMemberPath附加属性
        var searchMemberPath = GetSearchMemberPath(comboBox);
        if (!string.IsNullOrEmpty(searchMemberPath))
        {
            var property = item.GetType().GetProperty(searchMemberPath);
            if (property != null)
            {
                return property.GetValue(item)?.ToString() ?? string.Empty;
            }
        }

        // 尝试使用DisplayMemberBinding
        if (comboBox.DisplayMemberBinding is Avalonia.Data.Binding binding
            && !string.IsNullOrEmpty(binding.Path))
        {
            var property = item.GetType().GetProperty(binding.Path);
            if (property != null)
            {
                return property.GetValue(item)?.ToString() ?? string.Empty;
            }
        }

        // 尝试查找常见的显示属性名称
        var displayPropertyNames = new[]
        {
            "DisplayName",
            "Name",
            "Text",
            "Title",
            "Label",
            "Description"
        };
        foreach (var propName in displayPropertyNames)
        {
            var property = item.GetType().GetProperty(propName);
            if (property != null)
            {
                var value = property.GetValue(item)?.ToString();
                if (!string.IsNullOrEmpty(value))
                {
                    return value;
                }
            }
        }

        return item.ToString() ?? string.Empty;
    }

    #endregion

    static ComboBoxExtensions()
    {
        DisableNavigationOnLostFocusProperty.Changed.Subscribe(OnDisableNavigationOnLostFocusChanged);
        CanSearchProperty.Changed.Subscribe(OnCanSearchChanged);
        ComboBox.IsDropDownOpenProperty.Changed.AddClassHandler<ComboBox>((combo, _) =>
        {
            if (GetCanSearch(combo))
                UpdateSearch(combo, combo.IsDropDownOpen);
        });
    }
    public static IDisposable Subscribe<T>(this IObservable<T> observable, Action<T> action)
    {
        return observable.Subscribe((IObserver<T>)new AnonymousObserver<T>((Action<T>)action));
    }
}
