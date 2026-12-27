using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using EdgeNotificationHub;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    private static void CheckExtensionRecovery()
    {
        var folder = Directory.CreateTempSubdirectory("ExtRecovery-");
        var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
        var doc = store.Read();
        doc.Updates.Automatic = false;
        var board = new BoardViewModel(doc, store, DemoCards.All, new TestReader());
        var ext = board.Extensions;
        var hub = new HubWindow(board, _ => Task.FromResult(new LoginState(false, true, "fixture")))
            { Left = -30000, Top = -30000, Width = 280, Height = 360, ShowInTaskbar = false };
        var settings = (Button)hub.FindName("SettingsButton");
        var refresh = (Button)hub.FindName("RefreshExtension");
        var stop = (Button)hub.FindName("StopExtension");
        var status = (TextBlock)hub.FindName("ExtensionStatus");
        void Pump()
        {
            hub.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            hub.UpdateLayout();
        }
        void Click(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
        }
        void Back() => Click(Find<Button>(hub, b => b.IsVisible && b.Content is "返回")!);
        try
        {
            hub.Show();
            Pump();
            Click(settings);
            ext.Select(Path.Combine(folder.FullName, "private-fixture.exe")).GetAwaiter().GetResult();
            status.BringIntoView();
            Pump();
            Require(status.IsVisible && status.Text.Contains("未找到") && !status.Text.Contains("private-fixture")
                && refresh.IsEnabled && stop.IsEnabled, "missing executable is actionable without path disclosure");
            var payload = SampleCards;
            ext.ReadCards = (_, _) => Task.FromResult(ExtensionProtocol.Parse(Encoding.UTF8.GetBytes(payload), "fixture"));
            Click(refresh);
            var card = board.Sections[0].Cards.Single(c => c.Kind == CardKind.Extension);
            board.MoveCard(board.Sections[0], board.Sections[1], card, 0);
            ext.Choices.Single().Visible = false;
            foreach (var (bad, hint) in new[]
            {
                ("private-fixture", "JSON"),
                ("[]", "结构"),
                ("""{ "protocolVersion": 7, "cards": [] }""", "v1"),
                ("""{ "protocolVersion": 1, "cards": [null] }""", "结构"),
                ("""{ "protocolVersion": 1, "cards": [{"id":"private-fixture","title":"one","lines":[0]}] }""", "结构"),
                ("""{ "protocolVersion": 1, "cards": [{"id":"BAD","title":"private-fixture"}] }""", "ID"),
                ("""{ "protocolVersion": 1, "cards": [{"id":"a","title":"private-fixture","summary":42}] }""", "字段"),
                ("""{ "protocolVersion": 1, "cards": [{"id":"a","title":"one","lines":[{"label":"x","value":{}}]}] }""", "字段"),
                ("""{ "protocolVersion": 1, "cards": [{"id":"a","title":"private-fixture\uD800"}] }""", "字段"),
                (new string('a', ExtensionProtocol.MaxPayload + 1), "64 KiB")
            })
            {
                payload = bad;
                Click(refresh);
                Require(status.Text.Contains(hint) && !status.Text.Contains("private-fixture") &&
                    refresh.IsEnabled && ext.Choices.Length == 0 && board.Sections[1].Model.Vertical.Contains(card.Id),
                    "safe extension failure: " + hint);
            }
            Require(!ExtensionFailure.Explain(new InvalidDataException("private-fixture")).Contains("private-fixture")
                && ExtensionFailure.Explain(new TimeoutException()).Contains("4 秒") &&
                ExtensionFailure.Explain(new InvalidDataException(ExtensionFailure.Exit)).Contains("失败状态"),
                "fixed fallback, timeout and nonzero exit");
            payload = SampleCards;
            Click(refresh);
            Require(!ext.Choices.Single().Visible && store.Read().HiddenExtensionCards.Contains(card.Id), "choice survives retry");
            ext.Choices[0].Visible = true;
            Require(board.Sections[1].Cards.Any(c => c.Id == card.Id), "retry restored moved card");
            var pending = new TaskCompletionSource<HubCard[]>();
            CancellationToken token = default;
            ext.ReadCards = (_, cancellation) => { token = cancellation; return pending.Task; };
            ListBoxItem OpenWhileRefreshing()
            {
                Click(refresh);
                Back();
                var item = Find<ListBoxItem>(hub, i => i.Content is HubCard { Kind: CardKind.Extension })!;
                hub.OpenCard((HubCard)item.Content, item);
                Pump();
                Require(ext.Busy && hub.CardDetails && hub.DetailCard?.Id == card.Id, "open last snapshot while refreshing");
                return item;
            }
            OpenWhileRefreshing();
            var updated = card with { Title = "更新后的时钟" };
            pending.SetResult([updated]);
            Pump();
            Require(hub.CardDetails && hub.DetailCard == updated, "open detail follows the refreshed card");
            Back();
            Click(settings);
            pending = new();
            var stale = OpenWhileRefreshing();
            pending.SetException(new IOException("private-fixture"));
            Pump();
            Require(!hub.CardDetails && hub.DetailCard is null && ext.Choices.Length == 0 &&
                !status.Text.Contains("private-fixture"), "a failed refresh clears open extension details");
            hub.OpenCard(updated, stale);
            Require(!hub.CardDetails, "a stale open action cannot restore the failed snapshot");
            Click(settings);
            pending = new();
            Click(refresh);
            Require(!refresh.IsEnabled && stop.IsEnabled && ext.Busy, "stop available during read");
            Click(stop);
            string stopped = status.Text;
            pending.SetException(new IOException("private-fixture"));
            Pump();
            Require(token.IsCancellationRequested && !ext.Enabled && !ext.Busy && !refresh.IsEnabled &&
                !stop.IsEnabled && status.Text == stopped && stopped.Contains("已停止"), "late failure ignored");
            pending = new();
            var oldRead = ext.Select("fixture.exe");
            Click(stop);
            ext.ReadCards = (_, _) => Task.FromResult(new[] { updated });
            ext.Select("fixture.exe").GetAwaiter().GetResult();
            pending.SetResult([card]);
            Pump();
            Require(oldRead.IsCompletedSuccessfully && ext.Choices.Single().Title == updated.Title &&
                !ext.Busy && refresh.IsEnabled, "late success cannot replace the new selection");
            // This console harness has no Application.Run loop. Dispatch the entry
            // just like real WPF input so awaits resume on the owning UI thread.
            var check = hub.Dispatcher.InvokeAsync(() =>
            {
                Require(System.Threading.SynchronizationContext.Current is DispatcherSynchronizationContext,
                    "extension input has a dispatcher context");
                int wrongThread = 0;
                ext.PropertyChanged += (_, _) =>
                {
                    if (!hub.Dispatcher.CheckAccess()) System.Threading.Interlocked.Increment(ref wrongThread);
                };
                CheckExtensionPipes(ext, () => Click(refresh), () => Click(stop), Pump);
                Pump();
                Require(wrongThread == 0, "all extension state updates return to the WPF owner");
            });
            Pump();
            check.Task.GetAwaiter().GetResult();
            Console.WriteLine("PASS #109 WPF extension field errors, safe hints, detail refresh, recovery and stale completions");
        }
        finally
        {
            hub.Close();
            SqliteConnection.ClearAllPools();
            folder.Delete(true);
        }
    }
}
