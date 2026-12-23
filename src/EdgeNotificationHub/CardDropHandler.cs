using System.Windows;
using System.Windows.Controls;
using GongSolutions.Wpf.DragDrop;

namespace EdgeNotificationHub;

public sealed class CardDropHandler : IDropTarget
{
    public void DragOver(IDropInfo drop)
    {
        if (drop.Data is not HubCard card ||
            drop.VisualTarget is not FrameworkElement { DataContext: SectionViewModel { IsExpanded: true } section } ||
            section.Board.CardsLocked || section.Board.SourceOf(card) is not { IsExpanded: true })
        {
            drop.Effects = DragDropEffects.None;
            return;
        }
        drop.Effects = DragDropEffects.Move;
        drop.DropTargetAdorner = section.Cards.Count == 0 ? DropTargetAdorners.Highlight : DropTargetAdorners.Insert;
    }

    public void Drop(IDropInfo drop)
    {
        if (drop.Data is HubCard card &&
            drop.VisualTarget is ListBox { DataContext: SectionViewModel { IsExpanded: true } target } list &&
            target.Board.SourceOf(card) is { IsExpanded: true } source)
            target.Board.MoveCard(source, target, card, InsertionIndex(list, drop.DropPosition, target.Board.Horizontal));
    }

    // The scrolling template can translate its items independently of the target ListBox.
    private static int InsertionIndex(ListBox list, Point pointer, bool horizontal)
    {
        for (int index = 0; index < list.Items.Count; index++)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement item)
                continue;
            var midpoint = item.TranslatePoint(new Point(item.ActualWidth / 2, item.ActualHeight / 2), list);
            if (horizontal ? pointer.X < midpoint.X : pointer.Y < midpoint.Y)
                return index;
        }
        return list.Items.Count;
    }
}
