using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using EdgeNotificationHub;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    private static void CheckSettingsFind()
    {
        var dir = Directory.CreateTempSubdirectory("HubFind-");
        var store = new LayoutStore(Path.Combine(dir.FullName, "layout.db"));
        var doc = store.Read();
        doc.Sections[0].Name = "PrivateFixtureSection";
        doc.Updates.Automatic = false;
        var reader = new TestReader();
        var board = new BoardViewModel(doc, store, DemoCards.All, reader);
        int startupWrites = 0;
        var hub = new HubWindow(board, value =>
        {
            if (value is not null) startupWrites++;
            return Task.FromResult(new LoginState(false, true, "offline fixture"));
        }) { ShowInTaskbar = false, Left = -30000, Top = -30000 };
        T Control<T>(string name) where T : FrameworkElement => (T)hub.FindName(name);
        var page = Control<ScrollViewer>("SettingsScroll");
        var query = Control<TextBox>("SettingsQuery");
        var results = Control<StackPanel>("SettingsResults");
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
        void Search(string term)
        {
            Click(Control<Button>("FindSettingsButton"));
            query.Text = term;
            Pump();
            Require(query.IsVisible && !page.IsVisible && Control<ScrollViewer>("SettingsResultsScroll").ScrollableWidth < 1,
                "search is local to the narrow settings panel");
        }
        Button Result(string label)
        {
            Require(results.Children.Count == 1 && results.Children[0] is Button { Content: string text } && text == label,
                "unique alias: " + label);
            return (Button)results.Children[0];
        }
        void At(string name)
        {
            var target = Control<FrameworkElement>(name);
            var y = target.TranslatePoint(new Point(), page).Y;
            Require(!query.IsVisible && !query.CanUndo && query.Text.Length == 0 && page.IsVisible &&
                y >= -1 && y < page.ActualHeight && board.SettingsOpen, "settings jump: " + name);
        }
        try
        {
            hub.Show();
            hub.Activate();
            Pump();
            Click(Control<Button>("SettingsButton"));
            foreach (var (width, height) in new[] { (280, 285), (420, 220) })
            {
                hub.Width = width;
                hub.Height = height;
                Pump();
                page.ScrollToVerticalOffset(95);
                Pump();
                var offset = page.VerticalOffset;
                Search("PrivateFixtureSection");
                Require(results.Children.Count == 0 && Control<TextBlock>("NoSettingsFound").IsVisible,
                    "a user-defined section cannot be searched");
                Press(Key.Escape);
                Require(board.SettingsOpen && page.IsVisible && offset > 0 && Math.Abs(page.VerticalOffset - offset) < 1,
                    "escape restores the previous scroll position");
                board.HotkeyText = "Ctrl+Alt+K";
                var saved = doc.Hotkey;
                var trigger = doc.HotkeyTrigger;
                var theme = doc.Theme;
                doc.Sizes.Side = new PanelSize(314, 685);
                doc.Sizes.Bar = new PanelSize(827, 305);
                Search("恢复默认");
                Require(results.Children.Count == 2, "both reset scopes are discoverable");
                query.Text = "快捷键 恢复默认";
                Pump();
                Click(Result("恢复默认快捷键"));
                At("DefaultHotkeyEntry");
                Require(board.HotkeyText == "Ctrl+Alt+K", "jump does not apply defaults");
                Click(Control<Button>("DefaultHotkeyEntry"));
                Require(board.HotkeyText == HotkeySpec.Default.ToString() && doc.Hotkey == saved &&
                    doc.HotkeyTrigger == trigger && ReferenceEquals(doc.Theme, theme) &&
                    doc.Sizes.Side == new PanelSize(314, 685) && doc.Sizes.Bar == new PanelSize(827, 305),
                    "hotkey draft leaves saved binding, trigger, theme and both size profiles alone");
                Search("恢复当前窗口尺寸");
                Click(Result("贴边与窗口尺寸"));
                At("SizeEntry");
                Require(doc.Sizes.Side == new PanelSize(314, 685) && doc.Sizes.Bar == new PanelSize(827, 305),
                    "locating size reset leaves both profiles intact");
                Search("强调色");
                Click(Result("主题与强调色"));
                At("ThemeEntry");
                var entry = Control<Button>("ThemeEntry");
                var preview = new ThemeDialog(new ThemePreferences()) { Owner = hub };
                try
                {
                    var resources = Application.Current.Resources;
                    foreach (bool daylight in new[] { true, false })
                    {
                        preview.RefreshPreview(daylight, false);
                        Pump();
                        var expected = HubTheme.Palette(new(), daylight);
                        Require(entry.Foreground is System.Windows.Media.SolidColorBrush brush &&
                            brush.Color == expected["Accent"] && entry.Background is System.Windows.Media.SolidColorBrush surface &&
                            surface.Color == expected["AccentTint"] && HubTheme.Contrast(brush.Color, surface.Color) >= 4.5,
                            "located theme entry follows preview with readable accent");
                    }
                }
                finally
                {
                    preview.Close();
                    HubTheme.Apply(Application.Current.Resources, doc.Theme);
                }
                Search("隐藏通知卡片正文");
                Click(Result("隐藏通知卡片正文"));
                At("HideToastPreviewsToggle");
                Require(!board.Notifications.HidePreviews, "settings jump does not change notification privacy");
                Search("扩展 重试");
                Click(Result("扩展卡片"));
                At("ExtensionEntry");
                Search("开机自启");
                Click(Result("登录 Windows 时启动"));
                At("LoginToggle");
                Search("GiThUb   通知");
                Click(Result("GitHub 通知"));
                At("GitHubEntry");
                Search("内置卡片");
                Click(Result("首页内置卡片"));
                Require(Control<Expander>("BuiltInOptions").IsExpanded, "built-in choices open on jump");
                At("BuiltInOptions");
                Search("紧凑");
                Require(query.IsKeyboardFocused, "find field has keyboard focus");
                Press(Key.Enter);
                At("CompactCardsToggle");
                Search("锁定布局");
                Click(Result("锁定卡片位置和尺寸"));
                At("LockCardsToggle");
                Search("通知权限");
                Click(Result("Windows 通知"));
                Require(Control<Expander>("NotificationOptions").IsExpanded &&
                    !board.Notifications.Enabled && reader.Requests == 0, "notification options without permission request");
                Search("同步");
                Click(Result("Todoist 待办"));
                At("TodoEntry");
                Search("静音");
                Click(Result("通知与静音规则"));
                At("MuteEntry");
                Search("检查更新");
                Click(Result("版本与更新"));
                At("UpdateEntry");
                Search("不存在的词");
                Click(Control<Button>("CancelFindSettings"));
                Require(page.IsVisible && results.Children.Count == 0, "cancel clears results");
            }
            Require(!board.CardsLocked && !board.CompactCards && !board.Extensions.Enabled && !board.Todo.Enabled && !board.GitHub.Open &&
                !board.Notifications.Enabled && reader.Requests == 0 && reader.Reads == 0 && startupWrites == 0 &&
                !doc.Updates.Automatic, "find never invokes the setting or integration");
            Console.WriteLine("PASS WPF settings reset scopes, draft isolation and extension retry lookup");
            Console.WriteLine("PASS integration #106+#112 settings jumps and simulated light/dark theme resources");
            Console.WriteLine("PASS #90 WPF settings search, narrow and short windows, keyboard, scroll restoration, aliases and privacy");
        }
        finally
        {
            hub.Close();
            SqliteConnection.ClearAllPools();
            dir.Delete(true);
        }
    }
}
