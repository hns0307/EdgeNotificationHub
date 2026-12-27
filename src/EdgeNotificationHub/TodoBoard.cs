using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EdgeNotificationHub;

internal sealed record TodoTarget(string ProjectId, string Repository)
{
    internal bool Valid => Regex.IsMatch(ProjectId, @"^[A-Za-z0-9_-]{1,80}$") &&
        Regex.IsMatch(Repository, @"^[A-Za-z0-9-]+/[A-Za-z0-9_.-]+$");
    // Bind the cursor to this credential without persisting a reusable credential.
    internal string CacheScope(string token) => Convert.ToHexString(HMACSHA256.HashData(
        Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes($"EdgeHub/Todoist/v1|{ProjectId}|{Repository.ToLowerInvariant()}")));
    internal string IssuePrefix => $"https://github.com/{Repository}/issues/";

    internal string FindIssue(string description)
    {
        string prefix = IssuePrefix;
        foreach (string raw in description.Split('\n'))
        {
            string line = raw.Trim();
            // Todoist can wrap a pasted permalink in Markdown. Use the target, not the label.
            int marker = line.LastIndexOf("](", StringComparison.Ordinal);
            if (line.StartsWith('[') && marker > 0 && line.EndsWith(')'))
                line = line[(marker + 2)..^1];
            if (!line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || line.Any(char.IsWhiteSpace)) continue;
            var number = line.AsSpan(prefix.Length);
            int suffix = number.IndexOfAny('?', '#');
            if (suffix >= 0) number = number[..suffix];
            if (number.EndsWith("/")) number = number[..^1];
            if (long.TryParse(number, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var id) && id > 0)
                return Repository + "#" + id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return "";
    }

    internal static TodoTarget? Read()
    {
        var explicitPath = Environment.GetEnvironmentVariable("HUB_TODOIST_CONFIG");
        if (!string.IsNullOrWhiteSpace(explicitPath)) return ReadFile(Path.GetFullPath(explicitPath));

        // Portable installations can place the untracked config alongside the launcher; source checkouts use the repository root.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; dir is not null && i < 8; i++, dir = dir.Parent)
        {
            bool nearExecutable = i <= 1;
            bool projectRoot = File.Exists(Path.Combine(dir.FullName, "src", "EdgeNotificationHub", "EdgeNotificationHub.csproj"));
            if ((!nearExecutable && !projectRoot) || !File.Exists(Path.Combine(dir.FullName, "todoist.project.json"))) continue;
            return ReadFile(Path.Combine(dir.FullName, "todoist.project.json"));
        }
        return null;
    }

    private static TodoTarget? ReadFile(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var target = new TodoTarget(doc.RootElement.GetProperty("projectId").GetString() ?? "",
            doc.RootElement.GetProperty("repository").GetString() ?? "");
        return target.Valid ? target : null;
    }
}

internal sealed record TodoRow(string Id, string Name, string Issue, string Due)
{
    public string Info => string.Join(" · ", new[] { Issue, Due }.Where(value => value.Length > 0));
}

internal sealed record PendingTodoAdd(Guid Uuid, Guid TempId, DateTimeOffset Created);

internal sealed class TodoCache
{
    public string Scope { get; set; } = "";
    public string Cursor { get; set; } = "*";
    // Older cached rows don't contain descriptions. Refresh once without changing
    // account scope or discarding unresolved command receipts.
    public bool PermalinksIndexed { get; set; }
    public Dictionary<string, TodoRow> Rows { get; set; } = new();
    public DateTimeOffset? Updated { get; set; }
    public Dictionary<string, PendingTodoAdd> PendingAdds { get; set; } = new();

    private static string ReadId(JsonElement item, string field)
    {
        if (item.TryGetProperty(field, out var value))
        {
            if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } id &&
                !id.Any(char.IsWhiteSpace)) return id;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetUInt64(out var number) && number > 0)
                return value.GetRawText();
        }
        throw new InvalidDataException();
    }

    private static bool? ReadFlag(JsonElement item, string key)
    {
        if (!item.TryGetProperty(key, out var value)) return null;
        return value.ToString() switch
        {
            "True" or "true" or "1" => true,
            "False" or "false" or "0" => false,
            _ => throw new InvalidDataException()
        };
    }

    internal TodoCache Merge(JsonElement delta, TodoTarget target, DateTimeOffset now)
    {
        string cursor = delta.GetProperty("sync_token").GetString() ?? "";
        bool full = delta.GetProperty("full_sync").GetBoolean();
        if (string.IsNullOrWhiteSpace(cursor) || cursor == "*" || (full && !delta.TryGetProperty("items", out _)))
            throw new InvalidDataException();
        var rows = full ? new Dictionary<string, TodoRow>() : new(Rows);
        if (delta.TryGetProperty("items", out var items))
        {
            // A single snapshot has no ordering contract for conflicting versions.
            // Never let a second row silently erase an Issue link before a write.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in items.EnumerateArray())
            {
                string id = ReadId(item, "id");
                if (!seen.Add(id)) throw new InvalidDataException();
                bool removed = ReadFlag(item, "is_deleted") == true;
                if (!removed)
                {
                    var done = ReadFlag(item, "checked");
                    var completed = ReadFlag(item, "is_completed");
                    if (done.HasValue && completed.HasValue && done != completed) throw new InvalidDataException();
                    removed = done ?? completed ?? false;
                }
                // Tombstones need no project. A move needs a valid destination but no title.
                if (removed || ReadId(item, "project_id") != target.ProjectId)
                {
                    rows.Remove(id);
                    continue;
                }
                // An incomplete live row could erase an Issue link and authorize a duplicate add.
                var content = item.GetProperty("content").GetString();
                if (string.IsNullOrWhiteSpace(content)) throw new InvalidDataException();
                var description = item.TryGetProperty("description", out var desc) ? desc.GetString() ?? "" : "";
                string issue = target.FindIssue(description);
                string due = item.TryGetProperty("due", out var d) && d.ValueKind == JsonValueKind.Object &&
                    d.TryGetProperty("date", out var date) ? date.ToString() : "";
                rows[id] = new(id, content, issue, due);
            }
        }
        // Todoist guarantees command UUID deduplication for at least 14 days.
        var pending = (PendingAdds ?? []).Where(pair => pair.Value is { } add &&
            add.Created <= now && now - add.Created < TimeSpan.FromDays(14)).ToDictionary();
        return new() { Scope = Scope, Cursor = cursor, Rows = rows, Updated = now, PendingAdds = pending,
            PermalinksIndexed = full || PermalinksIndexed || Rows.Count == 0 };
    }
}

internal sealed partial class TodoBoard(
    BoardViewModel board, HttpClient? transport = null, Func<(TodoTarget? Target, string? Token)>? testConfig = null) : ObservableObject
{
    private static readonly HttpClient client = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(20) };
    private sealed class Session(string? suppliedToken)
    {
        internal readonly CancellationTokenSource Cancellation = new();
        internal readonly string? SuppliedToken = suppliedToken;
        internal TodoTarget? Target;
        internal string? Scope;
        internal DateTimeOffset NextRead;
        internal bool Busy;
    }

    private Session? session;
    private long draftRevision;
    partial void OnTitleChanged(string value) => draftRevision++;
    partial void OnIssueChanged(string value) => draftRevision++;

    [ObservableProperty] private string destination = "";
    [ObservableProperty] private bool enabled;
    [ObservableProperty] private bool ready;
    [ObservableProperty] private string status = "配置后可手动开启同步";
    [ObservableProperty] private string title = "";
    [ObservableProperty] private string issue = "";
    [ObservableProperty] private TodoRow[] rows = [];
    public string ToggleText => Enabled ? "停止同步" : "开始同步";
    [ObservableProperty] private string cardSummary = "Todoist 未同步";

    partial void OnEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(ToggleText));
        CardSummary = value ? "同步中…" : "Todoist 未同步";
    }

    private (TodoTarget? Target, string? Token) Configuration(Session current) =>
        testConfig?.Invoke() ?? (TodoTarget.Read(), current.SuppliedToken ?? Environment.GetEnvironmentVariable("HUB_TODOIST_TOKEN"));

    private bool CheckTarget(Session current, TodoTarget? target, string? token)
    {
        if (target is null || !target.Valid || string.IsNullOrWhiteSpace(token))
        {
            Stop(keepDraft: true);
            Status = "尚未配置项目和本地凭据。请检查配置并重新开始同步。";
            return false;
        }
        var scope = target.CacheScope(token.Trim());
        if (current.Scope is not null && current.Scope != scope)
        {
            Stop(keepDraft: true);
            Status = "目标项目、仓库或凭据已变更，已停止同步。请重新连接并确认目标后再提交。";
            return false;
        }
        current.Scope = scope;
        current.Target ??= target;
        Destination = $"目标项目 {current.Target.ProjectId} · {current.Target.Repository}";
        return true;
    }

    internal async Task Toggle(string? suppliedToken = null)
    {
        if (Enabled) { Stop(); return; }
        session = new(string.IsNullOrWhiteSpace(suppliedToken) ? null : suppliedToken.Trim());
        Enabled = true;
        await Sync(force: true);
    }

    internal void Stop(bool keepDraft = false)
    {
        var previous = session;
        Destination = "";
        session = null;
        previous?.Cancellation.Cancel();
        previous?.Cancellation.Dispose();
        Enabled = false;
        Ready = false;
        Rows = [];
        if (!keepDraft) Title = Issue = "";
        Status = "待办同步关闭。已发送的 Todoist 操作不会撤销。";
    }

    internal async Task Sync(bool force = false, TodoRow? complete = null, bool add = false)
    {
        if (!Enabled || session is not { } current || current.Busy ||
            !force && DateTimeOffset.UtcNow < current.NextRead) return;
        var ct = current.Cancellation.Token;
        string title = Title.Trim(), number = Issue.Trim();
        long revision = draftRevision;
        if (add && (title.Length is < 1 or > 500 || number.Length > 0 && !Regex.IsMatch(number, @"^[1-9][0-9]{0,15}$")))
        {
            Status = "请输入 1–500 字的标题，Issue 可留空或填写正整数。";
            return;
        }
        current.Busy = true;
        Ready = false;
        bool wrote = false, attemptedWrite = false;
        TodoCache? cache = null;
        try
        {
            var config = Configuration(current);
            if (!CheckTarget(current, config.Target, config.Token)) return;
            var target = current.Target!;
            string token = config.Token!.Trim();
            cache = board.Document.Todo;
            if (cache.Scope != current.Scope) cache = new() { Scope = current.Scope! };
            ShowRows(cache);
            Status = "同步中…";
            cache = await ReadDelta(cache, target, token, ct, beforeWrite: add || complete is not null);
            if (ct.IsCancellationRequested || session != current) return;
            bool persisted = Persist(cache);

            if (add || complete is not null)
            {
                // Configuration can change while the preflight read is pending.
                config = Configuration(current);
                if (!CheckTarget(current, config.Target, config.Token)) return;
                if (add && number.Length > 0 && cache.Rows.Values.Any(row => row.Issue.Equals(target.Repository + "#" + number, StringComparison.OrdinalIgnoreCase)))
                { Status = "该 Issue 已关联一条未完成待办，不重复新增。"; return; }

                string? draftKey = null;
                object command;
                string uuid;
                if (add)
                {
                    // A connection can drop after Todoist applied the command. Keep only
                    // opaque IDs and a scoped fingerprint for the next manual retry.
                    draftKey = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(token),
                        Encoding.UTF8.GetBytes($"EdgeHub/Todoist/add|{cache.Scope}|{number}|{title}")));
                    if (!cache.PendingAdds.TryGetValue(draftKey, out var pending))
                    {
                        pending = new(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow);
                        cache.PendingAdds[draftKey] = pending;
                        persisted = board.Save();
                        // A later layout save must not retain IDs for an unsent command.
                        if (!persisted) cache.PendingAdds.Remove(draftKey);
                    }
                    // A retry must keep the original IDs if its preflight save failed.
                    if (!persisted)
                    {
                        Status = "无法保存重试记录，本次未发送。请先解决布局保存问题，核对待办后再手动重试。";
                        return;
                    }
                    uuid = pending.Uuid.ToString();
                    command = new { type = "item_add", uuid, temp_id = pending.TempId,
                        args = new { project_id = target.ProjectId, content = title,
                            description = number.Length == 0 ? "" : target.IssuePrefix + number } };
                }
                else
                {
                    if (!cache.Rows.TryGetValue(complete!.Id, out var latest))
                    { Status = "任务已完成、已删除或已移出此项目，未发送修改。"; return; }
                    // A recurring task can advance to its next date under the same ID.
                    // Only close the version the user saw when clicking the button.
                    if (latest != complete)
                    { Status = "任务已更新，未发送完成请求。请核对后再决定是否完成。"; return; }
                    uuid = Guid.NewGuid().ToString();
                    command = new { type = "item_close", uuid, args = new { id = latest.Id } };
                }
                attemptedWrite = true;
                var result = await Post(token, new() { ["commands"] = JsonSerializer.Serialize(new[] { command }) }, ct);
                if (session != current) return;
                var outcome = result.GetProperty("sync_status").GetProperty(uuid);
                bool accepted = outcome.ValueKind == JsonValueKind.String && outcome.GetString() == "ok";
                // A malformed receipt or transient command error does not establish
                // rejection. Keep the same IDs available for a manual retry.
                if (!accepted && !IsTerminalRejection(outcome))
                    throw new InvalidDataException();
                if (draftKey is not null)
                {
                    cache.PendingAdds.Remove(draftKey);
                    board.Save();
                }
                if (!accepted)
                { Status = "Todoist 拒绝此操作；请从项目核对任务状态。"; return; }
                wrote = true;
                if (ct.IsCancellationRequested || session != current) return;
                if (add && revision == draftRevision) Title = Issue = "";
                cache = await ReadDelta(cache, target, token, ct);
                if (ct.IsCancellationRequested || session != current) return;
                Persist(cache);
            }
            Status = $"本项目 {Rows.Length} 项未完成 · {cache.Updated?.ToLocalTime():HH:mm:ss} 更新";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error) when (error is InvalidDataException or FormatException or HttpRequestException or JsonException or IOException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException or KeyNotFoundException or OperationCanceledException)
        {
            if (session != current) return;
            bool auth = error is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden };
            if (auth)
            {
                HideCachedRows();
                board.Document.Todo = new();
                board.Save(PrivacyChange.ClearTodo);
                Status = "Todoist 未授权，或账号尚未验证邮箱。同步已停止。";
                StopWithoutReplacingStatus();
            }
            else
            {
                string stale = cache?.Updated is { } time ? $" · 本地缓存 {time.ToLocalTime():MM-dd HH:mm}" : "";
                CardSummary = cache?.Updated is null ? "同步不可用" : $"缓存 · {Rows.Length} 项未完成";
                Status = (wrote ? "已提交，但刷新失败；请刷新后查看。" :
                    attemptedWrite ? "提交结果不确定，请先刷新，勿重复提交。" : "同步暂不可用，请检查网络或项目配置。") + stale;
            }
        }
        finally
        {
            current.Busy = false;
            current.NextRead = DateTimeOffset.UtcNow.AddMinutes(2);
            if (session == current) Ready = current.Target is not null;
        }
    }

    private static bool IsTerminalRejection(JsonElement outcome) =>
        outcome.ValueKind == JsonValueKind.Object &&
        outcome.TryGetProperty("http_code", out var code) && code.ValueKind == JsonValueKind.Number &&
        code.TryGetInt32(out int status) && status is 400 or 403 or 404 or 409 or 422;

    private void HideCachedRows() => Rows = [];

    private void StopWithoutReplacingStatus()
    {
        var message = Status;
        Stop();
        Status = message;
    }

    private bool Persist(TodoCache cache)
    {
        board.Document.Todo = cache;
        bool saved = board.Save();
        ShowRows(cache);
        CardSummary = $"{Rows.Length} 项未完成";
        return saved;
    }

    private void ShowRows(TodoCache cache) => Rows = cache.Rows.Values
        .OrderBy(row => row.Due.Length == 0 ? "\uffff" : row.Due, StringComparer.Ordinal)
        .ThenBy(row => row.Name, StringComparer.CurrentCulture).ToArray();

    private async Task<TodoCache> ReadDelta(TodoCache cache, TodoTarget target, string token, CancellationToken ct,
        bool beforeWrite = false)
    {
        async Task<JsonElement> Read(string cursor) =>
            await Post(token, new() { ["resource_types"] = "[\"items\"]", ["sync_token"] = cursor }, ct);
        JsonElement delta;
        string cursor = !cache.PermalinksIndexed && cache.Rows.Count != 0 ? "*" : cache.Cursor;
        try { delta = await Read(cursor); }
        catch (HttpRequestException error) when (cursor != "*" && error.StatusCode == HttpStatusCode.BadRequest)
        { cursor = "*"; delta = await Read(cursor); }
        bool full = delta.GetProperty("full_sync").GetBoolean();
        if (cursor == "*" && !full) throw new InvalidDataException();
        var next = cache.Merge(delta, target, DateTimeOffset.UtcNow);
        // Full snapshots may lag for large accounts. Reconcile once before
        // deciding whether an Issue already has a task or a task can be closed.
        if (beforeWrite && full)
            next = next.Merge(await Read(next.Cursor), target, DateTimeOffset.UtcNow);
        return next;
    }

    private async Task<JsonElement> Post(string token, Dictionary<string, string> form, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.todoist.com/api/v1/sync");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        request.Content = new FormUrlEncodedContent(form);
        using var response = await (transport ?? client).SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return json.RootElement.Clone();
    }
}
