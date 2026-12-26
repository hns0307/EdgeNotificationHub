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
            Require(board.Sections.Count == 1 && Open(true) is null, "no move submenu on a single section");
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
