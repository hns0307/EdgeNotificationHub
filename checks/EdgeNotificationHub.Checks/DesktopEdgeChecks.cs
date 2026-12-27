using System.Windows.Interop;
using System.Windows.Threading;
using EdgeNotificationHub;

internal static partial class Program
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint WindowFromPoint(PixelPoint point);

    private static void CheckDesktopEdges(bool useFixture = false)
    {
        var app = new App { ResourcesOnly = true };
        app.InitializeComponent();
        HubTheme.Apply(app.Resources, new());
        // Only the dedicated VM entry creates a foreground surface. The normal
        // desktop check must leave the caller's current application alone.
        var surface = useFixture ? new System.Windows.Window
        {
            WindowStyle = System.Windows.WindowStyle.None,
            ResizeMode = System.Windows.ResizeMode.NoResize,
            ShowInTaskbar = false, Width = 120, Height = 120,
            Background = System.Windows.Media.Brushes.White
        } : null;
        surface?.Show();
        nint behind = surface is null ? 0 : new WindowInteropHelper(surface).Handle;
        var foreground = GetForegroundWindow();
        if (useFixture) Require(behind != 0 && foreground == behind, "fixture owns foreground");
        var strip = new EdgeStrip();
        try
        {
            var handle = new WindowInteropHelper(strip).EnsureHandle();
            var displays = NativeWindow.Displays();
            Require(displays.Count > 0, "desktop required");
            foreach (var display in displays)
            foreach (var edge in new[] { DockEdge.Left, DockEdge.Right, DockEdge.Top, DockEdge.Bottom })
            {
                var placement = new PanelPlacement { Monitor = display.Id, Edge = edge };
                var expected = DockGeometry.Strip(display, placement);
                var trigger = DockGeometry.Strip(display, placement, hitArea: true);
                if (useFixture)
                    NativeWindow.Place(behind, DockGeometry.Expanded(display, placement), topmost: true);
                strip.ShowAt(expected);
                strip.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Require(NativeWindow.TryBounds(handle, out var actual) && actual == expected,
                    $"indicator {display.Dpi} {edge} expected {expected}, got {actual}");
                // WPF can activate its own thread's first window without taking system foreground.
                Require(foreground != 0 && GetForegroundWindow() == foreground && foreground != handle,
                    "test strip changed the desktop foreground window");
                if (useFixture)
                {
                    // Probe Windows hit testing without moving or clicking the pointer.
                    var first = new PixelPoint(trigger.Left, trigger.Top);
                    var last = new PixelPoint(trigger.Right - 1, trigger.Bottom - 1);
                    var center = new PixelPoint(actual.Left + actual.Width / 2, actual.Top + actual.Height / 2);
                    Require(WindowFromPoint(center) == handle, "visible indicator must be the hit-test control");
                    Require(WindowFromPoint(first) == behind && WindowFromPoint(last) == behind,
                        $"{edge} invisible trigger ends must leave the underlying window clickable");
                    var restored = FullSpanFixture(edge);
                    var size = restored.Sizes.For(edge);
                    var anchored = DockGeometry.Expanded(display, restored.Placement, size);
                    var indicator = DockGeometry.Strip(display, restored.Placement, size);
                    strip.Place(indicator);
                    strip.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    Require((DockGeometry.IsSide(edge) ? anchored.Bottom == display.Work.Bottom : anchored.Right == display.Work.Right)
                        && NativeWindow.TryBounds(handle, out var moved) && moved == indicator &&
                        WindowFromPoint(new PixelPoint(indicator.Left + indicator.Width / 2, indicator.Top + indicator.Height / 2)) == handle &&
                        GetForegroundWindow() == foreground, $"{edge}: native strip follows retained anchor without activation");
                    Console.WriteLine($"PASS #16 {edge} WPF anchored strip after simulated full-span resize");
                    Console.WriteLine($"PASS #30 {edge} native hit testing at both trigger ends and center, foreground retained");
                }
                Console.WriteLine($"PASS edge={edge} dpi={display.Dpi} indicator={actual.Width}x{actual.Height} px");
            }
        }
        finally { strip.Close(); surface?.Close(); }
    }
}
