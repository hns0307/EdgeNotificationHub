using System.IO;
using System.Text;
using EdgeNotificationHub;

internal static partial class Program
{
    private const string SampleCards = """
        {"protocolVersion":1,"cards":[{"id":"clock","title":"时钟","summary":"午后",
        "lines":[{"label":"来源","value":"合成"}],"openUri":"https://example.invalid"}]}
        """;

    private static async Task CheckExtension()
    {
        var cards = ExtensionProtocol.Parse(Encoding.UTF8.GetBytes(SampleCards), "fixture");
        Require(cards is [{ Id: "ext:fixture:clock", Kind: CardKind.Extension, OpenUri: null }],
            "plain card output is namespaced, unknown external URI cannot become an action");
        Require(cards[0].Lines.Single().Value == "合成", "card details are text rendered by the Hub");
        var minimal = ExtensionProtocol.Parse(
            """{"protocolVersion":1,"cards":[{"id":"a","title":"one","lines":[{"label":"x"}]}]}"""u8.ToArray(), "fixture");
        Require(minimal.Single().Summary == "" && minimal[0].Lines.Single().Value == "",
            "optional summary and line value can still be omitted");
        foreach (var json in new[]
        {
            """{"protocolVersion":99,"cards":[]}""",
            """{"protocolVersion":1,"cards":[{"id":"same","title":"one"},{"id":"same","title":"two"}]}""",
            """{"protocolVersion":1,"cards":[{"id":"&escape","title":"bad"}]}"""
        })
        {
            try { ExtensionProtocol.Parse(Encoding.UTF8.GetBytes(json), "fixture"); Require(false, "should reject bad payload"); }
            catch (InvalidDataException) { }
        }
        using var over = new MemoryStream(new byte[ExtensionProtocol.MaxPayload + 1]);
        try { await ExtensionRunner.ReadBounded(over, default); Require(false, "oversized output must stop"); }
        catch (InvalidDataException) { }

        var directory = Path.Combine(Path.GetTempPath(), $"HubExtension-{Guid.NewGuid():N}");
        var path = Path.Combine(directory, "layout.db");
        try
        {
            var store = new LayoutStore(path);
            var board = new BoardViewModel(store.Read(), store, DemoCards.All);
            board.ReplaceExtensionCards(cards);
            var start = board.Sections[0];
            var target = board.Sections[1];
            Require(start.Cards.Contains(cards[0]), "extension card is present on the standard board");
            board.MoveCard(start, target, cards[0], 0);
            board.ReplaceExtensionCards([]);
            Require(!target.Cards.Contains(cards[0]), "stop hides extension card immediately");
            board.ReplaceExtensionCards(cards);
            Require(target.Cards.Contains(cards[0]), "new snapshot with the same ID keeps its moved slot");
            board.LayoutIndex = (int)LayoutMode.Vertical;
            Require(target.Cards.Contains(cards[0]) && store.Read().Sections[1].Vertical.Contains(cards[0].Id),
                "same extension card can use vertical placement and persist across restart");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (Directory.Exists(directory)) Directory.Delete(directory);
        }
        Console.WriteLine("PASS extension protocol, limits, incompatibility, safe rendering and horizontal/vertical slot persistence");
    }

    private static async Task CheckExtensionProcess(string path)
    {
        var result = await ExtensionRunner.Read(path, CancellationToken.None);
        Require(result is [{ Kind: CardKind.Extension, Title: "示例卡片" }] && result[0].Lines.Count == 1,
            "real executable returns a rendered-compatible card");
        try
        {
            await ExtensionRunner.Read(path, CancellationToken.None, TimeSpan.Zero);
            Require(false, "a child cannot succeed after its deadline");
        }
        catch (TimeoutException) { }
        Console.WriteLine("PASS real independent extension process and expired deadline");

        var dir = Directory.CreateTempSubdirectory("HubExtensionSmoke-");
        try
        {
            var store = new LayoutStore(Path.Combine(dir.FullName, "layout.db"));
            BoardViewModel Restart() => new(store.Read(), store, DemoCards.All);
            var board = Restart();
            await board.Extensions.Select(path);
            var id = result.Single().Id;
            bool Shown() => board.Sections.SelectMany(section => section.Cards).Any(c => c.Id == id);
            Require(Shown() && board.Extensions.Choices.Single().Visible, "sample visible on selection");
            board.Extensions.Choices.Single().Visible = false;
            await board.Extensions.Refresh();
            Require(!Shown() && board.Extensions.Enabled && !board.Extensions.Choices.Single().Visible,
                "manual sample refresh must not re-show a hidden card");
            board.Extensions.Stop();
            board = Restart();
            Require(!board.Extensions.Enabled && board.Extensions.Choices.Length == 0, "restart never launches the sample");
            await board.Extensions.Select(path);
            Require(!Shown() && !board.Extensions.Choices.Single().Visible, "manual reselect remembers the hidden sample");
            board.Extensions.Choices.Single().Visible = true;
            Require(Shown() && store.Read().HiddenExtensionCards.Count == 0, "restore the live sample without relaunch");
            board.Extensions.Stop();
            Console.WriteLine("PASS #84 local EXE select, hide, refresh, stop, reopen and restore");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            dir.Delete(true);
        }
    }
}
