using System.Net;
using FamilyLibrarian.Application.Providers;
using FamilyLibrarian.Domain;
using FamilyLibrarian.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FamilyLibrarian.Web.Endpoints;

internal enum BrowserTrustReason { Undetermined, NotTrusted, SharedGateway, ListedNetwork, LocalNetwork, HomeAddress }

internal sealed record BrowserTrust(IPAddress? Address, BrowserTrustReason Reason)
{
    internal bool Trusted => Reason is BrowserTrustReason.ListedNetwork or BrowserTrustReason.LocalNetwork
        or BrowserTrustReason.HomeAddress;
}

internal sealed record HomeConnection(string Source, IPAddress Address);

/// <summary>
/// Whether this browser may open restricted links: a saved network, or, when an administrator has turned it on, the
/// local network or the home address an enabled source reports. Anything that cannot be told is not trusted.
/// </summary>
internal sealed class ProviderBrowserTrust(
    AppDbContext database, ProviderAccountService accounts, ServerGateways gateways)
{
    internal async Task<BrowserTrust> EvaluateAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var client = ProviderBrowserNetwork.ClientOf(context);
        if (client is null) return new(null, BrowserTrustReason.Undetermined);

        var settings = await database.ProviderBrowserNetworks.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (settings is null) return new(client, BrowserTrustReason.NotTrusted);
        if (ProviderBrowserNetwork.TryParseNetworks(settings.Networks, out var listed) &&
            listed.Any(network => network.Contains(client)))
        {
            return new(client, BrowserTrustReason.ListedNetwork);
        }

        if (!settings.TrustHomeConnection) return new(client, BrowserTrustReason.NotTrusted);
        if (ProviderBrowserNetwork.IsLocal(client))
        {
            return new(client, gateways.MayBe(client) ? BrowserTrustReason.SharedGateway : BrowserTrustReason.LocalNetwork);
        }

        // Only an administrator can open a restricted link, so nobody else's page waits on a source.
        return context.User.IsInRole(RoleNames.Admin) &&
               (await HomeConnectionsAsync(cancellationToken)).Any(home => home.Address.Equals(client))
            ? new(client, BrowserTrustReason.HomeAddress)
            : new(client, BrowserTrustReason.NotTrusted);
    }

    /// <summary>The home addresses enabled sources report now, from the same short-lived answer the account views use.</summary>
    internal async Task<IReadOnlyList<HomeConnection>> HomeConnectionsAsync(CancellationToken cancellationToken)
    {
        var providers = await database.ExternalProviders.AsNoTracking().Where(provider => provider.IsEnabled)
            .OrderBy(provider => provider.DisplayName)
            .Select(provider => new { provider.Id, provider.DisplayName })
            .ToArrayAsync(cancellationToken);
        var found = new List<HomeConnection>();
        foreach (var provider in providers)
        {
            var view = await accounts.GetAsync(provider.Id, cancellationToken);
            foreach (var account in view?.List?.Accounts ?? [])
            {
                if (IPAddress.TryParse(account.Facts?.HomeAddress, out var address))
                {
                    found.Add(new(provider.DisplayName, address));
                }
            }
        }

        return [.. found.Distinct()];
    }
}
