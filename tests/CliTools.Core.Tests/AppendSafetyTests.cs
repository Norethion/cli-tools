using System.Text;
using CliTools.Core.Util;

namespace CliTools.Core.Tests;

public class AppendSafetyTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("clitools-append").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Write(string content)
    {
        var path = Path.Combine(_root, "session.jsonl");
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }

    [Fact]
    public void AppendLines_UsesLfNotThePlatformNewline()
    {
        var path = Write("{\"a\":1}\n");

        FileUtil.AppendLines(path, ["{\"b\":2}", "{\"c\":3}"]);

        var bytes = File.ReadAllBytes(path);
        // Preserve LF throughout the transcript, even on Windows.
        Assert.DoesNotContain("\r", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        Assert.Equal(["{\"a\":1}", "{\"b\":2}", "{\"c\":3}"], File.ReadAllLines(path));
    }

    [Fact]
    public void AppendLines_AddsTheMissingNewlineInsteadOfGluingOntoTheLastRecord()
    {
        // Simulate an interrupted write that left the last line unterminated.
        var path = Write("{\"a\":1}\n{\"b\":2}");

        FileUtil.AppendLines(path, ["{\"c\":3}"]);

        Assert.Equal(["{\"a\":1}", "{\"b\":2}", "{\"c\":3}"], File.ReadAllLines(path));
    }

    [Fact]
    public void AppendLines_DoesNotAddABlankLineWhenTheFileIsAlreadyTerminated()
    {
        var path = Write("{\"a\":1}\n");

        FileUtil.AppendLines(path, ["{\"b\":2}"]);

        Assert.Equal("{\"a\":1}\n{\"b\":2}\n", File.ReadAllText(path));
    }

    [Fact]
    public void AppendLines_HandlesAnEmptyFile()
    {
        var path = Write("");

        FileUtil.AppendLines(path, ["{\"a\":1}"]);

        Assert.Equal("{\"a\":1}\n", File.ReadAllText(path));
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("tek satir", 1)]
    [InlineData("tek satir\n", 1)]
    [InlineData("iki\nsatir", 2)]
    [InlineData("iki\nsatir\n", 2)]
    [InlineData("bos satirli\n\nucuncu\n", 3)]
    [InlineData("crlf\r\nikinci\r\n", 2)]
    public void CountLines_MatchesReadLineSemantics(string content, int expected)
    {
        // Block counting must match ReadLine even when the last line has no newline.
        var path = Write(content);

        Assert.Equal(expected, FileUtil.CountLines(path));
        using var reader = new StreamReader(path);
        var viaReadLine = 0;
        while (reader.ReadLine() is not null) viaReadLine++;
        Assert.Equal(viaReadLine, FileUtil.CountLines(path));
    }
}
