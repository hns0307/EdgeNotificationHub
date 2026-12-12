using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace EdgeNotificationHub;

internal sealed class LayoutStore(string path)
{
    private readonly string connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = path,
        DefaultTimeout = 2,
        Pooling = false
    }.ToString();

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
        if (command.ExecuteScalar() is not string json)
            return LayoutDocument.CreateDefault();

        var document = JsonSerializer.Deserialize<LayoutDocument>(json);
        if (document is null || document.Version != 1 || document.Sections.Count == 0)
            throw new InvalidDataException("本地布局版本无法读取。");
        return document;
    }

    internal void Save(LayoutDocument document)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO layout(id, json) VALUES(1, $json)
            ON CONFLICT(id) DO UPDATE SET json = excluded.json;
            """;
        command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(document));
        command.ExecuteNonQuery();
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
