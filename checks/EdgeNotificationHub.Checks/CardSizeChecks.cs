using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using EdgeNotificationHub;

internal static partial class Program
{
    private static void CheckCardSizing(HubWindow hub, BoardViewModel board)
    {
        hub.Height = 550;
        hub.Width = 370;
        var mode = board.LayoutIndex;
        ListBoxItem Current()
        {
            hub.UpdateLayout();
            return Find<ListBoxItem>(hub, item => item.Content is HubCard { Id: "tasks" })!;
        }
        void Drag(string axis, int x, int y)
        {
            var grip = Find<Thumb>(Current(), t => t.Tag as string == axis)!;
            grip.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            grip.RaiseEvent(new DragDeltaEventArgs(x, y) { RoutedEvent = Thumb.DragDeltaEvent });
            hub.UpdateLayout();
            grip.RaiseEvent(new DragCompletedEventArgs(x, y, false) { RoutedEvent = Thumb.DragCompletedEvent });
            hub.UpdateLayout();
        }
        board.LayoutIndex = (int)LayoutMode.Horizontal;
        var item = Current();
        double h = item.ActualHeight;
        Drag("Width", 40, 19);
        Require(item.ActualWidth > 190 && Math.Abs(item.ActualHeight - h) < 1, "width grip only");
        Drag("Both", 25, 55);
        double wide = item.ActualWidth;
        Require(wide > 210 && item.ActualHeight > h, "corner changes both axes");
        board.LayoutIndex = (int)LayoutMode.Vertical;
        item = Current();
        Drag("Width", -70, 0);
        double narrow = item.ActualWidth;
        Drag("Height", 75, 30);
        Require(Math.Abs(item.ActualWidth - narrow) < 1 && !hub.CardDetails && hub.Width == 370, "height grip, no click or window change");
        Drag("Both", 5000, 5000);
        Require(item.ActualWidth <= item.MaxWidth + 1 && item.ActualHeight <= 481, "bounded resize");
        board.LayoutIndex = (int)LayoutMode.Horizontal;
        Require(Math.Abs(Current().ActualWidth - wide) < 1, "orientation restores size");
        hub.ResetCard(Current(), (HubCard)Current().Content);
        Require(Math.Abs(Current().ActualWidth - 166) < 1 && board.Document.VerticalCards.ContainsKey("tasks"), "reset one orientation");
        board.LayoutIndex = mode;
        Console.WriteLine("PASS WPF card edge and corner events, bounds, orientation and reset");
    }
}
