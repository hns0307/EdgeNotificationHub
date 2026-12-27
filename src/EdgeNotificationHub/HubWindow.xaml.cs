using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace EdgeNotificationHub;

public partial class HubWindow : Window
{
    private readonly BoardViewModel board;
    private readonly Func<bool?, Task<LoginState>> updateLogin;
    private readonly DispatcherTimer pointerTimer;
    private readonly DispatcherTimer themeTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private ThemeDialog? activeThemeDialog;
    private bool themeDialogOpen => activeThemeDialog is not null;
    private bool extensionPromptOpen;
    private bool displayDialogOpen;
    private int? opacityPreview;

    private WindowLook SavedWindowLook => board.Document.WindowLook ?? new();
    private readonly DispatcherTimer slideTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly TranslateTransform slideOffset = new();
    private EdgeMotion motion;
    private double slideProgress = 1;
    private bool collapsing;
    private readonly DispatcherTimer notificationTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer systemTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private Func<ISystemSampler>? createSampler;
    private ISystemSampler? sampler;
    private long sampleGeneration;
    private readonly CancellationTokenSource windowLifetime = new();
    private bool sampling;
    private HwndSource? source;
    private GlobalHotkey? hotkey;
    private RawShortcutInput? rawShortcut;
    private HotkeyTrigger activeHotkeyTrigger;
    private bool recordingHotkey;
    private int hotkeyGeneration;
    private readonly Action onHotkey;
    private EdgeStrip? strip;
    private DisplayArea? display;
    private ResizeDrag? resize;
    private readonly Dictionary<ResizeEdge, Thumb> resizeGrips = [];
    private bool moving;
    private bool updateQueued;
    private bool closing;
    private long? pointerLeftAt;
    private long keepOpenUntil;
    private readonly CardGesture cardGesture = new();
    private ContextMenu? actionMenu;
    internal ContextMenu? ActiveActionMenu => actionMenu;
    private BoardReturn? boardReturn;
    private sealed record PageVisit(PanelPage Page, FrameworkElement? Anchor, double Offset, string? CardId, ToastKey? Message, int NotificationPage);
    private readonly List<PageVisit> visits = [];
    private bool backCandidate;
    private bool restoringCardFocus;

    public static readonly DependencyProperty DetailCardProperty = DependencyProperty.Register(
        nameof(DetailCard), typeof(HubCard), typeof(HubWindow), new PropertyMetadata(null));
    public HubCard? DetailCard { get => (HubCard?)GetValue(DetailCardProperty); private set => SetValue(DetailCardProperty, value); }

    public static readonly DependencyProperty CardDetailsProperty = DependencyProperty.Register(
        nameof(CardDetails), typeof(bool), typeof(HubWindow), new PropertyMetadata(false));
    public bool CardDetails { get => (bool)GetValue(CardDetailsProperty); private set => SetValue(CardDetailsProperty, value); }

    private enum PanelPage { Board, Settings, Notifications, GitHub, Usage, System, Taskbar, Card }
    private sealed record BoardReturn(FrameworkElement? Focus, ScrollViewer? Row, double RowX, double X, double Y);
    private PanelPage CurrentPage => board.SettingsOpen ? PanelPage.Settings : board.Notifications.Open ? PanelPage.Notifications : board.GitHub.Open ? PanelPage.GitHub :
        board.Usage.Open ? PanelPage.Usage : board.Monitor.Open ? PanelPage.System :
        board.Taskbar.Open ? PanelPage.Taskbar : CardDetails ? PanelPage.Card : PanelPage.Board;

    private sealed record ResizeDrag(Thumb Grip, DisplayArea Display, DockEdge Edge, ResizeEdge Handle,
        PixelRect Start, PixelPoint Origin)
    {
        internal PixelRect Preview { get; set; } = Start;
    }

    internal HubWindow(BoardViewModel board, Func<bool?, Task<LoginState>>? updateLogin = null, Action? onHotkey = null)
    {
        this.board = board;
        this.onHotkey = onHotkey ?? (() => Reveal(activate: true, graceMilliseconds: 2800));
        this.updateLogin = updateLogin ?? LoginStartup.UpdateAsync;
        InitializeComponent();
        PreviewMouseRightButtonDown += (_, e) => backCandidate = CanGoBack(e.OriginalSource as DependencyObject);
        MouseRightButtonUp += (_, e) =>
        {
            bool go = backCandidate && !e.Handled && CanGoBack(e.OriginalSource as DependencyObject);
            backCandidate = false;
            if (!go) return;
            GoBack();
            e.Handled = true;
        };
        Deactivated += (_, _) => FinishRecording(null);
        Activated += async (_, _) => { if (board.SettingsOpen) await RefreshLoginAsync(); };
        Binding.AddTargetUpdatedHandler(this, CardUpdated);
        CreateResizeGrips();
        DockVisual.RenderTransform = slideOffset;
        slideTimer.Tick += (_, _) => AdvanceSlide();
        board.PropertyChanged += BoardLockChanged;
        board.Notifications.PropertyChanged += NotificationSessionChanged;
        DataContext = board;
        ApplyWindowLook();
        pointerTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(65)
        };
        pointerTimer.Tick += PointerTick;
        themeTimer.Tick += (_, _) =>
        {
            if (activeThemeDialog is { } preview) preview.RefreshPreview();
            else HubTheme.Apply(Application.Current.Resources, board.Document.Theme ?? new());
        };
        notificationTimer.Tick += async (_, _) =>
        {
            board.RetryPendingSave();
            await board.Notifications.TickAsync();
        };
        systemTimer.Tick += (_, _) => RefreshVisibleCards();
        updateTimer.Tick += async (_, _) => await board.Updates.CheckAsync(false, windowLifetime.Token);
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && !closing)
            {
                systemTimer.Start();
                RefreshVisibleCards();
            }
            else
            {
                systemTimer.Stop();
                RetireSampling();
            }
        };
    }

    private bool checkingLogin;
    private async void ChangeLoginStartup(object sender, RoutedEventArgs e)
    {
        if (board.SettingsOpen && LoginToggle.IsEnabled)
            await RefreshLoginAsync(LoginToggle.IsChecked);
    }

    private async Task RefreshLoginAsync(bool? enable = null)
    {
        if (checkingLogin) return;
        checkingLogin = true;
        LoginToggle.IsEnabled = false;
        var response = updateLogin(enable);
        // A package can wait for Windows consent. The checkbox already toggled at this point.
        if (!response.IsCompleted)
        {
            LoginToggle.IsChecked = null;
            LoginHint.Text = enable switch
            {
                true => "正在请求 Windows 开启登录启动…",
                false => "正在关闭登录启动…",
                null => "正在检查登录启动状态…"
            };
        }
        var state = await response;
        LoginToggle.IsChecked = state.Enabled;
        LoginToggle.IsEnabled = state.Editable;
        LoginHint.Text = state.Message;
        checkingLogin = false;
    }

    internal void ShowIfHidden()
    {
        if (!IsVisible && !closing) Reveal(activate: false, graceMilliseconds: 2800);
    }

    internal void Start(bool login = false)
    {
        StartMonitoring(() => new SystemSampler());
        nint handle = new WindowInteropHelper(this).EnsureHandle();
        source = HwndSource.FromHwnd(handle);
        source.AddHook(WindowMessage);
        hotkey = new GlobalHotkey(handle);
        rawShortcut = new RawShortcutInput(handle);
        rawShortcut.Released += DispatchHotkey;
        bool registered = ConfigureHotkey(board.Document.Hotkey, board.Document.HotkeyTrigger, out string? error);
        if (!registered && !login)
        {
            ShowPage(PanelPage.Settings, SettingsButton);
            Dispatcher.BeginInvoke(() => HotkeyInput.BringIntoView(), DispatcherPriority.Loaded);
        }
        board.HotkeyStatus = error ?? "";
        RefreshDisplays();
        if (board.IsDocked && (login || !board.Document.Placement.Pinned && registered))
            Collapse();
        else if (!login)
            Reveal(activate: false, graceMilliseconds: registered ? 650 : 8000);
        pointerTimer.Start();
        themeTimer.Start();
        notificationTimer.Start();
        _ = board.Notifications.ResumeAsync();
        updateTimer.Start();
        _ = board.Updates.CheckAsync(false, windowLifetime.Token);
    }

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == NativeWindow.WmHotkey && hotkey?.Matches(wParam) == true &&
            hotkey.Current is { } current && (uint)((lParam >> 16) & 0xffff) == current.Key &&
            (uint)(lParam & 0xf) == current.Modifiers)
        {
            // RegisterHotKey may swallow the keydown even when the editor has focus.
            if (recordingHotkey && HotkeyInput.IsKeyboardFocused)
                FinishRecording(current);
            else if (!recordingHotkey)
            {
                if (activeHotkeyTrigger == HotkeyTrigger.Press) DispatchHotkey();
                else rawShortcut?.Confirm(current);
            }
            handled = true;
        }
        else if (message == RawShortcutInput.InputMessage && rawShortcut is { Enabled: true } &&
                 hotkey?.Current is { } configured && activeHotkeyTrigger == HotkeyTrigger.Release)
        {
            if (recordingHotkey) rawShortcut.Reset();
            else if (rawShortcut.Process(lParam, configured)) DispatchHotkey();
            // Leave WM_INPUT unhandled so Windows can release the raw input packet.
        }
        else if (message == RawShortcutInput.DeviceChangeMessage && wParam == RawShortcutInput.DeviceRemoved &&
                 rawShortcut is { Enabled: true })
        {
            // Registration can queue arrival notices for existing keyboards after the first hotkey.
            hotkeyGeneration++;
            rawShortcut.Reset();
        }
        else if (message is NativeWindow.WmDpiChanged or NativeWindow.WmDisplayChange ||
                 (message == NativeWindow.WmSettingChange && wParam is 0 or 47))
        {
            if (!updateQueued && !closing)
            {
                updateQueued = true;
                Dispatcher.BeginInvoke(() =>
                {
                    updateQueued = false;
                    if (!moving && !closing)
                    {
                        RefreshDisplays();
                        if (resize is { } drag && drag.Display != display)
                            drag.Grip.CancelDrag();
                        UpdateGeometry();
                    }
                }, DispatcherPriority.Loaded);
            }
        }
        return 0;
    }

    private void DispatchHotkey()
    {
        int generation = hotkeyGeneration;
        Dispatcher.BeginInvoke(() =>
        {
            if (!closing && !recordingHotkey && generation == hotkeyGeneration) onHotkey();
        });
    }

    private bool ConfigureHotkey(HotkeySpec spec, HotkeyTrigger trigger, out string? error)
    {
        // Validate before registering either raw input or a system-wide key.
        if (!spec.Supported || !Enum.IsDefined(trigger))
        {
            error = "保存的快捷键或触发方式无效，未注册。请重新录入并保存。";
            return false;
        }
        bool hadRaw = rawShortcut!.Enabled;
        if (trigger == HotkeyTrigger.Release && !rawShortcut.Enable(out error)) return false;
        if (!hotkey!.TryChange(spec, out error))
        {
            if (!hadRaw) rawShortcut.Dispose();
            return false;
        }
        hotkeyGeneration++;
        activeHotkeyTrigger = trigger;
        if (trigger == HotkeyTrigger.Release) rawShortcut.Reset();
        else rawShortcut.Dispose();
        return true;
    }

    private void RefreshDisplays() => RefreshDisplays(NativeWindow.Displays());

    private void RefreshDisplays(IReadOnlyList<DisplayArea> displays)
    {
        if (displays.Count > 0)
        {
            display = DockGeometry.Resolve(displays, board.Document.Placement.Monitor);
            var bounds = ExpandedBounds(display);
            board.UpdatePlacement(bounds.Width < display.Pixels(500));
            ConfigureResizeGrips(board.Document.Placement.Edge);
        }
    }

    private PixelRect ExpandedBounds(DisplayArea target)
    {
        var placement = board.Document.Placement;
        return DockGeometry.Expanded(target, placement, board.Document.Sizes.For(placement.Edge));
    }

    private PixelRect StripBounds(DisplayArea target)
    {
        var placement = board.Document.Placement;
        return DockGeometry.Strip(target, placement, board.Document.Sizes.For(placement.Edge));
    }

    private void UpdateGeometry()
    {
        if (display is null || source is null)
            return;
        if (IsVisible && resize is null)
            NativeWindow.Place(source.Handle, ExpandedBounds(display), Topmost);
        if (strip?.IsVisible == true)
            strip.Place(StripBounds(display));
    }

    private void Reveal(bool activate, int graceMilliseconds)
    {
        if (closing || moving || resize is not null)
            return;

        pointerLeftAt = null;
        keepOpenUntil = Environment.TickCount64 + graceMilliseconds;
        if (!IsVisible)
        {
            if (display is not null && source is not null)
                NativeWindow.Place(source.Handle, ExpandedBounds(display), Topmost);
            if (!board.IsDocked || board.Document.Placement.Pinned)
                ApplySlide(1);
            Show();
        }
        strip?.Hide();
        UpdateGeometry();
        StartSlide(expand: true);
        if (activate)
            Activate();
    }

    private void Collapse()
    {
        if (display is null || collapsing)
            return;
        pointerLeftAt = null;
        if (!IsVisible)
        {
            ApplySlide(0);
            FinishCollapse();
            return;
        }
        StartSlide(expand: false);
    }

    private void StartSlide(bool expand)
    {
        double target = expand ? 1 : 0;
        if (slideTimer.IsEnabled && motion.To == target)
            return;
        collapsing = !expand;
        slideTimer.Stop();
        if (!SystemParameters.ClientAreaAnimation || !board.IsDocked || slideProgress == target)
        {
            ApplySlide(target);
            if (!expand) FinishCollapse();
            return;
        }
        motion = new EdgeMotion(slideProgress, target, Environment.TickCount64);
        slideTimer.Start();
    }

    private void AdvanceSlide()
    {
        long now = Environment.TickCount64;
        ApplySlide(motion.At(now));
        if (!motion.Finished(now)) return;
        slideTimer.Stop();
        if (collapsing) FinishCollapse();
    }

    private void ApplySlide(double progress)
    {
        slideProgress = progress;
        var (x, y) = EdgeMotion.Offset(board.Document.Placement.Edge, progress);
        slideOffset.X = x;
        slideOffset.Y = y;
        var look = opacityPreview is { } preview ? SavedWindowLook with { OpacityPercent = preview } : SavedWindowLook;
        Opacity = look.EffectiveOpacity(progress);
    }

    private void FinishSlideForInteraction()
    {
        collapsing = false;
        slideTimer.Stop();
        ApplySlide(1);
    }

    private void FinishCollapse()
    {
        collapsing = false;
        if (display is null || closing) return;
        if (strip is null)
        {
            strip = new EdgeStrip();
            strip.MouseEnter += (_, _) =>
            {
                if (!NativeWindow.LeftButtonDown) Reveal(activate: false, graceMilliseconds: 0);
            };
        }
        strip.ShowAt(StripBounds(display));
        Hide();
    }

    private void PointerTick(object? sender, EventArgs e)
    {
        if (closing || moving || resize is not null || cardDrag is not null || board.SettingsOpen ||
            themeDialogOpen || extensionPromptOpen || displayDialogOpen || actionMenu?.IsOpen == true ||
            !board.IsDocked || display is null)
            return;
        bool visible = IsVisible;
        var target = DockGeometry.HoverBounds(display, board.Document, visible, !visible && NativeWindow.LeftButtonDown);
        if (target is not { } hover || !NativeWindow.TryCursor(out var cursor))
            return;
        if (!visible || collapsing)
        {
            if (hover.Contains(cursor))
                Reveal(activate: false, graceMilliseconds: 0);
            return;
        }
        long now = Environment.TickCount64;
        if (now < keepOpenUntil || board.Notifications.Busy || hover.Contains(cursor) ||
            IsMouseCaptureWithin || NativeWindow.LeftButtonDown)
        {
            pointerLeftAt = null;
            return;
        }
        pointerLeftAt ??= now;
        if (now - pointerLeftAt >= 650)
            Collapse();
    }

    private void GripPressed(object sender, MouseButtonEventArgs e)
    {
        if (source is null || display is not { } origin || resize is not null || e.LeftButton != MouseButtonState.Pressed ||
            !NativeWindow.TryBounds(source.Handle, out var before))
            return;

        e.Handled = true;
        FinishSlideForInteraction();
        moving = true;
        try
        {
            DragMove();
        }
        finally
        {
            moving = false;
        }
        if (closing) return;

        // DragMove can dispatch a display change while geometry updates are suspended.
        var displays = NativeWindow.Displays();
        if (NativeWindow.TryBounds(source.Handle, out var panel) && panel != before &&
            NativeWindow.TryCursor(out var cursor) && board.Document.TryMovePanel(origin, displays, panel, cursor))
            board.Save();
        RefreshDisplays(displays);
        UpdateGeometry();
        pointerLeftAt = null;
    }

    private void CreateResizeGrips()
    {
        ResizeEdge[] handles =
        [
            ResizeEdge.Left, ResizeEdge.Top, ResizeEdge.Right, ResizeEdge.Bottom,
            ResizeEdge.Left | ResizeEdge.Top, ResizeEdge.Right | ResizeEdge.Top,
            ResizeEdge.Left | ResizeEdge.Bottom, ResizeEdge.Right | ResizeEdge.Bottom
        ];
        foreach (var handle in handles)
        {
            var grip = new Thumb { Style = (Style)FindResource("ResizeGrip"), Tag = handle };
            System.Windows.Automation.AutomationProperties.SetName(grip, $"缩放：{handle}");
            grip.DragStarted += ResizeStarted;
            grip.DragDelta += ResizeMoved;
            grip.DragCompleted += ResizeCompleted;
            resizeGrips.Add(handle, grip);
            ResizeSurface.Children.Add(grip);
        }
    }

    internal void ConfigureResizeGrips(DockEdge edge)
    {
        if (source is not null) NativeWindow.SetPanelCorners(source.Handle, edge == DockEdge.None);
        const int border = 8, corner = 13;
        var allowed = DockGeometry.AllowedResizeEdges(edge);
        bool IsFree(ResizeEdge e) => allowed.HasFlag(e);
        PanelContent.Margin = new Thickness(IsFree(ResizeEdge.Left) ? border : 1,
            IsFree(ResizeEdge.Top) ? border : 1, IsFree(ResizeEdge.Right) ? border : 1,
            IsFree(ResizeEdge.Bottom) ? border : 1);
        foreach (var (handle, grip) in resizeGrips)
        {
            bool left = handle.HasFlag(ResizeEdge.Left), right = handle.HasFlag(ResizeEdge.Right);
            bool top = handle.HasFlag(ResizeEdge.Top), bottom = handle.HasFlag(ResizeEdge.Bottom);
            bool x = left || right, y = top || bottom;
            grip.Visibility = IsFree(handle) ? Visibility.Visible : Visibility.Collapsed;
            grip.HorizontalAlignment = left ? HorizontalAlignment.Left :
                right ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
            grip.VerticalAlignment = top ? VerticalAlignment.Top :
                bottom ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
            grip.Width = x ? (y ? corner : border) : double.NaN;
            grip.Height = y ? (x ? corner : border) : double.NaN;
            grip.Margin = x == y ? new Thickness(0) : x
                ? new Thickness(0, IsFree(ResizeEdge.Top) ? corner : 0, 0, IsFree(ResizeEdge.Bottom) ? corner : 0)
                : new Thickness(IsFree(ResizeEdge.Left) ? corner : 0, 0, IsFree(ResizeEdge.Right) ? corner : 0, 0);
            grip.Cursor = x && y ? (left == top ? Cursors.SizeNWSE : Cursors.SizeNESW) :
                x ? Cursors.SizeWE : Cursors.SizeNS;
        }
    }

    private void ResizeStarted(object sender, DragStartedEventArgs e)
    {
        if (moving || closing || display is null || source is null ||
            !NativeWindow.TryBounds(source.Handle, out var bounds) || !NativeWindow.TryCursor(out var cursor) ||
            sender is not Thumb { Tag: ResizeEdge handle } grip)
            return;

        FinishSlideForInteraction();
        resize = new ResizeDrag(grip, display, board.Document.Placement.Edge, handle, bounds, cursor);
        pointerLeftAt = null;
    }

    private void ResizeMoved(object sender, DragDeltaEventArgs e)
    {
        if (resize is not { } drag || source is null || !NativeWindow.TryCursor(out var cursor))
            return;

        var delta = new PixelPoint(cursor.X - drag.Origin.X, cursor.Y - drag.Origin.Y);
        var next = DockGeometry.Resize(drag.Display, drag.Edge, drag.Start, drag.Handle, delta);
        if (drag.Preview == next)
            return;
        drag.Preview = next;
        NativeWindow.Place(source.Handle, next);
    }

    private void ResizeCompleted(object sender, DragCompletedEventArgs e)
    {
        if (resize is not { } drag)
            return;
        resize = null;
        var displays = NativeWindow.Displays();
        if (!e.Canceled)
        {
            // Use the same screen coordinates as the live preview on mixed-DPI displays.
            var final = NativeWindow.TryCursor(out var cursor)
                ? DockGeometry.Resize(drag.Display, drag.Edge, drag.Start, drag.Handle,
                    new PixelPoint(cursor.X - drag.Origin.X, cursor.Y - drag.Origin.Y))
                : drag.Preview;
            if (board.Document.TryResizePanel(drag.Display, displays, drag.Start, final))
                board.Save();
        }
        pointerLeftAt = null;
        RefreshDisplays(displays);
        UpdateGeometry();
    }

    private void BoardLockChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BoardViewModel.CardsLocked) && board.CardsLocked)
            CancelCardResize();
    }

    private bool CancelCardResize()
    {
        if (cardDrag is not { } card) return false;
        // CancelDrag can complete synchronously. Ignore that event and any late mouse-up.
        cardDrag = null;
        card.Grip.CancelDrag();
        ApplyCardSize(card.Item);
        return true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (board.Taskbar.Open && !recordingHotkey && e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            WindowSearch.Focus();
            WindowSearch.SelectAll();
            e.Handled = true;
            return;
        }
        if (recordingHotkey && HotkeyInput.IsKeyboardFocused)
        {
            RecordHotkeyKey(e);
            return;
        }
        if (board.SettingsOpen && HandleSettingsFindKey(e)) return;
        if (board.Notifications.Open && board.Notifications.InList && !ToastScope.IsDropDownOpen)
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                ToastQuery.Focus();
                ToastQuery.SelectAll();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape && (board.Notifications.Filtering || ToastQuery.Text.Length != 0))
            {
                ResetToastFilter();
                e.Handled = true;
                return;
            }
        }
        if (e.Key == Key.Escape && ToastScope.IsDropDownOpen) { base.OnPreviewKeyDown(e); return; }
        if (e.Key == Key.Escape && CancelCardResize())
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && resize is null && CurrentPage != PanelPage.Board)
        {
            GoBack();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && resize is { } drag)
        {
            drag.Grip.CancelDrag();
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    internal void ApplyWindowLook()
    {
        Topmost = SavedWindowLook.Topmost;
        ApplySlide(slideProgress);
    }

    private void DisplayClick(object sender, RoutedEventArgs e)
    {
        FinishSlideForInteraction();
        displayDialogOpen = true;
        try
        {
            var dialog = new WindowLookDialog(SavedWindowLook, board.IsDocked, board.Document.Placement.Pinned, value =>
            {
                opacityPreview = value;
                ApplySlide(slideProgress);
            }) { Owner = this };
            if (dialog.ShowDialog() == true)
            {
                board.Document.WindowLook = dialog.Selection;
                if (board.IsDocked) board.Document.Placement.Pinned = dialog.Pinned;
                RefreshDisplays();
                board.Save();
            }
        }
        finally
        {
            displayDialogOpen = false;
            opacityPreview = null;
            pointerLeftAt = null;
            ApplyWindowLook();
            UpdateGeometry();
        }
    }

    private void ThemeClick(object sender, RoutedEventArgs e)
    {
        FinishSlideForInteraction();
        var original = board.Document.Theme ?? new();
        try
        {
            var dialog = activeThemeDialog = new ThemeDialog(original) { Owner = this };
            if (dialog.ShowDialog() == true)
            {
                board.Document.Theme = dialog.Selection;
                board.Save();
            }
        }
        finally
        {
            activeThemeDialog = null;
            pointerLeftAt = null;
            HubTheme.Apply(Application.Current.Resources, board.Document.Theme ?? new());
        }
    }

    private void ResetSizeClick(object sender, RoutedEventArgs e)
    {
        board.Document.Sizes.Set(board.Document.Placement.Edge, null);
        RefreshDisplays();
        UpdateGeometry();
        board.Save();
    }

    private void DetachClick(object sender, RoutedEventArgs e)
    {
        var placement = board.Document.Placement;
        FinishSlideForInteraction();
        placement.Edge = DockEdge.None;
        placement.Pinned = false;
        placement.X = placement.Y = 0.5;
        RefreshDisplays();
        UpdateGeometry();
        board.Save();
    }

    private void SettingsClick(object sender, RoutedEventArgs e)
    {
        FinishSlideForInteraction();
        ShowPage(PanelPage.Settings, SettingsButton);
        SettingsScroll.ScrollToTop();
    }

    private void UpdateNoticeVisibility(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true) board.Updates.RememberShown();
    }

    private void UpdateLater(object sender, RoutedEventArgs e) => board.Updates.Dismiss(later: true);

    private void ViewUpdate(object sender, RoutedEventArgs e)
    {
        board.Updates.Dismiss(later: false);
        SettingsClick(sender, e);
        Dispatcher.BeginInvoke(() => UpdateOptions.BringIntoView(), DispatcherPriority.Loaded);
    }

    private async void CheckUpdates(object sender, RoutedEventArgs e) =>
        await board.Updates.CheckAsync(true, windowLifetime.Token);

    private void OpenReleaseNotes(object sender, RoutedEventArgs e) => board.Updates.Open(download: false);
    private void DownloadUpdate(object sender, RoutedEventArgs e) => board.Updates.Open(download: true);

    private void SettingsTodoClick(object sender, RoutedEventArgs e)
    {
        if (board.FindCard("tasks") is { } task) OpenCard(task, (FrameworkElement)sender);
    }

    private async void ChooseExtensionClick(object sender, RoutedEventArgs e)
    {
        extensionPromptOpen = true;
        FinishSlideForInteraction();
        try
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择已信任的 Hub 卡片扩展",
                Filter = "Windows 扩展程序 (*.exe)|*.exe",
                Multiselect = false, CheckFileExists = true
            };
            if (dialog.ShowDialog(this) != true) return;
            if (MessageBox.Show(this, "扩展会以当前 Windows 用户权限运行，Hub 不会对它进行沙箱限制。仅运行你信任的程序。是否继续？",
                    "运行卡片扩展", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
                await board.Extensions.Select(dialog.FileName);
        }
        finally { extensionPromptOpen = false; pointerLeftAt = null; }
    }

    private async void RefreshExtensionClick(object sender, RoutedEventArgs e)
    {
        await board.Extensions.Refresh();
        // The user can leave Settings and open a card from the previous snapshot
        // while the extension is running. Keep details tied to the same card ID.
        if (closing || DetailCard is not { Kind: CardKind.Extension } previous) return;
        DetailCard = board.Sections.SelectMany(s => s.Cards).FirstOrDefault(c => c.Id == previous.Id);
        if (DetailCard is null) GoBack();
    }

    private void StopExtensionClick(object sender, RoutedEventArgs e) => board.Extensions.Stop();

    private void SaveHotkeyClick(object sender, RoutedEventArgs e) => SaveHotkey();

    private string beforeRecording = "";

    private void RecordHotkeyClick(object sender, RoutedEventArgs e)
    {
        if (!HotkeyInput.Focus()) return;
        beforeRecording = board.HotkeyText;
        hotkeyGeneration++;
        recordingHotkey = true;
        HotkeyInput.IsReadOnly = true;
        rawShortcut?.Reset();
        board.HotkeyText = "请按键…";
        board.HotkeyStatus = "按下组合键或功能键，Esc 取消。无法识别的 Fn 不会录入。";
    }

    private void HotkeyLostFocus(object sender, KeyboardFocusChangedEventArgs e) => FinishRecording(null);

    private void FinishRecording(HotkeySpec? choice)
    {
        if (!recordingHotkey) return;
        recordingHotkey = false;
        HotkeyInput.IsReadOnly = false;
        rawShortcut?.Reset(choice is { } recorded && hotkey?.Current?.Key == recorded.Key ? recorded.Key : null);
        board.HotkeyText = choice?.ToString() ?? beforeRecording;
        board.HotkeyStatus = choice is null ? "已取消录入，原绑定不变。" : $"已录入 {choice}，请保存后生效。";
    }

    private void CancelHotkeyClick(object sender, RoutedEventArgs e)
    {
        FinishRecording(null);
        board.HotkeyText = board.Document.Hotkey.EditorText;
        board.HotkeyOnRelease = board.Document.HotkeyTrigger == HotkeyTrigger.Release;
        board.HotkeyStatus = hotkey?.Current is not null ? "" : "已取消，当前没有可用绑定。";
    }

    private void DefaultHotkeyClick(object sender, RoutedEventArgs e)
    {
        FinishRecording(null);
        board.HotkeyText = HotkeySpec.Default.ToString();
        board.HotkeyStatus = "已填入默认组合，触发方式不变。请保存后生效。";
    }

    private static uint RecordingModifiers() =>
        RecordingModifiers(Keyboard.Modifiers, Keyboard.IsKeyDown(Key.LWin), Keyboard.IsKeyDown(Key.RWin));

    internal static uint RecordingModifiers(ModifierKeys mods, bool leftWin, bool rightWin)
    {
        // WPF's Keyboard.Modifiers reports Ctrl, Alt and Shift, but omits the Windows keys.
        if (leftWin || rightWin) mods |= ModifierKeys.Windows;
        return (mods.HasFlag(ModifierKeys.Alt) ? HotkeySpec.Alt : 0) | (mods.HasFlag(ModifierKeys.Control) ? HotkeySpec.Ctrl : 0) |
            (mods.HasFlag(ModifierKeys.Shift) ? HotkeySpec.Shift : 0) | (mods.HasFlag(ModifierKeys.Windows) ? HotkeySpec.Win : 0);
    }

    private bool UpdateModifierPreview(Key key, uint mask)
    {
        if (key is not (Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin))
            return false;
        board.HotkeyText = mask == 0 ? "请按键…" : new HotkeySpec(mask, 0).ModifierPrefix + "…";
        return true;
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        if (recordingHotkey && HotkeyInput.IsKeyboardFocused &&
            UpdateModifierPreview(e.Key == Key.System ? e.SystemKey : e.Key, RecordingModifiers()))
        {
            e.Handled = true;
            return;
        }
        base.OnPreviewKeyUp(e);
    }

    private void RecordHotkeyKey(KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape) { FinishRecording(null); return; }
        if (e.IsRepeat) return;
        uint mask = RecordingModifiers();
        if (UpdateModifierPreview(key, mask)) return;
        var choice = new HotkeySpec(mask, (uint)KeyInterop.VirtualKeyFromKey(key));
        if (!choice.Supported)
        {
            board.HotkeyStatus = "此键不能用作全局快捷键。请换组合，或按 Esc 取消。";
            return;
        }
        FinishRecording(choice);
    }

    private void HotkeyEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        SaveHotkey();
        e.Handled = true;
    }

    private void SaveHotkey()
    {
        FinishRecording(null);
        if (!HotkeySpec.TryParse(board.HotkeyText, out var next))
        {
            board.HotkeyStatus = board.HotkeyText.Trim().Equals("Fn", StringComparison.OrdinalIgnoreCase)
                ? "Windows 没有通用 Fn 键码；能录到的键才可绑定。请改用如 F13 或 Ctrl+Alt+Space。"
                : "此组合不受支持。可试 Ctrl+Alt+Space、Ctrl+F9 或 F13。";
            return;
        }
        var trigger = board.HotkeyOnRelease ? HotkeyTrigger.Release : HotkeyTrigger.Press;
        if (!ConfigureHotkey(next, trigger, out string? error))
        {
            board.HotkeyStatus = error + (hotkey!.Current is { } previous ? $" 当前仍可用 {previous}。" : "");
            return;
        }
        board.Document.Hotkey = next;
        board.Document.HotkeyTrigger = trigger;
        board.HotkeyText = next.ToString();
        board.ShowSavedShortcut();
        board.Save();
    }

    private static void CommitSectionName(TextBox box)
    {
        BindingExpression? binding = box.GetBindingExpression(TextBox.TextProperty);
        binding?.UpdateSource();
        binding?.UpdateTarget();
    }

    private void MoveSectionClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SectionViewModel section } button)
            MoveSectionRow(section, button.Name == "MoveSectionUp" ? -1 : 1, button.Name);
    }

    private void MoveSectionRow(SectionViewModel section, int delta, string focusName)
    {
        if (!board.MoveSection(section, delta)) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!board.SettingsOpen || closing || !SettingsScroll.IsVisible) return;
            var control = FindInVisualTree<Control>(SettingsScroll, c => c.DataContext == section &&
                c.Name == focusName && c.IsEnabled) ??
                FindInVisualTree<TextBox>(SettingsScroll, t => t.DataContext == section && t.Name == "SectionNameEditor");
            control?.Focus();
            control?.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void SectionNameKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.Modifiers == ModifierKeys.Alt && key is Key.Up or Key.Down &&
            sender is TextBox { DataContext: SectionViewModel section } editor)
        {
            e.Handled = true;
            if (board.CardsLocked) return;
            CommitSectionName(editor);
            MoveSectionRow(section, key == Key.Up ? -1 : 1, editor.Name);
            return;
        }
        if (e.Key != Key.Enter)
            return;
        CommitSectionName((TextBox)sender);
        e.Handled = true;
    }

    private void CardRowWheel(object sender, MouseWheelEventArgs e)
    {
        var row = (ScrollViewer)sender;
        double delta = e.Delta / (double)Mouse.MouseWheelDeltaForOneLine * 56;
        double offset = Math.Clamp(row.HorizontalOffset - delta, 0, row.ScrollableWidth);
        if (offset != row.HorizontalOffset)
            row.ScrollToHorizontalOffset(offset);
        else if (BoardScroll.ScrollableHeight > 0)
            BoardScroll.ScrollToVerticalOffset(BoardScroll.VerticalOffset - delta);
        else if (board.IsBar)
            BoardScroll.ScrollToHorizontalOffset(BoardScroll.HorizontalOffset - delta);
        e.Handled = true;
    }

    private void CardBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        // Preserve the drop location while the mouse selects a partially visible card.
        if (restoringCardFocus || (board.Horizontal && Mouse.LeftButton == MouseButtonState.Pressed))
            e.Handled = true;
    }

    private static T? Ancestor<T>(DependencyObject? element) where T : DependencyObject
    {
        for (DependencyObject? p = element; p is not null;)
        {
            if (p is T match) return match;
            p = p is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(p) : LogicalTreeHelper.GetParent(p);
        }
        return null;
    }

    private void CardPointerDown(object sender, MouseButtonEventArgs e)
    {
        cardGesture.Clear();
        if (Ancestor<Thumb>(e.OriginalSource as DependencyObject) is not null) return;
        if (sender is ListBoxItem item && item.Content is HubCard &&
            Ancestor<ButtonBase>(e.OriginalSource as DependencyObject) is null)
            cardGesture.Arm(item, e.GetPosition(this));
    }

    private void CardPointerMove(object sender, MouseEventArgs e) =>
        cardGesture.Move(e.GetPosition(this), e.LeftButton == MouseButtonState.Pressed,
            SystemParameters.MinimumHorizontalDragDistance, SystemParameters.MinimumVerticalDragDistance);

    private void CardPointerUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem item && cardGesture.Release(item, e.GetPosition(this),
                SystemParameters.MinimumHorizontalDragDistance, SystemParameters.MinimumVerticalDragDistance) &&
            item.Content is HubCard card && Ancestor<ButtonBase>(e.OriginalSource as DependencyObject) is null)
        {
            OpenCard(card, item);
            e.Handled = true;
        }
    }

    private void SectionContext(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Button { DataContext: SectionViewModel section } button) return;
        e.Handled = true;
        ShowSectionMenu(button, section);
    }

    // F10 normally arrives as WM_SYSKEYDOWN, so WPF puts it in SystemKey.
    internal static bool IsMenuShortcut(Key key, Key systemKey, ModifierKeys modifiers)
    {
        var actual = key == Key.System ? systemKey : key;
        return actual == Key.Apps || (actual == Key.F10 && modifiers == ModifierKeys.Shift);
    }

    private void SectionKeyboard(object sender, KeyEventArgs e)
    {
        if (!IsMenuShortcut(e.Key, e.SystemKey, e.KeyboardDevice.Modifiers)) return;
        if (sender is not Button { DataContext: SectionViewModel section } button) return;
        e.Handled = true;
        if (!e.IsRepeat) ShowSectionMenu(button, section);
    }

    private void ShowSectionMenu(Button button, SectionViewModel section)
    {
        var actions = new List<(string Label, Action Run)>
        {
            ("只展开此分区", () =>
            {
                if (board.Sections.Contains(section)) board.SetSectionsExpanded(s => s == section);
            }),
            ("全部折叠", () => board.SetSectionsExpanded(_ => false)),
            ("全部展开", () => board.SetSectionsExpanded(_ => true))
        };
        if (board.CanUndoExpansion) actions.Add(("撤销上次批量调整", board.UndoExpansion));
        // Expanding earlier sections can push the invoking heading off screen.
        Action KeepInView(Action change) => () =>
        {
            change();
            Dispatcher.BeginInvoke(() =>
            {
                if (button.IsVisible && button.DataContext == section) button.BringIntoView();
            }, DispatcherPriority.Loaded);
        };
        ShowActionMenu(button, actions.Select(action => (action.Label, KeepInView(action.Run))));
    }

    private void CardKeyboard(object sender, KeyEventArgs e)
    {
        if (sender is not ListBoxItem { Content: HubCard card } item ||
            Ancestor<ButtonBase>(e.OriginalSource as DependencyObject) is not null) return;
        if (e.Key == Key.Enter) { OpenCard(card, item); e.Handled = true; }
        else if (IsMenuShortcut(e.Key, e.SystemKey, e.KeyboardDevice.Modifiers))
        {
            e.Handled = true;
            if (!e.IsRepeat) ShowCardMenu(card, item);
        }
    }

    private void CardContext(object sender, MouseButtonEventArgs e)
    {
        cardGesture.Clear();
        if (cardDrag is not null || Ancestor<Thumb>(e.OriginalSource as DependencyObject) is not null) return;
        if (sender is not ListBoxItem { Content: HubCard card } item) return;
        ShowCardMenu(card, item);
        e.Handled = true;
    }

    internal void ShowCardMenu(HubCard card, ListBoxItem item)
    {
        item.IsSelected = true;
        var actions = new List<(string Label, Action Run)> { ("打开", () => OpenCard(card, item)) };
        if (card.Kind == CardKind.Notifications && board.Notifications.Rows.FirstOrDefault(row => row.Key == card.Id) is { } sourceRow)
        {
            if (sourceRow.HasUnread) actions.Add((NotificationCenter.ReadAllLabel, () => board.Notifications.MarkRead(sourceRow)));
            var mute = board.Notifications.QuickMute;
            actions.Add((mute.ActionLabel, () => board.Notifications.SetRule(sourceRow, mute.Duration)));
            actions.Add((NotificationCenter.DisableLabel, () => board.Notifications.SetRule(sourceRow, null)));
        }
        if (!board.CardsLocked) actions.Add(("恢复卡片默认尺寸", () => ResetCard(item, card)));
        ShowActionMenu(item, actions, OrderMenu(card), MoveMenu(card));
    }

    private MenuItem? OrderMenu(HubCard card)
    {
        if (board.CardsLocked || board.SourceOf(card) is not { IsExpanded: true } source ||
            source.Cards.Count < 2) return null;
        bool horizontal = board.Horizontal;
        var snapshot = source.Cards.ToArray();
        int from = Array.FindIndex(snapshot, c => ReferenceEquals(c, card));
        if (from < 0) return null;
        var menu = new MenuItem { Header = "区内排序" };
        menu.SetResourceReference(ForegroundProperty, "Ink");
        void Add(string label, int to)
        {
            var option = new MenuItem { Header = label };
            option.SetResourceReference(ForegroundProperty, "Ink");
            option.Click += (_, _) =>
            {
                if (!board.ReorderVisible(source, horizontal, snapshot, from, to)) return;
                Dispatcher.BeginInvoke(() =>
                {
                    if (closing || CurrentPage != PanelPage.Board || !source.IsExpanded) return;
                    var item = FindInVisualTree<ListBoxItem>(BoardScroll, i => ReferenceEquals(i.Content, card));
                    if (item is null) return;
                    item.IsSelected = true;
                    item.BringIntoView();
                    item.Focus();
                }, DispatcherPriority.Loaded);
            };
            menu.Items.Add(option);
        }
        if (from > 1) Add("移到首位", 0);
        if (from > 0) Add("前移一位", from - 1);
        if (from < snapshot.Length - 1) Add("后移一位", from + 1);
        if (from < snapshot.Length - 2) Add("移到末位", snapshot.Length - 1);
        return menu;
    }

    private MenuItem? MoveMenu(HubCard card)
    {
        if (board.CardsLocked || board.Sections.Count < 2 || board.SourceOf(card) is not { } source)
            return null;

        var move = new MenuItem { Header = "移到分区" };
        move.SetResourceReference(ForegroundProperty, "Ink");
        for (int i = 0; i < board.Sections.Count; i++)
        {
            var target = board.Sections[i];
            if (target == source) continue;
            string label = $"{i + 1} · {(target.IsExpanded ? "" : "已折叠 · ")}{target.Name}";
            var option = new MenuItem
            {
                Header = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 184 },
                ToolTip = label
            };
            System.Windows.Automation.AutomationProperties.SetName(option, label);
            option.SetResourceReference(ForegroundProperty, "Ink");
            option.Click += (_, _) =>
            {
                // Either the notification snapshot or the target may have changed while the popup was open.
                if (board.CardsLocked || !board.Sections.Contains(target) || board.SourceOf(card) != source) return;
                board.MoveCard(source, target, card, target.Cards.Count);
            };
            move.Items.Add(option);
        }
        return move;
    }

    private void ActionRowContext(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Button button) return;
        (string Label, Action Run)? action = button.DataContext switch
        {
            GitHubThread item => ("打开原页面", () => board.GitHub.OpenOriginal(item)),
            DeskApp app => (app.Windows.Length == 1 ? "切换到窗口" : "查看窗口", () => ChooseTaskbarApp(app)),
            DeskWindow window => ("切换到窗口", () => board.Taskbar.SwitchTo(window)),
            _ => null
        };
        if (action is not { } entry) return;
        ShowActionMenu(button, [entry]);
        e.Handled = true;
    }

    private void ShowActionMenu(FrameworkElement target, IEnumerable<(string Label, Action Run)> actions, params MenuItem?[] extras)
    {
        if (actionMenu is not null) actionMenu.IsOpen = false;
        var menu = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.Bottom };
        menu.SetResourceReference(BackgroundProperty, "Surface");
        menu.SetResourceReference(FontFamilyProperty, "UiFont");
        menu.SetResourceReference(ForegroundProperty, "Ink");
        foreach (var (label, run) in actions)
        {
            var item = new MenuItem { Header = label };
            item.SetResourceReference(ForegroundProperty, "Ink");
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        foreach (var extra in extras)
            if (extra is not null) menu.Items.Add(extra);
        restoringCardFocus = true;
        try { target.Focus(); }
        finally { restoringCardFocus = false; }
        menu.Closed += (_, _) => { if (ReferenceEquals(actionMenu, menu)) actionMenu = null; };
        actionMenu = menu;
        menu.IsOpen = true;
    }

    internal void OpenCard(HubCard card, FrameworkElement item)
    {
        // An open context menu can outlive the extension snapshot it captured.
        if (card.Kind == CardKind.Extension && board.SourceOf(card) is null) return;
        if (card.OpenUri is { IsAbsoluteUri: true } uri && uri.Scheme == Uri.UriSchemeHttps)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
            { DetailCard = card with { Summary = "无法打开链接，请检查默认浏览器。" }; ShowPage(PanelPage.Card, item); }
            return;
        }

        var page = card.Kind switch
        {
            CardKind.Notifications => PanelPage.Notifications, CardKind.GitHub => PanelPage.GitHub,
            CardKind.Usage => PanelPage.Usage, CardKind.System => PanelPage.System, _ => PanelPage.Card
        };
        if (page == PanelPage.Card) DetailCard = card;
        ShowPage(page, item);
        if (page == PanelPage.Notifications && card.Id != "notifications")
        {
            board.Notifications.ShowSourcePage(card.Id);
            Dispatcher.BeginInvoke(() =>
            {
                if (board.Notifications.Open && FindInVisualTree<Border>(NotificationScroll,
                    x => x.Tag is AppRow row && row.Key == card.Id) is { } section) Highlight(section);
            }, DispatcherPriority.Loaded);
        }
    }

    private static T? FindInVisualTree<T>(DependencyObject parent, Func<T, bool> match) where T : DependencyObject
    {
        if (parent is T element && match(element)) return element;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); ++i)
            if (FindInVisualTree(VisualTreeHelper.GetChild(parent, i), match) is { } found) return found;
        return null;
    }

    internal bool CanGoBack(DependencyObject? origin)
    {
        if (CurrentPage == PanelPage.Board || recordingHotkey || resize is not null || moving ||
            cardDrag is not null || themeDialogOpen || extensionPromptOpen || displayDialogOpen ||
            actionMenu?.IsOpen == true || Mouse.LeftButton == MouseButtonState.Pressed) return false;
        for (var node = origin; node is not null; node = node is Visual
                 ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (node is TextBoxBase or PasswordBox or ComboBox or Thumb or ScrollBar or MenuBase or MenuItem ||
                node is FrameworkElement { ContextMenu: not null } ||
                node is Button { DataContext: GitHubThread or DeskApp or DeskWindow } ||
                node is ListBoxItem { Content: HubCard }) return false;
        }
        return true;
    }

    private void TogglePage(PanelPage page, object sender)
    {
        if (CurrentPage == page) GoBack();
        else ShowPage(page, sender as FrameworkElement);
    }

    private static void Highlight(FrameworkElement target)
    {
        target.BringIntoView();
        target.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(
            0.55, 1, TimeSpan.FromMilliseconds(450)) { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop });
    }

    private async void OpenToast(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ToastRow row }) return;
        var center = board.Notifications;
        if (!center.IsListed(row)) return;
        var offset = NotificationScroll.VerticalOffset;
        center.Selected = row.Key;
        messageOffset = offset;
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (center.Open && center.Selected == row.Key)
            {
                ToastDetail.Focus();
                Highlight(ToastDetail);
            }
        }, DispatcherPriority.Loaded);
        await center.ReadOneAsync(row.Item);
    }

    private double messageOffset;

    private void NotificationSessionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(NotificationCenter.Enabled) || board.Notifications.Enabled) return;
        // Back may still refer to a detail behind Settings. A new session must
        // require a fresh selection even when Windows returns the same key.
        messageOffset = 0;
        for (int i = 0; i < visits.Count; i++)
            if (visits[i].Page == PanelPage.Notifications)
                visits[i] = visits[i] with { Message = null, Anchor = null, Offset = 0, NotificationPage = 0 };
        if (boardReturn?.Focus is ListBoxItem { Content: HubCard { Kind: CardKind.Notifications } })
            boardReturn = boardReturn with { Focus = null, Row = null };
    }

    private void GoBack()
    {
        if (SettingsFinder.IsVisible) { EndSettingsFind(); return; }
        if (board.Taskbar.Open && board.Taskbar.Query.Length > 0) { ResetWindowSearch(); return; }
        if (board.Taskbar.Open && board.Taskbar.Selected is not null) { ReturnToApps(); return; }
        if (board.Notifications.Open && board.Notifications.Selected is { } key)
        {
            board.Notifications.Selected = null;
            Dispatcher.BeginInvoke(() =>
            {
                if (!board.Notifications.Open || board.Notifications.InMessage) return;
                var row = FindInVisualTree<Button>(NotificationScroll, b => b.Tag is ToastKey id && id == key);
                if (row is not null) { row.Focus(); Highlight(row); }
                else ToastQuery.Focus();
                NotificationScroll.ScrollToVerticalOffset(messageOffset);
            }, DispatcherPriority.Loaded);
            return;
        }
        if (visits.Count == 0) { ShowPage(PanelPage.Board, null); return; }
        var last = visits[^1];
        visits.RemoveAt(visits.Count - 1);
        if (last.Page == PanelPage.Card)
        {
            DetailCard = board.FindCard(last.CardId);
            if (DetailCard is null) { GoBack(); return; }
        }
        ShowPage(last.Page, null, last);
    }

    private void ShowPage(PanelPage page, FrameworkElement? anchor, PageVisit? returning = null)
    {
        if (page != CurrentPage && (sampling || page is not (PanelPage.Board or PanelPage.System)))
            RetireSampling();
        if (page == PanelPage.Board) visits.Clear();
        else if (returning is null && CurrentPage != PanelPage.Board && CurrentPage != page)
        {
            if (visits.Count >= 32) visits.RemoveAt(0);
            double offset = board.SettingsOpen ? SettingsScroll.VerticalOffset :
                board.Notifications.InMessage ? messageOffset : NotificationScroll.VerticalOffset;
            visits.Add(new(CurrentPage, anchor, offset, DetailCard?.Id, board.Notifications.Selected,
                board.Notifications.ReturnPage));
        }
        board.Notifications.Selected = returning?.Message;
        if (returning?.Message is not null) messageOffset = returning.Offset;
        if (CurrentPage == PanelPage.Board && page != PanelPage.Board)
        {
            var row = Ancestor<ScrollViewer>(anchor);
            boardReturn = new(anchor, row, row?.HorizontalOffset ?? 0, BoardScroll.HorizontalOffset, BoardScroll.VerticalOffset);
        }
        if (page != PanelPage.Settings && SettingsFinder.Visibility == Visibility.Visible)
            EndSettingsFind(restore: false);
        board.SettingsOpen = page == PanelPage.Settings;
        if (board.SettingsOpen) _ = RefreshLoginAsync();
        if (!board.SettingsOpen)
        {
            NotificationDiagnostics.IsExpanded = false;
            FinishRecording(null);
        }
        pointerLeftAt = null;
        board.Notifications.Open = page == PanelPage.Notifications;
        if (board.Notifications.Open && returning is not null)
            board.Notifications.RestorePage(returning.NotificationPage);
        board.GitHub.Open = page == PanelPage.GitHub;
        if (!board.GitHub.Open) GitHubSecret.Clear();
        board.Usage.Open = page == PanelPage.Usage;
        board.Monitor.Open = page == PanelPage.System;
        board.Taskbar.Open = page == PanelPage.Taskbar;
        CardDetails = page == PanelPage.Card;
        if (!CardDetails) { DetailCard = null; TodoSecret.Clear(); }
        if (page == PanelPage.Board && boardReturn is { } previous)
        {
            boardReturn = null;
            Dispatcher.BeginInvoke(() =>
            {
                if (CurrentPage != PanelPage.Board || closing) return;
                restoringCardFocus = true;
                try
                {
                    if (previous.Focus is { IsVisible: true } focus) focus.Focus();
                    BoardScroll.ScrollToHorizontalOffset(previous.X);
                    BoardScroll.ScrollToVerticalOffset(previous.Y);
                    previous.Row?.ScrollToHorizontalOffset(previous.RowX);
                }
                finally { restoringCardFocus = false; }
            }, DispatcherPriority.Loaded);
        }
        else if (page != PanelPage.Board)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (CurrentPage != page || closing) return;
                if (returning?.Anchor is { IsVisible: true } target) target.Focus();
                else FindInVisualTree<Button>(this, b => b.IsVisible && b.Content is "返回")?.Focus();
                if (returning is not null)
                {
                    if (page == PanelPage.Settings) SettingsScroll.ScrollToVerticalOffset(returning.Offset);
                    if (page == PanelPage.Notifications && returning.Message is null)
                        NotificationScroll.ScrollToVerticalOffset(returning.Offset);
                }
            }, DispatcherPriority.Loaded);
        }
        RefreshVisibleCards();
    }

    private async void TodoToggle(object sender, RoutedEventArgs e)
    {
        var pending = board.Todo.Toggle(TodoSecret.Password);
        TodoSecret.Clear();
        await pending;
    }
    private async void TodoRefresh(object sender, RoutedEventArgs e) => await board.Todo.Sync(force: true);
    private async void TodoAdd(object sender, RoutedEventArgs e) => await board.Todo.Sync(force: true, add: true);
    private async void TodoComplete(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TodoRow task }) await board.Todo.Sync(force: true, complete: task);
    }

    private void GenericBackClick(object sender, RoutedEventArgs e) => GoBack();

    private void RefreshVisibleCards()
    {
        if (closing || !IsVisible) return;
        RefreshSystem();
        if (source is null) return;
        if (board.Todo.Enabled)
            _ = board.Todo.Sync();
        if (board.Taskbar.Open)
        {
            board.Taskbar.Refresh();
            return;
        }
        _ = board.GitHub.RefreshAsync(false, windowLifetime.Token);
        if (board.Notifications.Open || board.GitHub.Open || CardDetails) return;
        if (!board.Monitor.Open)
            _ = board.Usage.RefreshAsync(false, windowLifetime.Token);
    }

    private void GitHubClick(object sender, RoutedEventArgs e) => TogglePage(PanelPage.GitHub, sender);

    private void GitHubTokenPage(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "https://github.com/settings/tokens/new?scopes=notifications&description=EdgeNotificationHub") { UseShellExecute = true });
        }
        catch (Exception) { board.GitHub.Status = "请在 GitHub 设置的 Developer settings → Personal access tokens → Tokens (classic) 新建令牌。"; }
    }

    private async void ConnectGitHub(object sender, RoutedEventArgs e)
    {
        var pending = board.GitHub.ConnectAsync(GitHubSecret.Password, windowLifetime.Token);
        GitHubSecret.Clear();
        await pending;
    }

    private async void ReadGitHub(object sender, RoutedEventArgs e)
    {
        GitHubSecret.Clear();
        await board.GitHub.RefreshAsync(true, windowLifetime.Token);
    }
    internal void RestoreGitHub(GitHubVault vault) =>
        _ = board.GitHub.RestoreAsync(vault, windowLifetime.Token);

    private void StopGitHub(object sender, RoutedEventArgs e) => board.GitHub.Forget();
    private void PreviewGitHub(object sender, RoutedEventArgs e) { GitHubSecret.Clear(); board.GitHub.Preview(); }
    private void OpenGitHub(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: GitHubThread item })
            board.GitHub.OpenOriginal(item);
    }

    private void UsageClick(object sender, RoutedEventArgs e) => TogglePage(PanelPage.Usage, sender);

    private async void RefreshUsageClick(object sender, RoutedEventArgs e) =>
        await board.Usage.RefreshAsync(true, windowLifetime.Token);

    internal void StartMonitoring(Func<ISystemSampler> factory)
    {
        createSampler = factory;
        if (IsVisible) RefreshSystem();
    }

    private bool NeedsSample() =>
        !closing && IsVisible && !board.Monitor.Paused &&
        (CurrentPage == PanelPage.System || (CurrentPage == PanelPage.Board &&
            board.Sections.Any(s => s.IsExpanded && s.Cards.Any(c => c.Id == "system"))));

    private void RetireSampling()
    {
        sampleGeneration++;
        // The native counter query belongs to the in-flight reader until it exits.
        if (sampling) return;
        sampler?.Dispose();
        sampler = null;
    }

    private async void RefreshSystem()
    {
        if (createSampler is null || sampling) return;
        if (!NeedsSample())
        {
            if (sampler is not null) RetireSampling();
            return;
        }
        long generation = sampleGeneration;
        bool details = board.Monitor.Open;
        bool Current() => generation == sampleGeneration && NeedsSample() && board.Monitor.Open == details;
        sampling = true;
        try
        {
            sampler ??= createSampler();
            var sample = await sampler.ReadAsync(details);
            if (Current()) board.Monitor.Apply(sample);
        }
        catch (Exception)
        {
            if (Current())
                board.Monitor.Apply(new(null, null, null, "系统状态暂不可用", null, null, false, DateTime.Now));
        }
        finally
        {
            sampling = false;
            if (!Current())
            {
                RetireSampling();
                if (NeedsSample()) RefreshSystem();
            }
        }
    }

    private void SystemSizeChanged(object sender, SizeChangedEventArgs e) =>
        SystemDetails.Visibility = e.NewSize.Height >= 166 ? Visibility.Visible : Visibility.Collapsed;

    private void ClearWindowSearch(object sender, RoutedEventArgs e) => ResetWindowSearch();

    private void ResetWindowSearch()
    {
        board.Taskbar.Query = "";
        WindowSearch.Focus();
    }

    private void WindowSearchChanged(object sender, TextChangedEventArgs e) => WindowScroll?.ScrollToTop();

    private void WindowSearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Down) || !board.Taskbar.Searching) return;
        e.Handled = true;
        var rows = board.Taskbar.Matches;
        if (rows.Length == 0) return;
        if (e.Key == Key.Enter && rows.Length == 1) board.Taskbar.SwitchTo(rows[0]);
        else FindInVisualTree<Button>(WindowMatches, b => ReferenceEquals(b.DataContext, rows[0]))?.Focus();
    }

    private void TaskbarClick(object sender, RoutedEventArgs e) => TogglePage(PanelPage.Taskbar, sender);

    private void TaskbarAppsClick(object sender, RoutedEventArgs e) => ReturnToApps();

    private void ChooseTaskbarApp(DeskApp app)
    {
        board.Taskbar.Choose(app);
        if (!ReferenceEquals(board.Taskbar.Selected, app)) return;
        WindowScroll.ScrollToTop();
        WindowScroll.UpdateLayout();
        FindInVisualTree<Button>(TaskbarWindows, b => ReferenceEquals(b.DataContext, app.Windows[0]))?.Focus();
    }

    private void ReturnToApps()
    {
        if (board.Taskbar.Selected is not { } app) return;
        board.Taskbar.Selected = null;
        WindowScroll.UpdateLayout();
        var tile = FindInVisualTree<Button>(TaskbarApps, b => ReferenceEquals(b.DataContext, app));
        if (tile is null) WindowSearch.Focus();
        else { tile.Focus(); tile.BringIntoView(); }
    }

    private void TaskbarAppClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DeskApp app }) ChooseTaskbarApp(app);
    }

    private void TaskbarWindowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DeskWindow window }) board.Taskbar.SwitchTo(window);
    }

    private void SystemClick(object sender, RoutedEventArgs e) => TogglePage(PanelPage.System, sender);

    private void PauseClick(object sender, RoutedEventArgs e)
    {
        board.Monitor.Paused = !board.Monitor.Paused;
        if (board.Monitor.Paused) RetireSampling();
        else RefreshSystem();
    }

    private void DismissNotificationGuide(object sender, RoutedEventArgs e) => board.Notifications.DismissGuide();

    private void OpenNotificationSettings(object sender, RoutedEventArgs e)
    {
        ShowPage(PanelPage.Settings, sender as FrameworkElement);
        NotificationOptions.IsExpanded = true;
        Dispatcher.BeginInvoke(() => NotificationOptions.BringIntoView(new Rect(0, 0, 1, 25)), DispatcherPriority.Loaded);
    }

    internal Action<System.Diagnostics.ProcessStartInfo> StartNotificationSettings { get; init; } =
        info => System.Diagnostics.Process.Start(info);

    private void OpenSystemNotifications(object sender, RoutedEventArgs e)
    {
        try
        {
            StartNotificationSettings(new("ms-settings:notifications") { UseShellExecute = true });
        }
        catch (Exception)
        {
            board.Notifications.Status = "请在 Windows 设置 → 系统 → 通知中调整。";
        }
    }

    private void ChangeReadRemoval(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: NotificationCenter center } toggle) return;
        center.ChangeReadRemoval(toggle.IsChecked == true, () => MessageBox.Show(this,
            "查看单条未读消息或点击「标为已读」时，该条通知也会从 Windows 通知中心消失，无法撤销。不会修改来源应用的收件箱。可随时在这里关闭。是否开启？",
            "同时移除系统通知", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes);
    }

    private void ToastQueryKey(object sender, KeyEventArgs e)
    {
        var center = board.Notifications;
        if (!center.Open || !center.InList || Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key is Key.PageDown or Key.PageUp && center.HasPages)
        {
            center.TurnPage(e.Key == Key.PageDown ? 1 : -1);
            NotificationScroll.ScrollToTop();
            e.Handled = true;
        }
        else if (e.Key == Key.Down && FindInVisualTree<Button>(FilteredSources,
            b => b.IsVisible && b.IsEnabled && b.Tag is ToastKey) is { } first)
        {
            // Focus only. Opening an unread message may also dismiss its Windows copy.
            first.Focus();
            first.BringIntoView();
            e.Handled = true;
        }
    }

    private void ToastScopeChanged(object sender, SelectionChangedEventArgs e) =>
        NotificationScroll?.ScrollToTop();

    private void TurnToastPage(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { IsEnabled: true } button) return;
        board.Notifications.TurnPage(button == NextToasts ? 1 : -1);
        NotificationScroll.ScrollToTop();
        if (!button.IsEnabled) (button == NextToasts ? PreviousToasts : NextToasts).Focus();
    }

    private void ToastQueryChanged(object sender, TextChangedEventArgs e) => NotificationScroll?.ScrollToTop();

    private void ClearToastFilterClick(object sender, RoutedEventArgs e) => ResetToastFilter();

    private void ResetToastFilter()
    {
        board.Notifications.ClearFilter();
        NotificationScroll.ScrollToTop();
        ToastQuery.Focus();
    }

    private async void ReadToast(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ToastRow row } && board.Notifications.IsListed(row))
            await board.Notifications.ReadOneAsync(row.Item);
    }

    private async void RemoveToast(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ToastRow row } || !board.Notifications.IsListed(row)) return;
        if (MessageBox.Show(this, $"从 Windows 通知中心移除 {row.Item.Name} 的这条通知？此操作无法撤销。",
            "移除单条通知", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
            await board.Notifications.RemoveOneAsync(row.Item);
    }

    private void NotificationClick(object sender, RoutedEventArgs e) => TogglePage(PanelPage.Notifications, sender);

    private void SendProbe(object sender, RoutedEventArgs e) =>
        board.Notifications.SendProbe(WindowsToastReader.SendProbe);

    private async void ToggleListener(object sender, RoutedEventArgs e)
    {
        if (board.Notifications.Enabled)
            board.Notifications.StopByUser();
        else
            await board.Notifications.EnableAsync();
    }

    private void ChangeSource(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: AppRow row } button)
            return;
        if (!board.Notifications.PageRows.Contains(row) || (!row.ShowSourceActions && button.Tag is not "restore")) return;
        switch (button.Tag)
        {
            case "read": board.Notifications.MarkRead(row); break;
            case "mute": board.Notifications.SetRule(row, board.Notifications.QuickMute.Duration); break;
            case "disable": board.Notifications.SetRule(row, null); break;
            case "restore": board.Notifications.Restore(row); break;
        }
    }

    private void ExitClick(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox { DataContext: SectionViewModel } box)
            CommitSectionName(box);
        base.OnClosing(e);
        if (!e.Cancel)
        {
            hotkeyGeneration++;
            rawShortcut?.Dispose();
            hotkey?.Dispose();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        closing = true;
        board.Extensions.Stop();
        board.GitHub.Stop();
        board.Todo.Stop();
        board.PropertyChanged -= BoardLockChanged;
        board.Notifications.PropertyChanged -= NotificationSessionChanged;
        windowLifetime.Cancel();
        windowLifetime.Dispose();
        pointerTimer.Stop();
        themeTimer.Stop();
        slideTimer.Stop();
        notificationTimer.Stop();
        systemTimer.Stop();
        updateTimer.Stop();
        RetireSampling();
        if (board.Notifications.Enabled)
            board.Notifications.Stop();
        strip?.Close();
        base.OnClosed(e);
    }
}

public sealed class HubTemplateSelector : DataTemplateSelector
{
    public DataTemplate? Standard { get; set; }
    public DataTemplate? SystemTile { get; set; }
    public DataTemplate? UsageTile { get; set; }
    public override DataTemplate? SelectTemplate(object item, DependencyObject container) =>
        item switch
        {
            HubCard { Id: "system" } => SystemTile,
            HubCard { Id: "quota" } => UsageTile,
            _ => Standard
        };
}

internal sealed class EdgeStrip : Window
{
    private readonly nint handle;

    internal EdgeStrip()
    {
        Title = "Edge Notification Hub 边缘细条";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "Accent");
        Width = 2;
        Height = 16;
        handle = new WindowInteropHelper(this).EnsureHandle();
        HwndSource.FromHwnd(handle).AddHook(MouseActivation);
    }

    internal void ShowAt(PixelRect bounds)
    {
        Place(bounds);
        Show();
        Place(bounds);
    }

    internal void Place(PixelRect bounds) => NativeWindow.Place(handle, bounds, topmost: true);

    private static nint MouseActivation(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != NativeWindow.WmMouseActivate)
            return 0;
        handled = true;
        return NativeWindow.MouseNoActivate;
    }
}
