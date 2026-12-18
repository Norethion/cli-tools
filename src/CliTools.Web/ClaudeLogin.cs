using System.ComponentModel;
using System.Diagnostics;
using CliTools.Core.Config;

namespace CliTools.Web;

internal sealed class ClaudeLogin(AppConfig config)
{
    private int _running;

    internal string? Find()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!home.Equals(config.UserProfile, StringComparison.OrdinalIgnoreCase)) return null;
        var native = Path.Combine(home, ".local", "bin", "claude.exe");
        if (File.Exists(native)) return native;
        var extensions = Path.Combine(home, ".vscode", "extensions");
        try
        {
            return Directory.EnumerateDirectories(extensions, "anthropic.claude-code-*-win32-*")
                .Select(dir => Path.Combine(dir, "resources", "native-binary", "claude.exe"))
                .Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Use a fixed location independent of the HTTP request and PATH. Hold the file open from verification
    // through launch.
    internal static ProcessStartInfo SignatureCheck(string path)
    {
        var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        var start = Hidden(powershell);
        start.Environment["PSModulePath"] = Path.Combine(Path.GetDirectoryName(powershell)!, "Modules");
        start.Environment["CLITOOLS_CLAUDE_EXE"] = path;
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("""
            $s = Get-AuthenticodeSignature -LiteralPath $env:CLITOOLS_CLAUDE_EXE -ErrorAction Stop
            if ($s.Status -eq 'Valid' -and $s.SignerCertificate.GetNameInfo('SimpleName', $false) -eq 'Anthropic, PBC') { exit 0 }
            exit 1
            """);
        return start;
    }

    internal async Task<bool> SignInAsync(CancellationToken cancellationToken)
    {
        if (Find() is not { } path || Interlocked.Exchange(ref _running, 1) != 0) return false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            using var file = File.OpenRead(path);
            if (!await RunAsync(SignatureCheck(path), timeout.Token)) return false;

            var login = Hidden(path);
            login.ArgumentList.Add("auth");
            login.ArgumentList.Add("login");
            login.ArgumentList.Add("--claudeai");
            if (!config.ClaudeLoginDir.Equals(Path.Combine(config.UserProfile, ".claude"), StringComparison.OrdinalIgnoreCase))
                login.Environment["CLAUDE_CONFIG_DIR"] = config.ClaudeLoginDir;
            else login.Environment.Remove("CLAUDE_CONFIG_DIR");
            return await RunAsync(login, timeout.Token);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception
                                      or OperationCanceledException or InvalidOperationException)
        {
            return false;
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    private static ProcessStartInfo Hidden(string path) => new(path)
    {
        UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory,
        RedirectStandardOutput = true, RedirectStandardError = true
    };

    internal static async Task<bool> RunAsync(ProcessStartInfo start, CancellationToken token)
    {
        using var process = Process.Start(start)!;
        // Discard console output, including login links, to keep it out of the dashboard and logs.
        using var drain = new CancellationTokenSource();
        var output = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, drain.Token);
        var error = process.StandardError.BaseStream.CopyToAsync(Stream.Null, drain.Token);
        try
        {
            await process.WaitForExitAsync(token);
            return process.ExitCode == 0;
        }
        finally
        {
            if (!process.HasExited) process.Kill();
            // A child can inherit the output handles and keep them open after the login client exits.
            drain.Cancel();
            try { await Task.WhenAll(output, error); }
            catch (OperationCanceledException) when (drain.IsCancellationRequested) { }
        }
    }
}
