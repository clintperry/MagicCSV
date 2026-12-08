using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;

namespace MagicCSV.Core;

public sealed record CsvSqlTableInfo(string Name, int ColumnCount, long RowCount);

public sealed record CsvSqlQueryResult(int ColumnCount, long RowCount);

/// <summary>Disk-backed SQLite session populated from CSV tables and restricted to read-only queries.</summary>
public sealed class CsvSqlQuerySession : IDisposable
{
    private const int MaxColumns = 2_000;
    private readonly string _databasePath;
    private readonly SqliteConnection _connection;
    private readonly HashSet<string> _tableNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<CsvSqlTableInfo> _tables = [];
    private bool _queryOnly;
    private bool _disposed;

    public IReadOnlyList<CsvSqlTableInfo> Tables => _tables;

    public CsvSqlQuerySession()
    {
        string directory = Path.Combine(Path.GetTempPath(), "MagicCSV", "sql");
        Directory.CreateDirectory(directory);
        _databasePath = Path.Combine(directory, $"query-{Guid.NewGuid():N}.sqlite");
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());

        try
        {
            _connection.Open();
            ExecutePragma("journal_mode=OFF");
            ExecutePragma("synchronous=OFF");
            ExecutePragma("temp_store=FILE");
        }
        catch
        {
            _connection.Dispose();
            DeleteDatabaseFiles();
            throw;
        }
    }

    public CsvSqlTableInfo AddCsv(string sourceName, Stream input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        using var reader = new CsvRecordReader(input, leaveOpen: true);
        using var records = reader.ReadRecords().GetEnumerator();
        IReadOnlyList<string> headers = records.MoveNext() ? records.Current : [];

        IEnumerable<IReadOnlyList<string>> ReadRows()
        {
            while (records.MoveNext())
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return records.Current;
            }
        }

        return AddRows(sourceName, headers, ReadRows(), cancellationToken);
    }

    public CsvSqlTableInfo AddRows(
        string sourceName,
        IReadOnlyList<string> headers,
        IEnumerable<IReadOnlyList<string>> rows,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(rows);

        if (_queryOnly)
        {
            ExecutePragma("query_only=OFF");
            _queryOnly = false;
        }

        var columns = NormalizeHeaders(headers);
        if (columns.Count > MaxColumns)
            throw new InvalidDataException($"SQLite supports at most {MaxColumns:N0} columns per CSV table.");

        string tableName = UniqueTableName(sourceName);
        using var transaction = _connection.BeginTransaction();
        using (var create = _connection.CreateCommand())
        {
            create.Transaction = transaction;
            create.CommandText = $"CREATE TABLE {QuoteIdentifier(tableName)} ({string.Join(", ", columns.Select(column => $"{QuoteIdentifier(column)} TEXT"))})";
            create.ExecuteNonQuery();
        }

        SqliteCommand? insert = null;
        long rowCount = 0;
        try
        {
            insert = CreateInsertCommand(transaction, tableName, columns);
            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (row.Count > MaxColumns)
                    throw new InvalidDataException($"CSV rows cannot exceed {MaxColumns:N0} columns in SQLite.");

                if (row.Count > columns.Count)
                {
                    insert.Dispose();
                    insert = null;
                    AddColumns(transaction, tableName, columns, row.Count);
                    insert = CreateInsertCommand(transaction, tableName, columns);
                }

                for (int i = 0; i < columns.Count; i++)
                    insert.Parameters[i].Value = i < row.Count && row[i] is { } value ? value : DBNull.Value;
                insert.ExecuteNonQuery();
                rowCount++;
            }

            transaction.Commit();
        }
        finally
        {
            insert?.Dispose();
        }

        _tableNames.Add(tableName);
        var table = new CsvSqlTableInfo(tableName, columns.Count, rowCount);
        _tables.Add(table);
        return table;
    }

    public CsvSqlQueryResult ExecuteToCsv(
        string sql,
        Stream output,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(output);
        ValidateReadOnlyQuery(sql);
        cancellationToken.ThrowIfCancellationRequested();

        if (!_queryOnly)
        {
            ExecutePragma("query_only=ON");
            _queryOnly = true;
        }

        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        using var cancellationRegistration = cancellationToken.Register(command.Cancel);
        using var reader = command.ExecuteReader();
        using var writer = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 1024, leaveOpen: true);

        var headers = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
        bool wroteRecord = false;
        CsvWriter.WriteRecord(writer, headers, CsvOptions.Default, wroteRecord);
        wroteRecord = true;

        long rowCount = 0;
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var values = new string[reader.FieldCount];
            for (int i = 0; i < values.Length; i++)
                values[i] = reader.IsDBNull(i) ? string.Empty : FormatValue(reader.GetValue(i));
            CsvWriter.WriteRecord(writer, values, CsvOptions.Default, wroteRecord);
            wroteRecord = true;
            rowCount++;
        }

        writer.Flush();
        return new CsvSqlQueryResult(headers.Length, rowCount);
    }

    public static void ValidateReadOnlyQuery(string sql)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        int start = SkipTrivia(sql, 0);
        int end = start;
        while (end < sql.Length && char.IsAsciiLetter(sql[end])) end++;
        string keyword = sql[start..end];
        if (!keyword.Equals("SELECT", StringComparison.OrdinalIgnoreCase) &&
            !keyword.Equals("WITH", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only SELECT queries and read-only CTEs are allowed.");

        char quote = '\0';
        bool lineComment = false, blockComment = false;
        for (int i = start; i < sql.Length; i++)
        {
            char current = sql[i];
            char next = i + 1 < sql.Length ? sql[i + 1] : '\0';
            if (lineComment)
            {
                if (current is '\r' or '\n') lineComment = false;
                continue;
            }
            if (blockComment)
            {
                if (current == '*' && next == '/')
                {
                    blockComment = false;
                    i++;
                }
                continue;
            }
            if (quote != '\0')
            {
                if (current == quote)
                {
                    if (next == quote && quote != '[') i++;
                    else quote = '\0';
                }
                else if (quote == '[' && current == ']')
                {
                    quote = '\0';
                }
                continue;
            }

            if (current == '-' && next == '-') { lineComment = true; i++; }
            else if (current == '/' && next == '*') { blockComment = true; i++; }
            else if (current is '\'' or '"' or '`') quote = current;
            else if (current == '[') quote = '[';
            else if (current == ';' && SkipTrivia(sql, i + 1) < sql.Length)
                throw new InvalidOperationException("Run one SQL statement at a time.");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _connection.Dispose();
        DeleteDatabaseFiles();
    }

    private void ExecutePragma(string pragma)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = $"PRAGMA {pragma}";
        command.ExecuteNonQuery();
    }

    private static List<string> NormalizeHeaders(IReadOnlyList<string> headers)
    {
        var names = new List<string>(Math.Max(1, headers.Count));
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < headers.Count; i++)
        {
            string baseName = string.IsNullOrWhiteSpace(headers[i]) ? $"Column{i + 1}" : headers[i];
            string name = baseName;
            int suffix = 2;
            while (!used.Add(name))
                name = $"{baseName}_{suffix++}";
            names.Add(name);
        }
        if (names.Count == 0) names.Add("Column1");
        return names;
    }

    private static void AddColumns(SqliteTransaction transaction, string tableName, List<string> columns, int count)
    {
        var used = new HashSet<string>(columns, StringComparer.OrdinalIgnoreCase);
        while (columns.Count < count)
        {
            string baseName = $"Column{columns.Count + 1}";
            string name = baseName;
            int suffix = 2;
            while (!used.Add(name))
                name = $"{baseName}_{suffix++}";
            using var command = transaction.Connection!.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"ALTER TABLE {QuoteIdentifier(tableName)} ADD COLUMN {QuoteIdentifier(name)} TEXT";
            command.ExecuteNonQuery();
            columns.Add(name);
        }
    }

    private SqliteCommand CreateInsertCommand(SqliteTransaction transaction, string tableName, IReadOnlyList<string> columns)
    {
        var command = _connection.CreateCommand();
        command.Transaction = transaction;
        var columnSql = string.Join(", ", columns.Select(QuoteIdentifier));
        var parameterSql = string.Join(", ", Enumerable.Range(0, columns.Count).Select(index => $"$p{index}"));
        command.CommandText = $"INSERT INTO {QuoteIdentifier(tableName)} ({columnSql}) VALUES ({parameterSql})";
        for (int i = 0; i < columns.Count; i++)
            command.Parameters.AddWithValue($"$p{i}", DBNull.Value);
        return command;
    }

    private string UniqueTableName(string sourceName)
    {
        string baseName = NormalizeTableName(sourceName);
        string name = baseName;
        int suffix = 2;
        while (_tableNames.Contains(name))
            name = $"{baseName}_{suffix++}";
        return name;
    }

    private static string NormalizeTableName(string sourceName)
    {
        string baseName = Path.GetFileNameWithoutExtension(sourceName).Trim();
        if (baseName.Length == 0) baseName = "Table";
        var result = new StringBuilder(baseName.Length + 1);
        foreach (char character in baseName)
        {
            char normalized = char.IsLetterOrDigit(character) || character == '_' ? character : '_';
            if (normalized != '_' || result.Length == 0 || result[^1] != '_')
                result.Append(normalized);
        }
        if (result.Length == 0) result.Append("Table");
        if (char.IsDigit(result[0])) result.Insert(0, '_');
        return result.ToString();
    }

    private static string QuoteIdentifier(string identifier) => $"\"{identifier.Replace("\"", "\"\"")}\"";

    private static int SkipTrivia(string sql, int index)
    {
        while (index < sql.Length)
        {
            if (char.IsWhiteSpace(sql[index]))
            {
                index++;
                continue;
            }
            if (index + 1 < sql.Length && sql[index] == '-' && sql[index + 1] == '-')
            {
                index += 2;
                while (index < sql.Length && sql[index] is not '\r' and not '\n') index++;
                continue;
            }
            if (index + 1 < sql.Length && sql[index] == '/' && sql[index + 1] == '*')
            {
                int close = sql.IndexOf("*/", index + 2, StringComparison.Ordinal);
                return close < 0 ? sql.Length : SkipTrivia(sql, close + 2);
            }
            break;
        }
        return index;
    }

    private static string FormatValue(object value) => value switch
    {
        byte[] bytes => Convert.ToBase64String(bytes),
        DateTime dateTime => dateTime.ToString("O", CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
    };

    private void DeleteDatabaseFiles()
    {
        foreach (string path in new[] { _databasePath, $"{_databasePath}-journal", $"{_databasePath}-wal", $"{_databasePath}-shm" })
            if (File.Exists(path)) File.Delete(path);
    }
}
