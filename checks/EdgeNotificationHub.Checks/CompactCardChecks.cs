using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using EdgeNotificationHub;

internal static partial class Program
{
    private static void CheckCompactCards()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hub-density-{Guid.NewGuid():N}.db");
        var store = new LayoutStore(path);
        var doc = store.Read();
        var clock = new TestClock();
        const string longName = "这是一个用于测试窄栏的超长通知来源";
        var reader = new TestReader { Items = [
            new("mail", longName, 1, clock.Now, "项目更新和一段很长的摘要，用于检查截断后角标仍然可见"),
            new("mail", longName, 2, clock.Now, "第二条"),
            new("chat", "聊天", 3, clock.Now, "新消息"),
            new("mute", "静音", 4, clock.Now, "不应显示")] };
        doc.ResumeNotifications = true;
        doc.Updates.Automatic = false;
        doc.Placement.Edge = DockEdge.Right;
        doc.HorizontalCards["tasks"] = new(180, 119);
        var todoSource = new DelayedTodo { Code = System.Net.HttpStatusCode.ServiceUnavailable };
        using var client = new System.Net.Http.HttpClient(todoSource);
        var board = new BoardViewModel(doc, store, DemoCards.All, reader, clock, createTodo: b =>
            new TodoBoard(b, client, () => (new TodoTarget("p", "example/hub"), "synthetic")));
        board.UpdatePlacement(false);
        var alerts = board.Notifications;
        alerts.ResumeAsync().GetAwaiter().GetResult();
        alerts.SetRule(alerts.Rows.Single(r => r.Name == "静音"), null);
        var work = board.Sections[0];
        var hub = new HubWindow(board) { ShowInTaskbar = false, Left = -30000, Top = -30000, Width = 320, Height = 592 };
        var scroll = (ScrollViewer)hub.FindName("BoardScroll");
        var toggle = (CheckBox)hub.FindName("CompactCardsToggle");
        void Pump()
        {
            hub.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            hub.UpdateLayout();
        }
        ListBoxItem Item(string id) => Find<ListBoxItem>(scroll, i => i.Content is HubCard card && card.Id == id)!;
        double WorkHeight() => work.Cards.Sum(c => Item(c.Id).ActualHeight);
        void Click(Button button)
        {
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
            Pump();
        }
        void SetDensity(bool enabled)
        {
            Click((Button)hub.FindName("SettingsButton"));
            toggle.BringIntoView();
            Pump();
            var settings = (ScrollViewer)hub.FindName("SettingsScroll");
            Require(settings.IsVisible && toggle.IsVisible && toggle.IsTabStop && toggle.IsChecked == !enabled &&
                settings.ExtentWidth <= settings.ViewportWidth + 1 && toggle.ActualWidth <= settings.ViewportWidth, "narrow settings switch");
            ((IToggleProvider)new CheckBoxAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)!).Toggle();
            Pump();
            Require(toggle.IsChecked == enabled && store.Read().CompactCards == enabled, "settings persisted");
            Click(Find<Button>(hub, b => b.IsVisible && b.Content as string == "返回")!);
            Require(scroll.IsVisible && !settings.IsVisible, "return to board");
        }
        string State() => JsonSerializer.Serialize(new { doc.Sections, doc.HorizontalCards, doc.VerticalCards, doc.NotificationRules });
        try
        {
            hub.PreviewGotKeyboardFocus += (_, e) => e.Handled = true;
            hub.ConfigureResizeGrips(doc.Placement.Edge);
            hub.Show();
            Pump();
            double regular = WorkHeight();
            double meters = Item("quota").ActualHeight + Item("system").ActualHeight;
            int reads = reader.Reads;
            string prior = State();
            Require(!JsonSerializer.Deserialize<LayoutDocument>("{}")!.CompactCards && !board.CompactCards &&
                work.Cards.Count == 4 && alerts.UnreadCount == 3, "legacy and new layouts start in regular density");
            SetDensity(true);
            double compact = WorkHeight();
            Require(regular - compact >= 48 && scroll.ScrollableWidth < 1 &&
                Item("quota").ActualHeight + Item("system").ActualHeight == meters, "compact saves space without compressing meters");
            foreach (var card in work.Cards)
            {
                var item = Item(card.Id);
                var title = Find<TextBlock>(item, t => t.Name == "WorkTitle")!;
                var caption = Find<TextBlock>(item, t => t.Name == "Caption")!;
                var position = caption.TranslatePoint(new Point(), item);
                Require(title.Text == card.Title && title.IsVisible && title.ActualWidth > 15 && caption.IsVisible &&
                    caption.Text.Length > 0 && caption.ActualWidth > 60 && DockPanel.GetDock(title) == Dock.Left &&
                    position.X + caption.ActualWidth < item.ActualWidth && position.Y + caption.ActualHeight < item.ActualHeight - 6 &&
                    Find<Thumb>(item, t => t.Tag as string == "Both") is { IsVisible: true }, "single row, summary and resize grip " + card.Title);
            }
            string TaskCaption()
            {
                Pump();
                return Find<TextBlock>(Item("tasks"), t => t.IsVisible && t.Name == "Caption")!.Text;
            }
            Require(TaskCaption() == "Todoist 未同步", "task summary before opt-in");
            board.Todo.Toggle().GetAwaiter().GetResult();
            Require(TaskCaption() == "同步不可用", "a failed initial sync must not report zero open tasks");
            todoSource.Code = System.Net.HttpStatusCode.OK;
            board.Todo.Sync(force: true).GetAwaiter().GetResult();
            Require(TaskCaption() == "1 项未完成", "card displays the fresh count");
            todoSource.Code = System.Net.HttpStatusCode.ServiceUnavailable;
            board.Todo.Sync(force: true).GetAwaiter().GetResult();
            Require(TaskCaption() == "缓存 · 1 项未完成" && WorkHeight() == compact && scroll.ScrollableWidth < 1,
                "an offline compact task card identifies its cached count");
            todoSource.Code = System.Net.HttpStatusCode.OK;
            board.Todo.Sync(force: true).GetAwaiter().GetResult();
            Require(TaskCaption() == "1 项未完成", "a successful refresh clears the stale label even when the count is unchanged");
            board.Todo.Stop();
            Require(TaskCaption() == "Todoist 未同步" && todoSource.Writes == 0, "stopping hides the count without a write");
            Console.WriteLine("PASS #57 320 DIP WPF task summary before opt-in, offline, cached, recovered and stopped");
            var mail = Item(work.Cards.Single(c => c.Title == longName).Id);
            Require(Find<TextBlock>(mail, t => t.Text == "2") is { IsVisible: true, ActualWidth: > 0 } &&
                Find<Grid>(mail, g => g.ToolTip is ToolTip) != null, "long source retains unread count and hover detail");
            Console.WriteLine($"PASS #57 320 DIP work rows {regular:F1} -> {compact:F1} DIP, titles, summaries, unread, grips and meters");
            board.StorageError = "布局未保存，将重试。";
            Pump();
            Require(Find<TextBlock>(hub, t => t.IsVisible && t.Text == board.StorageError) != null, "storage warning remains visible");
            board.StorageError = "";
            Click(Find<Button>(Item("github"), b => b.Name == "GitHubAction")!);
            Require(board.GitHub.Open, "GitHub detail remains available");
            Click(Find<Button>(hub, b => b.IsVisible && b.Content as string == "返回")!);
            var header = Find<Button>(hub, b => b.Name == "SectionHeading" && b.DataContext == work)!;
            Click(header);
            Require(!work.IsExpanded && work.UnreadCount == 3 && store.Read().CompactCards, "fold preserves unread and density");
            SetDensity(false);
            SetDensity(true);
            Require(!work.IsExpanded && !store.Read().Sections[0].IsExpanded, "settings leave folded sections alone");
            Click(header);
            Require(WorkHeight() == compact && State() == prior, "reopening restores compact view without changing layout");
            var fresh = new BoardViewModel(store.Read(), store, DemoCards.All, new TestReader(), clock);
            Require(fresh.CompactCards, "restart restores compact preference");

            doc.Placement.Edge = DockEdge.Top;
            hub.Width = 690;
            hub.Height = 240;
            hub.ConfigureResizeGrips(doc.Placement.Edge);
            board.UpdatePlacement(false);
            Pump();
            Require(board.IsBar && board.Horizontal && Item("github").ActualHeight > 100, "bar keeps its normal row");
            doc.Placement.Edge = DockEdge.Left;
            hub.Width = 320;
            hub.Height = 592;
            hub.ConfigureResizeGrips(doc.Placement.Edge);
            board.UpdatePlacement(false);
            Pump();
            Require(!board.Horizontal && WorkHeight() == compact, "auto mode restores density on the other side");

            void Drag(string id, string axis, double dx, double dy, bool escape = false)
            {
                var item = Item(id);
                var grip = Find<Thumb>(item, t => t.Tag as string == axis)!;
                double startHeight = item.ActualHeight;
                // The available width can change when the preview toggles a scrollbar.
                bool Restored() => item.ActualHeight == startHeight && Math.Abs(item.ActualWidth - item.MaxWidth) < 1 &&
                    item.ReadLocalValue(FrameworkElement.WidthProperty) == DependencyProperty.UnsetValue;
                var saved = escape ? JsonSerializer.Serialize(store.Read().VerticalCards) : null;
                grip.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
                grip.RaiseEvent(new DragDeltaEventArgs(dx, dy) { RoutedEvent = Thumb.DragDeltaEvent });
                Pump();
                bool restored = false;
                if (escape)
                {
                    Require(item.ActualHeight != startHeight, "card resize preview must be visible before Escape");
                    var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(item)!, Environment.TickCount, Key.Escape)
                        { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    item.RaiseEvent(key);
                    Pump();
                    restored = key.Handled && Restored();
                    // Deliver stale events after cancellation, including a non-canceled completion.
                    grip.RaiseEvent(new DragDeltaEventArgs(dx, dy) { RoutedEvent = Thumb.DragDeltaEvent });
                }
                grip.RaiseEvent(new DragCompletedEventArgs(dx, dy, false) { RoutedEvent = Thumb.DragCompletedEvent });
                Pump();
                if (escape)
                    Require(restored && Restored() && hub.Width == 320 && saved == JsonSerializer.Serialize(doc.VerticalCards) &&
                        saved == JsonSerializer.Serialize(store.Read().VerticalCards) && !hub.CardDetails,
                        $"Escape must restore {axis} immediately and reject late events");
            }
            {
                var item = Item("tasks");
                var grip = Find<Thumb>(item, t => t.Tag as string == "Height")!;
                void Delta() => grip.RaiseEvent(new DragDeltaEventArgs(0, 58) { RoutedEvent = Thumb.DragDeltaEvent });
                grip.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
                Delta();
                Pump();
                Require(WorkHeight() > compact, "visible resize before locking");
                board.CardsLocked = true;
                Pump();
                bool reverted = WorkHeight() == compact;
                board.CardsLocked = false;
                Pump();
                Delta();
                grip.RaiseEvent(new DragCompletedEventArgs(0, 58, false) { RoutedEvent = Thumb.DragCompletedEvent });
                Pump();
                Require(reverted && WorkHeight() == compact && !doc.VerticalCards.ContainsKey("tasks") &&
                    !store.Read().VerticalCards.ContainsKey("tasks"), "lock must cancel an active resize even after unlock");
                Console.WriteLine("PASS #59 lock cancels live resize and rejects stale events after unlock");
            }
            Drag("tasks", "Both", -54, 47, escape: true);
            Drag("tasks", "Height", 0, -8);
            Require(WorkHeight() == compact && !doc.VerticalCards.ContainsKey("tasks"), "upward drag must not enlarge a compact card");
            Drag("tasks", "Height", 0, 58);
            Require(Math.Abs(Item("tasks").ActualHeight - 102) < 1, "downward drag gives manual height priority");
            Drag("tasks", "Height", 0, 36, escape: true);
            Console.WriteLine("PASS #29 Escape cancels compact corner and manual height previews, ignoring late drag events");
            Drag("github", "Both", 184 - Item("github").ActualWidth, 1);
            Require(doc.VerticalCards["github"].Height == 0, "narrow fallback does not save an unintended height");
            board.LayoutIndex = (int)LayoutMode.Horizontal;
            Pump();
            Require(Math.Abs(Item("tasks").ActualHeight - 119) < 1 && Item("github").ActualHeight > 100, "horizontal unchanged");
            board.LayoutIndex = (int)LayoutMode.Vertical;
            Pump();
            Require(Math.Abs(Item("tasks").ActualHeight - 102) < 1 && Item("github").ActualHeight >= 58 &&
                DockPanel.GetDock(Find<TextBlock>(Item("github"), t => t.Name == "WorkTitle")!) == Dock.Top, "manual height and narrow fallback");
            hub.ResetCard(Item("tasks"), work.Cards.Single(c => c.Id == "tasks"));
            hub.ResetCard(Item("github"), work.Cards.Single(c => c.Id == "github"));
            Pump();
            Require(WorkHeight() == compact, "reset to automatic compact height");
            SetDensity(false);
            Require(WorkHeight() == regular && State() == prior && alerts.UnreadCount == 3 && reader.Reads == reads &&
                reader.Requests == 0 && reader.Removes == 0 && !hub.IsActive, "restored density, unchanged orders, mutes and messages");
            // An unrelated notification can arrive between DragDelta and DragCompleted.
            var original = work.Cards.Single(c => c.Title == longName);
            var resizing = Item(original.Id);
            var handle = Find<Thumb>(resizing, t => t.Tag as string == "Height")!;
            double initial = resizing.ActualHeight;
            handle.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            handle.RaiseEvent(new DragDeltaEventArgs(0, 38) { RoutedEvent = Thumb.DragDeltaEvent });
            Pump();
            double preview = resizing.ActualHeight;
            double dpi = System.Windows.Media.VisualTreeHelper.GetDpi(resizing).DpiScaleY;
            Require(resizing.Height == initial + 38 && preview == Math.Round((initial + 38) * dpi) / dpi,
                $"mail preview before unrelated refresh ({initial} -> {resizing.Height} rendered as {preview} at {dpi})");
            reader.Items = [.. reader.Items, new("chat", "聊天", 5, clock.Now.AddSeconds(1), "刷新聊天")];
            alerts.TickAsync().GetAwaiter().GetResult();
            Pump();
            Require(work.Cards.Single(c => c.Title == "聊天").UnreadCount == 2 && alerts.UnreadCount == 4,
                "unrelated notification is visible without delaying refresh");
            handle.RaiseEvent(new DragCompletedEventArgs(0, 38, false) { RoutedEvent = Thumb.DragCompletedEvent });
            Pump();
            Require(ReferenceEquals(Item(original.Id).Content, original) &&
                store.Read().VerticalCards.GetValueOrDefault(original.Id).Height == preview,
                "unrelated toast refresh must not discard an active resize");
            reader.Items[1] = new("mail", longName, 2, clock.Now, "第二条已更新");
            alerts.TickAsync().GetAwaiter().GetResult();
            Pump();
            Require(work.Cards.Single(c => c.Id == original.Id).Lines.Any(l => l.Value.Contains("第二条已更新")) &&
                Item(original.Id).ActualHeight == preview && reader.RemovalAttempts == 0,
                "detail-only changes refresh the card while preserving the resized height");

            // A new app inserts a slot before GitHub. A subsequent snapshot removes it.
            var github = Item("github");
            var githubGrip = Find<Thumb>(github, t => t.Tag as string == "Height")!;
            double githubStart = github.ActualHeight;
            githubGrip.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            githubGrip.RaiseEvent(new DragDeltaEventArgs(0, 40) { RoutedEvent = Thumb.DragDeltaEvent });
            Pump();
            double githubPreview = github.ActualHeight;
            var beforeInsert = reader.Items;
            reader.Items = [.. beforeInsert, new("news", "新闻", 6, clock.Now.AddSeconds(2), "新来源")];
            alerts.TickAsync().GetAwaiter().GetResult();
            Pump();
            Require(alerts.UnreadCount == 5 && githubPreview > githubStart &&
                ReferenceEquals(Item("github"), github) && github.ActualHeight == githubPreview,
                "inserting a source ahead of the resized card keeps the gesture");
            reader.Items = beforeInsert;
            alerts.TickAsync().GetAwaiter().GetResult();
            Pump();
            Require(alerts.UnreadCount == 4 && ReferenceEquals(Item("github"), github) && github.ActualHeight == githubPreview,
                "removing a source ahead of the resized card keeps the gesture");
            githubGrip.RaiseEvent(new DragCompletedEventArgs(0, 40, false) { RoutedEvent = Thumb.DragCompletedEvent });
            Pump();
            Require(store.Read().VerticalCards.GetValueOrDefault("github").Height == githubPreview,
                "the original grip commits the preview after source insertion and removal");
            Console.WriteLine("PASS #29 resize across unrelated notification changes, source insertion, removal and changed detail lines");
            Console.WriteLine("PASS #57 settings, SQLite reload, details, folding, manual size, narrow fallback and no notification actions");
        }
        finally { hub.Close(); File.Delete(path); }
    }
}
