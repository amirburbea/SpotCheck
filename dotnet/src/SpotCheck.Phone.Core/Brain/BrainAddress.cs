using System.Diagnostics.CodeAnalysis;
using System.Net;

namespace SpotCheck.Phone.Core.Brain;

/// <summary>Where the Brain is. Accepts what people type: a bare host, or an http, https, ws or wss address.</summary>
public sealed record BrainAddress
{
    private static readonly string[] LocalEndings = [".local", ".lan", ".home.arpa"];
    private static readonly IPNetwork[] LocalNetworks =
    [
        IPNetwork.Parse("10.0.0.0/8"),
        IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("169.254.0.0/16"),
        // Tailscale and other private networks.
        IPNetwork.Parse("100.64.0.0/10"),
        IPNetwork.Parse("fc00::/7"),
        IPNetwork.Parse("fe80::/10"),
    ];

    private readonly Uri _uri;

    private BrainAddress(Uri uri) => this._uri = uri;

    public string BaseUrl => this._uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    public string Origin => this._uri.GetLeftPart(UriPartial.Authority);
    public string WebSocketUrl => $"{(this._uri.Scheme == Uri.UriSchemeHttps ? "wss" : "ws")}{this.BaseUrl[this._uri.Scheme.Length..]}/ws";

    /// <summary>The phone's own address, which USB debugging forwards to the computer.</summary>
    public bool IsOverUsb => this._uri.IsLoopback;

    /// <summary>Whether Android 17 treats this as the local network, which needs a permission.</summary>
    public bool IsLocalNetwork
    {
        get
        {
            if (this.IsOverUsb)
            {
                return false;
            }
            if (IPAddress.TryParse(this._uri.DnsSafeHost, out IPAddress? address))
            {
                return LocalNetworks.Any(n => n.Contains(address));
            }
            string host = this._uri.Host;
            return !host.Contains('.') || LocalEndings.Any(e => host.EndsWith(e, StringComparison.OrdinalIgnoreCase));
        }
    }

    public static BrainAddress? TryParse(string? text)
    {
        string trimmed = text?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            return null;
        }
        string full = trimmed.Contains("://") ? trimmed : $"http://{trimmed}";
        if (full.StartsWith("ws", StringComparison.OrdinalIgnoreCase))
        {
            full = $"http{full[2..]}";
        }
        full = full.TrimEnd('/');
        if (full.EndsWith("/ws", StringComparison.OrdinalIgnoreCase))
        {
            full = full[..^3];
        }
        bool isWeb = Uri.TryCreate(full, UriKind.Absolute, out Uri? uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        return isWeb && uri!.Host.Length > 0 && uri.UserInfo.Length == 0 ? new(uri) : null;
    }

    /// <summary>Whether a web page at <paramref name="url"/> is the Brain's own, and so may have the sign-in token.</summary>
    public bool Serves([NotNullWhen(true)] string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.GetLeftPart(UriPartial.Authority) == this.Origin;

    public string UrlOf(string path) => $"{this.BaseUrl}/{path.TrimStart('/')}";

    public bool Equals(BrainAddress? other) => this.BaseUrl == other?.BaseUrl;
    public override int GetHashCode() => this.BaseUrl.GetHashCode(StringComparison.Ordinal);
    public override string ToString() => this.BaseUrl;
}
