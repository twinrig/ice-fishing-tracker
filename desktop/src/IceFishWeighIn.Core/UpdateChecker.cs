using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace IceFishWeighIn.Core;

/// <summary>Looks for a newer "weighin-app-v*" GitHub release. Informational only — never blocks weigh-ins.</summary>
public static class UpdateChecker
{
    public const string ReleasesPage = "https://github.com/twinrig/ice-fishing-tracker/releases";
    const string Api = "https://api.github.com/repos/twinrig/ice-fishing-tracker/releases?per_page=50";
    const string Prefix = "weighin-app-v";

    public static Version Current => typeof(UpdateChecker).Assembly.GetName().Version ?? new Version(0, 0);

    public static async Task<(Version version, string url)?> CheckAsync(HttpClient? http = null)
    {
        try
        {
            using var h = http == null ? new HttpClient { Timeout = TimeSpan.FromSeconds(8) } : null;
            var client = http ?? h!;
            using var req = new HttpRequestMessage(HttpMethod.Get, Api);
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("IceFishWeighIn", Current.ToString()));
            using var res = await client.SendAsync(req);
            if (!res.IsSuccessStatusCode) return null;
            var arr = JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonArray;
            (Version, string)? best = null;
            foreach (var r in arr ?? [])
            {
                var tag = r?["tag_name"]?.GetValue<string>() ?? "";
                if (r?["draft"]?.GetValue<bool>() == true || r?["prerelease"]?.GetValue<bool>() == true) continue;
                if (!tag.StartsWith(Prefix, StringComparison.Ordinal) || !Version.TryParse(tag[Prefix.Length..], out var v)) continue;
                if (best == null || v > best.Value.Item1) best = (v, r?["html_url"]?.GetValue<string>() ?? ReleasesPage);
            }
            return best is { } b && Normalize(b.Item1) > Normalize(Current) ? b : null;
        }
        catch { return null; }
    }

    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));
}
