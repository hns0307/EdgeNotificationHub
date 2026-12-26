using System.Windows;
using System.Windows.Controls;
using EdgeNotificationHub;

internal static partial class Program
{
    private static void CheckLoginOwnership()
    {
        string install = System.IO.Path.GetFullPath("Hub Test");
        string executable = System.IO.Path.Combine(install, "EdgeNotificationHub.exe");
        Require(LoginStartup.MatchesInstallLocation(install, executable.ToUpperInvariant()) is true &&
            LoginStartup.MatchesInstallLocation(install + System.IO.Path.DirectorySeparatorChar, executable) is true &&
            LoginStartup.MatchesInstallLocation(install, System.IO.Path.Combine(install, "App", "EdgeNotificationHub.exe")) is false &&
            LoginStartup.MatchesInstallLocation("relative", executable) is null &&
            LoginStartup.MatchesInstallLocation(null, executable) is null &&
            LoginStartup.MatchesInstallLocation(install, null) is null,
            "distinguish installed, portable and indeterminate paths");
        string command = LoginStartup.Command(@"C:\Hub Test\EdgeNotificationHub.exe");
        Require(command == "\"C:\\Hub Test\\EdgeNotificationHub.exe\" --startup" &&
            LoginStartup.Inspect(command, null, null) is { Editable: true, Enabled: false } &&
            LoginStartup.Inspect(command, command, null).Enabled is true &&
            LoginStartup.Inspect(command, command, new byte[] { 2, 0, 0, 0 }).Enabled is true &&
            !LoginStartup.Inspect(command, "foreign", null).Editable &&
            !LoginStartup.Inspect(command, command, new byte[] { 3, 0, 0, 0 }).Editable &&
            !LoginStartup.Inspect(command, command, new byte[] { 2, 1, 0, 0 }).Editable &&
            !LoginStartup.PackageState(Windows.ApplicationModel.StartupTaskState.DisabledByUser).Editable &&
            LoginStartup.PackageState(Windows.ApplicationModel.StartupTaskState.Enabled).Enabled is true,
            "startup ownership, default off and Windows disable");
        Console.WriteLine("PASS #40 startup ownership and Windows disable states");
    }

    private static void CheckSettings(HubWindow hub, BoardViewModel board)
    {
        var opener = (Button)hub.FindName("SettingsButton");
        var settings = (ScrollViewer)hub.FindName("SettingsScroll");
        var cards = (ScrollViewer)hub.FindName("BoardScroll");
        void Click(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            hub.UpdateLayout();
        }
        foreach (var (width, height) in new[] { (280, 285), (420, 220) })
        {
            hub.Width = width;
            hub.Height = height;
            hub.UpdateLayout();
            Require(opener.IsVisible && !settings.IsVisible && cards.IsVisible, "settings entry");
            Click(opener);
            Require(settings.IsVisible && !cards.IsVisible && settings.ViewportHeight > 30 &&
                settings.ScrollableHeight > 0 && settings.ExtentWidth <= settings.ViewportWidth + 1, "narrow settings viewport");
            foreach (var label in new[] { "主题与强调色", "固定、置顶与透明度", "恢复当前窗口尺寸", "保存快捷键",
                "＋ 新增分区", "通知与静音规则  ›", "Todoist  ›", "选择可信扩展" })
            {
                var button = Find<Button>(settings, b => b.Content as string == label);
                Require(button is { IsVisible: true } && button.ActualWidth <= settings.ViewportWidth, "accessible setting " + label);
            }
            Require(((CheckBox)hub.FindName("LoginToggle")).IsVisible, "login switch visible");
            var input = (TextBox)hub.FindName("HotkeyInput");
            var original = board.Document.Hotkey;
            board.HotkeyText = "F14";
            Click(Find<Button>(settings, b => b.Content as string == "恢复默认")!);
            Require(board.HotkeyText == HotkeySpec.Default.ToString() && board.Document.Hotkey == original, "default is a draft");
            board.HotkeyText = "F15";
            Click(Find<Button>(settings, b => b.Content as string == "取消")!);
            Require(input.Text == original.ToString() && !input.IsReadOnly, "cancel restores binding");
            Require(Find<Button>(settings, b => b.Content as string == "录入快捷键") is not null, "capture entry");
            var capture = Find<Button>(settings, b => b.Content as string == "录入快捷键")!;
            if (hub.Activate())
            {
                void Press(System.Windows.Input.Key key)
                {
                    var press = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                        PresentationSource.FromVisual(hub)!, Environment.TickCount, key)
                        { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
                    input.RaiseEvent(press);
                }
                void ReleaseControl()
                {
                    input.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                        PresentationSource.FromVisual(hub)!, Environment.TickCount, System.Windows.Input.Key.LeftCtrl)
                        { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyUpEvent });
                }
                Click(capture);
                Require(input.IsKeyboardFocused && input.IsReadOnly, "record only in focused editor");
                // A routed event does not alter the OS keyboard state. Seed the held-key
                // preview, then release it without injecting any physical system input.
                if (System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.None)
                {
                    board.HotkeyText = "Ctrl+…";
                    Require(input.Text == "Ctrl+…", "modifier preview reached the recording field");
                    ReleaseControl();
                    Require(input.Text == "请按键…" && input.IsReadOnly && board.Document.Hotkey == original,
                        "released modifier must leave an empty preview while recording stays active");
                    Console.WriteLine("PASS #33 WPF modifier release clears the recording preview");
                }
                else Console.WriteLine("SKIP modifier release while a physical modifier is pressed");
                Press(System.Windows.Input.Key.Escape);
                Require(!input.IsReadOnly && input.Text == original.ToString() && board.SettingsOpen, "Esc cancels only recording");
                Click(capture);
                capture.Focus();
                Require(!input.IsReadOnly, "blur ends recording");
                Click(capture);
                Press(System.Windows.Input.Key.F14);
                ReleaseControl();
                Require(!input.IsReadOnly && input.Text.EndsWith("F14") && board.Document.Hotkey == original, "capture without saving");
                Click(Find<Button>(settings, b => b.Content as string == "取消")!);
                Console.WriteLine("PASS WPF focus, synthetic F14, Esc and blur");
            }
            else Console.WriteLine("SKIP focus-dependent capture: test window not activated");
            settings.ScrollToBottom();
            hub.UpdateLayout();
            Require(settings.VerticalOffset > 0, "settings can scroll");
            Click(Find<Button>(hub, b => b.IsVisible && b.Content as string == "返回")!);
            Require(!board.SettingsOpen && cards.IsVisible && opener.IsVisible, "return from settings");
        }
        Console.WriteLine("PASS WPF settings at 280x285 and 420x220, integrations, scroll and return");
    }
}
