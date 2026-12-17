using System.Text;

namespace CliTools.Core.Util;

public static class FileUtil
{
    /// <summary>
    /// Paylasimli okuma. Claude Code ve Codex acik oturumun transkript dosyasini
    /// yazmak icin tutuyor; varsayilan FileShare.Read ile acmak "another process"
    /// hatasi verirdi. Panel surekli calistigi icin bu durum kacinilmaz.
    /// </summary>
    public static FileStream OpenShared(string path)
        => new(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);

    public static StreamReader OpenTextShared(string path)
        => new(OpenShared(path), Encoding.UTF8);

    /// <summary>
    /// JSONL dosyasinin sonuna satir ekler.
    ///
    /// Iki ayrinti onemli: satir sonu daima "\n" (StreamWriter varsayilani
    /// Windows'ta CRLF ve transkriptler saf LF, aradaki tek CRLF dosyayi
    /// biciminden ayirir), ve dosya satir sonuyla bitmiyorsa once o eklenir
    /// (aksi halde yeni satir son kaydin uzerine yapisip onu bozar).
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
    /// Dosyanin son <paramref name="maxBytes"/> baytindaki tam satirlar.
    /// Ortadan baslandiysa ilk satir yarim kalmis olabilir, o atilir.
    ///
    /// "Son sunu tasiyan kayit" aramalari icin: rollout dosyalari 400 MB'a
    /// cikabiliyor ve son bir degeri ogrenmek icin tamamini okumak gereksiz.
    /// Pencerede bulunamazsa cagiran tarafin tam taramaya donmesi beklenir.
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
    /// Dosyayi atomik degistirir: gecici dosyaya yazip yerine taşır, boylece
    /// yarim yazilmis bir dosya hic olusmaz. <paramref name="backup"/> ile
    /// once ".bak" kopyasi alinir.
    ///
    /// Dort ayri yerde (settings.json, config.toml, esitleme durumu, imza
    /// onbellegi) elle tekrarlaniyordu ve kopyalar birbirinden ayrisiyordu:
    /// biri yedegi File.Exists ile koruyor, digeri korumuyordu; biri ust
    /// klasoru olusturuyor, digeri olusturmuyordu.
    /// </summary>
    public static void WriteAtomic(string path, string content, bool backup = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (backup && File.Exists(path)) File.Copy(path, path + ".bak", overwrite: true);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Dosyayi satir satir akitir; tamami bellege alinmaz.</summary>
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
    /// Okuyucunun KALANINDAKI satir sayisi. Blok blok okuyup yeni satirlari
    /// sayiyor: ReadLine ile saymak dosyadaki her satir icin bir string
    /// uretiyordu ve 96 MB'lik bir projede liste cizimine yuz milisaniyeler
    /// ekliyordu.
    ///
    /// Cevap ReadLine ile ayni: son satir yeni satirla bitmiyorsa o da sayilir.
    /// Okuyucu disaridan geldigi icin ozeti cikaran kod ilk 300 satiri okuyup
    /// gerisini buraya birakabiliyor, yani dosya yine TEK kez geziliyor.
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
