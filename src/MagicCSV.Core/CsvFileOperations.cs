using System.Text;

namespace MagicCSV.Core;

public sealed record CsvSplitResult(int FileCount, long DataRows);

public sealed record CsvMergeResult(int FileCount, long DataRows);

/// <summary>Streaming split, merge, and view-export operations for CSV data.</summary>
public static class CsvFileOperations
{
    public const int DefaultRowsPerChunk = 100_000;

    public static CsvSplitResult Split(
        Stream input,
        Func<int, Stream> createOutput,
        int rowsPerChunk = DefaultRowsPerChunk,
        bool repeatHeader = true,
        CancellationToken cancellationToken = default)
    {
        using var reader = new CsvRecordReader(input, leaveOpen: true);
        using var records = reader.ReadRecords().GetEnumerator();
        string[]? header = null;
        if (reader.Options.HasHeader && records.MoveNext())
            header = records.Current;

        IEnumerable<IReadOnlyList<string>> DataRows()
        {
            while (records.MoveNext())
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return records.Current;
            }
        }

        return SplitRecords(header, DataRows(), reader.Options, createOutput, rowsPerChunk, repeatHeader, cancellationToken);
    }

    public static CsvSplitResult SplitRows(
        IReadOnlyList<string> headers,
        IEnumerable<IReadOnlyList<string>> rows,
        CsvOptions options,
        Func<int, Stream> createOutput,
        int rowsPerChunk = DefaultRowsPerChunk,
        bool repeatHeader = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(headers);
        return SplitRecords(options.HasHeader ? headers : null, rows, options, createOutput, rowsPerChunk, repeatHeader, cancellationToken);
    }

    private static CsvSplitResult SplitRecords(
        IReadOnlyList<string>? header,
        IEnumerable<IReadOnlyList<string>> rows,
        CsvOptions options,
        Func<int, Stream> createOutput,
        int rowsPerChunk,
        bool repeatHeader,
        CancellationToken cancellationToken)
    {
        if (rowsPerChunk <= 0)
            throw new ArgumentOutOfRangeException(nameof(rowsPerChunk), "Rows per chunk must be greater than zero.");
        ArgumentNullException.ThrowIfNull(createOutput);

        using var rowEnumerator = rows.GetEnumerator();
        bool hasRow = rowEnumerator.MoveNext();
        if (!hasRow && header is null)
            return new CsvSplitResult(0, 0);

        int fileCount = 0;
        long dataRows = 0;
        bool headerOnlyPending = !hasRow && header is not null;
        while (hasRow || (fileCount == 0 && headerOnlyPending))
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var output = createOutput(fileCount + 1);
            using var writer = new StreamWriter(output, options.TextEncoding);
            bool wroteRecord = false;
            if (header is not null && (fileCount == 0 || repeatHeader))
            {
                CsvWriter.WriteRecord(writer, header, options, wroteRecord);
                wroteRecord = true;
            }

            int rowsInChunk = 0;
            while (hasRow && rowsInChunk < rowsPerChunk)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CsvWriter.WriteRecord(writer, rowEnumerator.Current, options, wroteRecord);
                wroteRecord = true;
                rowsInChunk++;
                dataRows++;
                hasRow = rowEnumerator.MoveNext();
            }

            writer.Flush();
            fileCount++;
        }

        return new CsvSplitResult(fileCount, dataRows);
    }

    public static CsvFileSchema ValidateMergeSchemas(IReadOnlyList<CsvFileSchema> schemas)
    {
        if (schemas.Count == 0)
            throw new ArgumentException("Select at least one CSV file to merge.", nameof(schemas));

        var reference = schemas.FirstOrDefault(schema => schema.FirstRecord is not null);
        if (reference is null)
            return new CsvFileSchema(CsvOptions.Default.HasHeader, null, CsvOptions.Default.Delimiter);

        foreach (var schema in schemas)
        {
            if (schema.FirstRecord is null) continue;

            bool matches = schema.HasHeader == reference.HasHeader &&
                (schema.HasHeader
                    ? schema.FirstRecord.SequenceEqual(reference.FirstRecord, StringComparer.Ordinal)
                    : schema.ColumnCount == reference.ColumnCount);
            if (!matches)
                throw new InvalidDataException("CSV files must have matching headers and column counts to merge.");
        }

        return reference;
    }

    public static CsvMergeResult Merge(IReadOnlyList<Stream> inputs, Stream output, CancellationToken cancellationToken = default)
    {
        if (inputs.Count == 0)
            throw new ArgumentException("Select at least one CSV file to merge.", nameof(inputs));

        var readers = new List<CsvRecordReader>(inputs.Count);
        var enumerators = new List<IEnumerator<string[]>>(inputs.Count);
        try
        {
            foreach (var input in inputs)
            {
                var reader = new CsvRecordReader(input, leaveOpen: true);
                readers.Add(reader);
                enumerators.Add(reader.ReadRecords().GetEnumerator());
            }

            var firstRecords = new string[]?[inputs.Count];
            var schemas = new CsvFileSchema[inputs.Count];
            for (int i = 0; i < enumerators.Count; i++)
            {
                if (enumerators[i].MoveNext())
                    firstRecords[i] = enumerators[i].Current;
                schemas[i] = new CsvFileSchema(readers[i].Options.HasHeader, firstRecords[i], readers[i].Options.Delimiter);
            }

            var schema = ValidateMergeSchemas(schemas);
            int referenceIndex = Array.FindIndex(schemas, item => item.FirstRecord is not null);
            var options = referenceIndex >= 0
                ? readers[referenceIndex].Options
                : CsvOptions.Default with { Delimiter = schema.Delimiter };

            using var writer = new StreamWriter(output, options.TextEncoding, 1024, leaveOpen: true);
            bool wroteRecord = false;
            long dataRows = 0;
            if (schema.HasHeader && schema.FirstRecord is not null)
            {
                CsvWriter.WriteRecord(writer, schema.FirstRecord, options, wroteRecord);
                wroteRecord = true;
            }

            for (int i = 0; i < enumerators.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (firstRecords[i] is not null && schemas[i].HasHeader)
                {
                    while (enumerators[i].MoveNext())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        CsvWriter.WriteRecord(writer, enumerators[i].Current, options, wroteRecord);
                        wroteRecord = true;
                        dataRows++;
                    }
                }
                else if (firstRecords[i] is not null)
                {
                    CsvWriter.WriteRecord(writer, firstRecords[i]!, options, wroteRecord);
                    wroteRecord = true;
                    dataRows++;
                    while (enumerators[i].MoveNext())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        CsvWriter.WriteRecord(writer, enumerators[i].Current, options, wroteRecord);
                        dataRows++;
                    }
                }
            }

            writer.Flush();
            return new CsvMergeResult(inputs.Count, dataRows);
        }
        finally
        {
            foreach (var enumerator in enumerators) enumerator.Dispose();
            foreach (var reader in readers) reader.Dispose();
        }
    }

    public static long ExportView(
        Stream output,
        IReadOnlyList<string> headers,
        IEnumerable<IReadOnlyList<string>> rows,
        CsvOptions options,
        CancellationToken cancellationToken = default)
    {
        using var writer = new StreamWriter(output, options.TextEncoding, 1024, leaveOpen: true);
        bool wroteRecord = false;
        if (options.HasHeader)
        {
            CsvWriter.WriteRecord(writer, headers, options, wroteRecord);
            wroteRecord = true;
        }

        long count = 0;
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CsvWriter.WriteRecord(writer, row, options, wroteRecord);
            wroteRecord = true;
            count++;
        }

        writer.Flush();
        return count;
    }

    public static long ExportAll(Stream input, Stream output, CancellationToken cancellationToken = default)
    {
        using var reader = new CsvRecordReader(input, leaveOpen: true);
        using var records = reader.ReadRecords().GetEnumerator();
        using var writer = new StreamWriter(output, reader.Options.TextEncoding, 1024, leaveOpen: true);
        bool wroteRecord = false;
        if (reader.Options.HasHeader && records.MoveNext())
        {
            CsvWriter.WriteRecord(writer, records.Current, reader.Options, wroteRecord);
            wroteRecord = true;
        }

        long count = 0;
        while (records.MoveNext())
        {
            cancellationToken.ThrowIfCancellationRequested();
            CsvWriter.WriteRecord(writer, records.Current, reader.Options, wroteRecord);
            wroteRecord = true;
            count++;
        }

        writer.Flush();
        return count;
    }
}
