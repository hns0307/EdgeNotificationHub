using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;
using EdgeNotificationHub;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    private static void CheckNotificationPages()
    {
        var folder = Directory.CreateTempSubdirectory("HubPages-");
        var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
        var doc = store.Read();
        doc.ResumeNotifications = doc.RemoveOnRead = doc.NotificationGuideDismissed = true;
        doc.Updates.Automatic = false;
        var clock = new TestClock();
        var batch = Enumerable.Range(1, 160).Select(i =>
            new ToastItem("a", "Inbox", (uint)i, clock.Now, $"Report {i:000}")).ToArray();
        var tail = new ToastItem("z", "Inbox", 161, clock.Now, "Unique tail");
        var reader = new TestReader { Items = [.. batch, tail] };
        var board = new BoardViewModel(doc, store, DemoCards.All, reader, clock);
        var center = board.Notifications;
        center.ResumeAsync().GetAwaiter().GetResult();
        var hub = new HubWindow(board, _ => Task.FromResult(new LoginState(false, false, "Test")))
            { Width = 320, Height = 410, Left = -30000, Top = -30000, ShowInTaskbar = false };
        var results = (ItemsControl)hub.FindName("FilteredSources");
        var query = (TextBox)hub.FindName("ToastQuery");
        var scroll = (ScrollViewer)hub.FindName("NotificationScroll");
        var next = (Button)hub.FindName("NextToasts");
        var prev = (Button)hub.FindName("PreviousToasts");
        void Pump()
        {
            hub.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            hub.UpdateLayout();
        }
        void Click(Button b) { b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(); }
        void KeyFrom(FrameworkElement sender, Key key)
        {
            sender.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(hub)!,
                Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Pump();
        }
        void Search(string value) { query.Text = value; Pump(); }
        static int Rendered(DependencyObject node)
        {
            int count = node is Button { Tag: ToastKey } ? 1 : 0;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                count += Rendered(VisualTreeHelper.GetChild(node, i));
            return count;
        }
        try
        {
            hub.Show();
            Pump();
            var last = board.FindCard(center.Rows.Last().Key)!;
            var tile = Find<ListBoxItem>(hub, item => ReferenceEquals(item.Content, last))!;
            Require(tile is not null, "late source card realized");
            hub.OpenCard(last, tile!);
            Pump();
            Require(center.PageLabel == "6 / 6" && Rendered(results) == 1 && !next.IsEnabled &&
                Find<Button>(results, b => b.Tag is ToastKey id && id == tail.Key) is not null,
                "opening a board source jumps directly to its page");
            Click((Button)hub.FindName("SettingsButton"));
            KeyFrom(hub, Key.Escape);
            Require(center.Open && center.PageLabel == "6 / 6" && Rendered(results) == 1,
                "Back from settings restores unfiltered page");
            Search("report");
            Require(center.PageLabel == "1 / 5" && center.FilterSummary.Contains("160") &&
                Rendered(results) == NotificationCenter.PageSize && !prev.IsEnabled && next.IsEnabled,
                "search covers every page and resets the position");

            // A/B control: same window, identical filtered data and item templates.
            // Temporarily restore the old unbounded ItemsSource, then the actual binding.
            var binding = BindingOperations.GetBindingBase(results, ItemsControl.ItemsSourceProperty)!;
            var full = new Binding("ListedRows");
            (long Us, long Bytes) Measure(BindingBase source, int expected)
            {
                BindingOperations.ClearBinding(results, ItemsControl.ItemsSourceProperty);
                Pump();
                Require(Rendered(results) == 0, "empty tree between measurements");
                var start = System.Diagnostics.Stopwatch.GetTimestamp();
                long before = GC.GetAllocatedBytesForCurrentThread();
                results.SetBinding(ItemsControl.ItemsSourceProperty, source);
                Pump();
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                long us = (long)System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMicroseconds;
                Require(Rendered(results) == expected, "bounded WPF realization versus prior binding");
                return (us, allocated);
            }
            const int baseline = 160, bounded = 32;
            Measure(full, baseline);
            Measure(binding, bounded);
            var all = new (long Us, long Bytes)[5];
            var page = new (long Us, long Bytes)[5];
            for (int trial = 0; trial < all.Length; trial++)
            {
                if (trial % 2 == 0) all[trial] = Measure(full, baseline);
                page[trial] = Measure(binding, bounded);
                if (trial % 2 != 0) all[trial] = Measure(full, baseline);
            }
            static long Median(IEnumerable<long> values) => values.Order().ElementAt(2);
            Console.WriteLine($"MEASURE WPF bind+layout n=5 full_us={Median(all.Select(x => x.Us))} paged_us={Median(page.Select(x => x.Us))} " +
                $"full_alloc_B={Median(all.Select(x => x.Bytes))} paged_alloc_B={Median(page.Select(x => x.Bytes))}");
            Require(center.UnreadCount == 161 && reader.RemovalAttempts == 0 && reader.Requests == 0,
                "layout trials preserve unread state and never request access or remove");

            query.Focus();
            KeyFrom(query, Key.PageDown);
            Require(center.PageLabel == "2 / 5", "PageDown from query");
            KeyFrom(query, Key.Down);
            Require(FocusManager.GetFocusedElement(hub) is Button { Tag: ToastKey focused } &&
                focused == batch[32].Key && center.InList && center.UnreadCount == 161 && reader.RemovalAttempts == 0,
                "Down only focuses the first result on this page without opening it");
            query.Focus();
            KeyFrom(query, Key.PageUp);
            Require(center.PageLabel == "1 / 5", "PageUp from query");
            Console.WriteLine("PASS WPF toast keyboard paging, focused result, no implicit read, settings return");
            var stale = Find<Button>(results, b => b.Tag is ToastKey)!;
            Click(next);
            Click(stale);
            Require(center.PageLabel == "2 / 5" && center.InList && center.UnreadCount == 161 &&
                reader.RemovalAttempts == 0 && scroll.ScrollableWidth < 1, "off-page controls cannot mark or remove");
            for (int i = 0; i < 3; i++) Click(next);
            Require(!next.IsEnabled && center.PageLabel == "5 / 5", "last page reached");
            reader.Items = [.. batch.Take(35), tail];
            center.TickAsync().GetAwaiter().GetResult();
            Pump();
            Require(center.PageLabel == "2 / 2" && Rendered(results) == 3, "shrinking results clamp to last remaining page");
            Click(prev);
            hub.Width = 280;
            Search("INBOX 035");
            Require(!next.IsVisible && Rendered(results) == 1 && center.ListedRows.Single().Messages.Single().Key == batch[34].Key &&
                scroll.ScrollableWidth < 1, "narrow multi-term match beyond the first page");
            Search("");
            var mark = Find<Button>(results, b => b.IsVisible && b.Tag as string == "read")!;
            Click(mark);
            Require(center.UnreadCount == 1 && reader.RemovalAttempts == 0 && reader.Requests == 0,
                "explicit unfiltered source-wide local read retains full scope across pages");
            Click(next);
            ((ComboBox)hub.FindName("ToastScope")).SelectedIndex = 1;
            Pump();
            Require(!next.IsVisible && center.PageLabel == "1 / 1" && Rendered(results) == 1 &&
                center.ListedRows.Single().Messages.Single().Key == tail.Key, "scope change resets page and keeps other source");
            Console.WriteLine($"PASS WPF notification pages: {baseline} to {bounded} message buttons, source jump, filter, stale action, shrink, group read");
        }
        finally
        {
            hub.Close();
            SqliteConnection.ClearAllPools();
            folder.Delete(true);
        }
    }
}
