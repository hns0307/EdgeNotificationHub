using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EdgeNotificationHub;

internal static class ExtensionFailure
{
    internal const string Missing = "未找到扩展文件，请重新选择可信的 .exe。";
    internal const string Exit = "扩展返回了失败状态，请检查扩展后刷新。";
    internal const string Size = "扩展输出超过 64 KiB，请精简后刷新。";
    internal const string Version = "扩展版本不兼容，请选择支持卡片协议 v1 的版本。";
    internal const string Shape = "扩展数据结构不正确，请检查 v1 JSON 格式。";
    internal const string Cards = "请检查扩展的 cards 数组，最多支持 12 张卡片。";
    internal const string Id = "卡片 ID 无效或重复，请修正后刷新。";
    internal const string Lines = "请检查扩展的 lines 数组，每张卡最多 8 行。";
    internal const string Field = "卡片字段无效，请检查必填项、文本类型、长度与控制字符。";

    // Only return fixed Hub strings. Exception messages can contain file paths or payload fragments.
    internal static string Explain(Exception error) => error switch
    {
        TimeoutException => "扩展超过 4 秒未返回，请重试或停止。",
        JsonException => "扩展输出不是有效的 JSON，请检查标准输出后刷新。",
        InvalidDataException invalid => invalid.Message switch
        {
            Missing => Missing, Exit => Exit, Size => Size, Version => Version, Shape => Shape,
            Cards => Cards, Id => Id, Lines => Lines, Field => Field,
            _ => "扩展数据无效，请检查卡片协议后刷新。"
        },
        UnauthorizedAccessException => "无法访问扩展，请检查文件权限或重新选择。",
        System.ComponentModel.Win32Exception => "无法启动扩展，请确认文件可运行后重新选择。",
        _ => "无法读取扩展，请刷新或重新选择可信文件。"
    };
}

internal static class ExtensionProtocol
{
    internal const int Version = 1, MaxPayload = 64 * 1024;
    internal const string Argument = "--hub-card-v1";

    internal static HubCard[] Parse(ReadOnlyMemory<byte> json, string sourceId)
    {
        if (json.Length > MaxPayload) throw new InvalidDataException(ExtensionFailure.Size);
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException(ExtensionFailure.Shape);
        if (!root.TryGetProperty("protocolVersion", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out var n) || n != Version)
            throw new InvalidDataException(ExtensionFailure.Version);
        if (!root.TryGetProperty("cards", out var cards) || cards.ValueKind != JsonValueKind.Array || cards.GetArrayLength() > 12)
            throw new InvalidDataException(ExtensionFailure.Cards);

        var used = new HashSet<string>(StringComparer.Ordinal);
        var output = new List<HubCard>();
        foreach (var card in cards.EnumerateArray())
        {
            string id = Text(card, "id", 40, required: true);
            if (!Regex.IsMatch(id, @"^[a-z0-9][a-z0-9-]*$") || !used.Add(id))
                throw new InvalidDataException(ExtensionFailure.Id);
            string title = Text(card, "title", 80, required: true);
            string summary = Text(card, "summary", 180);
            var lines = new List<CardLine>();
            if (card.TryGetProperty("lines", out var items))
            {
                if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > 8)
                    throw new InvalidDataException(ExtensionFailure.Lines);
                foreach (var item in items.EnumerateArray())
                    lines.Add(new(Text(item, "label", 45, required: true), Text(item, "value", 180)));
            }
            output.Add(new($"ext:{sourceId}:{id}", CardKind.Extension, "扩展", title, summary, lines));
        }
        return output.ToArray();
    }

    private static string Text(JsonElement value, string name, int max, bool required = false)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException(ExtensionFailure.Shape);
        if (!value.TryGetProperty(name, out var field) && !required) return "";
        if (field.ValueKind != JsonValueKind.String) throw new InvalidDataException(ExtensionFailure.Field);
        string text;
        // JsonDocument defers validation of escaped surrogate pairs until GetString.
        try { text = field.GetString()!.Trim(); }
        catch (InvalidOperationException error) { throw new InvalidDataException(ExtensionFailure.Field, error); }
        if ((required && text.Length == 0) || text.Length > max || text.Any(char.IsControl))
            throw new InvalidDataException(ExtensionFailure.Field);
        return text;
    }

    internal static string SourceId(string executable) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(executable).ToUpperInvariant())))[..24];
}

internal static class ExtensionRunner
{
    internal static async Task<HubCard[]> Read(string executable, CancellationToken cancellation, TimeSpan? testBudget = null)
    {
        executable = Path.GetFullPath(executable);
        if (!Path.GetExtension(executable).Equals(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(executable))
            throw new InvalidDataException(ExtensionFailure.Missing);
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        start.ArgumentList.Add(ExtensionProtocol.Argument);
        // Do not pass the Hub parent process's API credentials or profile environment.
        start.Environment.Clear();
        foreach (string name in new[] { "SystemRoot", "WINDIR", "TEMP", "TMP" })
            if (Environment.GetEnvironmentVariable(name) is { } value) start.Environment[name] = value;
        return await ReadProcess(start, cancellation, testBudget ?? TimeSpan.FromSeconds(4)).ConfigureAwait(false);
    }

    internal static async Task<HubCard[]> ReadProcess(ProcessStartInfo start, CancellationToken cancellation, TimeSpan budget)
    {
        cancellation.ThrowIfCancellationRequested();
        if (budget <= TimeSpan.Zero) throw new TimeoutException();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(budget);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("扩展无法启动。");
        try
        {
            process.StandardInput.Close();
            var read = ReadBounded(process.StandardOutput.BaseStream, deadline.Token);
            ObserveFault(read);
            // Consume stderr separately to avoid deadlocks; it is neither interpreted nor logged.
            var drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null, deadline.Token);
            ObserveFault(drain);
            // A pipe may ignore cancellation while blocked in a synchronous OS read.
            // Bound our wait independently so cleanup can terminate a stalled producer.
            var payload = await read.WaitAsync(deadline.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            await drain.WaitAsync(deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new InvalidDataException(ExtensionFailure.Exit);
            return ExtensionProtocol.Parse(payload, ExtensionProtocol.SourceId(start.FileName));
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new TimeoutException("扩展未在 4 秒内返回。");
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
    }

    private static void ObserveFault(Task task) =>
        _ = task.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    internal static async Task<byte[]> ReadBounded(Stream stream, CancellationToken cancellation)
    {
        using var output = new MemoryStream();
        byte[] buffer = new byte[4096];
        int count;
        while ((count = await stream.ReadAsync(buffer, cancellation).ConfigureAwait(false)) != 0)
        {
            if (output.Length + count > ExtensionProtocol.MaxPayload) throw new InvalidDataException(ExtensionFailure.Size);
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }
}

internal sealed class ExtensionCardChoice(BoardViewModel board, HubCard card)
{
    public string Title => card.Title;
    public bool Visible
    {
        get => !board.Document.HiddenExtensionCards.Contains(card.Id);
        set => board.SetExtensionVisible(card, value);
    }
}

internal sealed partial class ExtensionBoard(BoardViewModel board) : ObservableObject
{
    [ObservableProperty] private ExtensionCardChoice[] choices = [];

    internal void UpdateChoices(IEnumerable<HubCard> snapshot) =>
        Choices = snapshot.Select(card => new ExtensionCardChoice(board, card)).ToArray();

    private string? executable;
    private CancellationTokenSource? running;
    internal Func<string, CancellationToken, Task<HubCard[]>> ReadCards { get; set; } =
        (path, token) => ExtensionRunner.Read(path, token);
    public bool CanRefresh => Enabled && !Busy;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanRefresh))] private bool enabled;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanRefresh))] private bool busy;
    [ObservableProperty] private string status = "只运行你信任的独立扩展。打开应用后需要重新选择。";

    internal async Task Select(string file)
    {
        Stop();
        executable = file;
        Enabled = true;
        await Refresh();
    }

    internal async Task Refresh()
    {
        if (executable is not { } path || running is not null) return;
        var request = new CancellationTokenSource();
        running = request;
        Busy = true;
        Status = "正在读取扩展卡片…";
        try
        {
            var cards = await ReadCards(path, request.Token);
            if (running != request) return;
            board.ReplaceExtensionCards(cards);
            Status = $"已加载 {cards.Length} 张卡片 · {DateTime.Now:HH:mm:ss}";
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidDataException or TimeoutException or JsonException or IOException or
            InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            if (running != request) return;
            board.ReplaceExtensionCards([]);
            Status = ExtensionFailure.Explain(error);
        }
        finally
        {
            if (running == request) { running = null; Busy = false; }
            request.Dispose();
        }
    }

    internal void Stop()
    {
        var previous = running;
        running = null;
        previous?.Cancel();
        executable = null;
        Enabled = Busy = false;
        board.ReplaceExtensionCards([]);
        Status = "扩展已停止。";
    }
}
