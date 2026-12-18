using System.Diagnostics;

namespace CliTools.Web.Tests;

public class ClaudeLoginTests
{
    [Fact]
    public async Task LoginCompletesWhenAChildKeepsTheOutputHandlesOpen()
    {
        // The launcher exits immediately, but its child holds both redirected streams past the timeout.
        var helper = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        var launcher = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            $"""/d /c start "" /b "{helper}" -NoProfile -NonInteractive -WindowStyle Hidden -Command Start-Sleep -Seconds 4""")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        Assert.True(await ClaudeLogin.RunAsync(launcher, timeout.Token));
        Assert.False(timeout.IsCancellationRequested);
    }
}
