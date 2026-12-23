using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace EdgeNotificationHub;

internal static class CardSizing
{
    internal const int MinimumWorkWidth = 112;
    internal static int MinimumHeight(HubCard card, bool horizontal) =>
        horizontal || card.Kind is CardKind.System or CardKind.Usage ? 90 : 59;
    internal static int MinimumWidth(HubCard card, bool horizontal) =>
        !horizontal || card.Kind is CardKind.System or CardKind.Usage ? 150 : MinimumWorkWidth;
}

public partial class HubWindow
{
    private sealed record CardDrag(Thumb Grip, ListBoxItem Item, HubCard Card, bool Horizontal,
        double StartWidth, double StartHeight, bool StartedCompact);
    private CardDrag? cardDrag;

    private void CardLoaded(object sender, RoutedEventArgs e) => ApplyCardSize((ListBoxItem)sender);

    private void CardUpdated(object? sender, DataTransferEventArgs e)
    {
        if (e.Property == TagProperty && e.TargetObject is ListBoxItem item && item.Content is HubCard)
            ApplyCardSize(item);
    }

    private void ApplyCardSize(ListBoxItem item)
    {
        if (item.Content is not HubCard card) return;
        if (board.Document.CardSizes(board.Horizontal).TryGetValue(card.Id, out var size))
        {
            if (size.Width > 0)
            {
                item.Width = Math.Max(CardSizing.MinimumWidth(card, board.Horizontal), size.Width);
                item.HorizontalAlignment = HorizontalAlignment.Left;
            }
            else
            {
                item.ClearValue(WidthProperty);
                item.ClearValue(HorizontalAlignmentProperty);
            }
            if (size.Height > 0) item.Height = Math.Clamp(size.Height, CardSizing.MinimumHeight(card, board.Horizontal), 480);
            else item.ClearValue(HeightProperty);
        }
        else
        {
            item.ClearValue(WidthProperty);
            item.ClearValue(HeightProperty);
            item.ClearValue(HorizontalAlignmentProperty);
        }
    }

    internal void ResetCard(ListBoxItem item, HubCard card)
    {
        if (board.CardsLocked) return;
        board.Document.CardSizes(board.Horizontal).Remove(card.Id);
        ApplyCardSize(item);
        board.Save();
    }

    private void CardSizeStart(object sender, DragStartedEventArgs e)
    {
        if (board.CardsLocked || sender is not Thumb grip || Ancestor<ListBoxItem>(grip) is not { Content: HubCard card } item) return;
        cardGesture.Clear();
        cardDrag = new(grip, item, card, board.Horizontal, item.ActualWidth, item.ActualHeight,
            item.Height == CompactWorkCard.Height);
        e.Handled = true;
    }

    private void CardSizeDelta(object sender, DragDeltaEventArgs e)
    {
        if (cardDrag is not { } drag || sender != drag.Grip) return;
        if (board.CardsLocked) return;
        var item = drag.Item;
        // WPF Thumb reports the remaining displacement relative to its moving origin.
        if (drag.Grip.Tag is "Width" or "Both")
        {
            item.HorizontalAlignment = HorizontalAlignment.Left;
            double minimum = Math.Min(CardSizing.MinimumWidth(drag.Card, drag.Horizontal), item.MaxWidth);
            item.Width = Math.Clamp(item.ActualWidth + e.HorizontalChange, minimum, item.MaxWidth);
        }
        if (drag.Grip.Tag is "Height" or "Both")
        {
            int minimum = CardSizing.MinimumHeight(drag.Card, drag.Horizontal);
            double requested = item.ActualHeight + e.VerticalChange;
            // Do not enlarge an automatic single row when the user drags upward.
            if (drag.StartedCompact && requested < minimum)
                item.ClearValue(HeightProperty);
            else
                item.Height = Math.Clamp(requested, minimum, Math.Clamp(BoardScroll.ViewportHeight, minimum, 480));
        }
        e.Handled = true;
    }

    private void CardSizeEnd(object sender, DragCompletedEventArgs e)
    {
        if (cardDrag is not { } drag || sender != drag.Grip) return;
        cardDrag = null;
        var item = drag.Item;
        if (!board.CardsLocked && !e.Canceled && board.Horizontal == drag.Horizontal && ReferenceEquals(item.Content, drag.Card))
        {
            item.UpdateLayout();
            // Keep automatic sizing and unclipped preferences on axes the user didn't resize.
            bool widthChanged = (drag.Grip.Tag is "Width" or "Both") &&
                e.HorizontalChange != 0 && item.ActualWidth != drag.StartWidth;
            bool heightChanged = (drag.Grip.Tag is "Height" or "Both") &&
                e.VerticalChange != 0 && item.ActualHeight != drag.StartHeight &&
                item.ReadLocalValue(HeightProperty) != DependencyProperty.UnsetValue;
            if (widthChanged || heightChanged)
            {
                var sizes = board.Document.CardSizes(board.Horizontal);
                var prior = sizes.GetValueOrDefault(drag.Card.Id);
                sizes[drag.Card.Id] = new(widthChanged ? item.ActualWidth : prior.Width,
                    heightChanged ? item.ActualHeight : prior.Height);
                board.Save();
            }
        }
        ApplyCardSize(item);
        e.Handled = true;
    }
}
