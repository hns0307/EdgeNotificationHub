using System.IO;
using EdgeNotificationHub;

internal static partial class Program
{
    private static void CheckSimulatedDisplays()
    {
        CheckGeometry();
        CheckEdgeMotion();
        CheckResize();

        var main = new DisplayArea("main", true, new(0, 0, 3840, 2160), new(0, 0, 3840, 2088), 144);
        var portrait = new DisplayArea("portrait", false, new(-1920, -460, 0, 2612), new(-1920, -460, 0, 2516), 192);
        CheckEdgeHover(main, portrait);
        var folder = Directory.CreateTempSubdirectory("Hub-displays-");
        try
        {
            var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
            _ = store.Read(); // Initialize the isolated schema through the application startup path.
            foreach (var edge in new[] { DockEdge.Left, DockEdge.Right, DockEdge.Top, DockEdge.Bottom })
            {
                var full = FullSpanFixture(edge);
                store.Save(full);
                var roundTrip = store.Read();
                foreach (var screen in new[] { main, portrait })
                {
                    var position = roundTrip.Placement;
                    var expanded = DockGeometry.Expanded(screen, position, roundTrip.Sizes.For(edge));
                    Require(position.Pinned && (DockGeometry.IsSide(edge)
                        ? expanded.Bottom == screen.Work.Bottom && expanded.Height < screen.Work.Height
                        : expanded.Right == screen.Work.Right && expanded.Width < screen.Work.Width),
                        $"{edge}: full-span anchor restored after SQLite reload at {screen.Dpi} DPI");
                }
                var doc = store.Read();
                doc.Placement = new() { Monitor = portrait.Id, Edge = edge, Pinned = true, X = .35, Y = .73 };
                doc.Hotkey = new(HotkeySpec.Ctrl, 0x7C); // Ctrl+F13
                doc.HotkeyTrigger = HotkeyTrigger.Release;
                var size = DockGeometry.IsSide(edge) ? new PanelSize(360, 748) : new PanelSize(714, 286);
                doc.Sizes.Set(edge, size);
                var original = DockGeometry.Expanded(portrait, doc.Placement, size);
                var fallback = DockGeometry.Expanded(main, doc.Placement, size);
                var handle = DockGeometry.FreeEdges(edge).Width;
                var preview = DockGeometry.Resize(portrait, edge, original, handle, new(60, 0));
                Require(preview != original, $"{edge}: resize preview changed");

                // Windows may move both the cursor and the panel before WM_DISPLAYCHANGE is handled.
                var seam = new PixelPoint(0, 950);
                Require(!doc.TryMovePanel(portrait, [main], fallback, seam), $"{edge}: unplug is not a drag to main");
                Require(!doc.TryResizePanel(portrait, [main], original, preview), $"{edge}: unplug cancels resize");
                Require(!doc.TryResizePanel(portrait, [portrait with { Dpi = 144 }], original, preview) &&
                    !doc.TryResizePanel(portrait, [portrait with { Work = portrait.Bounds }], original, preview),
                    $"{edge}: stale DPI and work area cannot set the saved size");
                Require(!doc.TryMovePanel(portrait, [], fallback, seam) &&
                    !doc.TryMovePanel(portrait, [main, portrait], fallback, new(0, -1)),
                    $"{edge}: no guessed target during display enumeration");
                var reconnected = portrait with { Id = "PORTRAIT" };
                Require(!doc.TryMovePanel(main, [main, reconnected], fallback, seam),
                    $"{edge}: reconnect cancels a drag started on fallback");

                store.Save(doc);
                var restored = store.Read();
                var target = DockGeometry.Resolve([main, reconnected], restored.Placement.Monitor);
                Require(target == reconnected && restored.Placement.Pinned && restored.Placement.Edge == edge &&
                    restored.Sizes.For(edge) == size && DockGeometry.Expanded(target, restored.Placement, size) == original,
                    $"{edge}: saved position, size and pin survive fallback and restart");
                Require(restored.Hotkey == doc.Hotkey && restored.HotkeyTrigger == HotkeyTrigger.Release,
                    $"{edge}: custom shortcut survives fallback");

                Require(doc.TryResizePanel(portrait, [main, portrait], original, preview) &&
                    DockGeometry.Expanded(portrait, doc.Placement, doc.Sizes.For(edge)) == preview,
                    $"{edge}: stable resize commits");
                Require(doc.TryMovePanel(portrait, [main, portrait], fallback, seam) &&
                    doc.Placement is { Monitor: "main", Edge: DockEdge.Left, Pinned: true },
                    $"{edge}: intentional cross-screen move commits");
            }
        }
        finally { folder.Delete(true); }
        Console.WriteLine("PASS #16 full-span drag and resize anchors survive SQLite restart at 144 and 192 DPI");
        Console.WriteLine("PASS #16 mixed-DPI drag, interrupted resize, unplug, reconnect and SQLite layout recovery");
    }

    private static LayoutDocument FullSpanFixture(DockEdge edge)
    {
        var work = new PixelRect(-900, -120, 0, 600);
        var small = new DisplayArea("small", true, work, work, 144);
        bool side = DockGeometry.IsSide(edge);
        var doc = LayoutDocument.CreateDefault();
        doc.Placement = new() { Edge = edge, Monitor = small.Id, X = 1, Y = 1, Pinned = true };
        doc.Sizes.Set(edge, side ? new PanelSize(300, 320) : new PanelSize(450, 240));
        var start = DockGeometry.Expanded(small, doc.Placement, doc.Sizes.For(edge));
        var after = DockGeometry.Resize(small, edge, start, side ? ResizeEdge.Top : ResizeEdge.Left, new(-2000, -2000));
        Require(doc.TryResizePanel(small, [small], start, after) &&
            (side ? doc.Placement.Y : doc.Placement.X) == 1 &&
            DockGeometry.Expanded(small, doc.Placement, doc.Sizes.For(edge)) == after,
            $"{edge}: stretching to full span must not recenter the anchored end");
        // Move to this edge from its opposite, while the long axis still has no travel.
        doc.Placement.Edge = edge switch
        {
            DockEdge.Left => DockEdge.Right, DockEdge.Right => DockEdge.Left,
            DockEdge.Top => DockEdge.Bottom, _ => DockEdge.Top
        };
        var cursor = side
            ? new PixelPoint(edge == DockEdge.Left ? work.Left : work.Right - 1, 180)
            : new PixelPoint(-450, edge == DockEdge.Top ? work.Top : work.Bottom - 1);
        Require(doc.TryMovePanel(small, [small], after, cursor) && doc.Placement.Edge == edge &&
            (side ? doc.Placement.Y : doc.Placement.X) == 1, $"{edge}: full-span cross-edge move retains anchor");
        return doc;
    }

    private static void CheckEdgeHover(params DisplayArea[] displays)
    {
        var layout = LayoutDocument.CreateDefault();
        layout.Sizes.Side = new(338, 660);
        layout.Sizes.Bar = new(655, 253);
        foreach (var display in displays)
        {
            PixelRect? Hover(bool visible, bool pressed = false) =>
                DockGeometry.HoverBounds(display, layout, visible, pressed);
            layout.Placement = new();
            Require(Hover(false) is null && Hover(true) is null, "Floating panels ignore the screen edge");
            foreach (var edge in new[] { DockEdge.Left, DockEdge.Top, DockEdge.Right, DockEdge.Bottom })
            {
                layout.Placement = new() { Edge = edge, Pinned = true, X = .72, Y = .24 };
                var size = layout.Sizes.For(edge);
                var panel = DockGeometry.Expanded(display, layout.Placement, size);
                var line = DockGeometry.Strip(display, layout.Placement, size);
                bool side = DockGeometry.IsSide(edge);
                int x = edge == DockEdge.Right ? panel.Right - 1 : panel.Left;
                int y = edge == DockEdge.Bottom ? panel.Bottom - 1 : panel.Top;
                var first = new PixelPoint(x, y);
                var last = side ? new PixelPoint(x, panel.Bottom - 1) : new PixelPoint(panel.Right - 1, y);
                var before = side ? first with { Y = first.Y - 1 } : first with { X = first.X - 1 };
                var after = side ? last with { Y = last.Y + 1 } : last with { X = last.X + 1 };
                int depth = display.Pixels(6) * (edge is DockEdge.Right or DockEdge.Bottom ? -1 : 1);
                var inside = side ? new PixelPoint(x + depth, y) : new PixelPoint(x, y + depth);
                string id = $"{display.Dpi} DPI {edge}";
                Require(!line.Contains(first) && !line.Contains(last) &&
                    Hover(false) is { } trigger && trigger.Contains(first) && trigger.Contains(last) &&
                    !trigger.Contains(before) && !trigger.Contains(after) && !trigger.Contains(inside),
                    $"{id}: both invisible ends reveal the pinned startup panel, adjacent pixels do not");
                Require(Hover(false, pressed: true) is null && Hover(true) is null,
                    $"{id}: no reveal during a drag, no auto-collapse once pinned and visible");
                layout.Placement.Pinned = false;
                Require(Hover(true) == panel && Hover(false) == DockGeometry.Strip(display, layout.Placement, size, hitArea: true),
                    $"{id}: the full panel can reverse a collapse until it hides, then only the edge is active");
            }
        }
        Console.WriteLine("PASS #30 pinned login hover, resized edge endpoints, drag suppression and collapse reentry");
    }
}
