using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using EdgeNotificationHub;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    private static void CheckToastPreviewPrivacy()
    {
        var folder = Directory.CreateTempSubdirectory("ToastPreview-");
        var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
        var doc = store.Read();
        doc.Updates.Automatic = false;
        doc.CompactCards = doc.CardsLocked = true;
        doc.ResumeNotifications = doc.RemoveOnRead = true;
        doc.Mode = LayoutMode.Vertical;
        var clock = new TestClock();
        var first = new ToastItem("local", "Chat", 1, clock.Now, "FixturePrivate-A");
        var next = first with { Id = 2, Created = clock.Now.AddMinutes(1), Preview = "FixturePrivate-B" };
        var reader = new TestReader { Items = [first] };
        var board = new BoardViewModel(doc, store, DemoCards.All, reader, clock);
        var center = board.Notifications;
        center.ResumeAsync().GetAwaiter().GetResult();
        var hub = new HubWindow(board, _ => Task.FromResult(new LoginState(false, true, "fixture")))
            { Left = -30000, Top = -30000, Width = 280, Height = 350, ShowInTaskbar = false };
        HubCard Card() => board.Sections.SelectMany(s => s.Cards).Single(c => c.Kind == CardKind.Notifications);
        void Pump()
        {
            hub.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            hub.UpdateLayout();
        }
        void Click(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
        }
        void Toggle()
        {
            Click((Button)hub.FindName("SettingsButton"));
            var box = (CheckBox)hub.FindName("HideToastPreviewsToggle");
            box.BringIntoView();
            Pump();
            Require(box.IsVisible && ((ScrollViewer)hub.FindName("SettingsScroll")).ScrollableWidth < 1, "preview setting fits");
            ((IToggleProvider)new CheckBoxAutomationPeer(box).GetPattern(PatternInterface.Toggle)!).Toggle();
            Pump();
            Click(Find<Button>((DockPanel)hub.FindName("SettingsHeading"), b => b.Content as string == "返回")!);
        }
        void VerifyHidden(int count, ToastItem latest)
        {
            var card = Card();
            var tile = Find<ListBoxItem>(hub, i => ReferenceEquals(i.Content, card))!;
            var caption = Find<TextBlock>(tile, t => t.Name == "Caption")!;
            Require(card.Title == "Chat" && card.UnreadCount == count && card.Lines.Count == 0 &&
                caption.IsVisible && caption.Text == card.Summary &&
                caption.Text.Contains(latest.Created.ToLocalTime().ToString("HH:mm")) &&
                caption.Text.Contains($"{count} 条") && !JsonSerializer.Serialize(card).Contains("FixturePrivate"),
                "tile and tooltip projection contain time and counts only");
        }
        try
        {
            hub.Show();
            Pump();
            int reads = reader.Reads;
            var rows = center.Rows;
            string orders = JsonSerializer.Serialize(doc.Sections);
            Require(!center.HidePreviews && Card().Summary == first.Preview, "existing previews by default");
            Toggle();
            VerifyHidden(1, first);
            Require(ReferenceEquals(rows, center.Rows) && reader.Reads == reads && store.Read().HideToastPreviews,
                "no new snapshot or list changes, saved preference");
            reader.Items = [first, next];
            center.TickAsync().GetAwaiter().GetResult();
            Pump();
            VerifyHidden(2, next);
            hub.Width = 540;
            board.LayoutIndex = (int)LayoutMode.Horizontal;
            Pump();
            VerifyHidden(2, next);
            var saved = store.Read();
            Require(!JsonSerializer.Serialize(saved).Contains("FixturePrivate") &&
                JsonSerializer.Serialize(saved.Sections) == orders && saved.CardsLocked && saved.CompactCards,
                "layout preserved without content");
            var reopened = new BoardViewModel(saved, store, DemoCards.All, new TestReader { Items = [next] }, clock);
            reopened.Notifications.ResumeAsync().GetAwaiter().GetResult();
            Require(reopened.Notifications.HidePreviews && reopened.Sections.SelectMany(s => s.Cards)
                .Single(c => c.Kind == CardKind.Notifications).Lines.Count == 0, "masked on reload");
            Require(center.Rows.Single().Messages.First().Value == next.Preview && center.UnreadCount == 2,
                "full messages still available in the list");
            Toggle();
            Require(Card().Summary == next.Preview && Card().Lines.Count == 2 && !store.Read().HideToastPreviews &&
                reader.Reads == reads + 1 && reader.Requests == 0 && reader.RemovalAttempts == 0 &&
                center.UnreadCount == 2, "restore latest content with no extra read or dismissal");
            Console.WriteLine("PASS #105 WPF toast preview privacy, compact and horizontal tiles, snapshot refresh and reload");
        }
        finally
        {
            hub.Close();
            SqliteConnection.ClearAllPools();
            folder.Delete(true);
        }
    }
}
