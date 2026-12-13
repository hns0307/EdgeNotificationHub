// Host-independent policy. The cloud adapter must supply a fresh Todoist read
// and durable, atomic delivery keyed by the supplied idempotency key.
namespace EdgeNotificationHub.Reminders;

internal sealed record ReminderTask(string ProjectId, string Id, DateTimeOffset? DueInstant, bool Active);

internal static class DotReminderPolicy
{
    // A date without a time, or a floating time without a known zone, maps to null.
    internal static async Task<bool> TryDeliver(ReminderTask scheduled, DateTimeOffset now,
        Func<string, Task<ReminderTask?>> readCurrent,
        Func<string, ReminderTask, Task<bool>> deliverOnce)
    {
        if (!scheduled.Active || scheduled.DueInstant is not { } due || now < due ||
            string.IsNullOrWhiteSpace(scheduled.Id) || string.IsNullOrWhiteSpace(scheduled.ProjectId))
            return false;
        var current = await readCurrent(scheduled.Id);
        if (current != scheduled) return false;
        string key = FormattableString.Invariant($"todoist:{scheduled.Id}:{due.UtcTicks}");
        return await deliverOnce(key, current);
    }
}
