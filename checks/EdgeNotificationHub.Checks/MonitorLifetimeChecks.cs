using EdgeNotificationHub;
using Microsoft.Data.Sqlite;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

internal static partial class Program
{
    private sealed class DelayedSampler : ISystemSampler
    {
        internal readonly TaskCompletionSource<SystemSample> Result = new();
        internal bool Details, Disposed, DisposedDuringRead;
        internal int Calls;
        public Task<SystemSample> ReadAsync(bool includeProcesses)
        {
            Calls++;
            Details = includeProcesses;
            return Result.Task;
        }
        public void Dispose()
        {
            DisposedDuringRead |= !Result.Task.IsCompleted || Disposed;
            Disposed = true;
        }
    }

    private static void CheckMonitorLifetime()
    {
        var folder = Directory.CreateTempSubdirectory("HubSampling-");
        var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
        var board = new BoardViewModel(store.Read(), store, DemoCards.All);
        board.Monitor.Open = true;
        var hub = new HubWindow(board, _ => Task.FromResult(new LoginState(false, false, "Test")))
            { Left = -30000, Top = -30000, ShowInTaskbar = false, Width = 320, Height = 400 };
        var reads = new List<DelayedSampler>();
        hub.StartMonitoring(() =>
        {
            var sampler = new DelayedSampler();
            reads.Add(sampler);
            return sampler;
        });
        void Run(Action action)
        {
            hub.Dispatcher.Invoke(action, DispatcherPriority.Normal);
            hub.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }
        void Click(string label) => Run(() =>
            Find<Button>(hub, b => b.IsVisible && Equals(b.Content, label))!
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
        SystemSample Snapshot(int pid) => new(20, 30, null, "test", 1,
            [new(pid, "test", 20, 1024, null)], false, DateTime.Now);
        bool closed = false;
        try
        {
            Run(hub.Show);
            var first = reads.Single();
            Require(first.Details, "process page requests details");
            for (int i = 0; i < 3; i++) { Run(hub.Hide); Run(hub.Show); }
            Require(reads.Count == 1 && first.Calls == 1 && !first.Disposed, "no overlap while hidden or reopening");
            Run(() => first.Result.SetResult(Snapshot(101)));
            Require(first.Disposed && reads.Count == 2 && board.Monitor.Rows.Length == 0,
                "discard pre-hide result and coalesce three resumes");
            var second = reads.Last();
            Click("暂停");
            Click("继续");
            Run(() => second.Result.SetResult(Snapshot(202)));
            Require(second.Disposed && reads.Count == 3 && board.Monitor.Rows.Length == 0,
                "resume cannot revive a sample taken before pause");
            var third = reads.Last();
            Run(() => ((Button)hub.FindName("SettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            Require(board.SettingsOpen && !board.Monitor.Open, "settings replace the process view");
            string before = board.Monitor.Hint;
            Run(() => third.Result.SetException(new IOException("old sample")));
            Require(third.Disposed && reads.Count == 3 && board.Monitor.Hint == before,
                "late failure cannot replace the summary or start a settings sample");
            Click("返回");
            var fresh = reads.Last();
            Require(reads.Count == 4 && fresh.Details, "Back requests a fresh process list");
            Run(() => fresh.Result.SetResult(Snapshot(404)));
            Require(board.Monitor.Rows.Single().Pid == 404, "current result applied");
            Run(hub.Hide);
            Require(fresh.Disposed, "idle counters released on hide");
            board.Monitor.Open = false;
            board.SetBuiltInVisible("system", false);
            Run(hub.Show);
            Require(reads.Count == 4, "hidden meter does not sample");
            Run(hub.Hide);
            board.SetBuiltInVisible("system", true);
            var section = board.Sections.Single(s => s.Cards.Any(c => c.Id == "system"));
            section.SetExpanded(false);
            Run(hub.Show);
            Require(reads.Count == 4, "collapsed meter does not sample");
            Run(hub.Hide);
            section.SetExpanded(true);
            Run(hub.Show);
            var final = reads.Last();
            Require(reads.Count == 5 && !final.Details, "visible board needs only the summary");
            before = board.Monitor.Hint;
            Run(hub.Close);
            closed = true;
            Require(!final.Disposed, "close does not dispose counters under a reader");
            Run(() => final.Result.SetResult(Snapshot(505)));
            Require(reads.Count == 5 && board.Monitor.Hint == before &&
                reads.All(s => s.Disposed && !s.DisposedDuringRead),
                "close drains the reader exactly once without a late write or restart");
            Console.WriteLine("PASS WPF sampler lifetime: hide/show, pause, stale failure, settings, collapsed meter and close");
        }
        finally
        {
            if (!closed) hub.Close();
            SqliteConnection.ClearAllPools();
            folder.Delete(true);
        }
    }
}
