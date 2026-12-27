using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using EdgeNotificationHub;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    private static void CheckUsageEntry()
    {
        var folder = Directory.CreateTempSubdirectory("HubUsage-");
        var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
        var doc = store.Read();
        doc.Updates.Automatic = false;
        var clock = new TestClock();
        var due = clock.Now.AddSeconds(10);
        var first = new UsageSnapshot([new("5 小时", 83, due)], new("1 天", 46, due), false);
        var fake = new FakeUsage { Result = () => Task.FromResult(first) };
        var board = new BoardViewModel(doc, store, DemoCards.All, new TestReader(), clock, usageSource: fake);
        var vm = board.Usage;
        var hub = new HubWindow(board, _ => Task.FromResult(new LoginState(false, false, "fixture")))
            { Width = 280, Height = 350, Left = -30000, Top = -30000, ShowInTaskbar = false };
        var refresh = (Button)hub.FindName("RefreshUsageButton");
        var periods = (ItemsControl)hub.FindName("UsagePeriods");
        var dot = (TextBlock)hub.FindName("DotRemaining");
        void Pump()
        {
            hub.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            hub.UpdateLayout();
        }
        void Click(Button target)
        {
            var dispatch = hub.Dispatcher.InvokeAsync(() => target.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            Pump();
            dispatch.Task.GetAwaiter().GetResult();
        }
        void WaitForRefresh()
        {
            var timer = Stopwatch.StartNew();
            while (!vm.CanRefresh && timer.Elapsed < TimeSpan.FromSeconds(6))
            {
                Thread.Sleep(10);
                Pump();
            }
            Pump();
            Require(vm.CanRefresh && refresh.IsEnabled, "quota read completed");
        }
        try
        {
            hub.Show();
            Pump();
            Click((Button)hub.FindName("SettingsButton"));
            Click((Button)hub.FindName("UsageEntry"));
            Require(vm.Open && refresh.IsVisible && fake.Calls == 0, "isolated settings to usage entry");
            Click(refresh);
            WaitForRefresh();
            Require(periods.Items.Count == 1 && vm.ShowMeters && vm.Hint.Contains("83%") && dot.Text.Contains("46%"),
                "independent synthetic daily and Codex values");
            var pending = new TaskCompletionSource<UsageSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            fake.Result = () => pending.Task;
            Click(refresh);
            Require(!refresh.IsEnabled && !vm.ShowMeters && periods.Items.Count == 0 && !vm.Hint.Contains('%') &&
                !vm.Summary.Contains('%') && dot.Text == "暂不可用" && vm.DotReset == "" && vm.Updated.StartsWith("上次成功"),
                "pending account refresh removes old percentages on every surface");
            clock.Now = due;
            pending.SetResult(first);
            WaitForRefresh();
            Require(periods.Items.Count == 0 && dot.Text == "暂不可用" && vm.Summary == "暂不可用",
                "a response arriving exactly at reset cannot revive either window");
            fake.Result = () => Task.FromResult(new UsageSnapshot([new("7 天", 71, due.AddDays(1))], null, true));
            Click(refresh);
            WaitForRefresh();
            Require(vm.Restricted && !vm.ShowMeters && !vm.Hint.Contains("71%") && periods.Items.Count == 0 &&
                vm.Summary.Contains("受限"), "restriction masks Codex detail and hint too");
            fake.Result = () => Task.FromResult(new UsageSnapshot([new("7 天", 54, due.AddDays(1))], null, false));
            Click(refresh);
            WaitForRefresh();
            Require(vm.Summary.Contains("54%") && periods.Items.Count == 1 && dot.Text == "暂不可用",
                "new account snapshot cannot inherit Dot");
            fake.Result = () => throw new IOException("PRIVATE");
            Click(refresh);
            WaitForRefresh();
            Require(periods.Items.Count == 0 && !vm.Hint.Contains('%') && !vm.Status.Contains("PRIVATE") &&
                vm.Updated.StartsWith("上次成功") && fake.Calls == 5, "offline retry clears values and keeps only timestamp");
            Console.WriteLine("PASS #14 WPF quota pending refresh, exact reset, restricted detail, snapshot replacement and offline timestamp");
        }
        finally
        {
            hub.Close();
            SqliteConnection.ClearAllPools();
            folder.Delete(true);
        }
    }
}
