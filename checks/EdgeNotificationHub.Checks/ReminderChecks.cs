using EdgeNotificationHub.Reminders;

internal static partial class Program
{
    private static async Task CheckReminderPolicy()
    {
        var due = new DateTimeOffset(2026, 12, 13, 18, 0, 0, TimeSpan.FromHours(8));
        var task = new ReminderTask("p", "a", due, true);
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
