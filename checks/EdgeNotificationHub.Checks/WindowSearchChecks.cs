using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using EdgeNotificationHub;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    private static void CheckWindowSearch()
    {
        var folder = Directory.CreateTempSubdirectory("WindowSearch-");
        var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
        var doc = store.Read();
        doc.Updates.Automatic = false;
        var board = new BoardViewModel(doc, store, DemoCards.All, new TestReader());
        var taskbar = board.Taskbar;
        DeskWindow[] snapshot =
        [
            new(0, 1, "edit", "Editor", "Alpha · design", false, true),
            new(0, 2, "EDIT", "Editor", "Beta · design", true, false),
            new(0, 3, "web", "Browser", "Alpha · tabs " + new string('x', 150), false, false)
        ];
        int reads = 0;
        List<uint> activated = [];
        taskbar.ReadWindows = () => { reads++; return snapshot; };
        taskbar.ActivateWindow = w => { activated.Add(w.Pid); return false; };
        var hub = new HubWindow(board) { Left = -30000, Top = -30000, Width = 280, Height = 380, ShowInTaskbar = false };
        var query = (TextBox)hub.FindName("WindowSearch");
        var matches = (ItemsControl)hub.FindName("WindowMatches");
        var apps = (ItemsControl)hub.FindName("TaskbarApps");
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
        void Press(Key key)
        {
            query.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(query)!,
                Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Pump();
        }
        try
        {
            hub.Show();
            Pump();
            Click((Button)hub.FindName("WindowListEntry"));
            // Show() creates the WPF surface without Start() and its system timers.
            // Deliver the first snapshot through the same refresh entry as the timer.
            taskbar.Refresh();
            Pump();
            Require(taskbar.Open && apps.IsVisible && apps.Items.Count == 2, "actual grouped taskbar entry");
            var group = Find<Button>(apps, b => b.DataContext is DeskApp { Key: "edit" })!;
            Click(group);
            Require(FocusManager.GetFocusedElement(hub) is Button { DataContext: DeskWindow { Pid: 2, Active: true } } &&
                activated.Count == 0, "group entry focuses the active row without switching");
            Press(Key.Escape);
            Require(taskbar.Selected is null && ReferenceEquals(FocusManager.GetFocusedElement(hub), group),
                "escape restores the originating application");
            Click(group);
            Click(Find<Button>(hub, b => b.Content is "‹ 所有应用")!);
            Require(ReferenceEquals(FocusManager.GetFocusedElement(hub), group), "back button restores the same tile");
            Click(group);
            int before = reads;
            query.Text = "aLPha";
            Require(reads == before, "typing only projects the cached snapshot");
            Pump();
            Require(matches.IsVisible && !apps.IsVisible && matches.Items.Count == 2 && taskbar.Selected is null,
                "search across apps even from selected group");
            foreach (int width in new[] { 280, 820 })
            {
                hub.Width = width;
                Pump();
                Require(query.ActualWidth > 85 && ((ScrollViewer)hub.FindName("WindowScroll")).ScrollableWidth < 1,
                    "long titles fit within the panel");
            }
            Press(Key.Enter);
            Require(activated.Count == 0, "ambiguous query does not switch");
            query.Text = "EDITOR  alpha";
            Pump();
            Require(taskbar.Matches.Single().Minimized && taskbar.Matches.Single().Pid == 1, "combined terms");
            Press(Key.Enter);
            Require(activated.SequenceEqual(new uint[] { 1 }) && taskbar.Status.Contains("Windows"), "exact activation and rejection");
            var stale = Find<Button>(matches, b => b.DataContext is DeskWindow)!;
            var closed = (DeskWindow)stale.DataContext;
            snapshot = [snapshot[1], snapshot[2]];
            taskbar.Refresh();
            Pump();
            Click(stale);
            Require(activated.Count == 1 && matches.Items.Count == 0 && taskbar.Status.Contains("没有"),
                "no activation on refresh, no stale action");
            // A replacement can reuse a handle in the same process and have
            // exactly the same title. A delayed command still belongs to the old row.
            snapshot = [closed with { }, .. snapshot];
            taskbar.Refresh();
            Pump();
            taskbar.SwitchTo(closed);
            Require(activated.Count == 1 && matches.Items.Count == 1,
                "an equal replacement window cannot be activated by a stale command");
            Press(Key.Enter);
            Require(activated.SequenceEqual(new uint[] { 1, 1 }), "the current replacement remains selectable");
            Press(Key.Escape);
            Require(taskbar.Open && query.Text.Length == 0 && apps.IsVisible && !matches.IsVisible, "escape restores groups");
            query.Text = "Beta";
            Pump();
            Click(Find<Button>(matches, b => b.DataContext is DeskWindow)!);
            Require(activated.SequenceEqual(new uint[] { 1, 1, 2 }), "click precise result");
            snapshot =
            [
                new(0, 123, "edit", "Editor", "Design 12", false, false),
                new(0, 12, "edit", "Editor", "Design 12", true, false),
                new(0, 12, "edit", "Editor", "Review", false, true)
            ];
            taskbar.Refresh();
            Pump();
            before = reads;
            query.Text = "12";
            Pump();
            Require(taskbar.Matches.Length == 2 && taskbar.Matches.Any(w => w.Pid == 123),
                "bare numbers retain title search");
            query.Text = " PID: 12 ";
            Pump();
            Press(Key.Enter);
            Require(taskbar.Matches.Length == 2 && taskbar.Matches.All(w => w.Pid == 12) &&
                FocusManager.GetFocusedElement(hub) is Button { DataContext: DeskWindow { Active: true } } &&
                activated.Count == 3, "ambiguous exact PID only focuses the active result");
            foreach (string invalid in new[] { "pid:", "pid:0", "PID:-12", "pid:4294967296" })
            {
                query.Text = invalid;
                Pump();
                Press(Key.Enter);
                Require(matches.Items.Count == 0 && activated.Count == 3, "invalid selector cannot activate");
            }
            hub.Width = 280;
            query.Text = "pID:12 edi design";
            Pump();
            var target = Find<Button>(matches, b => b.DataContext is DeskWindow { Pid: 12 })!;
            Require(matches.Items.Count == 1 && System.Windows.Automation.AutomationProperties.GetName(target).Contains("PID 12") &&
                Find<TextBlock>(target, t => t.Text.Contains("PID 12")) is not null &&
                ((ScrollViewer)hub.FindName("WindowScroll")).ScrollableWidth < 1 && reads == before,
                "cached exact PID plus keywords disambiguates identical titles visually and for automation");
            Press(Key.Enter);
            Require(activated.SequenceEqual(new uint[] { 1, 1, 2, 12 }), "one exact switch request");
            Console.WriteLine("PASS WPF taskbar group focus, return, identical titles, exact PID and invalid selectors");
            taskbar.Open = false;
            Pump();
            Require(query.Text.Length == 0 && !query.CanUndo && matches.Items.Count == 0 &&
                taskbar.Apps.Length == 0 && !taskbar.Searching, "clear window data on exit");
            Console.WriteLine("PASS #103 WPF window search, activation fixture, regrouping, stale results and query cleanup");
        }
        finally
        {
            hub.Close();
            SqliteConnection.ClearAllPools();
            folder.Delete(true);
        }
    }
}
