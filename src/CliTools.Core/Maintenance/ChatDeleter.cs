using CliTools.Core.Claude;
using CliTools.Core.Codex;
using CliTools.Core.Models;
using CliTools.Core.Sync;

namespace CliTools.Core.Maintenance;

/// <summary>Silinecek oturum. Codex tarafinda proje adi kullanilmaz.</summary>
public readonly record struct SessionRef(string Project, string Uuid);

public sealed record ChatDeleteResult(int Deleted, long FreedKb, int Peers, IReadOnlyList<string> Errors);

/// <summary>
/// Sohbet silmenin tek yolu. Panelin uc yolu da (secim, proje, filtre) buradan
/// gecer; once yalnizca tek oturum yolu karsi taraftaki esi soruyordu, en genis
/// etkili iki yol sessizce yarim is yapiyordu.
/// </summary>
public sealed class ChatDeleter(ClaudeStore claude, CodexStore codex, SyncService sync)
{
    public ChatDeleteResult Delete(AgentKind agent, IReadOnlyList<SessionRef> sessions, bool alsoPeer)
    {
        if (sessions.Count == 0) throw new InvalidOperationException("Silinecek sohbet yok");

        // Es haritasi dongunun disinda kuruluyor: her oturum icin ayri sormak
        // ayni 200 KB'lik durum dosyasini oturum sayisi kadar ayristiriyordu ve
        // asil silme (0,08 ms) yaninda bu tek basina isin %99'u oluyordu.
        var mates = alsoPeer ? sync.Counterparts(agent) : null;

        var deleted = 0;
        long freed = 0;
        var peers = 0;
        var errors = new List<string>();
        var forget = new List<string>();

        foreach (var (project, uuid) in sessions)
        {
            // Esi ONCE bakiyoruz: kayit silinen tarafin yolunu da tasiyor,
            // sonra sormak gereksiz yere kirilgan olurdu. Dosyasi kalmamis es
            // yok sayilir; silmeye kalkmak (Codex'te CLI cagrisi) yalnizca
            // kullaniciya anlamsiz bir hata satiri yazdirirdi.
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
                // Bir sohbetin silinememesi kalanlari iptal etmemeli.
                errors.Add(e.Message);
                continue;
            }

            // Es secilmemis olsa bile eslesmeyi soruyoruz: karsi taraf daha once
            // silinmis olabilir ve o olu satiri baska hicbir sey toplamiyor.
            forget.Add(uuid);
            if (mate is null) continue;
            if (DeletePeer(mate) is { } peerError) errors.Add(peerError);
            else peers++;
        }

        sync.ForgetPairs(agent, forget);
        return new ChatDeleteResult(deleted, freed, peers, errors);
    }

    /// <summary>
    /// Karsi taraftaki esi siler; basarisizsa hata metnini, basariliysa null
    /// doner. Hatasi asil silmeyi gecersiz kilmamali: bu tarafki zaten gitti.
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
                // Claude tarafinda silme proje klasoru istiyor; kayittaki yolun
                // ust klasoru zaten o.
                var peerProject = Path.GetFileName(Path.GetDirectoryName(mate.Path)) ?? "";
                claude.DeleteSession(peerProject, mate.NativeId);
            }
            return null;
        }
        catch (Exception e) when (e is InvalidOperationException or IOException
                                      or UnauthorizedAccessException or FileNotFoundException
                                      or DirectoryNotFoundException or TimeoutException)
        {
            return $"{mate.Side.Label()} eşi silinemedi: {e.Message}";
        }
    }
}
