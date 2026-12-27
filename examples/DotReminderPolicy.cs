// Host-independent policy. The cloud adapter must supply a fresh Todoist read
// and durable, atomic delivery keyed by the supplied idempotency key.
using System.Text.Json;

namespace EdgeNotificationHub.Reminders;

internal sealed record ReminderTask(string ProjectId, string Id, DateTimeOffset? DueInstant, bool Active)
{
    // The Sync API serializes fixed-zone occurrences in UTC. Never let the
    // worker's machine zone turn a floating time or date-only deadline into one.
    internal static ReminderTask? FromTodoist(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object ||
            !item.TryGetProperty("project_id", out var project) || project.ValueKind != JsonValueKind.String ||
            !item.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String ||
            !item.TryGetProperty("checked", out var done) || done.ValueKind != JsonValueKind.False ||
            (item.TryGetProperty("is_completed", out var completed) && completed.ValueKind != JsonValueKind.False) ||
            !item.TryGetProperty("is_deleted", out var deleted) || deleted.ValueKind != JsonValueKind.False)
            return null;

        DateTimeOffset? instant = null;
        if (item.TryGetProperty("due", out var due) && due.ValueKind == JsonValueKind.Object &&
            due.TryGetProperty("date", out var date) && date.ValueKind == JsonValueKind.String &&
            date.GetString()!.EndsWith('Z') && date.TryGetDateTimeOffset(out var utc))
            instant = utc;
        return new(project.GetString()!, id.GetString()!, instant, true);
    }
}

internal static class DotReminderPolicy
{
    // A date without a time, or a floating time without a known zone, maps to null.
    internal static async Task<bool> TryDeliver(ReminderTask scheduled, DateTimeOffset now,
        Func<string, Task<ReminderTask?>> readCurrent,
        Func<string, ReminderTask, Task<bool>> deliverOnce, CancellationToken cancellation = default)
    {
        if (cancellation.IsCancellationRequested || !scheduled.Active || scheduled.DueInstant is not { } due || now < due ||
            string.IsNullOrWhiteSpace(scheduled.Id) || string.IsNullOrWhiteSpace(scheduled.ProjectId))
            return false;
        var current = await readCurrent(scheduled.Id);
        // A scheduler may withdraw the occurrence while the fresh read is in flight.
        // Once handed off, the receiver still owns atomic delivery and deduplication.
        if (cancellation.IsCancellationRequested || current != scheduled) return false;
        string key = FormattableString.Invariant($"todoist:{scheduled.Id}:{due.UtcTicks}");
        return await deliverOnce(key, current);
    }
}
