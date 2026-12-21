using System.Globalization;
using Microsoft.Data.Sqlite;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Time;

namespace OrbBot.Infrastructure.Journal;

/// <summary>
/// The journal in a SQLite file (spec section 9: <c>data/journal.db</c>). Entries with a key are unique, so adding the same
/// key twice changes nothing; that is what lets a restarted bot skip what it already did. Write-ahead logging keeps the
/// file consistent if the machine dies mid-write.
/// </summary>
public sealed class SqliteTradeJournal : ITradeJournal, IDisposable
{
    private const string Schema = """
        PRAGMA journal_mode = WAL;
        CREATE TABLE IF NOT EXISTS journal (
            id      INTEGER PRIMARY KEY AUTOINCREMENT,
            day     TEXT NOT NULL,
            at      TEXT NOT NULL,
            kind    TEXT NOT NULL,
            key     TEXT UNIQUE,
            summary TEXT NOT NULL,
            payload TEXT);
        CREATE INDEX IF NOT EXISTS ix_journal_day  ON journal (day, id);
        CREATE INDEX IF NOT EXISTS ix_journal_kind ON journal (kind, day, id);
        """;

    private readonly string _connectionString;
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private bool _ready;

    /// <summary>Creates a journal over a file; the folder and the file are created on first use.</summary>
    /// <param name="path">The database file, such as <c>data/journal.db</c>.</param>
    public SqliteTradeJournal(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Path = path;
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString();
    }

    /// <summary>Gets the database file path.</summary>
    public string Path { get; }

    /// <summary>Releases the schema lock. Connections are opened per call, so nothing else is held.</summary>
    public void Dispose() => _schemaGate.Dispose();

    /// <inheritdoc />
    public async Task<bool> AppendAsync(JournalEntry entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return await RunAsync(
            "write an entry",
            async connection =>
            {
                await using SqliteCommand command = connection.CreateCommand();
                command.CommandText = "INSERT OR IGNORE INTO journal (day, at, kind, key, summary, payload) VALUES ($day, $at, $kind, $key, $summary, $payload)";
                command.Parameters.AddWithValue("$day", FormatDay(entry.Day));
                command.Parameters.AddWithValue("$at", Ist.ToIst(entry.At).ToString("O", CultureInfo.InvariantCulture));
                command.Parameters.AddWithValue("$kind", entry.Kind.ToString());
                command.Parameters.AddWithValue("$key", (object?)entry.Key ?? DBNull.Value);
                command.Parameters.AddWithValue("$summary", entry.Summary);
                command.Parameters.AddWithValue("$payload", (object?)entry.PayloadJson ?? DBNull.Value);
                return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
            },
            ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> HasKeyAsync(string key, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return await RunAsync(
            "look up a key",
            async connection =>
            {
                await using SqliteCommand command = connection.CreateCommand();
                command.CommandText = "SELECT 1 FROM journal WHERE key = $key LIMIT 1";
                command.Parameters.AddWithValue("$key", key);
                return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
            },
            ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<JournalEntry>> ReadDayAsync(DateOnly day, CancellationToken ct) =>
        ReadAsync("read a day", "WHERE day = $a ORDER BY id", FormatDay(day), null, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<JournalEntry>> ReadMonthAsync(MonthRef month, JournalKind kind, CancellationToken ct) =>
        ReadAsync("read a month", "WHERE day >= $a AND day <= $b AND kind = $kind ORDER BY day, id", FormatDay(month.FirstDay), FormatDay(month.LastDay), ct, kind);

    private async Task<IReadOnlyList<JournalEntry>> ReadAsync(string what, string where, string a, string? b, CancellationToken ct, JournalKind? kind = null) =>
        await RunAsync(
            what,
            async connection =>
            {
                await using SqliteCommand command = connection.CreateCommand();
                command.CommandText = "SELECT day, at, kind, key, summary, payload FROM journal " + where;
                command.Parameters.AddWithValue("$a", a);
                if (b is not null)
                {
                    command.Parameters.AddWithValue("$b", b);
                }

                if (kind is not null)
                {
                    command.Parameters.AddWithValue("$kind", kind.ToString());
                }

                var entries = new List<JournalEntry>();
                await using SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    entries.Add(new JournalEntry(
                        DateOnly.ParseExact(reader.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                        DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture),
                        Enum.Parse<JournalKind>(reader.GetString(2)),
                        reader.IsDBNull(3) ? null : reader.GetString(3),
                        reader.GetString(4),
                        reader.IsDBNull(5) ? null : reader.GetString(5)));
                }

                return (IReadOnlyList<JournalEntry>)entries;
            },
            ct).ConfigureAwait(false);

    private async Task<T> RunAsync<T>(string what, Func<SqliteConnection, Task<T>> work, CancellationToken ct)
    {
        try
        {
            await EnsureSchemaAsync(ct).ConfigureAwait(false);
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(ct).ConfigureAwait(false);
            return await work(connection).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or FormatException or ArgumentException)
        {
            throw new JournalException($"Cannot {what} in the journal '{Path}': {ex.Message}. Without the journal the bot cannot promise to avoid duplicate alerts.", ex);
        }
    }

    private async Task EnsureSchemaAsync(CancellationToken ct)
    {
        if (_ready)
        {
            return;
        }

        await _schemaGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_ready)
            {
                return;
            }

            string? directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = Schema;
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            _ready = true;
        }
        finally
        {
            _schemaGate.Release();
        }
    }

    private static string FormatDay(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
