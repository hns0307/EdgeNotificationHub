using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace EdgeNotificationHub;

public partial class HubWindow
{
    private sealed record CardDrag(Thumb Grip, ListBoxItem Item, HubCard Card, bool Horizontal);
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
                item.Width = Math.Max(150, size.Width);
                item.HorizontalAlignment = HorizontalAlignment.Left;
            }
            else
            {
                item.ClearValue(WidthProperty);
                item.ClearValue(HorizontalAlignmentProperty);
            }
            item.Height = size.Height > 0 ? Math.Clamp(size.Height, 90, 480) : double.NaN;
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
        board.Document.CardSizes(board.Horizontal).Remove(card.Id);
        ApplyCardSize(item);
        board.Save();
    }

    private void CardSizeStart(object sender, DragStartedEventArgs e)
    {
        if (sender is not Thumb grip || Ancestor<ListBoxItem>(grip) is not { Content: HubCard card } item) return;
        cardGesture.Clear();
        cardDrag = new(grip, item, card, board.Horizontal);
        e.Handled = true;
    }

    private void CardSizeDelta(object sender, DragDeltaEventArgs e)
    {
        if (cardDrag is not { } drag || sender != drag.Grip) return;
        var item = drag.Item;
        // WPF Thumb reports the remaining displacement relative to its moving origin.
        if (drag.Grip.Tag is "Width" or "Both")
        {
            item.HorizontalAlignment = HorizontalAlignment.Left;
            item.Width = Math.Clamp(item.ActualWidth + e.HorizontalChange, Math.Min(150, item.MaxWidth), item.MaxWidth);
        }
        if (drag.Grip.Tag is "Height" or "Both")
            item.Height = Math.Clamp(item.ActualHeight + e.VerticalChange, 90, Math.Clamp(BoardScroll.ViewportHeight, 90, 480));
        e.Handled = true;
    }

    private void CardSizeEnd(object sender, DragCompletedEventArgs e)
    {
        if (cardDrag is not { } drag || sender != drag.Grip) return;
        cardDrag = null;
        var item = drag.Item;
        if (!e.Canceled && board.Horizontal == drag.Horizontal && ReferenceEquals(item.Content, drag.Card) &&
            (e.HorizontalChange != 0 || e.VerticalChange != 0))
        {
            item.UpdateLayout();
            var sizes = board.Document.CardSizes(board.Horizontal);
            var prior = sizes.GetValueOrDefault(drag.Card.Id);
            sizes[drag.Card.Id] = new(drag.Grip.Tag is "Height" ? prior.Width : item.ActualWidth,
                drag.Grip.Tag is "Width" ? prior.Height : item.ActualHeight);
            board.Save();
        }
        ApplyCardSize(item);
        e.Handled = true;
    }
}
