namespace EdgeNotificationHub;

public enum CardKind { Tasks, Notifications, Usage, GitHub, System }

public sealed record CardLine(string Label, string Value);

public sealed record HubCard(
    string Id, CardKind Kind, string Category, string Title, string Summary,
    IReadOnlyList<CardLine> Lines, bool IsDemo = false, Uri? OpenUri = null);

public interface ICardSource
{
    Task<IReadOnlyList<HubCard>> ReadCardsAsync(CancellationToken cancellationToken);
}

public sealed record HubTask(
    string ProjectId, string TaskId, string Title, bool Completed, DateTimeOffset? DueAt,
    string? RepositoryId, string? IssueId);

public sealed record TaskChanges(
    IReadOnlyList<HubTask> Upserts, IReadOnlyList<string> DeletedTaskIds, string NextCursor);

public interface ISharedTaskSource : ICardSource
{
    Task<TaskChanges> ReadChangesAsync(string? cursor, CancellationToken cancellationToken);
    Task<HubTask> UpsertAsync(HubTask task, CancellationToken cancellationToken);
}

// Future external-process payload. The host renders only its own card templates.
public sealed record ExtensionCards(int ProtocolVersion, IReadOnlyList<HubCard> Cards);

internal static class DemoCards
{
    internal static readonly IReadOnlyList<HubCard> All =
    [
        new("tasks", CardKind.Tasks, "待办", "项目待办", "3 项待处理",
            [new("Edge Hub", "验收拖拽与贴边"), new("迭代计划", "整理下一阶段接口")], true),
        new("github", CardKind.GitHub, "协作", "GitHub", "2 个仓库有更新",
            [new("edge-hub", "PR #12 等待审阅"), new("sample-app", "Issue #46 有回复")], true)
    ];
}
