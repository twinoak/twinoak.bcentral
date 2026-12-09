using System.Text.Json;
using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;
using BCentral.Hub.Http;

namespace BCentral.Hub.Box;

// The files the hub and the box agent share under the hub's data directory (the container's
// /data is the host's /data/hub; box/agent/box_agent.py names the same files). The hub writes
// the desired configuration and the request flags; the agent writes status.json and the apply
// result. Every write is whole-file-then-rename, so neither side ever reads half a file.
public sealed class BoxFiles
{
    public BoxFiles(HubOptions options)
    {
        Directory = options.Data;
    }

    public string Directory { get; }
    public string Config => Path.Combine(Directory, "box.json");
    public string Status => Path.Combine(Directory, "status.json");
    public string ApplyFlag => Path.Combine(Directory, "apply.flag");
    public string ApplyResult => Path.Combine(Directory, "apply-result.json");
    public string RebootFlag => Path.Combine(Directory, "reboot.flag");
    public string FactoryResetFlag => Path.Combine(Directory, "factory-reset.flag");
    // "Renew now" (P4-18): the hub writes the flag with a request id, the agent starts
    // `box-cert force` and answers with the result file naming the request.
    public string CertRenewFlag => Path.Combine(Directory, "cert-renew.flag");
    public string CertRenewResult => Path.Combine(Directory, "cert-renew-result.json");
    // The hub's latest reading of the companion's clock (P4-15), for the agent to feed to chrony.
    public string CompanionClock => Path.Combine(Directory, "companion-clock.json");
    // Updates (P5-11). The agent publishes the releases the box could install (the contract's
    // BoxUpdates, but for `operationOpen`); the hub writes an install request ({requestId, tag})
    // and reads the agent's answer ({requestId, accepted, code, reason}); a check request is a
    // flag the agent takes without answering.
    public string Updates => Path.Combine(Directory, "updates.json");
    public string UpdateInstallFlag => Path.Combine(Directory, "update-install.flag");
    public string UpdateInstallResult => Path.Combine(Directory, "update-install-result.json");
    public string UpdateCheckFlag => Path.Combine(Directory, "update-check.flag");
    // The agent's record of the update under way or last ended (P5-19): {id, tag, fromVersion,
    // toVersion, deviceId, state, reasonCode, startedAt, endedAt}. Read for the audit rows
    // (UpdateAudit), never served.
    public string UpdateRecord => Path.Combine(Directory, "update-record.json");
    // Backups to the USB stick (P5-12). The agent publishes the stick and its copies (the
    // contract's BoxBackups); "back up now" is a flag the agent takes without answering; a stick
    // request ({requestId, action}) and a takeover ({requestId, copy, encryptedKey}) are answered
    // ({requestId, accepted, code, reason}); the takeover offer — the copies on the stick and the
    // agent's one-time recipient — is asked for with a request id and answered with it.
    public string Backups => Path.Combine(Directory, "backups.json");
    public string BackupNowFlag => Path.Combine(Directory, "backup-now.flag");
    public string BackupStickFlag => Path.Combine(Directory, "backup-stick.flag");
    public string BackupStickResult => Path.Combine(Directory, "backup-stick-result.json");
    public string TakeoverOfferFlag => Path.Combine(Directory, "takeover-offer.flag");
    public string TakeoverOffer => Path.Combine(Directory, "takeover-offer.json");
    public string TakeoverFlag => Path.Combine(Directory, "takeover.flag");
    public string TakeoverResult => Path.Combine(Directory, "takeover-result.json");

    // The file as a JSON object, or null when it is missing or not an object (the agent's file
    // may be mid-rename only in theory; a torn read is treated as absent and read again later).
    public JsonObject? ReadJson(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }
            return Fields.ParseObject(File.ReadAllText(path));
        }
        catch (IOException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public string? ReadText(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public void WriteJson(string path, JsonNode node)
    {
        WriteText(path, Fields.Serialize(node) + "\n");
    }

    public void WriteText(string path, string text)
    {
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }

    public bool Exists(string path)
    {
        return File.Exists(path);
    }

    public void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Gone already, or the agent is taking it this very moment.
        }
    }
}
