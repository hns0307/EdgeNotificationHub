using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using EdgeNotificationHub;

internal static partial class Program
{
    private static void CheckRecordingModifiers()
    {
        var spec = HotkeySpec.Default;
        var ordinary = ModifierKeys.Control | ModifierKeys.Alt;
        Require(HubWindow.RecordingModifiers(ordinary, false, false) == spec.Modifiers &&
            HubWindow.RecordingModifiers(ModifierKeys.None, false, false) == 0, "Ctrl+Alt and all modifiers released");
        foreach (var (left, right) in new[] { (true, false), (false, true), (true, true) })
        {
            var mask = HubWindow.RecordingModifiers(ordinary, left, right);
            var recorded = new HotkeySpec(mask, spec.Key);
            Require(recorded != spec && recorded.ToString() == "Ctrl+Alt+Win+Space" &&
                HotkeySpec.TryParse(recorded.ToString(), out var parsed) && parsed == recorded,
                "holding either Windows key must not record the old Ctrl+Alt+Space shortcut");
            Require(HubWindow.RecordingModifiers(ModifierKeys.None, left, right) == HotkeySpec.Win,
                "Windows stays in the preview until both sides are released");
        }
        Console.WriteLine("PASS #33 left and right Windows keys, ordinary chord and modifier release");
    }

    private static void CheckConfirmedRelease()
    {
        var spec = HotkeySpec.Default;
        var latch = new ReleaseChord();
        bool Primary(bool up, uint modifiers = 0, int device = 1, int? time = null) =>
            latch.Input(spec, spec.Key, modifiers, device, up, time);

        Require(latch.Confirm(10) && !latch.Confirm(11), "one confirmation per gesture");
        latch.Input(spec, 0x11, HotkeySpec.Ctrl, 1, false, modifier: HotkeySpec.Ctrl);
        latch.Input(spec, 0x12, spec.Modifiers, 1, false, modifier: HotkeySpec.Alt);
        Require(!Primary(false, spec.Modifiers), "queued modifiers after WM_HOTKEY do not cancel the chord");
        for (int i = 0; i < 100; i++)
            Require(!latch.Sample(true, 20 + i) && !Primary(false, spec.Modifiers), "hold and autorepeat stay silent");
        Require(!latch.Input(spec, 0x12, HotkeySpec.Ctrl, 1, true) &&
            !latch.Input(spec, 0x11, 0, 1, true) && !latch.Sample(true, 121), "modifier release alone is silent");
        Require(!latch.Sample(false, 122) && !Primary(true, device: 2) && Primary(true, time: 125) &&
            !latch.Sample(false, 126) && !Primary(true) && !latch.Confirm(10), "matching raw break wins exactly once");
        Require(latch.Confirm(130) && Primary(true, time: 140) && !Primary(true), "missing raw make accepts one break");

        Require(!Primary(false, time: 150) && latch.Confirm(151) && Primary(true, time: 154),
            "registered combination repairs stale raw modifiers");
        Require(latch.Confirm(160) && !latch.Sample(true, 161) && !latch.Sample(false, 162) &&
            !latch.Sample(true, 163) && !latch.Sample(false, 164) && latch.Sample(false, 165) &&
            !latch.Pending && !Primary(true, time: 166), "two consecutive up samples, late raw break ignored");
        Require(!Primary(false, spec.Modifiers, time: 161) && !Primary(true, time: 163),
            "delayed raw packets cannot replay the sampled release");
        Require(latch.Confirm(180) && !latch.Sample(false, 181) && latch.Sample(false, 182),
            "short registered tap works without any raw packets");

        Require(latch.Confirm(190) && !latch.Sample(false, 191) && !Primary(false, time: 192) &&
            !latch.Sample(false, 193) && latch.Sample(false, 194), "raw make interrupts consecutive up samples");

        foreach (bool rawFirst in new[] { true, false })
        {
            latch.Reset();
            if (rawFirst) Primary(false, spec.Modifiers);
            else latch.Confirm(5);
            latch.Input(spec, 0x41, 0, 1, false);
            latch.Confirm(6);
            Require(!Primary(false, spec.Modifiers) && !Primary(true), "other key cancels even across a late confirmation");
            latch.Confirm(10);
            latch.Input(spec, 0x41, 0, 1, false);
            Require(!latch.Sample(false, 11) && !latch.Sample(false, 12) && !latch.Pending, "cancelled fallback drains silently");
        }

        latch.Reset(suppressUntilUp: true);
        Require(!latch.Confirm(1) && !latch.Sample(false, 2) && !latch.Sample(false, 3) && !latch.Pending,
            "recorded shortcut with no raw break drains without opening");
        Require(latch.Confirm(4) && !latch.Sample(false, 5), "next gesture uses fresh samples");
        latch.Reset();
        Require(!latch.Sample(false, 6) && !Primary(true), "reset cancels a half-complete timer");
        long wrap = 1L << 32;
        Require(RawShortcutInput.ExpandTime(-2, wrap + 3) == wrap - 2 &&
            RawShortcutInput.ExpandTime(1, wrap + 3) == wrap + 1, "queued times span a 32-bit clock wrap");
        Require(latch.Confirm(8) && Primary(true, time: 9) && latch.Confirm(wrap + 1) && Primary(true),
            "long idle cannot suppress a fresh gesture");
        Console.WriteLine("PASS #33 registered and raw release orders, hold, repeats, modifiers, cancellation, suppression, reset and wrap");
    }

    [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    private static extern bool PostShortcutMessage(nint hwnd, int message, nint id, nint payload);

    // Use a separate profile and never synthesize global keystrokes. The activation callback
    // counts requests instead of bringing the panel in front of the user's application.
    private static void CheckInvalidSavedShortcut()
    {
        var folder = Directory.CreateTempSubdirectory("HubShortcutRecovery-");
        var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
        var valid = new HotkeySpec(HotkeySpec.Ctrl | HotkeySpec.Alt | HotkeySpec.Shift, 0x87);
        Require(!new HotkeySpec(0, 0x41).Supported && !new HotkeySpec(0, 0x7b).Supported &&
            !new HotkeySpec(0x10 | HotkeySpec.Ctrl, 0x41).Supported &&
            !new HotkeySpec(HotkeySpec.Ctrl, 0x61).Supported && valid.Supported,
            "reject bare letters, reserved F12, unknown flags and non-round-tripping numeric VK");
        try
        {
            foreach (bool badTrigger in new[] { false, true })
            {
                var doc = store.Read();
                doc.Hotkey = badTrigger ? valid : new HotkeySpec(0, 0x41);
                doc.HotkeyTrigger = badTrigger ? (HotkeyTrigger)99 : HotkeyTrigger.Release;
                doc.Updates.Automatic = false;
                doc.ResumeNotifications = false;
                doc.Placement.Edge = DockEdge.None;
                store.Save(doc);
                var board = new BoardViewModel(store.Read(), store, DemoCards.All, new TestReader());
                var hub = new HubWindow(board, _ => Task.FromResult(new LoginState(false, false, "Test")))
                    { ShowInTaskbar = false, Left = -30000, Top = -30000 };
                try
                {
                    hub.Show();
                    ((Button)hub.FindName("SettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    hub.UpdateLayout();
                    var save = Find<Button>(hub, b => b.Content as string == "保存快捷键")!;
                    hub.Hide();
                    hub.Start(login: true);
                    Require(!hub.IsVisible && board.HotkeyStatus.Contains("未注册") &&
                        (badTrigger || board.HotkeyText == "") && store.Read().Hotkey == doc.Hotkey &&
                        store.Read().HotkeyTrigger == doc.HotkeyTrigger, "invalid login shortcut is not silently replaced");
                    board.HotkeyText = valid.ToString();
                    board.HotkeyOnRelease = false;
                    save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var fixedDoc = store.Read();
                    Require(board.HotkeyStatus.Length == 0 && fixedDoc.Hotkey == valid &&
                        fixedDoc.HotkeyTrigger == HotkeyTrigger.Press, "explicit save repairs the isolated binding");
                }
                finally { hub.Close(); }
            }
            Console.WriteLine("PASS #33 invalid stored shortcut and trigger, hidden startup and WPF save recovery");
        }
        finally { folder.Delete(true); }
    }

    private static void CheckReleaseEntry()
    {
        CheckInvalidSavedShortcut();
        var path = Path.Combine(Path.GetTempPath(), $"hub-shortcut-{Guid.NewGuid():N}.db");
        var store = new LayoutStore(path);
        var doc = store.Read();
        doc.Updates.Automatic = false;
        doc.ResumeNotifications = false;
        var spec = new HotkeySpec(HotkeySpec.Ctrl | HotkeySpec.Alt | HotkeySpec.Shift, 0x87); // F24
        doc.Hotkey = spec;
        doc.HotkeyTrigger = HotkeyTrigger.Release;
        var board = new BoardViewModel(doc, store, DemoCards.All, new TestReader());
        int reveals = 0;
        var hub = new HubWindow(board, _ => Task.FromResult(new LoginState(false, false, "Test")), () => reveals++)
            { ShowInTaskbar = false, Left = -30000, Top = -30000 };
        void Pump(int milliseconds, int? target = null)
        {
            var frame = new DispatcherFrame();
            var end = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(15) };
            long until = Environment.TickCount64 + milliseconds;
            end.Tick += (_, _) =>
            {
                if (reveals == target || Environment.TickCount64 >= until) frame.Continue = false;
            };
            end.Start();
            try { Dispatcher.PushFrame(frame); }
            finally { end.Stop(); }
        }
        try
        {
            // Realize the settings controls before attaching the window hook and keeping the app hidden.
            hub.PreviewGotKeyboardFocus += (_, e) => e.Handled = true;
            hub.Show();
            ((Button)hub.FindName("SettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            hub.UpdateLayout();
            var save = Find<Button>(hub, b => b.Content as string == "保存快捷键")!;
            var toggle = Find<CheckBox>(hub, c => c.Content as string == "松开时触发")!;
            hub.Hide();
            hub.Start(login: true);
            Require(board.HotkeyStatus == "" && !hub.IsVisible, "isolated hidden registration: " + board.HotkeyStatus);
            var hwnd = new WindowInteropHelper(hub).Handle;
            void Signal(int id = 1, uint? key = null, uint? modifiers = null)
            {
                nint payload = (nint)(((key ?? spec.Key) << 16) | (modifiers ?? spec.Modifiers));
                Require(PostShortcutMessage(hwnd, NativeWindow.WmHotkey, id, payload), "post to isolated window only");
            }
            void Save(bool release)
            {
                Require(toggle.IsChecked == !release, "expected prior trigger mode");
                ((IToggleProvider)new CheckBoxAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)!).Toggle();
                Require(board.HotkeyOnRelease == release, "settings checkbox changes the trigger draft");
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(store.Read().HotkeyTrigger == (release ? HotkeyTrigger.Release : HotkeyTrigger.Press),
                    "settings save updates only isolated database");
            }
            Signal(id: 2);
            Signal(key: 0x86);
            Signal(modifiers: 0);
            Pump(150);
            Require(reveals == 0, "wrong ID, key and modifiers ignored");
            Signal();
            Signal();
            Pump(2500, target: 1);
            Pump(150);
            Require(reveals == 1, "WM_HOTKEY alone in release mode must produce exactly one delayed activation");
            Signal();
            hub.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Save(false);
            Pump(170);
            Require(reveals == 1, "reconfiguration cancels pending release");
            Signal();
            Pump(2500, target: 2);
            Require(reveals == 2, "press mode still activates");
            Save(true);
            Signal();
            Require(PostShortcutMessage(hwnd, RawShortcutInput.DeviceChangeMessage, 1, 0), "simulate queued keyboard arrival");
            Pump(2500, target: 3);
            Require(reveals == 3 && !hub.IsVisible && !hub.IsActive, "release restored, no foreground change requested");
            Signal();
            Require(PostShortcutMessage(hwnd, RawShortcutInput.DeviceChangeMessage, RawShortcutInput.DeviceRemoved, 0),
                "simulate device removal");
            Pump(170);
            Require(reveals == 3, "removal cancels pending release");

            using (var other = new HwndSource(new HwndSourceParameters("Hub shortcut conflict") { WindowStyle = 0 }))
            using (var owner = new GlobalHotkey(other.Handle))
            {
                var occupied = spec with { Key = 0x86 }; // F23
                Require(owner.TryChange(occupied, out var error), error ?? "reserve isolated conflict");
                board.HotkeyText = occupied.ToString();
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(board.HotkeyStatus.Contains("已被占用") && store.Read().Hotkey == spec &&
                    doc.HotkeyTrigger == HotkeyTrigger.Release, "failed save keeps original binding in SQLite");
                Signal();
                Pump(2500, target: 4);
                Require(reveals == 4, "failed save keeps the original release binding active");
            }
            Signal();
            hub.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            hub.Close();
            Pump(170);
            Require(reveals == 4, "no delayed activation after close");
            Console.WriteLine("PASS #33 hidden HubWindow, directed WM_HOTKEY, release fallback, mode change, press, conflict, SQLite and close");
        }
        finally
        {
            if (new WindowInteropHelper(hub).Handle != 0) hub.Close();
            File.Delete(path);
        }
    }
}
