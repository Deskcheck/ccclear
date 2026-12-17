using System.Text.Json;

namespace Ccclear;

/// <summary>
/// Claude Code's own record of a running session, <c>&lt;config dir&gt;\sessions\&lt;pid&gt;.json</c>. Its
/// <c>sessionId</c> changes on every <c>/clear</c> while pid and procStart stay (measured), so it is both
/// the match and the proof of the clear.
/// </summary>
internal sealed record SessionRecord(int Pid, long ProcStart, Guid SessionId, string? Status, string? Kind,
    string? Name = null, long? NameSince = null, string? BridgeSessionId = null)
{
    /// <summary>The record, or null when the text is not a session record.</summary>
    public static SessionRecord? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            if (!r.TryGetProperty("pid", out var pid) || pid.ValueKind != JsonValueKind.Number || !pid.TryGetInt32(out var p)) return null;
            if (!r.TryGetProperty("procStart", out var ps) || !TryLong(ps, out var start)) return null;
            if (!r.TryGetProperty("sessionId", out var sid) || sid.ValueKind != JsonValueKind.String || !Guid.TryParse(sid.GetString(), out var g)) return null;
            // name/nameSince change on /rename, bridgeSessionId appears on /remote-control (measured, Claude Code 2.1.351)
            long? since = r.TryGetProperty("nameSince", out var ns) && TryLong(ns, out var n) ? n : null;
            return new SessionRecord(p, start, g, Str(r, "status"), Str(r, "kind"), Str(r, "name"), since, Str(r, "bridgeSessionId"));
        }
        catch (JsonException) { return null; }
    }

    static bool TryLong(JsonElement e, out long v)
    {
        v = 0;
        return e.ValueKind switch
        {
            JsonValueKind.Number => e.TryGetInt64(out v),
            JsonValueKind.String => long.TryParse(e.GetString(), out v),
            _ => false,
        };
    }

    static string? Str(JsonElement r, string name) =>
        r.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

    /// <summary>Null when this record is the asked session and it is idle and interactive; else why not.</summary>
    public string? Mismatch(Arguments a)
    {
        if (Pid != a.Pid) return $"session file pid {Pid}, not {a.Pid}";
        if (ProcStart != a.ProcStart) return $"session file procStart {ProcStart}, not {a.ProcStart}";
        if (SessionId != a.SessionId) return $"session file sessionId {SessionId}, not {a.SessionId}";
        if (Kind != "interactive") return $"session kind '{Kind}', not interactive";
        if (Status != "idle") return $"session status '{Status}', not idle";
        return null;
    }
}
