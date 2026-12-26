using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using EdgeNotificationHub;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    private static void CheckTodoEntry()
    {
        var folder = Directory.CreateTempSubdirectory("HubTodoAdd-");
        string path = Path.Combine(folder.FullName, "layout.db");
        var store = new LayoutStore(path);
        var handler = new DelayedTodo { LoseReply = true };
        using var client = new System.Net.Http.HttpClient(handler);
        Action? onConfig = null;
        var board = new BoardViewModel(store.Read(), store, DemoCards.All, createTodo: b =>
            new TodoBoard(b, client, () =>
            {
                onConfig?.Invoke();
                return (new TodoTarget("p", "example/hub"), "synthetic");
            }));
        var todo = board.Todo;
        var hub = new HubWindow(board) { ShowInTaskbar = false, Left = -30000, Top = -30000, Width = 360, Height = 420 };
        try
        {
            // Show only the real card UI. Do not start the user's profile, services or hotkeys.
            hub.Show();
            hub.UpdateLayout();
            var task = Find<ListBoxItem>(hub, item => item.Content is HubCard { Id: "tasks" });
            Require(task is { IsVisible: true }, "project task card is available");
            hub.OpenCard((HubCard)task!.Content, task);
            hub.UpdateLayout();
            void Click(string label)
            {
                var button = Find<Button>(hub, b => b.IsVisible && b.DataContext == todo && b.Content as string == label);
                Require(button is { IsEnabled: true }, $"available Todoist button: {label}");
                button!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                hub.UpdateLayout();
            }
            Click("开始同步");
            var title = Find<TextBox>(hub, t => t.IsVisible && AutomationProperties.GetName(t) == "任务标题")!;
            title.SetCurrentValue(TextBox.TextProperty, "offline test task");
            Require(todo.Title == title.Text && todo.Title.Length != 0, "title input updates Todoist draft");

            using var other = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            other.Open();
            // Let the preflight snapshot commit. Take the lock only when the target is
            // rechecked, just before the new UUID and temporary ID need their own save.
            int checks = 0;
            SqliteTransaction? lateLock = null;
            onConfig = () => { if (++checks == 2) lateLock = other.BeginTransaction(); };
            try
            {
                Click("新增");
                Require(lateLock != null && handler.Writes == 0, "a failed ID save must prevent a new Todoist command");
                Require(board.StorageError.Length > 0 && todo.Ready && todo.Title == "offline test task" &&
                    board.Document.Todo.PendingAdds.Count == 0 &&
                    Find<TextBlock>(hub, t => t.IsVisible && t.DataContext == todo && t.Text.Contains("本次未发送")) != null,
                    "visible unsent status, retained draft and no unsent retry record");
            }
            finally { lateLock?.Dispose(); onConfig = null; }
            board.RetryPendingSave();
            Click("刷新");
            Require(handler.Writes == 0 && store.Read().Todo.PendingAdds.Count == 0 && board.StorageError.Length == 0,
                "storage recovery and refresh never submit a draft");

            PendingTodoAdd? onDiskAtSend = null;
            handler.AddReceived = () => onDiskAtSend = store.Read().Todo.PendingAdds.Values.SingleOrDefault();
            Click("新增");
            handler.AddReceived = null;
            Require(handler.Writes == 1 && onDiskAtSend != null &&
                (onDiskAtSend.Uuid, onDiskAtSend.TempId) == handler.LastAdd && todo.Status.Contains("不确定"),
                "manual submission uses both IDs already committed to SQLite before the lost reply");
            using (var locked = other.BeginTransaction())
            {
                Click("新增");
                Require(handler.Writes == 1 && todo.Status.Contains("本次未发送") &&
                    board.Document.Todo.PendingAdds.Values.Single() == onDiskAtSend,
                    "another lock must not send or discard a previous uncertain command");
            }
            board.RetryPendingSave();
            Require(store.Read().Todo.PendingAdds.Values.Single() == onDiskAtSend, "retry identity survives recovery");
            handler.LoseReply = false;
            Click("新增");
            Require(handler.Writes == 2 && (onDiskAtSend!.Uuid, onDiskAtSend.TempId) == handler.LastAdd &&
                store.Read().Todo.PendingAdds.Count == 0 && todo.Title.Length == 0, "acknowledged manual retry clears metadata");
            Console.WriteLine("PASS #10 WPF Todoist add, SQLite contention, manual retry and lost acknowledgement");

            CheckTodoCompletion(hub, todo, handler, store, Click);
        }
        finally { hub.Close(); folder.Delete(recursive: true); }
    }

    private static void CheckTodoCompletion(HubWindow hub, TodoBoard todo, DelayedTodo handler, LayoutStore store, Action<string> click)
    {
        const string id = "repeat";
        int before = handler.Writes;
        string title = "daily", issue = "8";
        // Each accepted close advances the same task, even if the reply is lost.
        handler.ReadItems = () => [new { id, project_id = "p", content = title,
            description = "https://github.com/example/hub/issues/" + issue,
            due = new { date = $"2026-12-{26 + handler.Writes - before}", is_recurring = true } }];
        void Complete()
        {
            var button = Find<Button>(hub, b => b.IsVisible && b.Content is "完成" && b.DataContext is TodoRow row && row.Id == id);
            Require(button is { IsEnabled: true }, "the recurring task has an enabled completion button");
            button!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            hub.UpdateLayout();
        }

        click("刷新");
        handler.LoseReply = true;
        Complete();
        Require(handler.Writes == before + 1 && handler.LastCommand == "item_close" && handler.Sent.GetProperty("id").GetString() == id &&
            todo.Status.Contains("不确定") && store.Read().Todo.Rows[id].Due == "2026-12-26", "lost close leaves the previous date visible");
        handler.LoseReply = false;
        Complete();
        Require(handler.Writes == before + 1, $"stale click must not close the next occurrence (sent {handler.Writes - before} closes)");
        Require(todo.Ready && store.Read().Todo.Rows[id].Due == "2026-12-27" &&
            Find<TextBlock>(hub, b => b.IsVisible && b.DataContext == todo && b.Text.Contains("未发送")) != null,
            "new date is cached and the card explains why no command was sent");

        title = "renamed elsewhere";
        Complete();
        Require(handler.Writes == before + 1 && store.Read().Todo.Rows[id].Name == title, "a rename also needs review");
        issue = "9";
        Complete();
        Require(handler.Writes == before + 1 && store.Read().Todo.Rows[id].Issue == "example/hub#9", "a changed Issue also needs review");
        Complete();
        Require(handler.Writes == before + 2 && store.Read().Todo.Rows[id].Due == "2026-12-28", "a fresh click can close an unchanged row once");
        handler.ReadItems = () => [new { id, is_deleted = true }];
        Complete();
        Require(handler.Writes == before + 2 && todo.Rows.All(row => row.Id != id) && !store.Read().Todo.Rows.ContainsKey(id),
            "a remote deletion removes the row without closing it");
        Console.WriteLine("PASS #10 WPF Todoist completion after lost reply, changed date, rename, Issue change and deletion");
    }
}
