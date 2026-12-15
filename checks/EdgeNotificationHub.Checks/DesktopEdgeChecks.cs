using System.Windows.Interop;
using System.Windows.Threading;
using EdgeNotificationHub;

internal static partial class Program
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    private static void CheckDesktopEdges()
    {
        var app = new App { ResourcesOnly = true };
        app.InitializeComponent();
        HubTheme.Apply(app.Resources, new());
        var foreground = GetForegroundWindow();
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
                strip.ShowAt(expected);
                strip.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Require(NativeWindow.TryBounds(handle, out var actual) && actual == expected,
                    $"indicator {display.Dpi} {edge} expected {expected}, got {actual}");
                // WPF can activate its own thread's first window without taking system foreground.
                Require(foreground != 0 && GetForegroundWindow() == foreground && foreground != handle,
                    "test strip changed the desktop foreground window");
                Console.WriteLine($"PASS edge={edge} dpi={display.Dpi} indicator={actual.Width}x{actual.Height} px");
            }
        }
        finally { strip.Close(); }
    }
}
