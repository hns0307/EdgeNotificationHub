using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace EdgeNotificationHub;

[Flags]
internal enum PrivacyChange
{
    None = 0, StopListener = 1, ClearTodo = 2, DisableReadRemoval = 4, HideToastPreviews = 8
}

internal sealed class LayoutStore(string path)
{
    private readonly string connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = path,
        DefaultTimeout = 2,
        Pooling = false
    }.ToString();

    private string StopMarker => path + ".edgehub-stop.pending";
    private string ClearMarker => path + ".edgehub-clear.pending";
    private string ReadRemovalMarker => path + ".edgehub-no-read-removal.pending";
    private string HidePreviewsMarker => path + ".edgehub-hide-previews.pending";
    internal PrivacyChange Pending { get; private set; }

    // A locked database must not undo an opt-out on the next launch. The empty
    // sidecars contain no user data and are retired only after a successful commit.
    internal void RecordPending(PrivacyChange change)
    {
        Pending |= change;
        // A previous marker can still be locked. Try every independent opt-out
        // before reporting failure, including during a retry of an earlier change.
        Exception? failure = null;
        void Record(PrivacyChange kind, string file)
        {
            if (!change.HasFlag(kind)) return;
            try { Mark(file); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failure ??= error;
            }
        }
        Record(PrivacyChange.StopListener, StopMarker);
        Record(PrivacyChange.ClearTodo, ClearMarker);
        Record(PrivacyChange.DisableReadRemoval, ReadRemovalMarker);
        Record(PrivacyChange.HideToastPreviews, HidePreviewsMarker);
        if (failure is not null) throw new IOException("部分隐私标记无法写入。", failure);
    }

    private static void Mark(string file)
    {
        using var marker = File.Open(file, FileMode.OpenOrCreate, FileAccess.Write);
        if (marker.Length != 0) throw new IOException("隐私标记文件已被占用。");
    }

    internal bool Temporary { get; private set; }

    internal LayoutDocument? ReadForStartup(Func<bool> useTemporary)
    {
        try { return Read(); }
        catch (Exception error) when (error is InvalidDataException or JsonException or
            SqliteException { SqliteErrorCode: 11 or 26 }) // SQLITE_CORRUPT, SQLITE_NOTADB
        {
            if (!useTemporary()) return null;
            Temporary = true;
            var fallback = LayoutDocument.CreateDefault();
            fallback.Updates.Automatic = false;
            fallback.ResumeNotifications = false;
            return fallback;
        }
    }

    internal LayoutDocument Read()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS layout (id INTEGER PRIMARY KEY CHECK(id = 1), json TEXT NOT NULL);
            """;
        command.ExecuteNonQuery();
        command.CommandText = "SELECT json FROM layout WHERE id = 1;";
        var document = command.ExecuteScalar() is string json
            ? JsonSerializer.Deserialize<LayoutDocument>(json) : LayoutDocument.CreateDefault();
        // JSON exponents can overflow a double without a deserialization error.
        // Those values cannot be written back on the next unrelated settings save.
        static bool InvalidSize(PanelSize? size) => size is { } s &&
            (!double.IsFinite(s.Width) || !double.IsFinite(s.Height));
        // Missing fields in older layouts retain their property initializers.
        // Explicit nulls can bypass those defaults during deserialization.
        if (document is null || document.Version != 1 || document.Sections is not { Count: > 0 } ||
            document.Sections.Any(section => section is null || section.Horizontal is null || section.Vertical is null ||
                section.Horizontal.Any(string.IsNullOrWhiteSpace) || section.Vertical.Any(string.IsNullOrWhiteSpace)) ||
            document.Placement is null || !Enum.IsDefined(document.Placement.Edge) || !Enum.IsDefined(document.Mode) ||
            document.Sizes is null || document.HorizontalCards is null || document.VerticalCards is null ||
            !double.IsFinite(document.Placement.X) || !double.IsFinite(document.Placement.Y) ||
            InvalidSize(document.Sizes.Side) || InvalidSize(document.Sizes.Bar) || InvalidSize(document.Sizes.Floating) ||
            document.HorizontalCards.Values.Any(s => InvalidSize(s)) || document.VerticalCards.Values.Any(s => InvalidSize(s)) ||
            document.NotificationRules is null || document.NotificationRules.Values.Any(rule => rule is null) ||
            document.Todo?.Rows is null || document.Todo.Cursor is null ||
            document.Todo.Rows.Values.Any(row => row is null || row.Id is null || row.Name is null ||
                row.Due is null || row.Issue is null))
            throw new InvalidDataException("本地布局版本或内容无法读取。");
        document.HiddenBuiltInCards ??= [];
        document.HiddenBuiltInCards.RemoveWhere(id => !LayoutDocument.IsBuiltInCard(id));
        document.HiddenExtensionCards ??= [];
        document.Updates ??= new();
        Pending = PrivacyChange.None;
        if (File.Exists(StopMarker))
        {
            Pending |= PrivacyChange.StopListener;
            document.ResumeNotifications = false;
        }
        if (File.Exists(ClearMarker))
        {
            Pending |= PrivacyChange.ClearTodo;
            document.Todo = new();
        }
        if (File.Exists(ReadRemovalMarker))
        {
            Pending |= PrivacyChange.DisableReadRemoval;
            document.RemoveOnRead = false;
        }
        if (File.Exists(HidePreviewsMarker))
        {
            Pending |= PrivacyChange.HideToastPreviews;
            document.HideToastPreviews = true;
        }
        return document;
    }

    internal void Save(LayoutDocument document)
    {
        if (Temporary) throw new InvalidOperationException("临时布局不能覆盖原始数据库。");
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO layout(id, json) VALUES(1, $json)
            ON CONFLICT(id) DO UPDATE SET json = excluded.json;
            """;
        command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(document));
        // Microsoft.Data.Sqlite retries busy commands synchronously. Acquire the
        // write lock without waiting, and let the dispatcher retry a fresh snapshot.
        var db = connection.Handle!;
        SqliteException.ThrowExceptionForRC(SQLitePCL.raw.sqlite3_exec(db, "BEGIN EXCLUSIVE"), db);
        command.ExecuteNonQuery();
        SqliteException.ThrowExceptionForRC(SQLitePCL.raw.sqlite3_exec(db, "COMMIT"), db);

        if (Pending.HasFlag(PrivacyChange.StopListener)) Retire(StopMarker);
        if (Pending.HasFlag(PrivacyChange.ClearTodo)) Retire(ClearMarker);
        if (Pending.HasFlag(PrivacyChange.DisableReadRemoval)) Retire(ReadRemovalMarker);
        if (Pending.HasFlag(PrivacyChange.HideToastPreviews)) Retire(HidePreviewsMarker);
        Pending = PrivacyChange.None;
    }

    private static void Retire(string file)
    {
        if (File.Exists(file) && new FileInfo(file).Length == 0) File.Delete(file);
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
