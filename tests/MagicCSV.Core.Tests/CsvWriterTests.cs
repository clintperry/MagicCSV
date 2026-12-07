using MagicCSV.Core;

namespace MagicCSV.Core.Tests;

public class CsvWriterTests
{
    [Fact]
    public void Quotes_only_when_needed()
    {
        var text = CsvWriter.Write([["plain", "a,b", "q\"t", "multi\nline"]]);
        Assert.Equal("plain,\"a,b\",\"q\"\"t\",\"multi\nline\"", text);
    }

    [Fact]
    public void Round_trips_through_parser()
    {
        string[][] original = [["h1", "h 2", "h,3"], ["", "\"quoted\"", "x\r\ny"]];
        var text = CsvWriter.Write(original);
        var parsed = CsvParser.Parse(text);
        Assert.Equal(original, parsed);
    }
}
