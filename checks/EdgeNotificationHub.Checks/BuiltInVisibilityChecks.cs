using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using EdgeNotificationHub;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    private static void CheckBuiltInVisibility()
    {
        var folder = Directory.CreateTempSubdirectory("BuiltIn-");
        var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
        var doc = store.Read();
        doc.CardsLocked = doc.CompactCards = true;
        doc.RemoveOnRead = doc.ResumeNotifications = true;
        doc.Updates.Automatic = false;
        doc.Sections[0].Vertical.Reverse();
        doc.Sections[1].IsExpanded = false;
        doc.HorizontalCards["tasks"] = new(185, 120);
        doc.VerticalCards["tasks"] = new(190, 108);
        doc.HiddenExtensionCards.Add("ext:fixture");
        var clock = new TestClock();
        var reader = new TestReader { Items = [new("chat", "Chat", 1, clock.Now, "local"),
            new("github", "GitHub", 2, clock.Now, "team/main#3")] };
        var board = new BoardViewModel(doc, store, DemoCards.All, reader, clock);
        var center = board.Notifications;
        center.ResumeAsync().GetAwaiter().GetResult();
        center.SetGitHubThreads([new("a", "team/main", 3, false, "synthetic", clock.Now)]);
        var hub = new HubWindow(board, _ => Task.FromResult(new LoginState(false, true, "fixture")))
            { Left = -30000, Top = -30000, ShowInTaskbar = false, Width = 280, Height = 340 };
        var group = (Expander)hub.FindName("BuiltInOptions");
        var page = (ScrollViewer)hub.FindName("SettingsScroll");
        void Pump()
        {
            hub.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            hub.UpdateLayout();
        }
        void Click(Button button)
        {
            button.BringIntoView();
            Pump();
            Require(button.IsVisible && button.IsEnabled, "visible navigation button");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
        }
        void Back() => Click(Find<Button>(hub, b => b.IsVisible && b.Content is "返回")!);
        void Toggle(BuiltInCardChoice choice)
        {
            var box = Find<CheckBox>(group, b => b.DataContext == choice)!;
            box.BringIntoView();
            Pump();
            Require(box.IsVisible && box.IsEnabled && page.ScrollableWidth < 1, "narrow built-in choice");
            var peer = new CheckBoxAutomationPeer(box);
            ((IToggleProvider)peer.GetPattern(PatternInterface.Toggle)!).Toggle();
            Pump();
        }
        try
        {
            hub.Show();
            Pump();
            Click((Button)hub.FindName("SettingsButton"));
            group.IsExpanded = true;
            Pump();
            int reads = reader.Reads;
            string orders = JsonSerializer.Serialize(doc.Sections);
            var original = board.Sections.SelectMany(s => s.Cards).ToArray();
            Require(board.BuiltInChoices.Count == 4 && board.BuiltInChoices.All(c => c.ShowOnBoard) &&
                original.Length == 5 && board.GitHubUnreadCount == 1, "defaults and merged fixture");
            foreach (var choice in board.BuiltInChoices) Toggle(choice);
            var resources = board.Sections[1];
            Require(board.Sections.SelectMany(s => s.Cards).Single().Kind == CardKind.Notifications &&
                !resources.HasMeters && !resources.IsExpanded && !board.DeleteSectionCommand.CanExecute(resources),
                "all hidden, live notifications remain and locked slots are protected");
            Click((Button)hub.FindName("TodoEntry"));
            Require(hub.CardDetails && hub.DetailCard?.Id == "tasks" && !board.Todo.Enabled,
                "settings can open hidden tasks without starting sync");
            Click((Button)hub.FindName("SettingsButton"));
            Back();
            Require(hub.CardDetails && hub.DetailCard?.Id == "tasks", "return to hidden task details");
            Back();
            Require(board.SettingsOpen && board.Sections.SelectMany(s => s.Cards).All(c => c.Id != "tasks"),
                "return to settings keeps the task card hidden");
            var saved = store.Read();
            Require(saved.HiddenBuiltInCards.SetEquals(["tasks", "system", "github", "quota"]) &&
                saved.HiddenExtensionCards.SetEquals(["ext:fixture"]) && saved.CompactCards && saved.CardsLocked,
                "only built-in choices changed");
            var reopened = new BoardViewModel(saved, store, DemoCards.All, new TestReader(), clock);
            Require(reopened.BuiltInChoices.All(c => !c.ShowOnBoard) &&
                reopened.Sections.All(s => s.Cards.Count == 0), "rehydrated hidden cards");
            hub.Width = 320;
            board.LayoutIndex = (int)LayoutMode.Vertical;
            Pump();
            foreach (var choice in board.BuiltInChoices.Reverse()) Toggle(choice);
            Require(resources.HasMeters && !resources.IsExpanded && board.Sections[0].Cards[0].Id == "github",
                "vertical order and collapsed meters restored");
            board.LayoutIndex = (int)LayoutMode.Horizontal;
            Pump();
            var restored = store.Read();
            Require(board.Sections.SelectMany(s => s.Cards).SequenceEqual(original) &&
                JsonSerializer.Serialize(restored.Sections) == orders && restored.HiddenBuiltInCards.Count == 0 &&
                restored.HorizontalCards["tasks"] == new PanelSize(185, 120) &&
                restored.VerticalCards["tasks"] == new PanelSize(190, 108), "orders and manual sizes retained");
            Require(center.UnreadCount == 1 && board.GitHubUnreadCount == 1 && reader.Reads == reads &&
                reader.RemovalAttempts == 0 && reader.Requests == 0, "no new reads, permissions or dismissal");
            Console.WriteLine("PASS #99 WPF built-in visibility, hidden Todoist navigation, lock, rehydration, both orientations and synthetic notifications");
        }
        finally
        {
            hub.Close();
            SqliteConnection.ClearAllPools();
            folder.Delete(true);
        }
    }
}
