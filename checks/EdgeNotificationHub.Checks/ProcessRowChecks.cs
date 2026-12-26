using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using EdgeNotificationHub;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    private static void CheckProcessRows()
    {
        var folder = Directory.CreateTempSubdirectory("HubRows-");
        var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
        var doc = store.Read();
        doc.Updates.Automatic = false;
        var board = new BoardViewModel(doc, store, DemoCards.All, new TestReader());
        var hub = new HubWindow(board) { Left = -30000, Top = -30000, Width = 280, Height = 410, ShowInTaskbar = false };
        var first = new ProcessRow(1234567890, "Project.Editor.Renderer.Process-01", 100, 1024L * 1073741824L, 100);
        var other = new ProcessRow(12, "Project.Editor.Renderer.Process-02", null, null, null);
        var list = (ListBox)hub.FindName("ProcessList");
        void Pump()
        {
            hub.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            hub.UpdateLayout();
        }
        void Fits(string name, string text)
        {
            var block = Find<TextBlock>(list, t => t.Name == name && t.DataContext == first)!;
            var measure = new TextBlock { Text = text, FontFamily = block.FontFamily, FontSize = block.FontSize,
                FontWeight = block.FontWeight, FontStyle = block.FontStyle };
            measure.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Require(block.IsVisible && block.Text == text && block.ActualWidth + 1 >= measure.DesiredSize.Width,
                $"{name} shows {text} in {block.ActualWidth} DIP (needs {measure.DesiredSize.Width})");
        }
        try
        {
            hub.Show();
            Pump();
            var tile = Find<ListBoxItem>(hub, i => i.Content is HubCard { Kind: CardKind.System })!;
            hub.OpenCard((HubCard)tile.Content, tile);
            board.Monitor.Apply(new SystemSample(100, 55, 100, "fixture", 2, [first, other], false, DateTime.Now));
            board.Monitor.Paused = true;
            Pump();
            list.SelectedItem = first;
            foreach (int width in new[] { 280, 680, 320 })
            {
                hub.Width = width;
                Pump();
                Require(list.IsVisible && list.SelectedItem == first && VirtualizingPanel.GetIsVirtualizing(list) &&
                    board.Monitor.Paused, "layout change preserves selection, virtualization and pause");
                if (width == 680)
                {
                    Require(Find<Grid>(list, g => g.Name == "ProcessColumns") is not null &&
                        Find<StackPanel>(list, s => s.Name == "ProcessLines") is null, "wide table restored");
                    continue;
                }
                Fits("RowPid", first.ProcessId);
                Fits("RowCpu", "CPU " + first.CpuText);
                Fits("RowRam", "内存 " + first.MemoryText);
                Fits("RowGpu", "GPU " + first.GpuText);
                var title = Find<TextBlock>(list, t => t.Name == "RowName" && t.DataContext == first)!;
                Require(title.ActualWidth > 100 && title.ToolTip as string == first.Name &&
                    Find<TextBlock>(list, t => t.Name == "RowGpu" && t.DataContext == other)!.Text == "GPU —",
                    "more room for name, full tooltip and unknown counters");
            }
            board.Monitor.SortByCommand.Execute("name");
            Pump();
            Require(list.Items.Count == 2 && board.Monitor.Rows[0] == first, "narrow list remains sortable");
            Console.WriteLine("PASS #113 WPF narrow process names, measured PID and metric widths, wide switch and selection");
        }
        finally
        {
            hub.Close();
            SqliteConnection.ClearAllPools();
            folder.Delete(true);
        }
    }
}
