using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using EdgeNotificationHub;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    private static void CheckSectionOrder()
    {
        var folder = Directory.CreateTempSubdirectory("SectionOrder-");
        var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
        var doc = store.Read();
        doc.ResumeNotifications = doc.RemoveOnRead = doc.NotificationGuideDismissed = true;
        doc.Updates.Automatic = false;
        doc.Sections[0].Vertical.Reverse();
        doc.HorizontalCards["tasks"] = new(185, 120);
        doc.VerticalCards["tasks"] = new(190, 108);
        var clock = new TestClock();
        var reader = new TestReader { Items = [new("chat", "Chat", 1, clock.Now, "Muted"),
            new("mail", "Mail", 2, clock.Now, "Unread")] };
        var board = new BoardViewModel(doc, store, DemoCards.All, reader, clock);
        var center = board.Notifications;
        center.ResumeAsync().GetAwaiter().GetResult();
        center.SetRule(center.Rows.Single(row => row.Name == "Chat"), null);
        int reads = reader.Reads;
        while (board.Sections.Count < 2) board.AddSectionCommand.Execute(null);
        var first = board.Sections[0];
        var second = board.Sections[1];
        first.Name = second.Name = "同名分区";
        board.AddSectionCommand.Execute(null);
        var empty = board.Sections.Last();
        board.SetSectionsExpanded(s => s != first);
        var expected = store.Read();
        (expected.Sections[0], expected.Sections[1]) = (expected.Sections[1], expected.Sections[0]);
        var hub = new HubWindow(board) { ShowInTaskbar = false, Left = -30000, Top = -30000, Width = 280, Height = 360 };
        var scroll = (ScrollViewer)hub.FindName("SettingsScroll");
        void Pump()
        {
            hub.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            hub.UpdateLayout();
        }
        Button Arrow(SectionViewModel s, string name) =>
            Find<Button>(scroll, b => b.Name == "MoveSection" + name && b.DataContext == s)!;
        void Click(Button button)
        {
            button.BringIntoView();
            Pump();
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
        }
        try
        {
            hub.Show();
            Pump();
            Click((Button)hub.FindName("SettingsButton"));
            Require(!Arrow(first, "Up").IsEnabled && !Arrow(empty, "Down").IsEnabled &&
                Arrow(first, "Down").IsEnabled && board.CanUndoExpansion, "section move boundaries");
            Click(Arrow(first, "Down"));
            var editor = Find<TextBox>(scroll, b => b.Name == "SectionNameEditor" && b.DataContext == first)!;
            Require(editor.ActualWidth > 32 && scroll.ScrollableWidth < 1, "narrow section editor remains usable");
            Require(board.Sections[0] == second && board.Sections[1] == first && !first.IsExpanded &&
                !board.CanUndoExpansion && !Arrow(second, "Up").IsEnabled && Arrow(first, "Up").IsEnabled,
                "move same-name section by identity and invalidate positional undo");
            Require(JsonSerializer.Serialize(expected.Sections) == JsonSerializer.Serialize(store.Read().Sections),
                "both card orders, hidden slots and fold states persisted");
            Click(Arrow(empty, "Up"));
            Require(board.Sections[^2] == empty, "move empty section");
            board.CardsLocked = true;
            Pump();
            Require(!Arrow(empty, "Down").IsEnabled && !board.MoveSection(empty, 1), "locked move rejected");
            board.CardsLocked = false;
            Pump();
            Click(Arrow(empty, "Down"));
            board.DeleteSectionCommand.Execute(empty);
            Require(!board.MoveSection(empty, 1) && !board.MoveSection(second, -1) && !board.MoveSection(second, 2),
                "stale or out-of-range move rejected");
            var saved = store.Read();
            Require(saved.HorizontalCards["tasks"] == expected.HorizontalCards["tasks"] &&
                saved.VerticalCards["tasks"] == expected.VerticalCards["tasks"] &&
                center.UnreadCount == 1 && reader.Reads == reads && reader.RemovalAttempts == 0,
                "manual sizes and synthetic notifications unaffected");
            Console.WriteLine("PASS #97 WPF section moves, lock, narrow editor, persistence, hidden slots and stale commands");
        }
        finally
        {
            hub.Close();
            SqliteConnection.ClearAllPools();
            folder.Delete(true);
        }
    }
}
