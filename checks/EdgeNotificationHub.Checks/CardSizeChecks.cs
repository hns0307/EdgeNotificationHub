using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using EdgeNotificationHub;

internal static partial class Program
{
    private static void CheckCardSizing(HubWindow hub, BoardViewModel board)
    {
        hub.Height = 550;
        hub.Width = 544;
        var mode = board.LayoutIndex;
        ListBoxItem Current()
        {
            hub.UpdateLayout();
            return Find<ListBoxItem>(hub, item => item.Content is HubCard { Id: "tasks" })!;
        }
        void Drag(string axis, int x, int y, bool canceled = false)
        {
            var grip = Find<Thumb>(Current(), t => t.Tag as string == axis)!;
            grip.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            grip.RaiseEvent(new DragDeltaEventArgs(x, y) { RoutedEvent = Thumb.DragDeltaEvent });
            hub.UpdateLayout();
            grip.RaiseEvent(new DragCompletedEventArgs(x, y, canceled) { RoutedEvent = Thumb.DragCompletedEvent });
            hub.UpdateLayout();
        }
        board.LayoutIndex = (int)LayoutMode.Horizontal;
        hub.UpdateLayout();
        var quota = Find<ListBoxItem>(hub, i => i.Content is HubCard { Id: "quota" })!;
        var system = Find<ListBoxItem>(hub, i => i.Content is HubCard { Id: "system" })!;
        var row = (ListBox)ItemsControl.ItemsControlFromItemContainer(quota);
        Require(Math.Abs(quota.ActualWidth - system.ActualWidth) < 1 &&
            Math.Abs(quota.ActualWidth + system.ActualWidth - row.ActualWidth) < 2,
            $"the two default resource cards share the available row ({quota.ActualWidth} + {system.ActualWidth} of {row.ActualWidth}, dpi {System.Windows.Media.VisualTreeHelper.GetDpi(row).DpiScaleX})");
        var item = Current();
        var work = ItemsControl.ItemsControlFromItemContainer(item);
        var scroll = Find<ScrollViewer>(work, _ => true)!;
        Require(work.Items.Count == 4 && scroll.ScrollableWidth < 1, "all four work cards fit at the default width");
        hub.Width = 370;
        hub.UpdateLayout();
        Require(scroll.ScrollableWidth > 0 && scroll.ViewportWidth > item.ActualWidth,
            "overflowing cards scroll in device-independent pixels");
        double h = item.ActualHeight;
        Drag("Width", 0, 30);
        Drag("Both", 50, 30, canceled: true);
        Require(!board.Document.HorizontalCards.ContainsKey("tasks") && Math.Abs(item.ActualWidth - 166) < 1 &&
            Math.Abs(item.ActualHeight - h) < 1, "off-axis and canceled drags leave automatic sizing intact");
        Drag("Width", 40, 19);
        Require(item.ActualWidth > 190 && Math.Abs(item.ActualHeight - h) < 1, "width grip only");
        double customWidth = item.ActualWidth;
        hub.Width = 750;
        Require(Math.Abs(Current().ActualWidth - customWidth) < 1, "manual width survives window resize");
        hub.Width = 370;
        hub.UpdateLayout();
        Drag("Both", 25, 55);
        double wide = item.ActualWidth;
        Require(wide > 210 && item.ActualHeight > h, "corner changes both axes");
        board.LayoutIndex = (int)LayoutMode.Vertical;
        item = Current();
        Drag("Width", -70, 0);
        double narrow = item.ActualWidth;
        var windowSize = hub.RenderSize;
        double startHeight = item.ActualHeight;
        Drag("Height", 75, 30);
        Require(item.ActualWidth == narrow && item.ActualHeight > startHeight && !hub.CardDetails && hub.RenderSize == windowSize,
            "height grip, no click or window change");
        Drag("Both", 5000, 5000);
        Require(item.ActualWidth <= item.MaxWidth + 1 && item.ActualHeight <= 481, "bounded resize");
        var preferred = board.Document.VerticalCards["tasks"];
        hub.Width = 280;
        hub.UpdateLayout();
        Require(Current().ActualWidth < preferred.Width, "narrower window clips the saved width");
        Drag("Both", 0, -50);
        hub.Width = 370;
        Require(Math.Abs(Current().ActualWidth - preferred.Width) < 1 && Current().ActualHeight < preferred.Height,
            "vertical corner drag preserves preferred width across clipping");
        board.LayoutIndex = (int)LayoutMode.Horizontal;
        Require(Math.Abs(Current().ActualWidth - wide) < 1, "orientation restores size");
        hub.ResetCard(Current(), (HubCard)Current().Content);
        Require(Math.Abs(Current().ActualWidth - 166) < 1 && board.Document.VerticalCards.ContainsKey("tasks"), "reset one orientation");
        board.LayoutIndex = mode;
        Console.WriteLine("PASS WPF card edge and corner events, bounds, orientation and reset");
    }
}
