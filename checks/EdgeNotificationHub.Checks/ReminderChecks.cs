using EdgeNotificationHub.Reminders;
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
        Console.WriteLine("PASS simulated reminder policy only (no Dot delivery)");
    }
}
