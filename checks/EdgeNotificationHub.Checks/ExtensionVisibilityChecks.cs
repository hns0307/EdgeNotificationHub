using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using EdgeNotificationHub;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    private static void CheckExtensionVisibility()
    {
        var folder = Directory.CreateTempSubdirectory("HubVisibility-");
        var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
        var doc = store.Read();
        doc.Mode = LayoutMode.Vertical;
        doc.CompactCards = true;
        doc.Updates.Automatic = false;
        var board = new BoardViewModel(doc, store, DemoCards.All);
        const string title = "扩展长标题 · 模拟项目跟踪与审核队列的当前状态还有其他信息";
        const string clockTitle = "世界时钟与跨时区日程 · 标题较长的扩展卡片";
        HubCard[] Snapshot(string source) => ExtensionProtocol.Parse(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            new { protocolVersion = 1, cards = new[] {
                new { id = "queue", title, summary = "synthetic-private-value" },
                new { id = "clock", title = clockTitle, summary = "" }
            }})), source);
        var cards = Snapshot("fixture");
        var first = cards[0];
        board.ReplaceExtensionCards(cards);
        board.MoveCard(board.Sections[0], board.Sections[1], first, 0);
        doc.VerticalCards[first.Id] = new(211, 88);
        doc.HorizontalCards[first.Id] = new(173, 121);
        board.CardsLocked = true;
        string Layout() => JsonSerializer.Serialize(new { doc.Sections, doc.VerticalCards, doc.HorizontalCards });
        var before = Layout();
        var hub = new HubWindow(board, _ => Task.FromResult(LoginStartup.Unverified))
            { Width = 320, Height = 460, Left = -30000, Top = -30000, ShowInTaskbar = false };
        void Pump()
        {
            hub.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            hub.UpdateLayout();
        }
        var settings = (ScrollViewer)hub.FindName("SettingsScroll");
        var choices = (ItemsControl)hub.FindName("ExtensionChoices");
        CheckBox Choice(string caption) => Find<CheckBox>(choices, box => AutomationProperties.GetName(box) == caption)!;
        void Toggle(string caption)
        {
            var box = Choice(caption);
            box.BringIntoView();
            Pump();
            Require(box is { IsVisible: true, Focusable: true } && settings.ExtentWidth <= settings.ViewportWidth + 1,
                "extension picker fits a narrow settings page");
            ((IToggleProvider)new CheckBoxAutomationPeer(box).GetPattern(PatternInterface.Toggle)!).Toggle();
            Pump();
        }
        try
        {
            hub.Show();
            Pump();
            var scroll = (ScrollViewer)hub.FindName("BoardScroll");
            ListBoxItem Clock() => Find<ListBoxItem>(scroll, i => i.Content is HubCard c && c.Id == cards[1].Id)!;
            TextBlock Field(string name) => Find<TextBlock>(Clock(), t => t.Name == name)!;
            Require(Clock().ActualHeight == CompactWorkCard.Height && Field("WorkTitle").ActualWidth > 92 &&
                !Field("Caption").IsVisible && scroll.ScrollableWidth < 1, "title-only extension uses the full compact row");
            board.ReplaceExtensionCards([first, cards[1] with { Summary = "午后" }]);
            Pump();
            Require(Clock().ActualHeight == CompactWorkCard.Height && Field("WorkTitle").ActualWidth <= 92 &&
                Field("Caption") is { Text: "午后", IsVisible: true, ActualWidth: > 0 },
                "an arriving summary restores the compact split");
            board.ReplaceExtensionCards(cards);
            Pump();
            Require(Field("WorkTitle").ActualWidth > 92 && !Field("Caption").IsVisible,
                "a refresh can return to a title-only extension");
            Console.WriteLine("PASS #57 320 DIP compact extension title and summary transitions");
            ((Button)hub.FindName("SettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Require(choices.Items.Count == 2 && Choice(title).IsChecked == true &&
                JsonSerializer.Deserialize<LayoutDocument>("{}")!.HiddenExtensionCards.Count == 0, "default visibility");
            Toggle(title);
            Require(board.SourceOf(first) is null && board.SourceOf(cards[1]) is not null &&
                store.Read().HiddenExtensionCards.SetEquals([first.Id]) && Layout() == before, "hide one while locked");
            Toggle(clockTitle);
            Require(board.SourceOf(cards[1]) is null && choices.Items.Count == 2, "all hidden remains reversible");
            Toggle(clockTitle);
            board.ReplaceExtensionCards([]);
            Pump();
            Require(!choices.IsVisible, "no stale extension titles after stop");
            board.ReplaceExtensionCards(Snapshot("another"));
            Pump();
            Require(Choice(title).IsChecked == true, "same card ID from another extension remains visible");
            board.ReplaceExtensionCards([first with { Title = "重命名" }, cards[1]]);
            Pump();
            Require(Choice("重命名").IsChecked == false, "renames and missing snapshots retain the preference");
            var saved = store.Read();
            var json = JsonSerializer.Serialize(saved, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All) });
            Require(!json.Contains("synthetic-private-value") && !json.Contains("重命名") &&
                saved.CardsLocked && saved.CompactCards, "only layout choices persist");
            var restart = new BoardViewModel(saved, store, DemoCards.All);
            Require(restart.Extensions.Choices.Length == 0 && !restart.Extensions.Enabled, "no automatic launch");
            restart.ReplaceExtensionCards(cards);
            Require(restart.SourceOf(first) is null && restart.SourceOf(cards[1]) is not null, "restart hides the same ID");
            Toggle("重命名");
            Require(board.Sections[1].Cards[0].Id == first.Id, "restored original section");
            // The other source introduced its own new slots. Verify the original ones independently.
            Require(doc.Sections[1].Vertical[0] == first.Id && doc.Sections[1].Horizontal.Contains(first.Id) &&
                doc.VerticalCards[first.Id].Height == 88 && doc.HorizontalCards[first.Id].Height == 121 &&
                store.Read().HiddenExtensionCards.Count == 0, "restore keeps both orders and sizes");
            board.Extensions.Stop();
            Pump();
            Require(choices.Items.Count == 0 && !choices.IsVisible, "stop removes the picker");
            Console.WriteLine("PASS #84 WPF extension visibility, hidden slots, refresh, rename, source isolation and restart");
        }
        finally
        {
            hub.Close();
            SqliteConnection.ClearAllPools();
            folder.Delete(true);
        }
    }
}
