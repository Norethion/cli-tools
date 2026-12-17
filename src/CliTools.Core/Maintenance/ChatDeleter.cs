using CliTools.Core.Claude;
using CliTools.Core.Codex;
using CliTools.Core.Models;
using CliTools.Core.Sync;
using CliTools.Core.Localization;

namespace CliTools.Core.Maintenance;

/// <summary>A session selected for deletion. Codex ignores the project name.</summary>
public readonly record struct SessionRef(string Project, string Uuid);

public sealed record ChatDeleteResult(int Deleted, long FreedKb, int Peers, IReadOnlyList<string> Errors);

/// <summary>
/// Handles deletion by selection, project and filter so all three paths can also remove paired sessions.
/// </summary>
public sealed class ChatDeleter(ClaudeStore claude, CodexStore codex, SyncService sync)
{
    public ChatDeleteResult Delete(AgentKind agent, IReadOnlyList<SessionRef> sessions, bool alsoPeer)
    {
        if (sessions.Count == 0) throw new InvalidOperationException(Ui.NoChatsToDelete);

        // Build the pair map once per batch to avoid parsing the state file for each session.
        var mates = alsoPeer ? sync.Counterparts(agent) : null;

        var deleted = 0;
        long freed = 0;
        var peers = 0;
        var errors = new List<string>();
        var forget = new List<string>();

        foreach (var (project, uuid) in sessions)
        {
            // Look up the partner before deleting the source path. Skip missing files to avoid spurious errors
            // from the Codex CLI.
            var mate = mates?.GetValueOrDefault(uuid) is { Exists: true } found ? found : null;
            try
            {
                var result = agent == AgentKind.Codex
                    ? codex.DeleteSession(uuid)
                    : claude.DeleteSession(project, uuid);
                deleted++;
                freed += result.FreedKb;
            }
            catch (Exception e) when (e is InvalidOperationException or IOException
                                          or UnauthorizedAccessException or FileNotFoundException
                                          or DirectoryNotFoundException or TimeoutException)
            {
                // Continue the batch after an individual deletion fails.
                errors.Add(e.Message);
                continue;
            }

            // Check the pair even when keeping the other side. If that file is gone, the stale pair can be
            // removed.
            forget.Add(uuid);
            if (mate is null) continue;
            if (DeletePeer(mate) is { } peerError) errors.Add(peerError);
            else peers++;
        }

        sync.ForgetPairs(agent, forget);
        return new ChatDeleteResult(deleted, freed, peers, errors);
    }

    /// <summary>
    /// Deletes a paired session and returns an error message on failure or null on success. A failure here does
    /// not undo the original deletion.
    /// </summary>
    private string? DeletePeer(SyncCounterpart mate)
    {
        try
        {
            if (mate.Side == AgentKind.Codex)
            {
                codex.DeleteSession(mate.NativeId);
            }
            else
            {
                // Claude requires a project folder. The parent of the stored session path provides it.
                var peerProject = Path.GetFileName(Path.GetDirectoryName(mate.Path)) ?? "";
                claude.DeleteSession(peerProject, mate.NativeId);
            }
            return null;
        }
        catch (Exception e) when (e is InvalidOperationException or IOException
                                      or UnauthorizedAccessException or FileNotFoundException
                                      or DirectoryNotFoundException or TimeoutException)
        {
            return string.Format(Ui.PeerDeleteError, mate.Side.Label(), e.Message);
        }
    }
}
