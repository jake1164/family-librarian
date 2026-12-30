using System.Net;
using IPNetwork = System.Net.IPNetwork;

namespace FamilyLibrarian.Web.Endpoints;

internal static class ProviderBrowserNetwork
{
    internal sealed record ClientAddress(IPAddress Address);

    internal static IApplicationBuilder CaptureProviderBrowserAddress(
        this IApplicationBuilder app, ForwardedHeadersOptions options)
    {
        app.Use(async (context, next) =>
        {
            IPAddress? expected = null;
            var peer = Normalize(context.Connection.RemoteIpAddress);
            var headers = context.Request.Headers;
            if (peer is not null && !headers.ContainsKey(options.OriginalForHeaderName))
            {
                if (IsProxy(peer, options))
                {
                    // This boundary supports one known forwarder. Duplicate values, chains, and proxy addresses
                    // cannot attest to the browser. ASP.NET must then consume the same value.
                    var forwarded = headers[options.ForwardedForHeaderName];
                    if (forwarded.Count == 1 && IPAddress.TryParse(forwarded[0], out var address) &&
                        Normalize(address) is { } client && !IsProxy(client, options))
                    {
                        expected = client;
                    }
                }
                else if (!headers.ContainsKey(options.ForwardedForHeaderName) &&
                         !headers.ContainsKey(options.ForwardedProtoHeaderName) &&
                         !headers.ContainsKey("Forwarded") && !headers.ContainsKey("X-Real-IP"))
                {
                    expected = peer;
                }
            }

            if (expected is not null)
            {
                context.Features.Set(new ClientAddress(expected));
            }

            await next(context);
        });
        return app;
    }

    /// <summary>The browser's address, only when the direct connection or one known proxy vouches for it.</summary>
    internal static IPAddress? ClientOf(HttpContext context) =>
        context.Features.Get<ClientAddress>() is { } captured &&
        captured.Address.Equals(Normalize(context.Connection.RemoteIpAddress)) &&
        !context.Request.Headers.ContainsKey("X-Forwarded-For")
            ? captured.Address
            : null;

    internal static bool IsTrusted(HttpContext context, IReadOnlyList<IPNetwork> networks) =>
        ClientOf(context) is { } client && networks.Any(network => network.Contains(client));

    private static readonly IPNetwork[] LocalNetworks =
    [
        IPNetwork.Parse("10.0.0.0/8"), IPNetwork.Parse("172.16.0.0/12"), IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("fc00::/7")
    ];

    /// <summary>A private LAN address. Loopback is left out: it is the host itself or a proxy on it, not a browser.</summary>
    internal static bool IsLocal(IPAddress address) => LocalNetworks.Any(network => network.Contains(address));

    internal static bool TryParseNetworks(string? input, out IPNetwork[] networks)
    {
        networks = [];
        if (input?.Length > 2_048) return false;
        var entries = (input ?? string.Empty).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (entries.Length > 32) return false;
        var parsed = new List<IPNetwork>();
        foreach (var entry in entries)
        {
            var slash = entry.IndexOf('/');
            if (slash <= 0 || !IPAddress.TryParse(entry.AsSpan(0, slash), out var address) ||
                !IPNetwork.TryParse(entry, out var network) || !address.Equals(network.BaseAddress) ||
                network.PrefixLength == 0 || network.BaseAddress.IsIPv4MappedToIPv6 ||
                (network.BaseAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 &&
                 network.BaseAddress.ScopeId != 0))
            {
                return false;
            }

            parsed.Add(network);
        }

        networks = [.. parsed.Distinct()];
        return true;
    }

    private static bool IsProxy(IPAddress address, ForwardedHeadersOptions options) =>
        options.KnownProxies.Any(proxy => address.Equals(Normalize(proxy))) ||
        options.KnownIPNetworks.Any(network => network.Contains(address) ||
            (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
             network.Contains(address.MapToIPv6())));

    private static IPAddress? Normalize(IPAddress? address) =>
        address?.IsIPv4MappedToIPv6 == true ? address.MapToIPv4() : address;
}
