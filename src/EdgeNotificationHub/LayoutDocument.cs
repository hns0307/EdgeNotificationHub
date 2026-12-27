namespace EdgeNotificationHub;

internal enum LayoutMode { Auto, Horizontal, Vertical }
internal enum DockEdge { None, Left, Top, Right, Bottom }

internal sealed class SectionLayout
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "新分区";
    public bool IsExpanded { get; set; } = true;
    public List<string> Horizontal { get; set; } = [];
    public List<string> Vertical { get; set; } = [];

    internal List<string> Order(bool horizontal) => horizontal ? Horizontal : Vertical;
}

internal sealed class PanelPlacement
{
    public string? Monitor { get; set; }
    public DockEdge Edge { get; set; }
    public bool Pinned { get; set; }
    public double X { get; set; } = 0.5;
    public double Y { get; set; } = 0.5;
}

internal readonly record struct PanelSize(double Width, double Height);

internal sealed class PanelSizes
{
    public PanelSize? Side { get; set; }
    public PanelSize? Bar { get; set; }
    public PanelSize? Floating { get; set; }

    internal PanelSize? For(DockEdge edge) => edge switch
    {
        DockEdge.Left or DockEdge.Right => Side,
        DockEdge.Top or DockEdge.Bottom => Bar,
        _ => Floating
    };

    internal void Set(DockEdge edge, PanelSize? size)
    {
        if (DockGeometry.IsSide(edge))
            Side = size;
        else if (DockGeometry.IsBar(edge))
            Bar = size;
        else
            Floating = size;
    }
}

internal sealed class LayoutDocument
{
    public int Version { get; set; } = 1;
    public LayoutMode Mode { get; set; }
    public bool CompactCards { get; set; }
    internal static bool IsBuiltInCard(string id) => id is "tasks" or "github" or "quota" or "system";
    public HashSet<string> HiddenBuiltInCards { get; set; } = [];
    public HashSet<string> HiddenExtensionCards { get; set; } = [];
    public bool CardsLocked { get; set; }
    public List<SectionLayout> Sections { get; set; } = [];
    public PanelPlacement Placement { get; set; } = new();
    public Dictionary<string, PanelSize> HorizontalCards { get; set; } = [];
    public Dictionary<string, PanelSize> VerticalCards { get; set; } = [];
    internal Dictionary<string, PanelSize> CardSizes(bool horizontal) => horizontal ? HorizontalCards : VerticalCards;
    public PanelSizes Sizes { get; set; } = new();
    public ThemePreferences Theme { get; set; } = new();
    public WindowLook WindowLook { get; set; } = new();
    public UpdatePreferences Updates { get; set; } = new();
    public TodoCache Todo { get; set; } = new();
    public int QuickMuteMinutes { get; set; } = 60;
    public bool HideToastPreviews { get; set; }
    public bool NotificationGuideDismissed { get; set; }
    public bool? ResumeNotifications { get; set; }
    // Null is off until the user has confirmed the consequences at least once.
    public bool? RemoveOnRead { get; set; }
    public Dictionary<string, NotificationRule> NotificationRules { get; set; } = new();
    public HotkeySpec Hotkey { get; set; } = HotkeySpec.Default;
    public HotkeyTrigger HotkeyTrigger { get; set; }

    internal static LayoutDocument CreateDefault() => new()
    {
        Sections =
        [
            new() { Name = "我的工作", Horizontal = ["tasks", "notifications", "github"], Vertical = ["tasks", "notifications", "github"] },
            new() { Name = "资源与状态", Horizontal = ["quota", "system"], Vertical = ["quota", "system"] }
        ]
    };

    // The display backing the saved layout can change before Windows delivers the queued display update.
    private bool GestureStillValid(DisplayArea origin, IReadOnlyList<DisplayArea> displays) =>
        displays.Count > 0 && DockGeometry.Resolve(displays, Placement.Monitor) == origin;

    internal bool TryMovePanel(DisplayArea origin, IReadOnlyList<DisplayArea> displays, PixelRect panel, PixelPoint cursor)
    {
        if (!GestureStillValid(origin, displays)) return false;
        var target = displays.FirstOrDefault(candidate => candidate.Bounds.Contains(cursor));
        if (target is null) return false;
        Placement = DockGeometry.FromDrag(target, panel, cursor, Placement.Pinned, Sizes, Placement);
        return true;
    }

    internal bool TryResizePanel(DisplayArea origin, IReadOnlyList<DisplayArea> displays, PixelRect before, PixelRect after)
    {
        if (before == after || !GestureStillValid(origin, displays)) return false;
        DockGeometry.SaveResize(origin, Placement, Sizes, before, after);
        return true;
    }

    internal void MoveCard(SectionLayout source, SectionLayout target, string card,
        int insertIndex, bool horizontal)
    {
        var sourceOrder = source.Order(horizontal);
        int oldIndex = sourceOrder.IndexOf(card);
        if (oldIndex < 0)
            return;

        var targetOrder = target.Order(horizontal);
        bool sameSection = ReferenceEquals(source, target);
        if (sameSection && oldIndex < insertIndex)
            insertIndex--;

        sourceOrder.RemoveAt(oldIndex);
        targetOrder.Insert(Math.Clamp(insertIndex, 0, targetOrder.Count), card);

        if (!sameSection)
        {
            source.Order(!horizontal).Remove(card);
            target.Order(!horizontal).Add(card);
        }
    }

    internal void RemoveSection(SectionLayout section)
    {
        int index = Sections.IndexOf(section);
        if (index < 0)
            return;

        Sections.RemoveAt(index);
        if (Sections.Count == 0)
            Sections.Add(new SectionLayout { Name = "未分区" });

        var target = Sections[Math.Min(index, Sections.Count - 1)];
        target.Horizontal.AddRange(section.Horizontal);
        target.Vertical.AddRange(section.Vertical);
    }
}
