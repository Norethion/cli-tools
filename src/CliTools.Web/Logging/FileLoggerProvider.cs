using System.Text;
using Microsoft.Extensions.Logging;

namespace CliTools.Web.Logging;

/// <summary>
/// Panelin uyarı ve hatalarını günlük dosyasına yazar.
/// Gun basina bir dosya, 14 gunden eskiler silinir.
/// </summary>
public sealed class FileLoggerProvider(string directory) : ILoggerProvider
{
    private const int RetentionDays = 14;
    private readonly Lock _gate = new();
    private DateOnly _currentDay;

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose() { }

    private void Write(string line)
    {
        lock (_gate)
        {
            var today = DateOnly.FromDateTime(DateTime.Now);
            if (today != _currentDay)
            {
                _currentDay = today;
                Directory.CreateDirectory(directory);
                Prune();
            }
            try
            {
                File.AppendAllText(
                    Path.Combine(directory, $"clitools-{today:yyyy-MM-dd}.log"),
                    line + Environment.NewLine,
                    Encoding.UTF8);
            }
            catch (IOException) { }
        }
    }

    private void Prune()
    {
        var cutoff = DateTime.Now.AddDays(-RetentionDays);
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "clitools-*.log"))
            {
                if (File.GetLastWriteTime(file) < cutoff) File.Delete(file);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var shortCategory = category.Split('.').LastOrDefault() ?? category;
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{logLevel}] {shortCategory}: " +
                       formatter(state, exception);
            if (exception is not null) line += Environment.NewLine + exception;
            provider.Write(line);
        }
    }
}
