using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using EdgeNotificationHub;
using Drag = GongSolutions.Wpf.DragDrop.DragDrop;
using IDropInfo = GongSolutions.Wpf.DragDrop.IDropInfo;

internal static partial class Program
{
    // Supply drop coordinates without moving the user's pointer or entering an OS drag loop.
    private class SectionDrop : DispatchProxy
    {
        internal ListBox Target = null!;
        internal HubCard Card = null!;
        internal DragDropEffects Effect;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "get_Data" => Card,
            "get_VisualTarget" => Target,
            "get_DropPosition" => new Point(),
            "set_Effects" => Effect = (DragDropEffects)args![0]!,
            "set_DropTargetAdorner" => null,
            _ => throw new NotSupportedException(method?.Name)
        };
    }

    private static void CheckSectionEntry()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hub-sections-{Guid.NewGuid():N}.db");
        var store = new LayoutStore(path);
        var doc = store.Read();
        var clock = new TestClock();
        var issue = new ToastItem("github", "GitHub", 1, clock.Now, "team/main#3");
        var mail = new ToastItem("mail", "Outlook", 2, clock.Now, "Local test mail");
        var muted = new ToastItem("chat", "Chat", 3, clock.Now, "Muted");
        var win = new TestReader { Items = [issue, mail, muted] };
        doc.ResumeNotifications = doc.RemoveOnRead = true;
        doc.Updates.Automatic = false;
        doc.Placement.Edge = DockEdge.Right;
        doc.Sections[0].Vertical.Reverse();
        doc.HorizontalCards["tasks"] = new(185, 120);
        doc.VerticalCards["tasks"] = new(190, 108);
        var board = new BoardViewModel(doc, store, DemoCards.All, win, clock);
        board.UpdatePlacement(false);
        var center = board.Notifications;
        center.ResumeAsync().GetAwaiter().GetResult();
        var section = board.Sections[0];
        var chat = center.Rows.Single(r => r.Name == "Chat");
        board.AddSectionCommand.Execute(null);
        var hidden = board.Sections.Last();
        board.MoveCard(section, hidden, section.Cards.Single(c => c.Id == chat.Key), 0);
        center.SetRule(chat, null);
        section.Name = "我的工作与项目消息 · 用于检查超长标题在窄窗口中的省略";
        board.AddSectionCommand.Execute(null);
        var empty = board.Sections.Last();
        var hub = new HubWindow(board) { ShowInTaskbar = false, Left = -30000, Top = -30000, Width = 280, Height = 360 };
        void Pump()
        {
            hub.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            hub.UpdateLayout();
        }
        Button Header(SectionViewModel vm) => Find<Button>(hub, b => b.Name == "SectionHeading" && b.DataContext == vm)!;
        ListBox List(SectionViewModel vm) => Find<ListBox>(hub, b => b.DataContext == vm)!;
        void Click(SectionViewModel vm)
        {
            var peer = new ButtonAutomationPeer(Header(vm));
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)!).Invoke();
            Pump();
        }
        void Press(Key key)
        {
            var button = Header(section);
            foreach (var ev in new[] { Keyboard.KeyDownEvent, Keyboard.KeyUpEvent })
                button.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(button)!,
                    Environment.TickCount, key) { RoutedEvent = ev });
            Pump();
        }
        void SectionAction(string label, bool mouse = false, SectionViewModel? target = null)
        {
            var button = Header(target ?? section);
            if (mouse)
                button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
                    { RoutedEvent = UIElement.MouseRightButtonUpEvent });
            else
                button.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(button)!,
                    Environment.TickCount, Key.Apps) { RoutedEvent = Keyboard.KeyDownEvent });
            Pump();
            Require(hub.ActiveActionMenu is { IsOpen: true } active && active.PlacementTarget == button,
                "section menu belongs to the heading");
            var menu = hub.ActiveActionMenu!;
            var command = menu.Items.OfType<MenuItem>().Single(m => m.Header as string == label);
            command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.IsOpen = false;
            Pump();
        }
        void CheckFolded(int cards, int unread)
        {
            var header = Header(section);
            var badge = Find<Border>(header, b => b.Name == "SectionUnread")!;
            var centerPoint = header.TranslatePoint(new Point(header.ActualWidth / 2, header.ActualHeight / 2), hub);
            var hit = hub.InputHitTest(centerPoint) as DependencyObject;
            Require(hit != null && (hit == header || header.IsAncestorOf(hit)) && header.IsTabStop && header.Focusable &&
                !List(section).IsVisible && !Drag.GetIsDropTarget(List(section)) && !Drag.GetIsDragSource(List(section)) &&
                AutomationProperties.GetItemStatus(header) == "已折叠" &&
                AutomationProperties.GetName(header) == $"{section.Name}，{cards} 张卡片，{unread} 条未读" &&
                Find<TextBlock>(header, t => t.Text == $"({cards})") is { IsVisible: true, ActualWidth: > 0 } &&
                badge.IsVisible == (unread > 0) && ((TextBlock)badge.Child).Text == unread.ToString(),
                $"folded header, card count {cards}, unread {unread}, no hidden drop target");
        }
        try
        {
            hub.PreviewGotKeyboardFocus += (_, e) => e.Handled = true;
            // Mirror RefreshDisplays without registering a shortcut or starting background services.
            hub.ConfigureResizeGrips(doc.Placement.Edge);
            hub.Show();
            Pump();
            Require(JsonSerializer.Deserialize<SectionLayout>("{}")!.IsExpanded && empty.IsExpanded &&
                List(section).IsVisible && !board.Horizontal && Drag.GetIsDropTarget(List(empty)), "legacy and new sections start open");
            string Orders() => JsonSerializer.Serialize(new { section.Model.Horizontal, section.Model.Vertical,
                doc.HorizontalCards, doc.VerticalCards, doc.NotificationRules });
            string before = Orders();
            int reads = win.Reads;
            SectionAction("只展开此分区", mouse: true);
            Require(section.IsExpanded && board.Sections.Skip(1).All(s => !s.IsExpanded) &&
                store.Read().Sections.Count(s => s.IsExpanded) == 1, "right click isolates the selected section");
            SectionAction("只展开此分区");
            SectionAction("撤销上次批量调整");
            Require(board.Sections.All(s => s.IsExpanded) && !board.CanUndoExpansion,
                "a no-op does not overwrite the last useful undo");
            SectionAction("全部折叠");
            CheckFolded(4, 2);
            Require(store.Read().Sections.All(s => !s.IsExpanded) &&
                board.Sections.All(s => !Drag.GetIsDropTarget(List(s))), "collapsed sections persist without drop targets");
            var viewport = (ScrollViewer)hub.FindName("BoardScroll");
            var bottom = Header(empty);
            bottom.BringIntoView();
            Pump();
            Require(AutomationProperties.GetAcceleratorKey(bottom) == "Shift+F10" &&
                AutomationProperties.GetHelpText(bottom).Contains("批量"), "announce the keyboard menu");
            SectionAction("全部展开", target: empty);
            double y = Header(empty).TranslatePoint(new Point(), viewport).Y;
            Require(y >= -1 && y + Header(empty).ActualHeight <= viewport.ActualHeight + 1,
                "expanding earlier rows must keep the invoking header in view");
            viewport.ScrollToTop();
            Pump();
            Require(Orders() == before && win.Reads == reads && win.RemovalAttempts == 0 &&
                center.UnreadCount == 2 && board.CanUndoExpansion, "batch actions are layout-only");
            Click(section);
            Require(!board.CanUndoExpansion, "individual toggle invalidates previous batch");
            CheckFolded(4, 2);
            Require(board.Sections[1].IsExpanded && !hub.CardDetails && !store.Read().Sections[0].IsExpanded &&
                win.Reads == reads && center.UnreadCount == 2 && Orders() == before, "fold saves only its own state");
            var scroll = (ScrollViewer)hub.FindName("BoardScroll");
            Require(scroll.ScrollableWidth < 1 && Header(section).ActualWidth <= scroll.ViewportWidth + 1,
                "long name fits the narrow board");
            Press(Key.Enter);
            Require(List(section).IsVisible && Drag.GetIsDropTarget(List(section)), "Enter expands and restores drop zone");
            Press(Key.Space);
            CheckFolded(4, 2);
            section.Name = "收件箱";
            var fresh = new BoardViewModel(store.Read(), store, DemoCards.All, new TestReader(), clock);
            Require(!fresh.Sections[0].IsExpanded && fresh.Sections[0].Name == "收件箱" &&
                fresh.Sections[1].IsExpanded && fresh.Sections.Last().IsExpanded, "restart preserves collapsed section after rename");

            win.Items = [issue, mail, muted, mail with { Id = 4 }];
            center.TickAsync().GetAwaiter().GetResult();
            Pump();
            CheckFolded(4, 3);
            center.SetGitHubThreads([new("a", "team/main", 3, false, "synthetic", clock.Now)]);
            Pump();
            CheckFolded(3, 3);
            Require(center.UnreadCount == 2 && center.Rows.Single(r => r.Name == "Chat").Visible == false,
                "GitHub thread counted once and mute retained");
            hub.Width = 690;
            hub.Height = 240;
            doc.Placement.Edge = DockEdge.Top;
            hub.ConfigureResizeGrips(doc.Placement.Edge);
            board.UpdatePlacement(false);
            Pump();
            CheckFolded(3, 3);
            Require(board.Horizontal && Header(section).ActualWidth < 200 && Orders() == before,
                "bar releases horizontal space without changing orders, sizes or mute rules");
            Click(section);
            Require(List(section).IsVisible && Orders() == before && win.Requests == 0 && win.Removes == 0 &&
                center.UnreadCount == 2 && center.RemoveOnRead, "expand is presentation only");
            Console.WriteLine("PASS #55 WPF section controls, keyboard, narrow/bar layouts, SQLite reload, synthetic dedup and no read or removal");

            var info = DispatchProxy.Create<IDropInfo, SectionDrop>();
            var drop = (SectionDrop)info;
            drop.Card = section.Cards.Single(c => c.Id == "tasks");
            drop.Target = List(empty);
            var handler = Drag.GetDropHandler(drop.Target)!;
            Button Delete(SectionViewModel target) => Find<Button>(hub, b => b.IsVisible &&
                b.Command == board.DeleteSectionCommand && b.CommandParameter == target)!;
            void Invoke(Button button)
            {
                ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
                Pump();
            }
            void SetLock(bool value)
            {
                ((Button)hub.FindName("SettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump();
                var toggle = (CheckBox)hub.FindName("LockCardsToggle");
                Require(toggle.IsVisible && toggle.IsChecked == !value, "lock switch in settings, default off");
                var remove = Delete(section);
                ((IToggleProvider)new CheckBoxAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)!).Toggle();
                Pump();
                if (value)
                {
                    Require(!remove.IsEnabled && hidden.Cards.Count == 0 && !Delete(hidden).IsEnabled &&
                        Delete(empty).IsEnabled, "lock protects visible and muted card slots but permits empty sections");
                    string saved = JsonSerializer.Serialize(store.Read().Sections);
                    board.DeleteSectionCommand.Execute(section);
                    board.DeleteSectionCommand.Execute(hidden);
                    Invoke(Find<Button>(hub, b => b.Command == board.AddSectionCommand)!);
                    var spare = board.Sections.Last();
                    Invoke(Delete(spare));
                    Require(!board.Sections.Contains(spare) && JsonSerializer.Serialize(store.Read().Sections) == saved,
                        "stale delete commands cannot move locked cards and a genuinely empty section can be deleted");
                }
                else
                {
                    Require(remove.IsEnabled && Delete(hidden).IsEnabled, "unlock immediately enables section removal");
                    Invoke(Delete(hidden));
                    var target = store.Read().Sections.Single(s => s.Id == empty.Model.Id);
                    Require(!board.Sections.Contains(hidden) && target.Horizontal.Contains(chat.Key) && target.Vertical.Contains(chat.Key),
                        "unlock restores moving a muted card to its neighbor in both orders");
                    Console.WriteLine("PASS #59 WPF section deletion, muted card slots, late commands, empty section and unlock");
                }
                Find<Button>(hub, b => b.IsVisible && b.Content as string == "返回")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump();
                Require(board.CardsLocked == value && store.Read().CardsLocked == value, "lock persists");
            }
            SetLock(true);
            var item = Find<ListBoxItem>(List(section), i => ReferenceEquals(i.Content, drop.Card))!;
            var grip = Find<Thumb>(item, g => g.Tag as string == "Both")!;
            Require(!grip.IsVisible && !Drag.GetIsDragSource(List(section)) && !Drag.GetIsDropTarget(drop.Target), "locked surfaces");
            handler.DragOver(info);
            handler.Drop(info);
            grip.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            grip.RaiseEvent(new DragDeltaEventArgs(20, 20) { RoutedEvent = Thumb.DragDeltaEvent });
            grip.RaiseEvent(new DragCompletedEventArgs(20, 20, false) { RoutedEvent = Thumb.DragCompletedEvent });
            hub.ResetCard(item, drop.Card);
            Require(drop.Effect == DragDropEffects.None && empty.Cards.Count == 0 && Orders() == before, "no stale move, resize or reset");
            scroll.ScrollToRightEnd();
            Pump();
            Require(scroll.HorizontalOffset > 0, "locked board still scrolls");
            SectionAction("全部折叠");
            Require(board.Sections.All(s => !s.IsExpanded) && board.CardsLocked && board.Horizontal,
                "locked horizontal board supports batch folding");
            SectionAction("撤销上次批量调整");
            Require(section.IsExpanded && empty.IsExpanded && Orders() == before, "undo restores the locked horizontal layout");
            Console.WriteLine("PASS #86 WPF section menus, persistence, no-op undo, unread badges and locked horizontal layout");
            scroll.ScrollToLeftEnd();
            Pump();
            Click(section);
            CheckFolded(3, 3);
            Click(section);
            var gitHub = Find<ListBoxItem>(List(section), i => i.Content is HubCard { Id: "github" })!;
            gitHub.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(gitHub)!,
                Environment.TickCount, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Pump();
            Require(board.GitHub.Open && center.UnreadCount == 2, "locked cards still open");
            Find<Button>(hub, b => b.IsVisible && b.Content as string == "返回")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            SetLock(false);
            Require(grip.IsVisible && Drag.GetIsDragSource(List(section)) && Drag.GetIsDropTarget(drop.Target) &&
                Orders() == before, "unlock restores controls");
            Console.WriteLine("PASS #59 lock, SQLite, blocked move/resize/reset, scroll, fold, open and unlock");

            handler.DragOver(info);
            Require(drop.Effect == DragDropEffects.Move, "open empty section accepts a drag");
            Click(empty);
            handler.DragOver(info);
            handler.Drop(info);
            Require(drop.Effect == DragDropEffects.None && empty.Cards.Count == 0 && Orders() == before,
                "stale drop after collapse cannot move cards");
            Click(empty);
            Click(section);
            handler.DragOver(info);
            handler.Drop(info);
            Require(drop.Effect == DragDropEffects.None && empty.Cards.Count == 0 && Orders() == before,
                "a stale drag from a collapsed source cannot move cards");
            Click(section);
            handler.DragOver(info);
            handler.Drop(info);
            Require(empty.Cards.Single() == drop.Card && !section.Cards.Contains(drop.Card) && !hub.IsActive,
                "reopening an empty section restores its drop zone");
            Console.WriteLine("PASS #55 real drop handler rejects a collapsed source or target, then accepts the reopened target");

            Click(section);
            CheckFolded(2, 3);
            center.SetGitHubThreads([]);
            foreach (var row in center.Rows.Where(row => row.Visible).ToArray()) center.MarkRead(row);
            Pump();
            CheckFolded(3, 0);
            Click(section);
            Require(center.UnreadCount == 0 && win.Removes == 0 && store.Read().Sections[0].IsExpanded,
                "no stale badge, no notification removal and expansion persisted");
            Console.WriteLine("PASS #55 folded counts react to synthetic source and read changes, zero badge hidden");

            // Model a layout with an empty first section, where new extension cards arrive.
            var first = new SectionViewModel(new(), board);
            SectionAction("全部折叠");
            Require(board.CanUndoExpansion, "undo available before a structural change");
            doc.Sections.Insert(0, first.Model);
            board.Sections.Insert(0, first);
            Require(!board.CanUndoExpansion, "structural changes invalidate stale undo");
            board.CardsLocked = true;
            Invoke((Button)hub.FindName("SettingsButton"));
            var deleteFirst = Delete(first);
            Require(deleteFirst.IsEnabled, "empty first section starts removable");
            board.ReplaceExtensionCards([new("ext:sample", CardKind.Extension, "test", "sample", "local", [])]);
            Pump();
            Require(deleteFirst.IsVisible && !deleteFirst.IsEnabled && store.Read().Sections[0].Horizontal.Contains("ext:sample"),
                "an incoming card disables the existing delete button before leaving settings");
            Console.WriteLine("PASS #59 new card protects an empty section while settings stay open");
        }
        finally { hub.Close(); File.Delete(path); }
    }
}
