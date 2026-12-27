namespace EdgeNotificationHub;

internal readonly record struct PixelPoint(int X, int Y);

internal readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    internal int Width => Right - Left;
    internal int Height => Bottom - Top;
    internal bool Contains(PixelPoint point) =>
        point.X >= Left && point.X < Right && point.Y >= Top && point.Y < Bottom;

    internal static PixelRect At(int x, int y, int width, int height) => new(x, y, x + width, y + height);
}

internal sealed record DisplayArea(string Id, bool Primary, PixelRect Bounds, PixelRect Work, uint Dpi)
{
    internal int Pixels(double dips) => Math.Max(1, (int)Math.Round(dips * Dpi / 96));
    internal double Dips(int pixels) => pixels * 96.0 / Dpi;
}

[Flags]
internal enum ResizeEdge { Left = 1, Top = 2, Right = 4, Bottom = 8 }

internal static class DockGeometry
{
    internal static DisplayArea Resolve(IReadOnlyList<DisplayArea> displays, string? id) =>
        displays.FirstOrDefault(display => string.Equals(display.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? displays.FirstOrDefault(display => display.Primary)
        ?? displays[0]; // A display change can temporarily leave no monitor marked primary.

    internal static DockEdge FindEdge(DisplayArea display, PixelRect panel, PixelPoint cursor)
    {
        var bounds = display.Bounds;
        var work = display.Work;
        var candidates = new (DockEdge Edge, int Pointer, int Panel)[]
        {
            (DockEdge.Left, cursor.X - bounds.Left, Math.Abs(panel.Left - work.Left)),
            (DockEdge.Top, cursor.Y - bounds.Top, Math.Abs(panel.Top - work.Top)),
            (DockEdge.Right, bounds.Right - 1 - cursor.X, Math.Abs(panel.Right - work.Right)),
            (DockEdge.Bottom, bounds.Bottom - 1 - cursor.Y, Math.Abs(panel.Bottom - work.Bottom))
        };
        var pointerEdge = candidates.MinBy(candidate => Math.Abs(candidate.Pointer));
        if (Math.Abs(pointerEdge.Pointer) <= display.Pixels(18))
            return pointerEdge.Edge;

        var panelEdge = candidates.MinBy(candidate => candidate.Panel);
        return panelEdge.Panel <= display.Pixels(24) ? panelEdge.Edge : DockEdge.None;
    }

    internal static bool IsSide(DockEdge edge) => edge is DockEdge.Left or DockEdge.Right;
    internal static bool IsBar(DockEdge edge) => edge is DockEdge.Top or DockEdge.Bottom;

    private static PanelSize DefaultSize(DockEdge edge) => edge switch
    {
        DockEdge.Left or DockEdge.Right => new(320, 592),
        DockEdge.Top or DockEdge.Bottom => new(780, 258),
        _ => new(544, 412)
    };

    private static PanelSize MinimumSize(DockEdge edge) => edge switch
    {
        DockEdge.Left or DockEdge.Right => new(280, 285),
        DockEdge.Top or DockEdge.Bottom => new(420, 220),
        _ => new(320, 280)
    };

    internal static (ResizeEdge Width, ResizeEdge Height) FreeEdges(DockEdge edge) =>
        (edge == DockEdge.Right ? ResizeEdge.Left : ResizeEdge.Right,
         edge == DockEdge.Bottom ? ResizeEdge.Top : ResizeEdge.Bottom);

    internal static ResizeEdge AllowedResizeEdges(DockEdge edge)
    {
        const ResizeEdge all = ResizeEdge.Left | ResizeEdge.Top | ResizeEdge.Right | ResizeEdge.Bottom;
        return all & ~(edge switch
        {
            DockEdge.Left => ResizeEdge.Left, DockEdge.Top => ResizeEdge.Top,
            DockEdge.Right => ResizeEdge.Right, DockEdge.Bottom => ResizeEdge.Bottom, _ => (ResizeEdge)0
        });
    }

    internal static PixelRect Expanded(DisplayArea display, PanelPlacement placement, PanelSize? preferred = null)
    {
        var work = display.Work;
        var size = preferred ?? DefaultSize(placement.Edge);
        var minimum = MinimumSize(placement.Edge);
        int width = Fit(display, size.Width, minimum.Width, work.Width);
        int height = Fit(display, size.Height, minimum.Height, work.Height);
        int x = work.Left + (int)Math.Round((work.Width - width) * Math.Clamp(placement.X, 0, 1));
        int y = work.Top + (int)Math.Round((work.Height - height) * Math.Clamp(placement.Y, 0, 1));
        return placement.Edge switch
        {
            DockEdge.Left => PixelRect.At(work.Left, y, width, height),
            DockEdge.Top => PixelRect.At(x, work.Top, width, height),
            DockEdge.Right => PixelRect.At(work.Right - width, y, width, height),
            DockEdge.Bottom => PixelRect.At(x, work.Bottom - height, width, height),
            _ => PixelRect.At(x, y, width, height)
        };
    }

    internal static PixelRect Strip(DisplayArea display, PanelPlacement placement, PanelSize? preferred = null,
        bool hitArea = false)
    {
        var panel = Expanded(display, placement, preferred);
        int thickness = display.Pixels(hitArea ? 6 : 2);
        int width = hitArea ? panel.Width : Math.Min(display.Pixels(16), panel.Width);
        int height = hitArea ? panel.Height : Math.Min(display.Pixels(16), panel.Height);
        int x = panel.Left + (panel.Width - width) / 2;
        int y = panel.Top + (panel.Height - height) / 2;
        return placement.Edge switch
        {
            DockEdge.Left => PixelRect.At(panel.Left, y, thickness, height),
            DockEdge.Right => PixelRect.At(panel.Right - thickness, y, thickness, height),
            DockEdge.Top => PixelRect.At(x, panel.Top, width, thickness),
            DockEdge.Bottom => PixelRect.At(x, panel.Bottom - thickness, width, thickness),
            _ => throw new ArgumentOutOfRangeException(nameof(placement))
        };
    }

    internal static PixelRect? HoverBounds(DisplayArea display, LayoutDocument layout, bool visible, bool leftButtonDown)
    {
        var placement = layout.Placement;
        // Login may hide a pinned panel. Pinning only disables pointer tracking after reveal.
        if (placement.Edge == DockEdge.None || (visible ? placement.Pinned : leftButtonDown))
            return null;
        var size = layout.Sizes.For(placement.Edge);
        return visible ? Expanded(display, placement, size) : Strip(display, placement, size, hitArea: true);
    }

    internal static PanelPlacement FromDrag(DisplayArea display, PixelRect panel, PixelPoint cursor, bool pinned,
        PanelSizes? sizes = null, PanelPlacement? previous = null)
    {
        DockEdge edge = FindEdge(display, panel, cursor);
        var placement = new PanelPlacement { Monitor = display.Id, Edge = edge, Pinned = pinned && edge != DockEdge.None };
        var size = Expanded(display, placement, sizes?.For(edge));
        placement.X = Measure(panel.Left - display.Work.Left + (panel.Width - size.Width) / 2, display.Work.Width - size.Width, previous?.X ?? 0.5);
        placement.Y = Measure(panel.Top - display.Work.Top + (panel.Height - size.Height) / 2, display.Work.Height - size.Height, previous?.Y ?? 0.5);
        return placement;
    }

    internal static PixelRect Resize(DisplayArea display, DockEdge edge, PixelRect start, ResizeEdge handle, PixelPoint delta)
    {
        var work = display.Work;
        var minimum = MinimumSize(edge);
        handle &= AllowedResizeEdges(edge);
        int left = start.Left, top = start.Top, right = start.Right, bottom = start.Bottom;

        if (handle.HasFlag(ResizeEdge.Left))
            left = Math.Clamp(left + delta.X, work.Left, Math.Max(work.Left, right - display.Pixels(minimum.Width)));
        else if (handle.HasFlag(ResizeEdge.Right))
            right = Math.Clamp(right + delta.X, Math.Min(work.Right, left + display.Pixels(minimum.Width)), work.Right);
        if (handle.HasFlag(ResizeEdge.Top))
            top = Math.Clamp(top + delta.Y, work.Top, Math.Max(work.Top, bottom - display.Pixels(minimum.Height)));
        else if (handle.HasFlag(ResizeEdge.Bottom))
            bottom = Math.Clamp(bottom + delta.Y, Math.Min(work.Bottom, top + display.Pixels(minimum.Height)), work.Bottom);
        return new PixelRect(left, top, right, bottom);
    }

    internal static void SaveResize(DisplayArea display, PanelPlacement placement, PanelSizes sizes, PixelRect before, PixelRect after)
    {
        var previous = sizes.For(placement.Edge) ?? DefaultSize(placement.Edge);
        bool widthChanged = after.Width != before.Width;
        bool heightChanged = after.Height != before.Height;
        sizes.Set(placement.Edge, new PanelSize(
            widthChanged ? display.Dips(after.Width) : previous.Width,
            heightChanged ? display.Dips(after.Height) : previous.Height));

        // Keep the stationary end of the bar in place when its length changes.
        var work = display.Work;
        if (widthChanged && !IsSide(placement.Edge))
            placement.X = Measure(after.Left - work.Left, work.Width - after.Width, placement.X);
        if (heightChanged && !IsBar(placement.Edge))
            placement.Y = Measure(after.Top - work.Top, work.Height - after.Height, placement.Y);
    }

    private static int Fit(DisplayArea display, double size, double minimum, int available) =>
        display.Pixels(Math.Min(display.Dips(available), Math.Max(minimum, size)));

    // A full-span panel gives no evidence about its position on a roomier screen.
    private static double Measure(int offset, int available, double previous) =>
        available > 0 ? Math.Clamp((double)offset / available, 0, 1) : previous;
}
