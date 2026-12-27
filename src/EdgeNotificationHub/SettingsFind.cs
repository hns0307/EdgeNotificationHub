using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace EdgeNotificationHub;

public partial class HubWindow
{
    private double settingsFindOffset;

    // Index only the built-in labels and aliases. Do not walk data-bound text
    // such as notification previews, account names or user-defined sections.
    private (string Label, string Aliases, FrameworkElement Target)[] SettingsTopics() =>
    [
        ("主题与强调色", "外观 颜色 配色 明暗 theme color", ThemeEntry),
        ("固定、置顶与透明度", "窗口 显示 pin opacity", DisplayEntry),
        ("登录 Windows 时启动", "开机启动 开机自启 自启动 自动启动 登录启动 startup login", LoginToggle),
        ("贴边与窗口尺寸", "位置 大小 恢复默认 恢复当前窗口尺寸 重置窗口 解除贴边 dock size", SizeEntry),
        ("卡片排列", "横排 竖排 自动 布局 layout", LayoutEntry),
        ("快捷键录入与触发", "热键 按下 松开 快捷键录制 hotkey shortcut", HotkeyInput),
        ("恢复默认快捷键", "热键 重置 默认组合 hotkey reset", DefaultHotkeyEntry),
        ("首页内置卡片", "选择卡片 显示卡片 隐藏卡片 项目待办 GitHub Codex 额度 系统状态 widgets", BuiltInOptions),
        ("竖排卡片紧凑显示", "布局 密度 紧凑模式 单行 compact", CompactCardsToggle),
        ("锁定卡片位置和尺寸", "布局锁定 锁定布局 拖动 缩放 lock", LockCardsToggle),
        ("新增与管理分区", "卡片 删除 改名 重命名 分区排序 上移 下移 section", AddSectionEntry),
        ("Windows 通知", "通知权限 系统通知 监听 已读移除 诊断 测试 notification", NotificationOptions),
        ("隐藏通知卡片正文", "预览 隐私 摘要 屏幕共享 preview privacy", HideToastPreviewsToggle),
        ("通知与静音规则", "消息 关闭 静音 恢复 mute", MuteEntry),
        ("GitHub 通知", "仓库 未读 收件箱 issue pull request", GitHubEntry),
        ("Todoist 待办", "项目 任务同步 待办事项 todo", TodoEntry),
        ("额度", "用量 Codex Dot quota usage", UsageEntry),
        ("版本与更新", "下载 检查更新 检查新版本 预发布 自动更新 update version", UpdateEntry),
        ("扩展卡片", "插件 选择可信扩展 刷新 停止 超时 重试 extension plugin", ExtensionEntry)
    ];

    private void FindSettingsClick(object sender, RoutedEventArgs e) => BeginSettingsFind();
    private void CancelFindClick(object sender, RoutedEventArgs e) => EndSettingsFind();

    private void BeginSettingsFind()
    {
        if (!SettingsFinder.IsVisible)
        {
            settingsFindOffset = SettingsScroll.VerticalOffset;
            SettingsHeading.Visibility = SettingsScroll.Visibility = Visibility.Collapsed;
            SettingsFinder.Visibility = Visibility.Visible;
            FilterSettings();
        }
        SettingsQuery.Focus();
        SettingsQuery.SelectAll();
    }

    private void SettingsQueryChanged(object sender, TextChangedEventArgs e)
    {
        if (SettingsFinder?.IsVisible == true) FilterSettings();
    }

    private void FilterSettings()
    {
        var words = SettingsQuery.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        SettingsResults.Children.Clear();
        foreach (var (label, aliases, target) in SettingsTopics())
        {
            string terms = label + " " + aliases;
            if (!words.All(word => terms.Contains(word, StringComparison.OrdinalIgnoreCase))) continue;
            var button = new Button
            {
                Content = label, Tag = target, Style = (Style)FindResource("QuietButton"),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            button.Click += (_, _) => EndSettingsFind(target);
            SettingsResults.Children.Add(button);
        }
        NoSettingsFound.Visibility = SettingsResults.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SettingsResultsScroll.ScrollToTop();
    }

    private bool HandleSettingsFindKey(KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            BeginSettingsFind();
        else if (!SettingsFinder.IsVisible) return false;
        else if (e.Key == Key.Escape) EndSettingsFind();
        else if (SettingsQuery.IsKeyboardFocused && e.Key is Key.Enter or Key.Down)
        {
            if (SettingsResults.Children.Count > 0 && SettingsResults.Children[0] is Button first)
            {
                if (e.Key == Key.Enter) EndSettingsFind((FrameworkElement)first.Tag);
                else first.Focus();
            }
        }
        else return false;
        e.Handled = true;
        return true;
    }

    private void EndSettingsFind(FrameworkElement? target = null, bool restore = true)
    {
        SettingsFinder.Visibility = Visibility.Collapsed;
        SettingsQuery.Clear();
        SettingsResults.Children.Clear();
        SettingsHeading.Visibility = SettingsScroll.Visibility = Visibility.Visible;
        if (!restore) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (closing || !board.SettingsOpen || SettingsFinder.IsVisible) return;
            if (target is null)
            {
                FindSettingsButton.Focus();
                SettingsScroll.ScrollToVerticalOffset(settingsFindOffset);
                return;
            }
            if (target is Expander group) group.IsExpanded = true;
            if (target.IsEnabled) target.Focus();
            if (target is Expander)
            {
                // A full expanded group can be taller than the panel. Anchor its
                // heading after expansion and focus have updated the layout.
                SettingsScroll.UpdateLayout();
                double y = target.TranslatePoint(new Point(), SettingsScroll).Y;
                SettingsScroll.ScrollToVerticalOffset(SettingsScroll.VerticalOffset + y - 6);
            }
            else target.BringIntoView();
        }, DispatcherPriority.Loaded);
    }
}
