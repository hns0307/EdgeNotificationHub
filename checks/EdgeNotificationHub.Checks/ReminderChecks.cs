using EdgeNotificationHub.Reminders;
using Microsoft.Data.Sqlite;
using System.IO;
using System.Text.Json;

internal static partial class Program
{
    private static async Task CheckReminderPolicy()
    {
        var due = new DateTimeOffset(2026, 12, 13, 18, 0, 0, TimeSpan.FromHours(8));
        var task = new ReminderTask("p", "a", due, true);
        static ReminderTask? FromSync(string date, bool done = false, bool deleted = false) =>
            ReminderTask.FromTodoist(JsonSerializer.SerializeToElement(new
            {
                id = "a", project_id = "p", @checked = done, is_deleted = deleted,
                due = new { date, timezone = date.EndsWith('Z') ? "Asia/Shanghai" : null },
                deadline = new { date = "2026-12-14" }
            }));
        const string fixedDate = "2026-12-13T10:00:00.000000Z";
        Require(FromSync(fixedDate) == task && FromSync(fixedDate, done: true) is null &&
            FromSync(fixedDate, deleted: true) is null, "Todoist UTC occurrence, completion and deletion");
        foreach (var noInstant in new[] { "2026-12-13", "2026-12-13T18:00:00", "bad-dateZ" })
            Require(FromSync(noInstant) is { DueInstant: null }, "do not assign the worker's zone or infer a time from a deadline");
        var conflicting = ReminderTask.FromTodoist(JsonSerializer.SerializeToElement(new
        {
            id = "a", project_id = "p", @checked = false, is_completed = true, is_deleted = false,
            due = new { date = fixedDate }
        }));
        Require(conflicting is null, "conflicting completion flags cannot authorize delivery");
        using var cancellation = new CancellationTokenSource();
        int reads = 0, sends = 0;
        var gate = new TaskCompletionSource<ReminderTask?>();
        Task<bool> Pending() => DotReminderPolicy.TryDeliver(task, due,
            _ => { reads++; return gate.Task; },
            (_, _) => { sends++; return Task.FromResult(true); }, cancellation.Token);
        var pending = Pending();
        Require(reads == 1 && !pending.IsCompleted, "fresh read pending");
        cancellation.Cancel();
        gate.SetResult(task);
        Require(!await pending && !await Pending() && reads == 1 && sends == 0,
            "cancellation during or before recheck must never call the receiver");
        Console.WriteLine("PASS #11 simulated cancellation before and during fresh read, conflicting completion flags");
        var seen = new HashSet<string>();
        Task<bool> Attempt(ReminderTask scheduled, ReminderTask? current, DateTimeOffset now) =>
            DotReminderPolicy.TryDeliver(scheduled, now, _ => Task.FromResult(current),
                (key, _) => Task.FromResult(seen.Add(key)));
        var moved = task with { DueInstant = due.AddHours(1) };
        var date = task with { DueInstant = null };
        Require(!await Attempt(date, date, due) && !await Attempt(task, task, due.AddSeconds(-1)) &&
            !await Attempt(task, moved, due) && !await Attempt(task, task with { Active = false }, due) &&
            !await Attempt(task, null, due) && !await Attempt(task, task with { ProjectId = "other" }, due),
            "no invented clock or stale send");
        var utc = task with { DueInstant = due.ToUniversalTime() };
        Require(await Attempt(task, utc, due) && !await Attempt(utc, task, due) &&
            await Attempt(moved, moved, due.AddHours(1)) && seen.Count == 2, "UTC instant dedup and rescheduling");
        await CheckReminderRetries(task, due).ConfigureAwait(false);
        Console.WriteLine("PASS simulated reminder policy only (no Dot delivery)");
    }

    // Model an idempotent receiver, not a local timer. Open a new connection for
    // each request so correctness cannot depend on any worker's in-memory cache.
    private static async Task CheckReminderRetries(ReminderTask task, DateTimeOffset due)
    {
        var directory = Directory.CreateTempSubdirectory("HubReminder-");
        string connection = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory.FullName, "receipts.db"), Pooling = false
        }.ToString();
        int Execute(string sql, string? key = null)
        {
            using var db = new SqliteConnection(connection);
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = sql;
            if (key is not null) command.Parameters.AddWithValue("$key", key);
            return command.ExecuteNonQuery();
        }
        Task<bool> Receive(string key, ReminderTask _) => Task.FromResult(Execute(
            "INSERT INTO receipts VALUES ($key) ON CONFLICT(id) DO NOTHING", key) == 1);
        Task<bool> Retry(ReminderTask scheduled, ReminderTask current) =>
            DotReminderPolicy.TryDeliver(scheduled, due.AddDays(1), _ => Task.FromResult<ReminderTask?>(current), Receive);
        try
        {
            Execute("CREATE TABLE receipts(id TEXT PRIMARY KEY)");
            try
            {
                await DotReminderPolicy.TryDeliver(task, due,
                    _ => Task.FromException<ReminderTask?>(new IOException("offline")), Receive);
                throw new InvalidOperationException("an unavailable source must not be treated as a successful refresh");
            }
            catch (IOException) { }
            var changed = task with { DueInstant = due.AddHours(1) };
            Require(!await Retry(task, changed), "a reschedule during an outage invalidates the old occurrence");
            try
            {
                await DotReminderPolicy.TryDeliver(task, due, _ => Task.FromResult<ReminderTask?>(task), async (key, item) =>
                {
                    Require(await Receive(key, item), "no send when the task could not be rechecked");
                    throw new IOException("response lost after acceptance");
                });
                throw new InvalidOperationException("an unacknowledged delivery must not be reported as successful");
            }
            catch (IOException) { }
            var utc = task with { DueInstant = due.ToUniversalTime() };
            Require(!await Retry(utc, task), "a lost receipt and a different zone still identify the same delivery");
            var results = await Task.WhenAll(Task.Run(() => Retry(changed, changed)),
                Task.Run(() => Retry(changed, changed))).ConfigureAwait(false);
            var other = changed with { Id = "another" };
            Require(results.Count(delivered => delivered) == 1 && await Retry(other, other),
                "concurrent retries share an occurrence, not a different task with the same due time");
            Console.WriteLine("PASS #11 simulated receiver, offline recheck, lost acknowledgement and concurrent retries");
        }
        finally { directory.Delete(true); }
    }
}
