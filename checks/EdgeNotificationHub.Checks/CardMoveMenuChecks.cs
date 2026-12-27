using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using EdgeNotificationHub;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    private static void CheckCardMoveMenu()
    {
        // WM_SYSKEYDOWN exposes F10 through SystemKey. Test both representations
        // without changing the desktop keyboard state or sending global keys.
        Require(HubWindow.IsMenuShortcut(Key.System, Key.F10, ModifierKeys.Shift) &&
            HubWindow.IsMenuShortcut(Key.F10, Key.None, ModifierKeys.Shift) &&
            HubWindow.IsMenuShortcut(Key.Apps, Key.None, ModifierKeys.None) &&
            !HubWindow.IsMenuShortcut(Key.System, Key.F10, ModifierKeys.None) &&
            !HubWindow.IsMenuShortcut(Key.System, Key.F10, ModifierKeys.Shift | ModifierKeys.Control) &&
            !HubWindow.IsMenuShortcut(Key.System, Key.F9, ModifierKeys.Shift), "Shift+F10 and menu key routing");

        var dir = Directory.CreateTempSubdirectory("HubMoveMenu-");
        var store = new LayoutStore(Path.Combine(dir.FullName, "layout.db"));
        var doc = store.Read();
        doc.Mode = LayoutMode.Vertical;
        doc.Updates.Automatic = false;
        doc.ResumeNotifications = doc.RemoveOnRead = true;
        var reader = new TestReader { Items = [new("chat", "合成聊天", 7, DateTimeOffset.UtcNow, "合成消息")] };
        var board = new BoardViewModel(doc, store, DemoCards.All, reader);
        board.Notifications.ResumeAsync().GetAwaiter().GetResult();
        int reads = reader.Reads;
        var home = board.Sections[0];
        var card = home.Cards.Single(c => c.Title == "合成聊天");
        doc.VerticalCards[card.Id] = new(213, 91);
        doc.HorizontalCards[card.Id] = new(150, 124);
        board.AddSectionCommand.Execute(null);
        var target = board.Sections.Last();
        target.Name = board.Sections[1].Name = "重复_分区，长名称用于测试跨区移动菜单中的标题显示";
        target.ToggleExpandedCommand.Execute(null);
        var hub = new HubWindow(board) { Width = 320, Height = 360, ShowInTaskbar = false, Left = -30000, Top = -30000 };
        void Pump()
        {
            hub.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            hub.UpdateLayout();
        }
        MenuItem? Open(bool keyboard)
        {
            var item = Find<ListBoxItem>(hub, i => ReferenceEquals(i.Content, card))!;
            item.BringIntoView();
            Pump();
            if (keyboard)
                item.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(item)!,
                    Environment.TickCount, Key.Apps) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            else
                item.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
                    { RoutedEvent = UIElement.PreviewMouseRightButtonUpEvent });
            Pump();
            Require(hub.ActiveActionMenu is { IsOpen: true } && !hub.CardDetails, "card menu does not open details");
            return hub.ActiveActionMenu!.Items.OfType<MenuItem>().SingleOrDefault(m => m.Header as string == "移到分区");
        }
        void CloseMenu()
        {
            hub.ActiveActionMenu!.IsOpen = false;
            Pump();
        }
        void Choose(MenuItem option)
        {
            option.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump();
        }
        try
        {
            hub.Show();
            Pump();
            MenuItem? Order() => hub.ActiveActionMenu!.Items.OfType<MenuItem>()
                .SingleOrDefault(m => m.Header as string == "区内排序");
            MenuItem ActionNamed(string label)
            {
                Open(true);
                var menu = Order()!;
                menu.IsSubmenuOpen = true;
                Pump();
                var action = menu.Items.OfType<MenuItem>().Single(m => m.Header as string == label);
                CloseMenu();
                return action;
            }

            var vertical = home.Model.Vertical.ToArray();
            var horizontal = home.Model.Horizontal.ToArray();
            var tasks = board.BuiltInChoices.Single(c => c.Id == "tasks");
            var staleOrder = ActionNamed("前移一位");
            tasks.ShowOnBoard = false;
            Pump();
            Choose(staleOrder);
            Require(home.Model.Vertical.SequenceEqual(vertical), "visibility change invalidates a menu snapshot");
            Choose(ActionNamed("后移一位"));
            var hiddenOrder = store.Read().Sections[0];
            Require(hiddenOrder.Vertical.SequenceEqual(new[] { "tasks", "github", "notifications", card.Id }) &&
                hiddenOrder.Horizontal.SequenceEqual(horizontal), "hidden built-in and notification positions survive visible rotation");
            var blocked = ActionNamed("前移一位");
            board.CardsLocked = true;
            Choose(blocked);
            Require(home.Model.Vertical.SequenceEqual(hiddenOrder.Vertical) && !board.MoveSection(home, 1),
                "lock protects section and visible order");
            board.CardsLocked = false;
            Choose(ActionNamed("前移一位"));
            tasks.ShowOnBoard = true;
            Pump();
            Require(home.Model.Vertical.SequenceEqual(vertical) && home.Cards[0].Id == "tasks" &&
                reader.RemovalAttempts == 0, "restore hidden card in original slot");
            Console.WriteLine("PASS integration #98+#100+#102 hidden slots, lock and order restoration");
            var oldNext = ActionNamed("后移一位");
            Choose(ActionNamed("前移一位"));
            Require(home.Cards[0] == card && Find<ListBoxItem>(hub, i => ReferenceEquals(i.Content, card))!.IsSelected,
                "move selection with the same card");
            var toEnd = ActionNamed("移到末位");
            Choose(toEnd);
            var moved = store.Read().Sections[0];
            Require(moved.Vertical.SequenceEqual(new[] { "tasks", "github", "notifications", card.Id }) &&
                horizontal.SequenceEqual(moved.Horizontal), "visible rotation preserves the hidden anchor and other layout");
            var toStart = ActionNamed("移到首位");
            board.CardsLocked = true;
            Choose(toStart);
            Open(false);
            Require(Order() is null && home.Cards.Last() == card, "locked order menu and stale action");
            CloseMenu();
            board.CardsLocked = false;
            board.LayoutIndex = (int)LayoutMode.Horizontal;
            Pump();
            Choose(toStart);
            Require(home.Model.Horizontal.SequenceEqual(horizontal), "vertical menu cannot reorder horizontal cards");
            Choose(ActionNamed("后移一位"));
            Require(home.Cards.Last() == card && home.Model.Vertical.SequenceEqual(moved.Vertical),
                "horizontal reorder affects only that layout");
            Choose(ActionNamed("前移一位"));
            board.LayoutIndex = (int)LayoutMode.Vertical;
            Pump();
            Choose(ActionNamed("移到首位"));
            Choose(oldNext);
            Require(home.Cards[0] == card, "old order snapshot cannot be replayed after a different move");
            Choose(ActionNamed("后移一位"));
            Require(home.Model.Vertical.SequenceEqual(vertical) && home.Model.Horizontal.SequenceEqual(horizontal) &&
                board.Notifications.UnreadCount == 1 && reader.Reads == reads && reader.RemovalAttempts == 0,
                "round trip restores both orders without opening or reading a message");
            Console.WriteLine("PASS #101 WPF in-section ordering, hidden slots, keyboard, selection and stale commands");

            var move = Open(false)!;
            move.IsSubmenuOpen = true;
            Pump();
            var destinations = move.Items.Cast<MenuItem>().ToArray();
            Require(destinations.Length == 2 && AutomationProperties.GetName(destinations[0]) == "2 · " + target.Name &&
                AutomationProperties.GetName(destinations[1]) == "3 · 已折叠 · " + target.Name &&
                destinations[1].Header is TextBlock { ActualWidth: > 0 and <= 184 },
                "exclude current section and distinguish folded destinations with duplicate long names");
            CloseMenu();
            board.CardsLocked = true;
            Choose(destinations[1]);
            Require(board.SourceOf(card) == home && Open(true) is null, "lock rejects stale commands and hides the submenu");
            CloseMenu();
            board.CardsLocked = false;
            var option = (MenuItem)Open(true)!.Items[1];
            CloseMenu();
            Choose(option);
            var saved = store.Read();
            Require(board.SourceOf(card) == target && !target.IsExpanded && target.UnreadCount == 1 &&
                saved.Sections[2].Horizontal.Last() == card.Id && saved.Sections[2].Vertical.Last() == card.Id &&
                !saved.Sections[0].Horizontal.Contains(card.Id) && !saved.Sections[0].Vertical.Contains(card.Id) &&
                !saved.Sections[2].IsExpanded && saved.VerticalCards[card.Id].Height == 91 &&
                saved.HorizontalCards[card.Id].Height == 124, "move to folded section preserves both saved layouts");
            Choose(destinations[0]);
            Require(board.SourceOf(card) == target, "old source menu cannot redirect a moved card");
            target.ToggleExpandedCommand.Execute(null);
            board.LayoutIndex = (int)LayoutMode.Horizontal;
            Pump();
            var deleted = (MenuItem)Open(false)!.Items[1];
            CloseMenu();
            board.DeleteSectionCommand.Execute(board.Sections[1]);
            Choose(deleted);
            Require(board.SourceOf(card) == target && board.Notifications.UnreadCount == 1 &&
                reader.Reads == reads && reader.RemovalAttempts == 0, "deleted destination leaves message and source intact");
            board.DeleteSectionCommand.Execute(home);
            Pump();
            Require(board.Sections.Count == 1 && Open(true) is null && Order() is not null, "no move submenu on a single section");
            CloseMenu();
            Console.WriteLine("PASS #88 WPF card move menu, keyboard, folded destination, SQLite, lock and stale menu actions");
        }
        finally
        {
            hub.Close();
            SqliteConnection.ClearAllPools();
            dir.Delete(true);
        }
    }
}
