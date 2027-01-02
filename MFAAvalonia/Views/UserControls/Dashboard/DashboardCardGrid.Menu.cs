using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using MFAAvalonia.Configuration;
using MFAAvalonia.Extensions;
using MFAAvalonia.Helper;

namespace MFAAvalonia.Views.UserControls.Dashboard;

public sealed partial class DashboardCardGrid
{
    // User preferences survive temporary visibility changes (maximize, disabled preview).
    private readonly HashSet<string> _userHidden = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<DashboardCard> _unavailable = new();
    private string HiddenKey => $"{GetLayoutKey()}.HiddenCards";

    internal void LoadHiddenCards()
    {
        _userHidden.UnionWith(ConfigurationManager.Current.GetValue(HiddenKey, new List<string>()));
        foreach (var card in Children.OfType<DashboardCard>())
            if (_userHidden.Contains(card.CardId)) card.IsVisible = false;
    }

    private bool ShouldShow(DashboardCard card) =>
        !_userHidden.Contains(card.CardId) && !_unavailable.Contains(card);

    internal void SetCardAvailable(DashboardCard card, bool available)
    {
        if (available) _unavailable.Remove(card);
        else _unavailable.Add(card);
        if (_maximizedCard == card && !available && card.IsMaximized)
            card.ToggleMaximized();
        card.IsVisible = ShouldShow(card) && (_maximizedCard == null || _maximizedCard == card);
    }

    internal bool SetCardShown(DashboardCard card, bool show)
    {
        if (_maximizedCard != null || _unavailable.Contains(card) || string.IsNullOrEmpty(card.CardId))
            return false;

        card.IsVisible = show;
        // The placement callback can reject a restore when every cell is occupied.
        if (show && !card.IsVisible) return false;
        if (show) _userHidden.Remove(card.CardId);
        else _userHidden.Add(card.CardId);
        ConfigurationManager.Current.SetValue(HiddenKey, _userHidden.ToList());
        return true;
    }

    private void OnCardMenuRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Source is not Visual source) return;
        var card = source.FindAncestorOfType<DashboardCard>(includeSelf: true);
        if (card != null)
        {
            // The corner resize handles overlap the header but aren't children of it.
            if (card.HeaderArea is not { } header) return;
            if (e.TryGetPosition(header, out var point)
                ? !new Rect(header.Bounds.Size).Contains(point)
                : source != header && !header.IsVisualAncestorOf(source)) return;
        }
        e.Handled = true;
        ShowCardMenu(this, card, true);
    }

    internal void ShowCardMenu(Control anchor, DashboardCard? current = null, bool atPointer = false)
    {
        var menu = new MenuFlyout();
        void Add(string label, Action action)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        if (_maximizedCard is { } maximized)
        {
            Add(LangKeys.DashboardCardRestore.ToLocalization(), maximized.ToggleMaximized);
        }
        else
        {
            if (current != null)
            {
                Add(LangKeys.DashboardHideCard.ToLocalization(), () => SetCardShown(current, false));
                menu.Items.Add(new Separator());
            }

            var cards = Children.OfType<DashboardCard>().Where(c => !string.IsNullOrEmpty(c.CardId)).ToArray();
            foreach (var card in cards)
            {
                var item = new MenuItem
                {
                    Header = card.Title,
                    ToggleType = MenuItemToggleType.CheckBox,
                    IsChecked = card.IsVisible,
                    IsEnabled = !_unavailable.Contains(card)
                };
                item.Click += (_, _) => SetCardShown(card, !card.IsVisible);
                menu.Items.Add(item);
            }

            var hidden = cards.Where(c => !c.IsVisible && !_unavailable.Contains(c)).ToArray();
            if (hidden.Length > 0)
            {
                menu.Items.Add(new Separator());
                Add(LangKeys.DashboardShowAll.ToLocalization(), () =>
                {
                    foreach (var card in hidden)
                        if (!SetCardShown(card, true)) break;
                });
            }
        }
        menu.ShowAt(anchor, atPointer);
    }
}
