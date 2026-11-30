using System.Text.Json.Nodes;

namespace IceFishWeighIn.Core;

/// <summary>Admin mode: the same server-side PIN unlock as the web (verify_admin_pin → 30-minute unlock for
/// this sign-in session, kept alive with admin_unlock_status(true), ended with lock_admin). The server enforces
/// it: admin-only RLS/RPCs check private.admin_unlocked() for this session.</summary>
public sealed partial class WeighInService
{
    public const int AdminIdleMinutes = 10;
    public DateTimeOffset? AdminUntil => Settings.AdminUntil;

    void SetModeLocal(string mode, DateTimeOffset? until)
    {
        Mode = mode;
        Settings.Mode = mode;
        Settings.AdminUntil = mode == "admin" ? until : null;
        PersistSettings();
        Notify();
    }

    /// <summary>Admin mode survives a restart only while this sign-in's PIN unlock is still valid.</summary>
    async Task RestoreModeAsync()
    {
        if (Settings.Mode != "admin" || !IsAdminAccount) { Mode = AvailableModes.Contains("normal") ? "normal" : "normal"; return; }
        try
        {
            var r = await Api.RpcAsync("admin_unlock_status", new { p_extend = false });
            if (r?["unlocked"]?.GetValue<bool>() == true) SetModeLocal("admin", ParseTime(r["unlocked_until"]));
            else SetModeLocal("normal", null);
        }
        catch (OfflineException) { if (Settings.AdminUntil > DateTimeOffset.UtcNow) Mode = "admin"; else SetModeLocal("normal", null); }
        catch (ApiException) { SetModeLocal("normal", null); }
    }

    static DateTimeOffset? ParseTime(JsonNode? n) => n == null ? null : DateTimeOffset.TryParse(n.ToString(), out var t) ? t : null;

    public void UseNormalMode()
    {
        if (Mode == "admin") _ = LockAdminAsync(null);
        else SetModeLocal("normal", null);
    }

    /// <summary>Returns null when unlocked, else the message to show (same wording as the web).</summary>
    public async Task<string?> UnlockAdminAsync(string pin)
    {
        pin = (pin ?? "").Trim();
        if (pin.Length == 0) return "Enter the PIN.";
        if (!IsAdminAccount) return "This account is not an admin.";
        JsonNode? r;
        try { r = await Api.RpcAsync("verify_admin_pin", new { p_pin = pin }); }
        catch (OfflineException) { return "Admin mode needs an internet connection to check the PIN."; }
        catch (ApiException e) { return e.Message; }
        if (r?["ok"]?.GetValue<bool>() == true)
        {
            SetModeLocal("admin", ParseTime(r["unlocked_until"]));
            return null;
        }
        var reason = r?["reason"]?.ToString();
        var until = ParseTime(r?["locked_until"]) is { } lu ? CentralTime.FormatTime(lu) : "";
        int remaining = r?["remaining"] is JsonNode rn ? rn.GetValue<int>() : 0;
        return reason switch
        {
            "wrong" => $"Wrong PIN. {remaining} {(remaining == 1 ? "try" : "tries")} left before a 5-minute lockout.",
            "locked" => $"Too many wrong PINs. Try again after {until}.",
            "no_pin" => "No admin PIN is set yet. Set it in Supabase: Table Editor → app_settings → admin_pin.",
            "not_admin" => "This account is not an admin.",
            "no_session" => "Please sign out and sign in again.",
            _ => "Could not unlock admin mode.",
        };
    }

    public async Task LockAdminAsync(string? reason)
    {
        SetModeLocal("normal", null);
        if (reason != null) { Notice = reason; Notify(); }
        try { await Api.RpcAsync("lock_admin", new { }); } catch { }
    }

    /// <summary>Called every ~30 s while in Admin mode. Extends the unlock every 4 minutes of use;
    /// drops to Normal if the server says it ended (or it expired while offline).</summary>
    DateTimeOffset _lastKeepAlive = DateTimeOffset.MinValue;
    public async Task AdminWatchAsync(DateTimeOffset lastActivity)
    {
        if (!AdminMode) return;
        var now = DateTimeOffset.UtcNow;
        if (now - lastActivity > TimeSpan.FromMinutes(AdminIdleMinutes))
        {
            await LockAdminAsync($"Admin mode locked after {AdminIdleMinutes} minutes without activity.");
            return;
        }
        if (now - _lastKeepAlive < TimeSpan.FromMinutes(4)) return;
        _lastKeepAlive = now;
        try
        {
            var r = await Api.RpcAsync("admin_unlock_status", new { p_extend = true });
            if (r?["unlocked"]?.GetValue<bool>() == true) { Settings.AdminUntil = ParseTime(r["unlocked_until"]); PersistSettings(); }
            else await LockAdminAsync("Admin mode expired – enter the PIN again.");
        }
        catch (OfflineException) { if (!(Settings.AdminUntil > now)) await LockAdminAsync("Admin mode expired."); }
        catch (ApiException) { }
    }
}
