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
        var folder = Directory.CreateTempSubdirectory("Hub-displays-");
        try
        {
            var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
            foreach (var edge in new[] { DockEdge.Left, DockEdge.Right, DockEdge.Top, DockEdge.Bottom })
            {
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
        Console.WriteLine("PASS #16 mixed-DPI drag, interrupted resize, unplug, reconnect and SQLite layout recovery");
    }
}
