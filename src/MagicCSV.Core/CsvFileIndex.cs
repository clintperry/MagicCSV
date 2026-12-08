using System.Text;

namespace MagicCSV.Core;

/// <summary>Indexes a seekable UTF CSV without retaining its cell data in memory.</summary>
public sealed class CsvFileIndex : IDisposable, IAsyncDisposable
{
    private const int ReadBufferSize = 1024 * 1024;
    private const int MaxCachedRows = 128;
    private const long MaxCachedCells = 1_000_000;
    private const long MaxCachedCharacters = 8_000_000;

    private readonly Stream _stream;
    private readonly Encoding _encoding;
    private readonly List<long> _recordOffsets;
    private readonly long _fileLength;
    private readonly SemaphoreSlim _streamLock = new(1, 1);
    private readonly object _cacheLock = new();
    private readonly Dictionary<int, LinkedListNode<CachedRow>> _cache = [];
    private readonly LinkedList<CachedRow> _cacheOrder = [];
    private long _cachedCharacters;
    private long _cachedCells;

    private sealed record CachedRow(int Row, string[] Cells, long Characters);

    public CsvOptions Options { get; }
    public IReadOnlyList<string> Headers { get; private set; }
    public int RowCount => Math.Max(0, _recordOffsets.Count - (Options.HasHeader && _recordOffsets.Count > 0 ? 1 : 0));
    public int ColumnCount { get; }

    private CsvFileIndex(Stream stream, Encoding encoding, List<long> recordOffsets, long fileLength, CsvOptions options, int columnCount)
    {
        _stream = stream;
        _encoding = encoding;
        _recordOffsets = recordOffsets;
        _fileLength = fileLength;
        Options = options;
        ColumnCount = columnCount;
        Headers = [];
    }

    public static async Task<CsvFileIndex> CreateAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        if (!stream.CanSeek)
            throw new NotSupportedException("Large-file mode requires a seekable file stream.");

        stream.Position = 0;
        byte[] sample = new byte[Math.Min(ReadBufferSize, checked((int)Math.Min(stream.Length, ReadBufferSize)))];
        int sampleLength = 0;
        while (sampleLength < sample.Length)
        {
            int read = await stream.ReadAsync(sample.AsMemory(sampleLength), cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            sampleLength += read;
        }

        var (encoding, bomLength, unitWidth, bigEndian) = GetEncoding(sample.AsSpan(0, sampleLength));

        int textLength = sampleLength - bomLength;
        textLength -= textLength % unitWidth;
        var textSample = encoding.GetString(sample, bomLength, textLength);
        var options = CsvParser.DetectOptions(textSample, encoding);
        stream.Position = 0;
        long fileLength = stream.Length;
        var (records, columnCount) = await BuildIndexAsync(stream, options, bomLength, unitWidth, bigEndian, cancellationToken).ConfigureAwait(false);

        var index = new CsvFileIndex(stream, encoding, records, fileLength, options, columnCount);
        if (options.HasHeader && records.Count > 0)
        {
            var header = await index.ReadRecordAsync(0, cancellationToken).ConfigureAwait(false);
            var headers = new List<string>(columnCount);
            headers.AddRange(header.Take(columnCount));
            while (headers.Count < columnCount)
                headers.Add(CsvDocument.ColumnName(headers.Count));
            index.Headers = headers;
        }
        else
        {
            index.Headers = Enumerable.Range(0, columnCount).Select(CsvDocument.ColumnName).ToList();
        }

        return index;
    }

    private static (Encoding Encoding, int BomLength, int UnitWidth, bool BigEndian) GetEncoding(ReadOnlySpan<byte> sample)
    {
        if (sample.Length >= 4 && sample[0] == 0xff && sample[1] == 0xfe && sample[2] == 0 && sample[3] == 0)
            return (new UTF32Encoding(false, true), 4, 4, false);
        if (sample.Length >= 4 && sample[0] == 0 && sample[1] == 0 && sample[2] == 0xfe && sample[3] == 0xff)
            return (new UTF32Encoding(true, true), 4, 4, true);
        if (sample.Length >= 3 && sample[0] == 0xef && sample[1] == 0xbb && sample[2] == 0xbf)
            return (Encoding.UTF8, 3, 1, false);
        if (sample.Length >= 2 && sample[0] == 0xff && sample[1] == 0xfe)
            return (new UnicodeEncoding(false, true), 2, 2, false);
        if (sample.Length >= 2 && sample[0] == 0xfe && sample[1] == 0xff)
            return (new UnicodeEncoding(true, true), 2, 2, true);

        int pairs = Math.Min(sample.Length / 2, 128);
        if (pairs >= 4)
        {
            int evenZeros = 0, oddZeros = 0;
            for (int i = 0; i < pairs * 2; i += 2)
            {
                if (sample[i] == 0) evenZeros++;
                if (sample[i + 1] == 0) oddZeros++;
            }
            if (oddZeros * 3 >= pairs && evenZeros * 10 < pairs)
                return (new UnicodeEncoding(false, false), 0, 2, false);
            if (evenZeros * 3 >= pairs && oddZeros * 10 < pairs)
                return (new UnicodeEncoding(true, false), 0, 2, true);
        }
        return (Encoding.UTF8, 0, 1, false);
    }

    private static uint ReadCode(byte[] buffer, int offset, int width, bool bigEndian)
    {
        if (width == 1) return buffer[offset];
        if (bigEndian)
        {
            uint value = 0;
            for (int i = 0; i < width; i++)
                value = (value << 8) | buffer[offset + i];
            return value;
        }

        uint littleEndianValue = 0;
        for (int i = width - 1; i >= 0; i--)
            littleEndianValue = (littleEndianValue << 8) | buffer[offset + i];
        return littleEndianValue;
    }

    private static async Task<(List<long> Records, int ColumnCount)> BuildIndexAsync(
        Stream stream, CsvOptions options, int bomLength, int unitWidth, bool bigEndian, CancellationToken cancellationToken)
    {
        var records = new List<long>();
        byte[] buffer = new byte[ReadBufferSize];
        long chunkOffset = 0;
        long recordStart = bomLength;
        int fields = 1, maxFields = 0;
        bool inQuotes = false, pendingQuote = false, skipLineFeed = false, fieldStarted = false;
        long pendingQuotedCrOffset = -1;
        var quoteRecoveryOffsets = new List<long>();
        var quoteRecoveryFieldCounts = new List<int>();
        int recoveryFieldsThisLine = 0;

        // CSV delimiters, quotes, and line endings are ASCII in UTF encodings; index them without decoding cell contents.
        while (true)
        {
            int count = 0;
            while (count < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(count), cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                count += read;
            }
            if (count == 0) break;
            if (count % unitWidth != 0)
                throw new InvalidDataException("The CSV file ends with an incomplete character.");

            for (int i = 0; i < count; i += unitWidth)
            {
                uint code = ReadCode(buffer, i, unitWidth, bigEndian);
                char value = code <= char.MaxValue ? (char)code : '\uffff';
                long position = chunkOffset + i;

                if (pendingQuotedCrOffset >= 0)
                {
                    quoteRecoveryOffsets.Add(value == '\n' ? position + unitWidth : pendingQuotedCrOffset);
                    pendingQuotedCrOffset = -1;
                }

                if (skipLineFeed)
                {
                    skipLineFeed = false;
                    if (value == '\n')
                    {
                        recordStart = position + unitWidth;
                        continue;
                    }
                }

                if (pendingQuote)
                {
                    pendingQuote = false;
                    if (value == options.Quote)
                        continue;
                    if (value == options.Delimiter || value is '\r' or '\n')
                    {
                        inQuotes = false;
                        quoteRecoveryOffsets.Clear();
                        quoteRecoveryFieldCounts.Clear();
                        recoveryFieldsThisLine = 0;
                    }
                    else
                    {
                        if (value == '\r')
                            pendingQuotedCrOffset = position + unitWidth;
                        else if (value == '\n')
                            quoteRecoveryOffsets.Add(position + unitWidth);
                        continue;
                    }
                }

                if (inQuotes)
                {
                    if (value == options.Quote)
                    {
                        if (i + unitWidth == count)
                            pendingQuote = true;
                        else if (ReadCode(buffer, i + unitWidth, unitWidth, bigEndian) == options.Quote)
                            i += unitWidth;
                        else if (IsQuoteTerminatorCode(ReadCode(buffer, i + unitWidth, unitWidth, bigEndian), options.Delimiter))
                        {
                            inQuotes = false;
                            quoteRecoveryOffsets.Clear();
                            quoteRecoveryFieldCounts.Clear();
                            recoveryFieldsThisLine = 0;
                        }
                    }
                    else if (value == '\r')
                    {
                        pendingQuotedCrOffset = position + unitWidth;
                        quoteRecoveryFieldCounts.Add(recoveryFieldsThisLine);
                        recoveryFieldsThisLine = 1;
                    }
                    else if (value == '\n')
                    {
                        quoteRecoveryOffsets.Add(position + unitWidth);
                        quoteRecoveryFieldCounts.Add(recoveryFieldsThisLine);
                        recoveryFieldsThisLine = 1;
                    }
                    else if (value == options.Delimiter)
                    {
                        recoveryFieldsThisLine++;
                    }
                    continue;
                }

                if (value == options.Quote && !fieldStarted)
                {
                    inQuotes = true;
                    fieldStarted = true;
                    quoteRecoveryOffsets.Clear();
                    quoteRecoveryFieldCounts.Clear();
                    recoveryFieldsThisLine = fields;
                }
                else if (value == options.Delimiter)
                {
                    fields++;
                    fieldStarted = false;
                }
                else if (value == '\r' || value == '\n')
                {
                    records.Add(recordStart);
                    maxFields = Math.Max(maxFields, fields);
                    fields = 1;
                    fieldStarted = false;
                    recordStart = position + unitWidth;
                    if (value == '\r') skipLineFeed = true;
                }
                else
                {
                    fieldStarted = true;
                }
            }

            chunkOffset += count;
        }

        if (pendingQuote)
        {
            inQuotes = false;
            quoteRecoveryOffsets.Clear();
            quoteRecoveryFieldCounts.Clear();
            recoveryFieldsThisLine = 0;
        }
        if (pendingQuotedCrOffset >= 0)
            quoteRecoveryOffsets.Add(pendingQuotedCrOffset);

        if (recordStart < chunkOffset)
        {
            records.Add(recordStart);
            maxFields = Math.Max(maxFields, fields);
        }
        if (inQuotes)
        {
            foreach (int recoveredFieldCount in quoteRecoveryFieldCounts)
                maxFields = Math.Max(maxFields, recoveredFieldCount);
            maxFields = Math.Max(maxFields, recoveryFieldsThisLine);
            foreach (long offset in quoteRecoveryOffsets)
            {
                if (offset > recordStart && offset < chunkOffset)
                    records.Add(offset);
            }
        }

        return (records, maxFields);
    }

    private static bool IsQuoteTerminatorCode(uint code, char delimiter) =>
        code == delimiter || code is '\r' or '\n';

    public bool TryGetCell(int row, int column, out string value)
    {
        lock (_cacheLock)
        {
            if (_cache.TryGetValue(row, out var node))
            {
                _cacheOrder.Remove(node);
                _cacheOrder.AddFirst(node);
                value = column >= 0 && column < node.Value.Cells.Length ? node.Value.Cells[column] : string.Empty;
                return true;
            }
        }

        value = string.Empty;
        return false;
    }

    public async Task LoadRowAsync(int row, CancellationToken cancellationToken = default)
    {
        if (row < 0 || row >= RowCount)
            return;

        lock (_cacheLock)
        {
            if (_cache.ContainsKey(row)) return;
        }

        int recordIndex = row + (Options.HasHeader ? 1 : 0);
        var cells = await ReadRecordAsync(recordIndex, cancellationToken).ConfigureAwait(false);
        long characters = cells.Sum(cell => (long)cell.Length);
        long cellCount = cells.Length;

        lock (_cacheLock)
        {
            if (_cache.ContainsKey(row)) return;
            var cached = new CachedRow(row, cells, characters);
            var node = _cacheOrder.AddFirst(cached);
            _cache.Add(row, node);
            _cachedCharacters += characters;
            _cachedCells += cellCount;

            while (_cache.Count > 1 && (_cache.Count > MaxCachedRows || _cachedCharacters > MaxCachedCharacters || _cachedCells > MaxCachedCells))
            {
                var last = _cacheOrder.Last!;
                _cacheOrder.RemoveLast();
                _cache.Remove(last.Value.Row);
                _cachedCharacters -= last.Value.Characters;
                _cachedCells -= last.Value.Cells.Length;
            }
        }
    }

    private async Task<string[]> ReadRecordAsync(int index, CancellationToken cancellationToken)
    {
        long offset = _recordOffsets[index];
        long end = index + 1 < _recordOffsets.Count ? _recordOffsets[index + 1] : _fileLength;
        long length = end - offset;
        if (length > int.MaxValue)
            throw new InvalidDataException("A CSV record is too large to display.");
        if (length == 0)
            return [string.Empty];

        byte[] bytes = new byte[(int)length];
        await _streamLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _stream.Position = offset;
            int read = 0;
            while (read < bytes.Length)
            {
                int count = await _stream.ReadAsync(bytes.AsMemory(read), cancellationToken).ConfigureAwait(false);
                if (count == 0) throw new EndOfStreamException("The CSV file changed while it was open.");
                read += count;
            }
        }
        finally
        {
            _streamLock.Release();
        }

        string text = _encoding.GetString(bytes);
        return CsvParser.Parse(text, Options).FirstOrDefault() ?? [string.Empty];
    }

    public void Dispose()
    {
        _stream.Dispose();
        _streamLock.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        await _stream.DisposeAsync();
        _streamLock.Dispose();
    }
}
