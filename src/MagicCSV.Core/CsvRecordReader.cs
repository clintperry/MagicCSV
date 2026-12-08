using System.Text;

namespace MagicCSV.Core;

/// <summary>Detects CSV formatting and exposes records without retaining the whole file.</summary>
public sealed class CsvRecordReader : IDisposable
{
    private const int SampleLength = 64 * 1024;
    private readonly StreamReader _reader;
    private readonly PrefixTextReader _source;
    private bool _recordsStarted;

    public CsvOptions Options { get; }

    public CsvRecordReader(Stream stream, bool leaveOpen = false)
    {
        _reader = new StreamReader(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), detectEncodingFromByteOrderMarks: true,
            bufferSize: SampleLength, leaveOpen: leaveOpen);
        char[] sample = new char[SampleLength];
        int length = _reader.Read(sample, 0, sample.Length);
        string prefix = new(sample, 0, length);
        Options = CsvParser.DetectOptions(prefix, _reader.CurrentEncoding);
        _source = new PrefixTextReader(prefix, _reader);
    }

    public IEnumerable<string[]> ReadRecords()
    {
        if (_recordsStarted)
            throw new InvalidOperationException("CSV records can only be read once.");
        _recordsStarted = true;
        return CsvParser.ReadRecords(_source, Options);
    }

    public static CsvFileSchema ReadSchema(Stream stream)
    {
        using var reader = new CsvRecordReader(stream, leaveOpen: true);
        using var records = reader.ReadRecords().GetEnumerator();
        string[]? firstRecord = records.MoveNext() ? records.Current : null;
        return new CsvFileSchema(reader.Options.HasHeader, firstRecord, reader.Options.Delimiter);
    }

    public void Dispose() => _reader.Dispose();

    private sealed class PrefixTextReader(string prefix, TextReader remainder) : TextReader
    {
        private int _position;

        public override int Peek() =>
            _position < prefix.Length ? prefix[_position] : remainder.Peek();

        public override int Read() =>
            _position < prefix.Length ? prefix[_position++] : remainder.Read();
    }
}

public sealed record CsvFileSchema(bool HasHeader, string[]? FirstRecord, char Delimiter)
{
    public int ColumnCount => FirstRecord?.Length ?? 0;
}
