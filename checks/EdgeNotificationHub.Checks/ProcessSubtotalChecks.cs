using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using EdgeNotificationHub;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    private static void CheckProcessSubtotal()
    {
        var folder = Directory.CreateTempSubdirectory("Processes-");
        var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
        var doc = store.Read();
        doc.Updates.Automatic = false;
        var board = new BoardViewModel(doc, store, DemoCards.All, new TestReader());
        var monitor = board.Monitor;
        var sample = new SystemSample(61, 45, 82, "fixture", 3,
            [new(12, "Editor", 2.5, 1048576, 90), new(123, "EDITOR", 7.5, 2097152, 95),
             new(4, "Other", null, null, null)], false, DateTime.Now);
        var hub = new HubWindow(board) { Left = -30000, Top = -30000, Width = 280, Height = 380, ShowInTaskbar = false };
        var search = (TextBox)hub.FindName("ProcessSearch");
        var total = (TextBlock)hub.FindName("ProcessSubtotal");
        void Pump()
        {
            hub.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            hub.UpdateLayout();
        }
        void Query(string query) { search.Text = query; Pump(); }
        try
        {
            hub.Show();
            Pump();
            var item = Find<ListBoxItem>(hub, i => i.Content is HubCard { Kind: CardKind.System })!;
            hub.OpenCard((HubCard)item.Content, item);
            monitor.Apply(sample);
            Pump();
            Require(search.IsVisible && monitor.Rows.Length == 3 && total.Text == "", "default process entry");
            Query("ediTOR");
            string expected = $"2 项 · CPU {10d:0.0}% · 工作集 {3d:0.0} M";
            Require(total.IsVisible && total.Text == expected && total.ActualWidth <= 280 &&
                monitor.CpuLoad == 61 && monitor.MemoryLoad == 45 && monitor.GpuLoad == 82,
                "narrow filtered totals and untouched machine meters");
            monitor.SortByCommand.Execute("ram");
            Require(monitor.Rows[0].Pid == 123 && monitor.Subtotal == expected, "sort independent");
            Query("12");
            Require(monitor.Rows.Length == 2, "legacy substring PID");
            Query(" PID: 12 ");
            Require(monitor.Rows.Single().Pid == 12, "exact PID excludes 123");
            var list = (ListBox)hub.FindName("ProcessList");
            foreach (int width in new[] { 280, 680, 320 })
            {
                hub.Width = width;
                Pump();
                Require(list.Items.Count == 1 && total.IsVisible && total.Text.Contains("1 项") &&
                    total.Text.Contains($"{2.5:0.0}%") && search.Text == " PID: 12 ", "filter and subtotal survive reflow");
                if (width < 365)
                    Require(Find<TextBlock>(list, t => t.Name == "RowPid")?.Text == "PID 12" &&
                        Find<TextBlock>(list, t => t.Name == "RowCpu")?.Text == $"CPU {2.5:0.0}%",
                        "narrow row matches exact subtotal");
                else Require(Find<Grid>(list, t => t.Name == "ProcessColumns") is not null, "filtered wide table");
            }
            Console.WriteLine("PASS integration #108+#114 exact PID, subtotal and responsive row transitions");
            Query("pid:");
            Require(total.Text == "" && monitor.Empty.Contains("请输入"), "incomplete exact query");
            Query("other");
            Require(total.Text.Contains("CPU —") && total.Text.Contains("工作集 —"), "unknown is not zero");
            Query("editor");
            monitor.Paused = true;
            var incomplete = sample with { Processes = [new(12, "Editor", null, 0, null),
                new(123, "EDITOR", 0, null, 80)] };
            monitor.Apply(incomplete);
            Require(monitor.Subtotal == expected, "pause keeps filtered snapshot");
            monitor.Paused = false;
            monitor.Apply(incomplete);
            Pump();
            Require(total.Text.Contains($"{0d:0.0}%(部分)") && total.Text.Contains($"{0d:0.0} M(部分)"),
                "incomplete totals label each available subset");
            monitor.Apply(sample with { Processes = null });
            Query("missing");
            monitor.SortByCommand.Execute("cpu");
            Require(monitor.Subtotal == "" && monitor.Empty.Contains("无法读取"), "read failure survives query or sort");
            monitor.Apply(sample);
            Require(monitor.Subtotal == "" && monitor.Empty.Contains("没有匹配"), "no matches after recovery");
            Query("");
            Require(monitor.Status == "3 个进程" && total.Text == "", "clear restores normal status");
            Query("Editor");
            monitor.Open = false;
            Pump();
            Require(monitor.Subtotal == "" && search.Text == "" && !search.CanUndo, "exit clears search and undo");
            monitor.Open = true;
            monitor.Paused = true;
            Pump();
            Require(monitor.Status == "正在采样" && monitor.Rows.Length == 0 && total.Text == "",
                "reopening paused before the next sample does not leak the old match count");
            Query("pid:123");
            monitor.SortByCommand.Execute("cpu");
            Require(monitor.Empty.Contains("正在读取") && monitor.Status == "正在采样",
                "waiting for the first snapshot is not an empty result");
            monitor.Paused = false;
            monitor.Apply(sample);
            Pump();
            Require(monitor.Rows.Single().Pid == 123 && total.Text.Contains("1 项"),
                "the new search applies to the first snapshot after resume");
            Console.WriteLine("PASS #107 WPF process subtotals, PID, partial counters, pause, recovery and cleanup");
        }
        finally
        {
            hub.Close();
            SqliteConnection.ClearAllPools();
            folder.Delete(true);
        }
    }
}
