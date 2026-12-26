using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using EdgeNotificationHub;
using Windows.ApplicationModel;

internal static partial class Program
{
    private static void CheckLoginEntry()
    {
        CheckLoginOwnership();
        var path = Path.Combine(Path.GetTempPath(), $"hub-login-{Guid.NewGuid():N}.db");
        var store = new LayoutStore(path);
        var board = new BoardViewModel(store.Read(), store, DemoCards.All);
        int reads = 0;
        var writes = new List<bool>();
        string command = LoginStartup.Command(@"C:\Hub Test\EdgeNotificationHub.exe");
        var off = LoginStartup.Inspect(command, null, null);
        var on = LoginStartup.Inspect(command, command, null);
        var pending = new TaskCompletionSource<LoginState>();
        var reply = pending.Task;
        Task<LoginState> Update(bool? enable)
        {
            // Activation may issue another read, never another write.
            if (enable is bool value) writes.Add(value);
            else reads++;
            return reply;
        }
        // Use the real settings page and toggle, without starting services or registering a hotkey.
        var hub = new HubWindow(board, Update) { ShowInTaskbar = false, Left = -30000, Top = -30000, Width = 320, Height = 380 };
        try
        {
            hub.Show();
            hub.UpdateLayout();
            var toggle = (CheckBox)hub.FindName("LoginToggle");
            var hint = (TextBlock)hub.FindName("LoginHint");
            var action = (IToggleProvider)new CheckBoxAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)!;
            bool Indeterminate() => !toggle.IsEnabled && action.ToggleState == ToggleState.Indeterminate &&
                toggle.Template.FindName("Dot", toggle) is FrameworkElement { HorizontalAlignment: HorizontalAlignment.Center };
            void Click(Button button)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                hub.UpdateLayout();
            }
            void OpenSettings()
            {
                if (board.SettingsOpen) Click(Find<Button>(hub, b => b.IsVisible && b.Content is "返回")!);
                Click((Button)hub.FindName("SettingsButton"));
            }
            void Complete(LoginState state)
            {
                pending.SetResult(state);
                // Let the WPF continuation run at its normal priority before asserting.
                hub.Dispatcher.Invoke(() => { }, DispatcherPriority.Normal);
            }
            bool Shows(LoginState state) => toggle.IsChecked == state.Enabled && toggle.IsEnabled == state.Editable &&
                hint.Text == state.Message;
            Require(reads == 0 && writes.Count == 0, "startup switch untouched before opening settings");
            hub.Dispatcher.Invoke(OpenSettings, DispatcherPriority.Normal);
            Require(Indeterminate() && hint.Text.Contains("正在检查"), "pending read is not an off state");
            Complete(off);
            Require(reads > 0 && writes.Count == 0 && toggle.IsVisible && Shows(off), "read only, default off");
            reply = Task.FromResult(on);
            action.Toggle();
            Require(writes is [true] && Shows(on), "enable exactly once");
            reply = Task.FromResult(off);
            action.Toggle();
            Require(writes is [true, false] && Shows(off), "disable exactly once");

            pending = new TaskCompletionSource<LoginState>();
            reply = pending.Task;
            hub.Dispatcher.Invoke(action.Toggle, DispatcherPriority.Normal);
            Require(Indeterminate() && hint.Text.Contains("正在请求"),
                "do not show enabled before Windows confirms");
            OpenSettings();
            Require(writes is [true, false, true] && !toggle.IsEnabled, "reopen cannot duplicate an in-flight request");
            var denied = LoginStartup.PackageState(StartupTaskState.DisabledByUser);
            Complete(denied);
            Require(Shows(denied) && writes is [true, false, true], "Windows denial locks toggle without an inverse request");

            try { action.Toggle(); throw new InvalidOperationException("disabled switch accepted a toggle"); }
            catch (ElementNotEnabledException) { }

            var forced = LoginStartup.PackageState(StartupTaskState.EnabledByPolicy);
            reply = Task.FromResult(forced);
            OpenSettings();
            Require(Shows(forced) && writes is [true, false, true], "policy change refreshes without writing");

            reply = Task.FromResult(on);
            OpenSettings();
            Require(Shows(on), "editable after policy lifted");
            pending = new TaskCompletionSource<LoginState>();
            reply = pending.Task;
            hub.Dispatcher.Invoke(action.Toggle, DispatcherPriority.Normal);
            Require(Indeterminate() && hint.Text.Contains("正在关闭"), "wait for disable confirmation");
            Complete(LoginStartup.Unverified);
            Require(Indeterminate() && Shows(LoginStartup.Unverified), "unverified does not mean disabled");
            reply = Task.FromResult(on);
            OpenSettings();
            Require(Shows(on) && writes is [true, false, true, false],
                "reopen reads actual state without retrying failed disable");
        }
        finally { hub.Close(); File.Delete(path); }
        Console.WriteLine("PASS #40 WPF login settings with isolated desktop and package responses");
    }
}
