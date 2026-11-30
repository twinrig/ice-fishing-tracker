using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace IceFishWeighIn.Core;

/// <summary>Public client config — the same values the web app ships in config.js.
/// The publishable key is safe to ship; every read/write is enforced by Row Level Security.
/// NEVER put a service_role / secret key here.</summary>
public static class SupabaseConfig
{
    public const string Url = "https://cqnqqjaoeqsdakrdijzr.supabase.co";
    public const string PublishableKey = "sb_publishable_CvNc1ZLOejETdhht2xNGMw_bk-KalXT";
}

/// <summary>The server could not be reached (no Wi-Fi, DNS, timeout, 5xx). Safe to retry later.</summary>
public sealed class OfflineException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The server answered with an error (RLS, validation, bad credentials). Retrying won't help.</summary>
public sealed class ApiException(int status, string? code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string? Code { get; } = code;
    public bool IsAuth => Status == 401 || Code is "PGRST301" or "PGRST303" || Message.Contains("JWT", StringComparison.OrdinalIgnoreCase);
}

public sealed class Session
{
    public string AccessToken { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public Guid UserId { get; set; }
    public string? Email { get; set; }
}

/// <summary>Minimal Supabase client: Auth (email + password, refresh) and PostgREST, over HttpClient.
/// Uses the same tables / RPCs / RLS as the web app.</summary>
public sealed class SupabaseClient
{
    readonly HttpClient _http;
    readonly string _url, _key;
    readonly SemaphoreSlim _refreshLock = new(1, 1);
    public Session? Session { get; private set; }
    public event Action<Session?>? SessionChanged;

    public SupabaseClient(HttpClient? http = null, string? url = null, string? key = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _url = (url ?? SupabaseConfig.Url).TrimEnd('/');
        _key = key ?? SupabaseConfig.PublishableKey;
        if (_key.StartsWith("sb_secret_", StringComparison.Ordinal) || _key.Contains("service_role"))
            throw new InvalidOperationException("Refusing to run with a secret key. Only the publishable key may ship in the app.");
    }

    public void RestoreSession(Session? s) { Session = s; }

    // ------------------------------------------------------------------ auth
    public async Task<Session> SignInAsync(string email, string password, CancellationToken ct = default)
    {
        var s = await TokenAsync("password", new { email, password }, ct);
        SetSession(s);
        return s;
    }

    public async Task SignOutAsync()
    {
        var s = Session;
        SetSession(null);
        if (s == null) return;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{_url}/auth/v1/logout");
            req.Headers.Add("apikey", _key);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.AccessToken);
            using var _ = await _http.SendAsync(req);
        }
        catch { /* offline sign-out: the local session is gone either way */ }
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        var old = Session ?? throw new ApiException(401, "no_session", "Not signed in");
        await _refreshLock.WaitAsync(ct);
        try
        {
            if (!ReferenceEquals(old, Session) && Session != null) return; // someone else refreshed already
            var s = await TokenAsync("refresh_token", new { refresh_token = old.RefreshToken }, ct);
            SetSession(s);
        }
        finally { _refreshLock.Release(); }
    }

    void SetSession(Session? s) { Session = s; SessionChanged?.Invoke(s); }

    async Task<Session> TokenAsync(string grant, object body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{_url}/auth/v1/token?grant_type={grant}")
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("apikey", _key);
        var (status, text) = await SendRawAsync(req, ct);
        if (status >= 400) throw ParseError(status, text, auth: true);
        var j = JsonNode.Parse(text)!;
        var expiresIn = j["expires_in"]?.GetValue<int>() ?? 3600;
        return new Session
        {
            AccessToken = j["access_token"]!.GetValue<string>(),
            RefreshToken = j["refresh_token"]!.GetValue<string>(),
            ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(expiresIn),
            UserId = Guid.Parse(j["user"]!["id"]!.GetValue<string>()),
            Email = j["user"]?["email"]?.GetValue<string>(),
        };
    }

    // ------------------------------------------------------------------ PostgREST
    public Task<List<T>> GetAsync<T>(string pathAndQuery, CancellationToken ct = default)
        => SendJsonAsync<List<T>>(HttpMethod.Get, "/rest/v1/" + pathAndQuery, null, null, ct);

    /// <summary>All rows, 1000 at a time (PostgREST caps each response).</summary>
    public async Task<List<T>> GetAllAsync<T>(string table, string filter, string order, CancellationToken ct = default)
    {
        var all = new List<T>();
        for (int offset = 0; ; offset += 1000)
        {
            var page = await GetAsync<T>($"{table}?select=*&{filter}&order={order}&limit=1000&offset={offset}", ct);
            all.AddRange(page);
            if (page.Count < 1000) return all;
        }
    }

    public Task<List<T>> PostAsync<T>(string pathAndQuery, object body, string prefer = "return=representation", CancellationToken ct = default)
        => SendJsonAsync<List<T>>(HttpMethod.Post, "/rest/v1/" + pathAndQuery, body, prefer, ct);

    public Task<List<T>> PatchAsync<T>(string pathAndQuery, object body, CancellationToken ct = default)
        => SendJsonAsync<List<T>>(HttpMethod.Patch, "/rest/v1/" + pathAndQuery, body, "return=representation", ct);

    public async Task DeleteAsync(string pathAndQuery, CancellationToken ct = default)
        => await SendJsonAsync<JsonNode?>(HttpMethod.Delete, "/rest/v1/" + pathAndQuery, null, "return=minimal", ct);

    /// <summary>Insert rows; existing ids are left untouched (same as the web's upsert ignoreDuplicates).</summary>
    public async Task InsertIgnoreDuplicatesAsync(string table, object rows, CancellationToken ct = default)
        => await SendJsonAsync<JsonNode?>(HttpMethod.Post, $"/rest/v1/{table}?on_conflict=id", rows, "resolution=ignore-duplicates,return=minimal", ct);

    public Task<JsonNode?> RpcAsync(string fn, object args, CancellationToken ct = default)
        => SendJsonAsync<JsonNode?>(HttpMethod.Post, "/rest/v1/rpc/" + fn, args, null, ct);

    /// <summary>Idempotent insert of a weigh-in (same as the web: upsert on id, ignore duplicates).
    /// Returns the server's ticket_no/status for the row.</summary>
    public async Task<(int? ticketNo, string? status)> UpsertCatchAsync(Catch c, CancellationToken ct = default)
    {
        var rows = await SendJsonAsync<List<JsonNode>>(HttpMethod.Post, "/rest/v1/catches?on_conflict=id&select=id,status,ticket_no",
            new[] { c.ToInsertRow() }, "resolution=ignore-duplicates,return=representation", ct);
        if (rows.Count == 0) // already uploaded earlier (e.g. the answer was lost): read it back
            rows = await GetAsync<JsonNode>($"catches?select=id,status,ticket_no&id=eq.{c.Id}", ct);
        if (rows.Count == 0) throw new ApiException(403, "NOROWS", "Saved, but this account can't read it back (check staff role).");
        var tn = rows[0]["ticket_no"];
        return (tn is null ? null : tn.GetValue<int>(), rows[0]["status"]?.GetValue<string>());
    }

    async Task<T> SendJsonAsync<T>(HttpMethod method, string path, object? body, string? prefer, CancellationToken ct, bool retried = false)
    {
        if (Session != null && Session.ExpiresAt < DateTimeOffset.UtcNow.AddSeconds(60) && !retried)
        {
            try { await RefreshAsync(ct); } catch (ApiException) { /* let the request fail with 401 below */ }
        }
        using var req = new HttpRequestMessage(method, _url + path);
        req.Headers.Add("apikey", _key);
        if (Session != null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Session.AccessToken);
        if (prefer != null) req.Headers.Add("Prefer", prefer);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body != null) req.Content = new StringContent(JsonSerializer.Serialize(body, Json.Options), Encoding.UTF8, "application/json");
        var (status, text) = await SendRawAsync(req, ct);
        if (status >= 400)
        {
            var err = ParseError(status, text, auth: false);
            if (err.IsAuth && !retried && Session != null)
            {
                await RefreshAsync(ct);
                return await SendJsonAsync<T>(method, path, body, prefer, ct, retried: true);
            }
            throw err;
        }
        if (string.IsNullOrWhiteSpace(text)) return default!;
        return JsonSerializer.Deserialize<T>(text, Json.Options)!;
    }

    async Task<(int status, string text)> SendRawAsync(HttpRequestMessage req, CancellationToken ct)
    {
        HttpResponseMessage res;
        try { res = await _http.SendAsync(req, ct); }
        catch (HttpRequestException e) { throw new OfflineException("Can't reach Supabase: " + e.Message, e); }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested) { throw new OfflineException("Supabase timed out", e); }
        using (res)
        {
            var text = await res.Content.ReadAsStringAsync(ct);
            int status = (int)res.StatusCode;
            if (status >= 500 || res.StatusCode == HttpStatusCode.RequestTimeout || status == 429)
                throw new OfflineException($"Supabase is unavailable ({status})");
            return (status, text);
        }
    }

    static ApiException ParseError(int status, string text, bool auth)
    {
        try
        {
            var j = JsonNode.Parse(text);
            string? code = j?["code"]?.ToString() ?? j?["error_code"]?.ToString() ?? j?["error"]?.ToString();
            string msg = j?["message"]?.ToString() ?? j?["msg"]?.ToString() ?? j?["error_description"]?.ToString() ?? text;
            if (auth && (code is "invalid_grant" or "invalid_credentials" || msg.Contains("Invalid login", StringComparison.OrdinalIgnoreCase)))
                msg = "Wrong email or password.";
            return new ApiException(status, code, msg);
        }
        catch { return new ApiException(status, null, $"HTTP {status}: {text}"); }
    }
}
