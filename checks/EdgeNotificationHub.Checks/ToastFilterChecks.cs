using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using EdgeNotificationHub;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    private static void CheckToastFilters()
    {
        var folder = Directory.CreateTempSubdirectory("ToastFilter-");
        var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
        var doc = store.Read();
        doc.ResumeNotifications = doc.RemoveOnRead = doc.NotificationGuideDismissed = true;
        doc.Updates.Automatic = false;
        var clock = new TestClock();
        var first = new ToastItem("chat.a", "聊天", 1, clock.Now, "Alpha sprint");
        var other = first with { Id = 2, Preview = "Other" };
        var same = first with { AppId = "chat.b", Id = 3, Preview = "Bravo" };
        var muted = first with { AppId = "quiet", Name = "Quiet", Id = 4, Preview = "private muted content" };
        var github = new ToastItem("github", "GitHub", 5, clock.Now, "team/main#3");
        var reader = new TestReader { Items = [first, other, same, muted, github] };
        var board = new BoardViewModel(doc, store, DemoCards.All, reader, clock);
        var center = board.Notifications;
        center.ResumeAsync().GetAwaiter().GetResult();
        center.SetGitHubThreads([new("a", "team/main", 3, false, "synthetic", clock.Now)]);
        center.SetRule(center.Rows.Single(r => r.Name == "Quiet"), null);
        center.MarkRead(center.Rows.Single(r => r.Messages.Any(m => m.Key == same.Key)));
        center.Open = true;
        var hub = new HubWindow(board, _ => Task.FromResult(new LoginState(false, false, "Test"))) { Left = -30000, Top = -30000, ShowInTaskbar = false, Height = 360 };
        var text = (TextBox)hub.FindName("ToastQuery");
        var scope = (ComboBox)hub.FindName("ToastScope");
        var results = (ItemsControl)hub.FindName("FilteredSources");
        var scroll = (ScrollViewer)hub.FindName("NotificationScroll");
        void Pump()
        {
            hub.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            hub.UpdateLayout();
        }
        void Escape()
        {
            hub.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(hub)!,
                Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Pump();
        }
        void Query(string value) { text.Text = value; Pump(); }
        void Click(Button b) { b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(); }
        Button Message(ToastKey key) => Find<Button>(results, b => b.Tag is ToastKey id && id == key)!;
        try
        {
            hub.Width = 280;
            hub.Show();
            Pump();
            int reads = reader.Reads;
            int badge = board.Sections.Sum(s => s.UnreadCount);
            Require(center.UnreadCount == 2 && results.Items.Count == 3 && !center.Filtering, "initial notification groups");
            var stale = Message(other.Key);
            var bulk = Find<Button>(results, b => b.Tag as string == "read" && b.IsEnabled)!;
            Query("聊天  AlPhA");
            Require(center.ListedRows.Single().Messages.Single().Key == first.Key &&
                Find<Button>(results, b => b.IsVisible && b.Tag as string == "read") is null,
                "multi-token search and no group action on partial results");
            Click(stale);
            Click(bulk);
            Require(!center.InMessage && center.UnreadCount == 2 && reader.RemovalAttempts == 0, "ignore stale actions");
            Query("private muted");
            Require(results.Items.Count == 0 && center.FilterSummary.Contains("没有"), "no muted body match");
            Query("team/main");
            Require(results.Items.Count == 0, "do not surface merged GitHub copies");
            Query("聊天");
            Require(results.Items.Count == 2, "distinct same-name apps");
            scope.SelectedIndex = 1;
            Pump();
            Require(results.Items.Count == 1 && center.ListedRows.Single().Messages.Count == 2,
                "unread scope ignores read rows");
            foreach (int width in new[] { 280, 320 })
            {
                hub.Width = width;
                Pump();
                Require(text.ActualWidth >= 70 && scope.IsVisible && scroll.ScrollableWidth < 1 &&
                    ((Button)hub.FindName("ClearToastFilter")).IsVisible, "narrow filter controls and results");
            }
            Require(center.UnreadCount == 2 && board.Sections.Sum(s => s.UnreadCount) == badge &&
                reader.Reads == reads && reader.Requests == 0 && reader.RemovalAttempts == 0,
                "presentation-only filtering with removal enabled");
            Escape();
            Require(center.Open && !center.Filtering && text.Text == "" && scope.SelectedIndex == 0, "Escape clears first");
            scope.SelectedIndex = 2;
            Query("quiet");
            Require(center.ListedRows.Single().Messages.Count == 0, "hidden scope offers names only");
            Click(Find<Button>(results, b => b.IsVisible && b.Tag as string == "restore")!);
            Require(results.Items.Count == 0 && center.UnreadCount == 3, "early restore removes the filtered rule");
            Click((Button)hub.FindName("ClearToastFilter"));
            center.ChangeReadRemoval(false, () => false);
            Query("sprint");
            var matching = center.ListedRows;
            int beforeMask = reader.Reads;
            center.HidePreviews = true;
            Pump();
            Require(ReferenceEquals(matching, center.ListedRows) && text.Text == "sprint" &&
                reader.Reads == beforeMask && reader.RemovalAttempts == 0, "redaction does not change active search");
            var later = other with { Id = 6, Preview = "Sprint review" };
            reader.Items = [first, other, same, muted, github, later];
            center.TickAsync().GetAwaiter().GetResult();
            Pump();
            Require(center.ListedRows.Single().Messages.Count == 2, "refresh respects current search");
            var masked = board.Sections.SelectMany(s => s.Cards).Where(c => c.Kind == CardKind.Notifications).ToArray();
            Require(masked.Length > 0 && masked.All(c => c.Lines.Count == 0 &&
                !c.Summary.Contains("sprint", StringComparison.OrdinalIgnoreCase)) &&
                center.ListedRows.Single().Messages.All(m => m.Value.Contains("sprint", StringComparison.OrdinalIgnoreCase)),
                "refreshed tiles remain redacted while explicit search shows matches");
            Click(Message(first.Key));
            Require(center.InMessage && !text.IsVisible && center.MessageBody == first.Preview, "open only the selected match");
            Escape();
            Require(text.Text == "sprint" && center.InList && center.ListedRows.Single().Messages.Single().Key == later.Key,
                "detail return preserves query and updates the list");
            Require(center.HidePreviews && reader.RemovalAttempts == 0, "detail return preserves home privacy");
            Console.WriteLine("PASS integration #96+#106 filtered refresh, masked cards and explicit detail return");
            Query("FILTER_SECRET_X");
            board.Save();
            Require(!JsonSerializer.Serialize(store.Read()).Contains("FILTER_SECRET_X"), "no persisted query");
            center.Open = false;
            Pump();
            Require(!center.Filtering && text.Text == "" && !text.CanUndo && reader.RemovalAttempts == 0,
                "close clears query, including undo history");
            center.Open = true;
            Query("sprint");
            Click(Message(later.Key));
            Require(center.CurrentMessage?.Item == later, "detail before access loss");
            Click((Button)hub.FindName("SettingsButton"));
            Require(board.SettingsOpen, "settings over notification detail");
            reader.Access = ListenerAccess.Denied;
            center.TickAsync().GetAwaiter().GetResult();
            Require(!center.Enabled && center.Rows.Count == 0, "permission loss clears the snapshot");
            reader.Items = [later with { Preview = "edited behind settings" }, other];
            reader.Access = ListenerAccess.Allowed;
            center.EnableAsync().GetAwaiter().GetResult();
            Pump();
            Escape();
            Require(center.Open && center.InList && center.CurrentMessage is null &&
                center.ListedRows.Single().Messages.Single().Key == other.Key && reader.RemovalAttempts == 0,
                "Back after reauthorization cannot reopen an edited, locally dismissed notification");

            Query("Other");
            Click(Message(other.Key));
            Require(center.InMessage && center.Filtering, "active filtered detail before stop");
            center.StopByUser();
            Pump();
            Require(!center.Filtering && text.Text == "" && center.InList && center.CurrentMessage is null,
                "stop clears filter and current detail");
            reader.Items = [other with { Preview = "edited while stopped" }];
            center.EnableAsync().GetAwaiter().GetResult();
            Pump();
            Require(center.InList && center.CurrentMessage is null && center.Rows.Count == 0 &&
                reader.RemovalAttempts == 0, "reconnect does not restore a dismissed detail or replay removal");
            Console.WriteLine("PASS #39/#41 WPF revoke behind Settings, Back after reconnect, stop in detail and no replay");
            Console.WriteLine("PASS #95 WPF notification filter, unread, hidden sources, dedup, stale actions, refresh and detail return");
        }
        finally
        {
            hub.Close();
            SqliteConnection.ClearAllPools();
            folder.Delete(true);
        }
    }
}
