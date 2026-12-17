using System.Text;

namespace CliTools.Core.Util;

public static class FileUtil
{
    /// <summary>Allows concurrent writes while reading transcripts that Claude Code or Codex keeps open.</summary>
    public static FileStream OpenShared(string path)
        => new(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);

    public static StreamReader OpenTextShared(string path)
        => new(OpenShared(path), Encoding.UTF8);

    /// <summary>
    /// Appends LF-terminated JSONL records. If the previous record lacks a final newline, insert one before
    /// appending to avoid joining two records.
    /// </summary>
    public static void AppendLines(string path, IEnumerable<string> lines)
    {
        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n" };
        if (NeedsNewline(path)) writer.Write('\n');
        foreach (var line in lines) writer.WriteLine(line);
    }

    /// <summary>
    /// Reads complete lines from the last <paramref name="maxBytes"/> bytes, skipping an incomplete first line.
    /// Fall back to a full scan if the desired record is outside the window.
    /// </summary>
    public static IReadOnlyList<string> TailLines(string path, int maxBytes)
    {
        try
        {
            using var stream = OpenShared(path);
            var start = Math.Max(0, stream.Length - maxBytes);
            stream.Seek(start, SeekOrigin.Begin);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            if (start > 0) reader.ReadLine();

            var lines = new List<string>();
            while (reader.ReadLine() is { } line)
                if (line.Length > 0) lines.Add(line);
            return lines;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// Writes a temporary file and moves it into place atomically. Set <paramref name="backup"/> to save a .bak
    /// copy first.
    /// </summary>
    public static void WriteAtomic(string path, string content, bool backup = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (backup && File.Exists(path)) File.Copy(path, path + ".bak", overwrite: true);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Streams the file one line at a time.</summary>
    public static IEnumerable<string> ReadLines(string path)
    {
        StreamReader reader;
        try { reader = OpenTextShared(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { yield break; }

        using (reader)
        {
            while (true)
            {
                string? line;
                try { line = reader.ReadLine(); }
                catch (IOException) { yield break; }
                if (line is null) yield break;
                yield return line;
            }
        }
    }

    private static bool NeedsNewline(string path)
    {
        try
        {
            using var stream = OpenShared(path);
            if (stream.Length == 0) return false;
            stream.Seek(-1, SeekOrigin.End);
            var last = stream.ReadByte();
            return last is not ('\n' or '\r');
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Counts remaining lines in blocks without allocating a string per line. Include a final unterminated line
    /// as ReadLine does so summaries and counts can share one pass.
    /// </summary>
    public static int CountRemainingLines(TextReader reader)
    {
        var buffer = new char[16 * 1024];
        var count = 0;
        var last = -1;
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            for (var i = 0; i < read; i++)
            {
                if (buffer[i] == '\n') count++;
            }
            last = buffer[read - 1];
        }
        return last is < 0 or '\n' ? count : count + 1;
    }

    public static int CountLines(string path)
    {
        try
        {
            using var reader = OpenTextShared(path);
            return CountRemainingLines(reader);
        }
        catch (IOException)
        {
            return 0;
        }
    }
}
