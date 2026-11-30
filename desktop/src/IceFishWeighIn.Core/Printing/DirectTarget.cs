namespace IceFishWeighIn.Core.Printing;

/// <summary>"usb" (RAW through the Windows queue) or a host:port for TCP 9100.</summary>
public sealed record DirectTarget(bool IsTcp, string Host, int Port)
{
    public static readonly DirectTarget Usb = new(false, "", 0);

    public override string ToString() => IsTcp ? $"tcp://{Host}:{Port}" : "usb";

    public static DirectTarget Parse(string? s)
    {
        var v = (s ?? "").Trim();
        if (v.Length == 0 || v.Equals("usb", StringComparison.OrdinalIgnoreCase) || v.Equals("queue", StringComparison.OrdinalIgnoreCase)
            || v.Equals("spooler", StringComparison.OrdinalIgnoreCase))
            return Usb;
        var hostPort = v;
        int idx = v.IndexOf("://", StringComparison.Ordinal);
        if (idx >= 0)
        {
            var scheme = v[..idx];
            if (!new[] { "tcp", "raw", "socket" }.Contains(scheme, StringComparer.OrdinalIgnoreCase))
                throw new FormatException($"Unsupported target \"{scheme}://\" (use usb or tcp://IP:9100).");
            hostPort = v[(idx + 3)..].TrimEnd('/');
        }
        if (hostPort.Length == 0) throw new FormatException("Target is missing the printer's IP address.");
        int port = 9100;
        var host = hostPort;
        int colon = hostPort.LastIndexOf(':');
        if (colon > 0)
        {
            host = hostPort[..colon];
            if (!int.TryParse(hostPort[(colon + 1)..], out port) || port <= 0 || port > 65535)
                throw new FormatException($"Bad port in \"{v}\".");
        }
        if (host.Length == 0 || host.Contains(' ') || host.Contains('/')) throw new FormatException($"Bad printer address \"{v}\".");
        return new DirectTarget(true, host, port);
    }
}
