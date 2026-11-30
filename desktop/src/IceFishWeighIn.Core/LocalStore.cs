using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace IceFishWeighIn.Core;

/// <summary>One weigh-in waiting to upload. The Catch already has its final id (client UUID), so
/// uploading twice is harmless (upsert on id). The server assigns ticket_no when it arrives.</summary>
public sealed class PendingWeighIn
{
    public Catch Catch { get; set; } = new();
    public DateTimeOffset QueuedAt { get; set; } = DateTimeOffset.UtcNow;
    public int Attempts { get; set; }
    public string? Error { get; set; }
}

public sealed class TournamentCache
{
    public Tournament? Tournament { get; set; }
    public List<Species> Species { get; set; } = [];
    public List<Participant> Participants { get; set; } = [];
    public List<Catch> Catches { get; set; } = [];
    public DateTimeOffset SavedAt { get; set; }
}

public sealed class CachedProfile
{
    public Guid UserId { get; set; }
    public string? Email { get; set; }
    public string? DisplayName { get; set; }
    public List<string> Roles { get; set; } = [];
    public List<Tournament> Tournaments { get; set; } = [];
}

/// <summary>Everything this laptop keeps on disk, in %LOCALAPPDATA%\IceFishWeighIn:
/// queue.json (weigh-ins not uploaded yet), failed.json (rejected by the server), cache-&lt;tournament&gt;.json,
/// profile.json, printed.json (which tickets already printed) and session.bin (refresh token; DPAPI-encrypted on Windows).</summary>
public sealed class LocalStore
{
    readonly string _dir;
    readonly object _lock = new();
    public LocalStore(string? dir = null) { _dir = dir ?? DataFiles.Dir; Directory.CreateDirectory(_dir); }
    public string Dir => _dir;

    string P(string name) => Path.Combine(_dir, name);

    T Read<T>(string name, T fallback)
    {
        lock (_lock)
        {
            try { var f = P(name); return File.Exists(f) ? JsonSerializer.Deserialize<T>(File.ReadAllText(f), Json.Options) ?? fallback : fallback; }
            catch
            {
                try { File.Copy(P(name), P(name) + ".bad-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true); } catch { }
                return fallback;
            }
        }
    }
    void Write<T>(string name, T value) { lock (_lock) DataFiles.WriteAtomic(P(name), JsonSerializer.Serialize(value, Json.Indented)); }

    // queue
    public List<PendingWeighIn> LoadQueue() => Read("queue.json", new List<PendingWeighIn>());
    public void SaveQueue(List<PendingWeighIn> q) => Write("queue.json", q);
    public List<PendingWeighIn> LoadFailed() => Read("failed.json", new List<PendingWeighIn>());
    public void SaveFailed(List<PendingWeighIn> q) => Write("failed.json", q);

    // cache
    public TournamentCache? LoadCache(Guid tid) => Read<TournamentCache?>($"cache-{tid:N}.json", null);
    public void SaveCache(Guid tid, TournamentCache c) { c.SavedAt = DateTimeOffset.UtcNow; Write($"cache-{tid:N}.json", c); }
    public CachedProfile? LoadProfile() => Read<CachedProfile?>("profile.json", null);
    public void SaveProfile(CachedProfile? p) { if (p == null) Delete("profile.json"); else Write("profile.json", p); }

    // printed tickets (never auto-print the same ticket twice; later prints say REPRINT)
    public Dictionary<Guid, int> LoadPrinted() => Read("printed.json", new Dictionary<Guid, int>());
    public void SavePrinted(Dictionary<Guid, int> d) => Write("printed.json", d);

    void Delete(string name) { lock (_lock) { try { File.Delete(P(name)); } catch { } } }

    // session (refresh token). DPAPI CurrentUser on Windows, so another Windows account can't reuse it.
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("IceFishWeighIn.session.v1");
    public void SaveSession(Session? s)
    {
        if (s == null) { Delete("session.bin"); return; }
        var bytes = JsonSerializer.SerializeToUtf8Bytes(s, Json.Options);
        if (OperatingSystem.IsWindows()) bytes = ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser);
        lock (_lock)
        {
            var tmp = P("session.bin.tmp");
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, P("session.bin"), true);
        }
    }
    public Session? LoadSession()
    {
        try
        {
            byte[] bytes;
            lock (_lock) { if (!File.Exists(P("session.bin"))) return null; bytes = File.ReadAllBytes(P("session.bin")); }
            if (OperatingSystem.IsWindows()) bytes = ProtectedData.Unprotect(bytes, Entropy, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<Session>(bytes, Json.Options);
        }
        catch { return null; }
    }
}
