using System.IO;
using System.Text.Json.Nodes;
using System.Windows.Interop;
using EdgeNotificationHub;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args is ["--check-extension-pipe", var pipeMode, var pipeName])
        {
            RunPipeFixture(pipeMode, pipeName);
            return;
        }
        if (args is ["--monitor-lifetime"])
        {
            var app = new App { ResourcesOnly = true, ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
            HubTheme.Apply(app.Resources, new());
            CheckMonitorLifetime();
            return;
        }
        if (args is ["--release-hotkey"])
        {
            var app = new App { ResourcesOnly = true, ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
            HubTheme.Apply(app.Resources, new());
            try
            {
                CheckReleaseHotkey();
                CheckReleaseEntry();
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
            return;
        }
        if (args is ["--mute"])
        {
            var app = new App { ResourcesOnly = true };
            app.InitializeComponent();
            // Quick-mute, snapshot-read and mute-entry checks each close their own window.
            app.ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            HubTheme.Apply(app.Resources, new());
            CheckMuteEntry();
            return;
        }
        if (args is ["--simulated-displays"])
        {
            CheckSimulatedDisplays();
            CheckConfirmedRelease();
            return;
        }
        if (args is ["--desktop-edges"] or ["--desktop-edges-fixture"])
        {
            CheckDesktopEdges(useFixture: args[0] == "--desktop-edges-fixture");
            return;
        }
        if (args is ["--live-github"])
        {
            CheckLiveGitHub().GetAwaiter().GetResult();
            return;
        }
        if (args is ["--github"])
        {
            CheckGitHub().GetAwaiter().GetResult();
            if (OperatingSystem.IsWindows())
            {
                var app = new App { ResourcesOnly = true };
                app.InitializeComponent();
                HubTheme.Apply(app.Resources, new());
                CheckGitHubEntry();
            }
            return;
        }
        if (args is ["--todo"])
        {
            CheckTodo().GetAwaiter().GetResult();
            var app = new App { ResourcesOnly = true };
            app.InitializeComponent();
            HubTheme.Apply(app.Resources, new());
            CheckTodoEntry();
            return;
        }
        if (args is ["--notifications"])
        {
            CheckNotifications().GetAwaiter().GetResult();
            return;
        }
        if (args is ["--sections" or "--compact"])
        {
            var app = new App { ResourcesOnly = true };
            app.InitializeComponent();
            HubTheme.Apply(app.Resources, new());
            if (args[0] == "--sections") CheckSectionEntry();
            else CheckCompactCards();
            return;
        }
        if (args is ["--extension-smoke", var sample])
        {
            CheckExtensionProcess(sample).GetAwaiter().GetResult();
            return;
        }
        if (args is ["--live-quota"])
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var data = new CodexUsageSource().ReadAsync(timeout.Token).GetAwaiter().GetResult();
            foreach (var window in data.Codex)
                Console.WriteLine($"Codex {window.Label} {window.Value} {window.ResetText}");
            Console.WriteLine($"Dot available={data.Dot is not null} read at {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
            Require(data.Codex.Length > 0, "No Codex window returned");
            return;
        }
        if (args is ["--login"])
        {
            var app = new App { ResourcesOnly = true };
            app.InitializeComponent();
            HubTheme.Apply(app.Resources, new());
            CheckLoginEntry();
            return;
        }
        VerifyReleases().GetAwaiter().GetResult();
        CheckUpdatePolicy().GetAwaiter().GetResult();
        if (args is ["--updates"])
        {
            var app = new App { ResourcesOnly = true };
            app.InitializeComponent();
            HubTheme.Apply(app.Resources, new());
            CheckUpdateEntry();
            return;
        }
        CheckSimulatedDisplays();
        CheckResizeHitTargets();
        CheckLayout();
        CheckTheme();
        CheckNotifications().GetAwaiter().GetResult();
        CheckUsage().GetAwaiter().GetResult();
        CheckGitHub().GetAwaiter().GetResult();
        CheckExtension().GetAwaiter().GetResult();
        CheckTodo().GetAwaiter().GetResult();
        CheckReminderPolicy().GetAwaiter().GetResult();
        CheckSystem();
        CheckNativeHotkey();
        CheckReleaseHotkey();
        foreach (var display in NativeWindow.Displays())
            Console.WriteLine($"DISPLAY primary={display.Primary} bounds={display.Bounds} work={display.Work} dpi={display.Dpi}");
        Console.WriteLine("PASS all Hub checks");
    }

    // Pumping the WPF dispatcher must never launch the user's real profile or acquire its mutex.
    private static void CheckResizeHitTargets()
    {
        var app = new App { ResourcesOnly = true };
        app.InitializeComponent();
        HubTheme.Apply(app.Resources, new());
        var board = new BoardViewModel(LayoutDocument.CreateDefault(),
            new LayoutStore(Path.Combine(Path.GetTempPath(), $"Hub-hit-{Guid.NewGuid():N}.db")), DemoCards.All);
        board.Notifications.Open = true;
        var window = new HubWindow(board) { ShowInTaskbar = false, Left = -30000, Top = -30000, Width = 540, Height = 580 };
        try
        {
            var root = (System.Windows.FrameworkElement)window.Content;
            window.Show();
            window.UpdateLayout();
            double width = root.ActualWidth, height = root.ActualHeight;
            ResizeEdge? HitAt(double x, double y)
            {
                var hit = root.InputHitTest(new System.Windows.Point(x, y)) as System.Windows.DependencyObject;
                while (hit is not null)
                {
                    if (hit is System.Windows.Controls.Primitives.Thumb { Tag: ResizeEdge edge }) return edge;
                    hit = System.Windows.Media.VisualTreeHelper.GetParent(hit);
                }
                return null;
            }
            foreach (var dock in new[] { DockEdge.None, DockEdge.Left, DockEdge.Top, DockEdge.Right, DockEdge.Bottom })
            {
                window.ConfigureResizeGrips(dock);
                root.Measure(new(width, height));
                root.Arrange(new(0, 0, width, height));
                root.UpdateLayout();
                var allowed = DockGeometry.AllowedResizeEdges(dock);
                foreach (var (x, y, h) in new (double, double, ResizeEdge)[]
                {
                    (4, 40, ResizeEdge.Left), (4, 400, ResizeEdge.Left), (width - 4, 120, ResizeEdge.Right),
                    (110, 4, ResizeEdge.Top), (410, 4, ResizeEdge.Top), (250, height - 4, ResizeEdge.Bottom),
                    (4, 4, ResizeEdge.Left | ResizeEdge.Top), (width - 4, 4, ResizeEdge.Right | ResizeEdge.Top),
                    (4, height - 4, ResizeEdge.Left | ResizeEdge.Bottom),
                    (width - 4, height - 4, ResizeEdge.Right | ResizeEdge.Bottom)
                })
                {
                    var expected = allowed.HasFlag(h) ? (ResizeEdge?)h : null;
                    // Corners next to a fixed edge can still hit the adjacent free straight edge.
                    if (expected is null && ((int)h & ((int)h - 1)) != 0 && (h & allowed) != 0)
                        expected = h & allowed;
                    var hit = HitAt(x, y);
                    Require(hit == expected, $"{dock}: WPF resize hit at {x},{y}; expected {expected}, got {hit}");
                }
                Require(HitAt(width / 2, height / 2) is null, "Panel content isn't covered by resize grips");
            }
            CheckProcessSubtotal();
            CheckMonitorLifetime();
            CheckThemePreview(app, window);
            CheckGitHubEntry();
            CheckCardMoveMenu();
            CheckTaskbar(window, board);
            CheckWindowSearch();
            CheckTodoEntry();
            CheckCardInteraction(window, board);
            CheckProcessRows();
            CheckCardSizing(window, board);
            CheckSectionEntry();
            CheckSectionOrder();
            CheckCompactCards();
            CheckExtensionVisibility();
            CheckBuiltInVisibility();
            CheckSettings(window, board);
            CheckExtensionRecovery();
            CheckReleaseEntry();
            CheckLoginEntry();
            CheckUpdateEntry();
            CheckSettingsFind();
            CheckUsageEntry();
            CheckNotificationNavigation(window, board);
            CheckToastFilters();
            CheckNotificationPages();
            CheckWindowLook(window, board);
            CheckMuteEntry();
            CheckToastPreviewPrivacy();
        }
        finally { window.Close(); }
        Console.WriteLine("PASS WPF hit targets across all free edges and corners");
    }

    private static void CheckWindowLook(HubWindow window, BoardViewModel board)
    {
        var original = board.Document.WindowLook;
        bool wasPinned = board.Document.Placement.Pinned;
        try
        {
            foreach (var pin in new[] { false, true })
            foreach (var top in new[] { false, true })
            {
                board.Document.Placement.Pinned = pin;
                board.Document.WindowLook = new(top, 70);
                window.ApplyWindowLook();
                Require(window.Topmost == top && board.Document.Placement.Pinned == pin && Math.Abs(window.Opacity - .70) < 1e-8,
                    "WPF topmost and opacity don't change the pin choice");
            }
            Require(Math.Abs(new WindowLook(false, 0).EffectiveOpacity(1) - .55) < 1e-8 &&
                Math.Abs(new WindowLook(false, 70).EffectiveOpacity(.5) - .35) < 1e-8,
                "opacity clamped safely and compounded with the animation");
            int preview = -1;
            var dialog = new WindowLookDialog(new(true, 72), docked: true, pinned: false, value => preview = value);
            try
            {
                var controls = ((System.Windows.Controls.StackPanel)dialog.Content).Children;
                var slider = controls.OfType<System.Windows.Controls.Slider>().Single();
                var pins = controls.OfType<System.Windows.Controls.CheckBox>().ToArray();
                pins[0].IsChecked = true;
                pins[1].IsChecked = false;
                slider.Value = 60;
                Require(dialog.Pinned && dialog.Selection == new WindowLook(false, 60) && preview == 60,
                    "dialog controls are independent and opacity previews live");
            }
            finally { dialog.Close(); }
        }
        finally
        {
            board.Document.Placement.Pinned = wasPinned;
            board.Document.WindowLook = original;
            window.ApplyWindowLook();
        }
        Console.WriteLine("PASS independent pin/topmost/opacity, visibility floor and live settings preview");
    }

    private static T? Find<T>(System.Windows.DependencyObject p, Func<T, bool> filter) where T : System.Windows.DependencyObject
    {
        if (p is T match && filter(match)) return match;
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(p); i++)
            if (Find(System.Windows.Media.VisualTreeHelper.GetChild(p, i), filter) is { } found) return found;
        return null;
    }

    private static void CheckCardInteraction(HubWindow hub, BoardViewModel board)
    {
        var gesture = new CardGesture();
        object first = new(), second = new();
        gesture.Arm(first, new(10, 10));
        Require(gesture.Release(first, new(13, 10), 4, 4), "same-card left click opens");
        gesture.Arm(first, new(10, 10));
        gesture.Move(new(16, 10), true, 4, 4);
        Require(!gesture.Release(first, new(10, 10), 4, 4), "drag remains cancelled even upon return to its start");
        gesture.Arm(first, new(10, 10));
        Require(!gesture.Release(second, new(10, 10), 4, 4), "release on another card doesn't open either one");
        gesture.Arm(first, new(10, 10));
        gesture.Clear();
        Require(!gesture.Release(first, new(10, 10), 4, 4), "right-click or cancelled gesture doesn't trigger a left click");

        static void Pump()
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                () => frame.Continue = false, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
        board.Notifications.Open = false;
        hub.Height = 285;
        hub.Width = 320;
        for (int i = 0; i < 5; i++)
            board.Sections.Add(new SectionViewModel(new SectionLayout { Name = $"Test section {i}", Vertical = ["tasks"] }, board));
        hub.UpdateLayout();
        var listItem = Find<System.Windows.Controls.ListBoxItem>(hub, x => x.Content is HubCard { Kind: CardKind.Tasks, Id: "tasks" })!;
        Require(listItem is not null, "a task demo card is available in the WPF layout");
        var card = (HubCard)listItem!.Content;
        var scroller = (System.Windows.Controls.ScrollViewer)hub.FindName("BoardScroll");
        scroller.ScrollToVerticalOffset(45);
        hub.UpdateLayout();
        double original = scroller.VerticalOffset;
        Require(original > 0, "test board can scroll");

        hub.ShowCardMenu(card, listItem);
        Require(listItem.IsSelected && !hub.CardDetails && hub.ActiveActionMenu is { IsOpen: true },
            "right-click selection opens actions, not details");
        hub.ActiveActionMenu!.IsOpen = false;
        scroller.ScrollToVerticalOffset(original);
        hub.UpdateLayout();
        hub.OpenCard(card, listItem);
        Pump();
        Require(hub.CardDetails && hub.DetailCard == card, "card default target is its detail page");
        var key = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
            System.Windows.PresentationSource.FromVisual(hub)!, Environment.TickCount, System.Windows.Input.Key.Escape)
        { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
        hub.RaiseEvent(key);
        Pump();
        Require(!hub.CardDetails && Math.Abs(scroller.VerticalOffset - original) < 0.5,
            "Escape returns to board and restores the scroll position");
        Console.WriteLine("PASS card click versus drag, right-click menu, default details and Escape restoration");
    }

    private static void CheckTaskbar(HubWindow hub, BoardViewModel board)
    {
        DeskWindow[] fixture =
        [
            new(0, 101, "editor", "Editor", "One", false, true),
            new(0, 102, "EDITOR", "Editor", "Two", true, false),
            new(0, 103, "browser", "Browser", "Three", false, false)
        ];
        var grouped = TaskbarViewModel.Group(fixture);
        Require(grouped.Length == 2 && grouped[0].Windows.Length == 2 && grouped[0].Windows[0].Active,
            "group same application, current app and window first");
        var model = new TaskbarViewModel { Open = true };
        model.ApplySnapshot(fixture);
        model.Choose(model.Apps[0]);
        Require(model.Selected == model.Apps[0], "multi-window application opens its window choices");
        model.Open = false;
        Require(model.Selected is null && model.Apps.Length == 0, "closing window list discards visible window data");
        Require(!DesktopWindows.TryActivate(fixture[0]), "invalid window cannot be activated");

        board.Notifications.Open = false;
        var taskbar = board.Taskbar;
        taskbar.Open = true;
        taskbar.ApplySnapshot(fixture);
        var apps = (System.Windows.Controls.ItemsControl)hub.FindName("TaskbarApps");
        var detail = (System.Windows.Controls.ItemsControl)hub.FindName("TaskbarWindows");
        System.Windows.Point TileOrigin(int i) =>
            ((System.Windows.UIElement)apps.ItemContainerGenerator.ContainerFromIndex(i)).TranslatePoint(new(0, 0), apps);
        foreach (var width in new[] { 305d, 820d })
        {
            hub.Width = width;
            hub.UpdateLayout();
            var first = TileOrigin(0);
            var second = TileOrigin(1);
            Require(width < 400 ? second.Y > first.Y : second.X > first.X && second.Y == first.Y,
                "taskbar tiles stack in the narrow sidebar and wrap across in the wide bar");
        }
        taskbar.Choose(taskbar.Apps[0]);
        hub.UpdateLayout();
        Require(!apps.IsVisible && detail.IsVisible && detail.Items.Count == 2, "the WPF window list shows both titles for a selected app");
        taskbar.Open = false;
        board.Notifications.Open = true;
        string title = "Hub Window Check " + Guid.NewGuid().ToString("N");
        var a = new System.Windows.Window { Title = title + " 1", Width = 340, Height = 210, Left = -30000, Top = -30000, ShowActivated = false };
        var b = new System.Windows.Window { Title = title + " 2", Width = 340, Height = 210, Left = -31000, Top = -30000, ShowActivated = false };
        try
        {
            a.Show(); b.Show();
            var found = DesktopWindows.Read(includeThisProcessForTest: true).Where(w => w.Title.StartsWith(title, StringComparison.Ordinal)).ToArray();
            Require(found.Length == 2 && TaskbarViewModel.Group(found).Single().Windows.Length == 2,
                "controlled native windows appear as two windows of one application");
            Require(!DesktopWindows.Read().Any(w => w.Title.StartsWith(title, StringComparison.Ordinal)),
                "Hub does not list its own windows");
            Require(!DesktopWindows.TryActivate(found[0] with { Pid = 0 }), "stale or mismatched window identity is rejected");
        }
        finally { b.Close(); a.Close(); }
        Console.WriteLine("PASS taskbar grouping, controlled native windows and stale activation guard");
    }

    private static void CheckThemePreview(App app, HubWindow window)
    {
        static IEnumerable<System.Windows.DependencyObject> Descendants(System.Windows.DependencyObject parent)
        {
            foreach (var node in System.Windows.LogicalTreeHelper.GetChildren(parent).OfType<System.Windows.DependencyObject>())
            {
                yield return node;
                foreach (var nested in Descendants(node)) yield return nested;
            }
        }
        var light = new ThemePreferences(HubThemeMode.Light, "#FFDB00");
        var dark = new ThemePreferences(HubThemeMode.Dark, "#333399");
        HubTheme.Apply(app.Resources, light);
        var first = ((System.Windows.Media.SolidColorBrush)window.Background).Color;
        var dialog = new ThemeDialog(light);
        try
        {
            var nodes = Descendants(dialog).ToArray();
            var input = nodes.OfType<System.Windows.Controls.TextBox>().Single();
            var save = nodes.OfType<System.Windows.Controls.Button>().Single(b => Equals(b.Content, "保存"));
            var reset = nodes.OfType<System.Windows.Controls.Button>().Single(b => Equals(b.Content, "恢复默认"));
            input.Text = "#NOTHEX";
            Require(!save.IsEnabled, "invalid preview prevents save");
            input.Text = dark.Accent!;
            nodes.OfType<System.Windows.Controls.RadioButton>().Single(b => Equals(b.Content, "深色")).IsChecked = true;
            Require(save.IsEnabled && dialog.Selection == dark, "theme form previews dark mode with custom accent");
            window.UpdateLayout();
            var next = ((System.Windows.Media.SolidColorBrush)window.Background).Color;
            if (!System.Windows.SystemParameters.HighContrast)
                Require(first != next && next == HubTheme.Palette(dark, false)["Panel"], "existing Hub dynamically repaints");
            var feedback = nodes.OfType<System.Windows.Controls.TextBlock>().Single(t => t.Name == "AccentFeedback");
            string Effective()
            {
                var color = ((System.Windows.Media.SolidColorBrush)app.Resources["Accent"]).Color;
                return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
            }
            dialog.RefreshPreview(true, false);
            Require(feedback.Text.Contains("深色") && feedback.Text.Contains(Effective()) &&
                feedback.Text.Contains("对比度") && dialog.Selection == dark, "fixed mode, adjusted accent and raw preference");
            nodes.OfType<System.Windows.Controls.RadioButton>().Single(b => Equals(b.Content, "跟随系统")).IsChecked = true;
            input.Text = "#ffdb00";
            dialog.RefreshPreview(true, false);
            var day = Effective();
            Require(feedback.Text.Contains("浅色") && feedback.Text.Contains(day) && day != "#FFDB00", "light adjusted swatch");
            dialog.RefreshPreview(false, false);
            Require(feedback.Text.Contains("深色") && feedback.Text.Contains(Effective()) && day != Effective() &&
                input.Text == "#ffdb00" && dialog.Selection == new ThemePreferences(HubThemeMode.System, "#FFDB00"),
                "follow simulated system appearance without modifying original color");
            dialog.RefreshPreview(false, true);
            Require(feedback.Text.Contains("高对比度") && feedback.Text.Contains(Effective()), "high contrast priority");
            input.Text = "#xyz";
            string invalid = feedback.Text;
            dialog.RefreshPreview(true, false);
            Require(!save.IsEnabled && input.Text == "#xyz" && feedback.Text == invalid && Effective() == day,
                "invalid draft survives appearance update");
            Console.WriteLine("PASS #111 WPF live accent feedback, simulated theme changes, high contrast and invalid input");
            reset.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Require(dialog.Selection == new ThemePreferences(), "theme reset returns to system and default color");
        }
        finally { dialog.Close(); HubTheme.Apply(app.Resources, new()); }
        Console.WriteLine("PASS live WPF theme preview, contrast and reset controls");
    }

    private static void CheckEdgeMotion()
    {
        var show = new EdgeMotion(0, 1, 100);
        Require(show.At(90) == 0 && show.At(280) == 1 && show.Finished(280), "Reveal has bounded endpoints");
        Require(show.At(140) > show.At(120) && show.At(140) < show.At(200), "Reveal progresses monotonically");
        double midpoint = show.At(164);
        var reverse = new EdgeMotion(midpoint, 0, 164);
        Require(reverse.At(164) == midpoint && reverse.At(175) < midpoint && reverse.At(400) == 0, "Reversal preserves visible position");
        var collapse = new EdgeMotion(1, 0, 100);
        double collapsedPartway = collapse.At(172);
        var reenter = new EdgeMotion(collapsedPartway, 1, 172);
        Require(reenter.At(172) == collapsedPartway && reenter.At(220) > collapsedPartway && reenter.At(400) == 1,
            "Reentry into a collapsing window reverses without a jump");
        Require(EdgeMotion.Offset(DockEdge.Left, 0) == (-24, 0) && EdgeMotion.Offset(DockEdge.Right, 0) == (24, 0) &&
            EdgeMotion.Offset(DockEdge.Top, 0) == (0, -24) && EdgeMotion.Offset(DockEdge.Bottom, 0) == (0, 24) &&
            EdgeMotion.Offset(DockEdge.None, 0) == (0, 0) && EdgeMotion.Offset(DockEdge.Left, 1) == (0, 0), "Slide follows each dock edge");
        Console.WriteLine("PASS compact edge indicator, easing direction and continuous animation reversal");
    }

    private static void CheckGeometry()
    {
        var primary = new DisplayArea("primary", true, new(0, 0, 1920, 1080), new(0, 0, 1920, 1032), 96);
        var portrait = new DisplayArea("portrait", false, new(-1440, -440, 0, 2120), new(-1440, -440, 0, 2050), 144);
        foreach (DisplayArea display in new[] { primary, portrait })
        {
            var work = display.Work;
            (DockEdge Edge, PixelPoint Point)[] cases =
            [
                (DockEdge.Left, new(display.Bounds.Left, work.Top + 400)),
                (DockEdge.Right, new(display.Bounds.Right - 1, work.Top + 400)),
                (DockEdge.Top, new(work.Left + 400, display.Bounds.Top)),
                (DockEdge.Bottom, new(work.Left + 400, display.Bounds.Bottom - 1))
            ];
            foreach (var (edge, point) in cases)
            {
                var dragged = PixelRect.At(work.Left + 150, work.Top + 250, 350, 400);
                var placement = DockGeometry.FromDrag(display, dragged, point, false);
                Require(placement.Edge == edge, $"{display.Id} {edge}: snap");
                var panel = DockGeometry.Expanded(display, placement);
                var strip = DockGeometry.Strip(display, placement);
                var trigger = DockGeometry.Strip(display, placement, hitArea: true);
                Require(Contains(trigger, strip) && Contains(panel, trigger), $"{display.Id} {edge}: compact indicator within retained hit area");
                bool side = DockGeometry.IsSide(edge);
                Require(side ? trigger.Top == panel.Top && trigger.Bottom == panel.Bottom :
                    trigger.Left == panel.Left && trigger.Right == panel.Right, $"{display.Id} {edge}: panel-sized hover projection");
                var beginning = new PixelPoint(trigger.Left, trigger.Top);
                var ending = new PixelPoint(trigger.Right - 1, trigger.Bottom - 1);
                var before = side ? new PixelPoint(trigger.Left, trigger.Top - 1) : new PixelPoint(trigger.Left - 1, trigger.Top);
                var after = side ? new PixelPoint(trigger.Right - 1, trigger.Bottom) : new PixelPoint(trigger.Right, trigger.Bottom - 1);
                Require(trigger.Contains(beginning) && trigger.Contains(ending) && !trigger.Contains(before) && !trigger.Contains(after),
                    $"{display.Id} {edge}: both ends trigger, adjacent exterior does not");
                Require((DockGeometry.IsSide(edge) ? trigger.Width : trigger.Height) == display.Pixels(6), $"{display.Id} {edge}: trigger DPI");
                Require((DockGeometry.IsSide(edge) ? strip.Height : strip.Width) == display.Pixels(16), $"{display.Id} {edge}: compact indicator length");
                Require(Contains(work, panel) && Contains(panel, strip), $"{display.Id} {edge}: containment");
                Require(DockGeometry.IsSide(edge)
                    ? panel.Width == display.Pixels(320) && panel.Height == display.Pixels(592)
                    : panel.Width == display.Pixels(780) && panel.Height == display.Pixels(258),
                    $"{display.Id} {edge}: compact expanded size");
                Require((DockGeometry.IsSide(edge) ? strip.Width : strip.Height) == display.Pixels(2), $"{display.Id} {edge}: indicator DPI");
                Require(edge switch
                {
                    DockEdge.Left => strip.Left == work.Left,
                    DockEdge.Right => strip.Right == work.Right,
                    DockEdge.Top => strip.Top == work.Top,
                    _ => strip.Bottom == work.Bottom
                }, $"{display.Id} {edge}: workspace alignment");
            }
        }
        Require(portrait.Bounds.Contains(new(-1, 500)) && !primary.Bounds.Contains(new(-1, 500)), "portrait side of seam");
        Require(primary.Bounds.Contains(new(0, 500)) && !portrait.Bounds.Contains(new(0, 500)), "primary side of seam");
        Require(DockGeometry.Resolve([primary, portrait], "portrait") == portrait, "restore saved monitor");
        Require(DockGeometry.Resolve([primary], "portrait") == primary, "unplugged monitor fallback");
        Require(DockGeometry.Resolve([portrait], "primary") == portrait,
            "display change can temporarily enumerate a remaining monitor without the primary flag");
        Require(DockGeometry.Resolve([primary, portrait], "PORTRAIT") == portrait,
            "reconnected Windows monitor path may differ in case");
        foreach (var side in new[] { DockEdge.Left, DockEdge.Right, DockEdge.Top, DockEdge.Bottom })
        {
            var saved = new PanelPlacement { Monitor = portrait.Id, Edge = side, X = .73, Y = .27 };
            var original = DockGeometry.Expanded(portrait, saved);
            var fallback = DockGeometry.Expanded(DockGeometry.Resolve([primary], saved.Monitor), saved);
            Require(fallback.Left >= primary.Work.Left && fallback.Top >= primary.Work.Top &&
                fallback.Right <= primary.Work.Right && fallback.Bottom <= primary.Work.Bottom, "fallback stays visible");
            Require(DockGeometry.Expanded(DockGeometry.Resolve([portrait, primary], saved.Monitor), saved) == original,
                "reconnected portrait restores saved edge and offset");
        }
        Console.WriteLine("PASS simulated four edges, negative coordinates, mixed DPI, seam and unplug fallback");
    }

    private static void CheckLayout()
    {
        var document = LayoutDocument.CreateDefault();
        var work = document.Sections[0];
        var resources = document.Sections[1];
        document.MoveCard(work, work, "tasks", 3, true);
        Require(work.Horizontal.SequenceEqual(["notifications", "github", "tasks"]), "horizontal reorder");
        Require(work.Vertical.SequenceEqual(["tasks", "notifications", "github"]), "independent vertical order");
        document.MoveCard(work, work, "github", 0, false);
        Require(work.Vertical.SequenceEqual(["github", "tasks", "notifications"]), "vertical reorder");
        Require(work.Horizontal.SequenceEqual(["notifications", "github", "tasks"]), "horizontal order survives vertical reorder");
        var empty = new SectionLayout { Name = "验收分区" };
        document.Sections.Add(empty);
        document.MoveCard(work, empty, "github", 0, true);
        document.MoveCard(resources, empty, "system", 0, true);
        document.Placement = new() { Edge = DockEdge.Right, Monitor = "portrait", Pinned = true };
        document.Sizes.Set(DockEdge.Right, new PanelSize(398, 610));
        document.Sizes.Set(DockEdge.Top, new PanelSize(921, 312));
        document.Mode = LayoutMode.Vertical;
        document.Theme = new(HubThemeMode.Dark, "#FF7777");
        document.HotkeyTrigger = HotkeyTrigger.Release;
        document.WindowLook = new(true, 70);
        var folder = Path.Combine(Path.GetTempPath(), $"EdgeNotificationHub.Checks.{Guid.NewGuid():N}");
        var path = Path.Combine(folder, "layout.db");
        try
        {
            new LayoutStore(path).Read();
            document.HorizontalCards["tasks"] = new(222, 123);
            document.VerticalCards["tasks"] = new(203, 157);
            new LayoutStore(path).Save(document);
            var restored = new LayoutStore(path).Read();
            Require(restored.HorizontalCards["tasks"] == new PanelSize(222, 123) &&
                restored.VerticalCards["tasks"] == new PanelSize(203, 157), "both card dimensions survive SQLite reload");
            Require(restored.Theme == document.Theme, "theme settings persisted in SQLite");
            Require(restored.HotkeyTrigger == HotkeyTrigger.Release, "release mode persisted in SQLite");
            Require(restored.WindowLook == document.WindowLook, "topmost and opacity persisted in SQLite");
            var section = restored.Sections[2];
            Require(section.Name == "验收分区", "saved section");
            Require(section.Horizontal.SequenceEqual(["system", "github"]), "saved cross-section horizontal order");
            Require(section.Vertical.SequenceEqual(["github", "system"]), "saved cross-section vertical order");
            Require(restored.Mode == LayoutMode.Vertical && restored.Placement.Edge == DockEdge.Right &&
                restored.Placement.Pinned && restored.Placement.Monitor == "portrait", "saved mode and placement");
            Require(restored.Sizes.For(DockEdge.Left) == new PanelSize(398, 610) &&
                restored.Sizes.For(DockEdge.Bottom) == new PanelSize(921, 312), "saved independent dock sizes");
            restored.Sizes.Set(DockEdge.Left, null);
            Require(restored.Sizes.For(DockEdge.Right) is null &&
                restored.Sizes.For(DockEdge.Top) == new PanelSize(921, 312), "reset affects only the current shape");
            restored.RemoveSection(section);
            Require(restored.Sections[1].Horizontal.SequenceEqual(["quota", "system", "github"]), "delete migrates cards");
            restored.RemoveSection(restored.Sections[0]);
            restored.RemoveSection(restored.Sections[0]);
            Require(restored.Sections.Single().Horizontal.Distinct().Count() == 5, "delete last section preserves cards");

            // Phase 1 profiles created before resize support have no Sizes field.
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Pooling = false
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT json FROM layout WHERE id = 1;";
            var original = JsonNode.Parse((string)command.ExecuteScalar()!)!.AsObject();
            original.Remove("Sizes");
            original.Remove("HorizontalCards");
            original.Remove("VerticalCards");
            command.CommandText = "UPDATE layout SET json = $json WHERE id = 1;";
            command.Parameters.AddWithValue("$json", original.ToJsonString());
            command.ExecuteNonQuery();
            var legacy = new LayoutStore(path).Read();
            Require(legacy.HorizontalCards.Count == 0 && legacy.VerticalCards.Count == 0 && legacy.Sizes.For(DockEdge.Right) is null && legacy.Sizes.For(DockEdge.Top) is null &&
                legacy.Sections[2].Name == "验收分区", "legacy layout keeps its data and uses default dimensions");
            original.Remove("Placement");
            foreach (string fragment in new[]
            {
                """{"Placement":{"Y":1e400}}""",
                """{"Sizes":{"Bar":{"Height":-1e400,"Width":640}}}""",
                """{"HorizontalCards":{"tasks":{"Width":1e400,"Height":280}}}"""
            })
            {
                var damaged = fragment[..^1] + "," + original.ToJsonString()[1..];
                command.Parameters["$json"].Value = damaged;
                command.ExecuteNonQuery();
                var broken = new LayoutStore(path);
                Require(broken.ReadForStartup(() => false) is null, "overflowing geometry requires recovery choice");
                var temporary = broken.ReadForStartup(() => true);
                Require(broken.Temporary && temporary is { ResumeNotifications: false } && !temporary.Updates.Automatic,
                    "temporary recovery disables automatic integrations");
                using var verify = connection.CreateCommand();
                verify.CommandText = "SELECT json FROM layout WHERE id = 1;";
                Require((string)verify.ExecuteScalar()! == damaged, "original layout preserved");
            }
            Console.WriteLine("PASS #16 malformed geometry startup guard and original database preservation");
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
            Directory.Delete(folder);
        }
        Console.WriteLine("PASS layout model and real SQLite round-trip");
    }

    private static void CheckTheme()
    {
        int reads = 0;
        bool ReadAppearance() => ++reads == 1 ? throw new IOException("synthetic registry failure") : true;
        var fixedTheme = new ThemePreferences(HubThemeMode.Light, "#FFDB00");
        Require(HubTheme.ResolveLight(fixedTheme, ReadAppearance) &&
            !HubTheme.ResolveLight(new(HubThemeMode.Dark), ReadAppearance) && reads == 0,
            "fixed themes never need the system light setting");
        Require(!HubTheme.ResolveLight(new(), ReadAppearance) && HubTheme.ResolveLight(new(), ReadAppearance) && reads == 2,
            "failed appearance read falls back safely and is retried");
        var cached = HubTheme.Palette(fixedTheme, false);
        for (int i = 0; i < 100; i++)
            Require(ReferenceEquals(cached, HubTheme.Palette(fixedTheme, i % 2 == 0)), "reuse stable palette");
        var changed = HubTheme.Palette(fixedTheme with { Accent = "#333399" }, true);
        Require(changed["Accent"] != cached["Accent"] &&
            HubTheme.Palette(new(HubThemeMode.System, "#333399"), false)["Panel"] != changed["Panel"],
            "custom accent and effective appearance each invalidate the palette");
        Console.WriteLine("PASS fixed theme skips registry, simulated read recovery, palette reuse and invalidation");
        Require(HubTheme.Palette(new(), true)["Panel"] == HubTheme.Palette(new(HubThemeMode.Light), false)["Panel"], "system light uses light palette");
        Require(HubTheme.Palette(new(), false)["Panel"] != HubTheme.Palette(new(), true)["Panel"], "system mode selects distinct palettes");
        Require(!HubTheme.TryAccent("#123", out _) && !HubTheme.TryAccent("#X00000", out _) && HubTheme.TryAccent("#FF7700", out _), "validates custom HEX color");
        foreach (var mode in new[] { HubThemeMode.Light, HubThemeMode.Dark })
        foreach (var input in new string?[] { null, "#000000", "#FFFFFF", "#F8F00C", "#0C002B", "#9E00E0" })
        {
            var palette = HubTheme.Palette(new(mode, input), true);
            foreach (var key in new[] { "Ink", "Muted", "Accent", "Warning" })
            foreach (var surface in new[] { "Panel", "Surface", "Card", "AccentTint" })
                Require(HubTheme.Contrast(palette[key], palette[surface]) >= 4.5, $"{mode} {input}: {key} contrast against {surface}");
            Require(HubTheme.Contrast(palette["OnAccent"], palette["Accent"]) >= 4.5,
                $"{mode} {input}: primary button text contrast");
        }
        Console.WriteLine("PASS theme defaults, custom color validation, contrast and persisted settings");
    }

    private static void CheckResize()
    {
        var main = new DisplayArea("main", true, new(0, 0, 3840, 2160), new(0, 0, 3840, 2088), 144);
        var portrait = new DisplayArea("portrait", false, new(-1920, 0, 0, 3072), new(-1920, 0, -96, 3072), 192);
        foreach (var display in new[] { main, portrait })
        {
            foreach (var edge in new[] { DockEdge.Left, DockEdge.Right, DockEdge.Top, DockEdge.Bottom, DockEdge.None })
            {
                var placement = new PanelPlacement { Edge = edge, X = 0.23, Y = 0.31 };
                var sizes = new PanelSizes();
                var start = DockGeometry.Expanded(display, placement);
                var anchored = edge switch
                {
                    DockEdge.Left => ResizeEdge.Left, DockEdge.Top => ResizeEdge.Top,
                    DockEdge.Right => ResizeEdge.Right, DockEdge.Bottom => ResizeEdge.Bottom, _ => (ResizeEdge)0
                };
                foreach (var h in new[] { ResizeEdge.Left, ResizeEdge.Top, ResizeEdge.Right, ResizeEdge.Bottom })
                {
                    var position = DockGeometry.Resize(display, edge, start, h, h switch
                    {
                        ResizeEdge.Left => new(-30, 0), ResizeEdge.Right => new(30, 0),
                        ResizeEdge.Top => new(0, -30), _ => new(0, 30)
                    });
                    var expected = h == anchored ? start : h switch
                    {
                        ResizeEdge.Left => start with { Left = start.Left - 30 },
                        ResizeEdge.Top => start with { Top = start.Top - 30 },
                        ResizeEdge.Right => start with { Right = start.Right + 30 },
                        _ => start with { Bottom = start.Bottom + 30 }
                    };
                    Require(position == expected, $"{edge}: handle {h} respects pinned edge and moves just one side");
                }
                var (width, height) = DockGeometry.FreeEdges(edge);
                int dx = width == ResizeEdge.Left ? -80 : 80;
                int dy = height == ResizeEdge.Top ? -60 : 60;
                var after = DockGeometry.Resize(display, edge, start, width | height, new(dx, dy));
                Require(after.Width == start.Width + 80 && after.Height == start.Height + 60, $"{edge}: corner resizes both axes");
                Require((width == ResizeEdge.Left ? after.Right == start.Right : after.Left == start.Left) &&
                    (height == ResizeEdge.Top ? after.Bottom == start.Bottom : after.Top == start.Top), $"{edge}: opposite corner anchored");
                var edgeOnly = DockGeometry.Resize(display, edge, start, width, new(dx, dy));
                Require(edgeOnly.Width == start.Width + 80 && edgeOnly.Height == start.Height, $"{edge}: edge resizes one axis");
                var maximum = DockGeometry.Resize(display, edge, start, width | height, new(dx * 100, dy * 100));
                var minimum = DockGeometry.Resize(display, edge, start, width | height, new(-dx * 100, -dy * 100));
                Require(Contains(display.Work, maximum) && Contains(display.Work, minimum) &&
                    minimum.Width < start.Width && minimum.Height < start.Height, $"{edge}: workspace and minima");

                DockGeometry.SaveResize(display, placement, sizes, start, after);
                Require(DockGeometry.Expanded(display, placement, sizes.For(edge)) == after, $"{edge}: saved bounds match preview");
                var other = display == main ? portrait : main;
                Require(DockGeometry.Expanded(other, placement, sizes.For(edge)).Width ==
                    other.Pixels(display.Dips(after.Width)), $"{edge}: saved size scales across DPI");
                if (edge != DockEdge.None)
                {
                    Require(Contains(after, DockGeometry.Strip(display, placement, sizes.For(edge))), $"{edge}: strip follows resized bounds");
                    var hover = DockGeometry.Strip(display, placement, sizes.For(edge), hitArea: true);
                    Require(DockGeometry.IsSide(edge)
                        ? hover.Top == after.Top && hover.Bottom == after.Bottom
                        : hover.Left == after.Left && hover.Right == after.Right, $"{edge}: hover projection follows resized bounds");
                }
            }
        }

        var preferred = new PanelSizes { Side = new PanelSize(1200, 480) };
        var constrained = new PanelPlacement { Edge = DockEdge.Left };
        var clipped = DockGeometry.Expanded(portrait, constrained, preferred.Side);
        var taller = DockGeometry.Resize(portrait, constrained.Edge, clipped, ResizeEdge.Bottom, new(0, 48));
        DockGeometry.SaveResize(portrait, constrained, preferred, clipped, taller);
        Require(preferred.Side == new PanelSize(1200, 504), "height adjustment preserves a width clipped by the current monitor");
        Console.WriteLine("PASS resize anchors, work area limits, independent axes, DPI and persisted bounds");
    }

    private static void CheckReleaseHotkey()
    {
        Require(HotkeySpec.TryParse("F13", out var solo) && solo.Modifiers == 0 && solo.ToString() == "F13", "recordable function key by itself");
        Require(HotkeySpec.TryParse("Ctrl+PageDown", out var combo) && combo.Modifiers == HotkeySpec.Ctrl && combo.ToString() == "Ctrl+PageDown", "single modifier and navigation key");
        Require(HotkeySpec.TryParse("Win+Alt+F24", out var win) && win.ToString() == "Alt+Win+F24", "recordable Windows modifier");
        Require(!HotkeySpec.TryParse("Fn", out _) && !HotkeySpec.TryParse("F12", out _) && !HotkeySpec.TryParse("A", out _),
            "don't invent an Fn code, reserve F12, and don't swallow ordinary letters");
        CheckRecordingModifiers();
        CheckConfirmedRelease();
        var latch = new ReleaseChord();
        Require(!latch.Input(solo, solo.Key, 0, 1, up: false), "does not fire at key press");
        Require(!latch.Input(solo, solo.Key, 0, 1, up: false), "autorepeat does not fire");
        Require(latch.Input(solo, solo.Key, 0, 1, up: true), "standalone release fires");
        Require(!latch.Input(solo, solo.Key, 0, 1, up: true), "release cannot fire twice");
        latch.Input(solo, solo.Key, 0, 1, up: false);
        latch.Input(solo, 0x70, 0, 1, up: false);
        latch.Input(solo, solo.Key, 0, 1, up: false);
        Require(!latch.Input(solo, solo.Key, 0, 1, up: true), "other key cancels even if the original key autorepeats");
        latch.Input(solo, solo.Key, 0, 1, up: false);
        Require(!latch.Input(solo, solo.Key, 0, 2, up: true), "a different keyboard cannot complete the gesture");
        Require(latch.Input(solo, solo.Key, 0, 1, up: true), "matching keyboard retains gesture");
        latch.Input(combo, combo.Key, HotkeySpec.Ctrl, 1, up: false);
        Require(latch.Input(combo, combo.Key, 0, 1, up: true), "a valid combination fires on key release");
        latch.Input(combo, combo.Key, 0, 1, up: false);
        Require(!latch.Input(combo, combo.Key, 0, 1, up: true), "modifier mismatch is ignored");
        var recorded = HotkeySpec.Default;
        foreach (bool rawFirst in new[] { false, true })
        {
            if (rawFirst) latch.Input(recorded, recorded.Key, recorded.Modifiers, 1, up: false);
            latch.Reset(suppressUntilUp: true);
            latch.Input(recorded, recorded.Key, recorded.Modifiers, 1, up: false);
            latch.Input(recorded, recorded.Key, recorded.Modifiers, 1, up: false);
            Require(!latch.Input(recorded, recorded.Key, 0, 1, up: true),
                "captured Ctrl+Alt+Space and autorepeats never activate on release");
            latch.Input(recorded, recorded.Key, recorded.Modifiers, 1, up: false);
            Require(latch.Input(recorded, recorded.Key, 0, 1, up: true),
                "next Ctrl+Alt+Space restores the original binding");
        }
        using var target = new HwndSource(new HwndSourceParameters("Edge Hub checks: raw hotkey"));
        using var input = new RawShortcutInput(target.Handle);
        Require(input.Enable(out var error) && input.Enabled, error ?? "raw release registration accepted by Windows");
        input.Dispose();
        Require(!input.Enabled, "raw listener disposed when disabled");
        Console.WriteLine("PASS configurable hotkeys, repeat and cancellation, raw keyboard registration and persisted mode");
    }

    private static void CheckNativeHotkey()
    {
        using var owner = new HwndSource(new HwndSourceParameters("Edge Hub checks: owner"));
        using var candidate = new HwndSource(new HwndSourceParameters("Edge Hub checks: candidate"));
        using var first = new GlobalHotkey(owner.Handle);
        using var second = new GlobalHotkey(candidate.Handle);
        Require(HotkeySpec.TryParse("Ctrl+Alt+Shift+F10", out var occupied), "parse occupied chord");
        Require(HotkeySpec.TryParse("Ctrl+Alt+Shift+F11", out var existing), "parse existing chord");
        Require(!HotkeySpec.TryParse("Ctrl+Ctrl+F10", out _), "reject duplicate modifier");
        Require(first.TryChange(occupied, out var ownerError), ownerError ?? "native register owner");
        Require(second.TryChange(existing, out var secondError), secondError ?? "native register candidate");
        Require(!second.TryChange(occupied, out var error) && error?.Contains("已被占用") == true, "native collision");
        Require(second.Current == existing && second.Matches(1), "previous chord kept");
        first.Dispose();
        Require(second.TryChange(occupied, out var changeError), changeError ?? "released chord can be registered");
        Require(second.Current == occupied && second.Matches(2) && !second.Matches(1), "native switch");
        Console.WriteLine("PASS Win32 registration, conflict, previous registration and replacement");
    }

    private static bool Contains(PixelRect outer, PixelRect inner) =>
        outer.Contains(new(inner.Left, inner.Top)) && outer.Contains(new(inner.Right - 1, inner.Bottom - 1));

    private static void Require(bool result, string message)
    {
        if (!result)
            throw new InvalidOperationException(message);
    }
}
