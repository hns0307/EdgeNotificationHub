using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EdgeNotificationHub;

internal sealed record TodoTarget(string ProjectId, string Repository)
{
    internal bool Valid => Regex.IsMatch(ProjectId, @"^[A-Za-z0-9_-]{1,80}$") &&
        Regex.IsMatch(Repository, @"^[A-Za-z0-9-]+/[A-Za-z0-9_.-]+$");
    internal string Scope => ProjectId + "|" + Repository.ToLowerInvariant();
    internal string IssuePrefix => $"https://github.com/{Repository}/issues/";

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

internal sealed class TodoCache
{
    public string Scope { get; set; } = "";
    public string Cursor { get; set; } = "*";
    public Dictionary<string, TodoRow> Rows { get; set; } = new();
    public DateTimeOffset? Updated { get; set; }

    internal TodoCache Merge(JsonElement delta, TodoTarget target, DateTimeOffset now)
    {
        string cursor = delta.GetProperty("sync_token").GetString() ?? "";
        if (cursor.Length == 0) throw new InvalidDataException();
        var rows = delta.GetProperty("full_sync").GetBoolean() ? new Dictionary<string, TodoRow>() : new(Rows);
        if (delta.TryGetProperty("items", out var items))
        {
            foreach (var item in items.EnumerateArray())
            {
                string Field(string key) => item.TryGetProperty(key, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : "";
                bool Flag(string key) => Field(key) is "True" or "true" or "1";
                string id = Field("id");
                if (id.Length == 0) throw new InvalidDataException();
                if (Flag("is_deleted") || Flag("checked") || Flag("is_completed") || Field("project_id") != target.ProjectId)
                {
                    rows.Remove(id);
                    continue;
                }
                var description = Field("description");
                var issue = description.Split('\n').Select(s =>
                {
                    var line = s.Trim();
                    // Todoist may expand a pasted URL into a Markdown link.
                    int marker = line.LastIndexOf("](", StringComparison.Ordinal);
                    return line.StartsWith('[') && marker > 0 && line.EndsWith(')')
                        ? line[(marker + 2)..^1] : line;
                }).FirstOrDefault(s =>
                    s.StartsWith(target.IssuePrefix, StringComparison.OrdinalIgnoreCase) &&
                    long.TryParse(s[target.IssuePrefix.Length..], out var n) && n > 0);
                string due = item.TryGetProperty("due", out var d) && d.ValueKind == JsonValueKind.Object &&
                    d.TryGetProperty("date", out var date) ? date.ToString() : "";
                rows[id] = new(id, Field("content"), issue is null ? "" : target.Repository + "#" + issue[target.IssuePrefix.Length..], due);
            }
        }
        return new() { Scope = target.Scope, Cursor = cursor, Rows = rows, Updated = now };
    }
}

internal sealed partial class TodoBoard(
    BoardViewModel board, HttpClient? transport = null, Func<(TodoTarget? Target, string? Token)>? testConfig = null) : ObservableObject
{
    private static readonly HttpClient client = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(20) };
    private CancellationTokenSource? session;
    private DateTimeOffset nextRead;
    private bool busy;
    [ObservableProperty] private bool enabled;
    [ObservableProperty] private bool ready;
    [ObservableProperty] private string status = "待办同步关闭。配置后可手动开启。";
    [ObservableProperty] private string title = "";
    [ObservableProperty] private string issue = "";
    [ObservableProperty] private TodoRow[] rows = [];
    public string ToggleText => Enabled ? "停止同步" : "开始同步";
    public string CardSummary => Enabled ? $"{Rows.Length} 项 · 查看同步状态" : "Todoist 同步未开启";

    partial void OnEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(ToggleText));
        OnPropertyChanged(nameof(CardSummary));
    }

    partial void OnRowsChanged(TodoRow[] value) => OnPropertyChanged(nameof(CardSummary));

    private string? sessionToken;

    internal async Task Toggle(string? suppliedToken = null)
    {
        if (Enabled) { Stop(); return; }
        sessionToken = string.IsNullOrWhiteSpace(suppliedToken) ? null : suppliedToken.Trim();
        session = new();
        Enabled = true;
        await Sync(force: true);
    }

    internal void Stop()
    {
        var previous = session;
        sessionToken = null;
        session = null;
        previous?.Cancel();
        previous?.Dispose();
        Enabled = false;
        Ready = false;
        Rows = [];
        Title = Issue = "";
        Status = "待办同步关闭。已发送的 Todoist 操作不会撤销。";
    }

    internal async Task Sync(bool force = false, string? complete = null, bool add = false)
    {
        if (!Enabled || busy || !force && DateTimeOffset.UtcNow < nextRead || session is not { } current) return;
        var ct = current.Token;
        busy = true;
        Ready = false;
        bool wrote = false, attemptedWrite = false;
        TodoCache? cache = null;
        try
        {
            TodoTarget? target;
            string? token;
            if (testConfig is not null) (target, token) = testConfig();
            else { target = TodoTarget.Read(); token = sessionToken ?? Environment.GetEnvironmentVariable("HUB_TODOIST_TOKEN"); }
            if (target is null || !target.Valid || string.IsNullOrWhiteSpace(token))
            {
                Status = "尚未配置项目和本地凭据。请看 README；不要将凭据贴进聊天或提交到 Git。";
                Rows = [];
                StopWithoutReplacingStatus();
                return;
            }
            cache = board.Document.Todo;
            if (cache.Scope != target.Scope) cache = new() { Scope = target.Scope };
            ShowRows(cache);
            Status = "同步中…";
            cache = await ReadDelta(cache, target, token, ct);
            if (ct.IsCancellationRequested || session != current) return;
            Persist(cache);

            if (add || complete is not null)
            {
                string title = Title.Trim(), number = Issue.Trim();
                if (add && (title.Length is < 1 or > 500 || number.Length > 0 && !Regex.IsMatch(number, @"^[1-9][0-9]{0,15}$")))
                { Status = "请输入 1–500 字的标题；Issue 可留空或填写正整数。"; return; }
                if (add && number.Length > 0 && cache.Rows.Values.Any(row => row.Issue.Equals(target.Repository + "#" + number, StringComparison.OrdinalIgnoreCase)))
                { Status = "该 Issue 已关联一条未完成待办，不重复新增。"; return; }
                if (complete is not null && !cache.Rows.ContainsKey(complete))
                { Status = "任务已完成、已删除或已移出此项目，未发送修改。"; return; }

                string uuid = Guid.NewGuid().ToString();
                object command = add
                    ? new { type = "item_add", uuid, temp_id = Guid.NewGuid().ToString(),
                        args = new { project_id = target.ProjectId, content = title,
                            description = number.Length == 0 ? "" : target.IssuePrefix + number } }
                    : new { type = "item_close", uuid, args = new { id = complete } };
                attemptedWrite = true;
                var result = await Post(token, new() { ["commands"] = JsonSerializer.Serialize(new[] { command }) }, ct);
                if (result.GetProperty("sync_status").GetProperty(uuid).ToString() != "ok")
                { Status = "Todoist 拒绝此操作；请从项目核对任务状态。"; return; }
                wrote = true;
                if (ct.IsCancellationRequested || session != current) return;
                if (add) Title = Issue = "";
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
                board.Save();
                Status = "Todoist 未授权，或账号尚未验证邮箱。同步已停止。";
                StopWithoutReplacingStatus();
            }
            else
            {
                string stale = cache?.Updated is { } time ? $" · 本地缓存 {time.ToLocalTime():MM-dd HH:mm}" : "";
                Status = (wrote ? "已提交，但刷新失败；请刷新后查看。" :
                    attemptedWrite ? "提交结果不确定，请先刷新，勿重复提交。" : "同步暂不可用，请检查网络或项目配置。") + stale;
            }
        }
        finally
        {
            busy = false;
            Ready = Enabled;
            nextRead = DateTimeOffset.UtcNow.AddMinutes(2);
        }
    }

    private void HideCachedRows() => Rows = [];

    private void StopWithoutReplacingStatus()
    {
        var message = Status;
        Stop();
        Status = message;
    }

    private void Persist(TodoCache cache)
    {
        board.Document.Todo = cache;
        board.Save();
        ShowRows(cache);
    }

    private void ShowRows(TodoCache cache) => Rows = cache.Rows.Values
        .OrderBy(row => row.Due.Length == 0 ? "\uffff" : row.Due, StringComparer.Ordinal)
        .ThenBy(row => row.Name, StringComparer.CurrentCulture).ToArray();

    private async Task<TodoCache> ReadDelta(TodoCache cache, TodoTarget target, string token, CancellationToken ct)
    {
        async Task<JsonElement> Read(string cursor) =>
            await Post(token, new() { ["resource_types"] = "[\"items\"]", ["sync_token"] = cursor }, ct);
        JsonElement delta;
        try { delta = await Read(cache.Cursor); }
        catch (HttpRequestException error) when (cache.Cursor != "*" && error.StatusCode == HttpStatusCode.BadRequest)
        { delta = await Read("*"); }
        return cache.Merge(delta, target, DateTimeOffset.UtcNow);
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
