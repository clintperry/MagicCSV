using System.Text;

namespace MagicCSV.Core;

/// <summary>
/// Settings that control how CSV text is read and written.
/// </summary>
public sealed record CsvOptions
{
    public static CsvOptions Default { get; } = new();

    /// <summary>Field separator. Usually ',' but ';', '\t' and '|' are common.</summary>
    public char Delimiter { get; init; } = ',';

    /// <summary>Character used to quote fields that contain delimiters, quotes or line breaks.</summary>
    public char Quote { get; init; } = '"';

    /// <summary>When true, the first record is treated as column headers.</summary>
    public bool HasHeader { get; init; } = true;

    /// <summary>Line terminator used when writing.</summary>
    public string NewLine { get; init; } = "\r\n";

    /// <summary>Text encoding used when writing. Input readers replace this with the detected encoding.</summary>
    public Encoding TextEncoding { get; init; } = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
}
