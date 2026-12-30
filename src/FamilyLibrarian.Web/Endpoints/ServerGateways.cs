using System.Net;
using System.Net.NetworkInformation;

namespace FamilyLibrarian.Web.Endpoints;

/// <summary>
/// The gateways this server reaches other networks through. Docker's port publishing and address translation can
/// deliver everyone's connections from such an address, outside visitors included, so one never identifies a browser.
/// </summary>
internal class ServerGateways
{
    /// <summary>True also when the gateways cannot be read: an address is only local when that can be told.</summary>
    internal virtual bool MayBe(IPAddress address)
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .SelectMany(network => network.GetIPProperties().GatewayAddresses)
                .Any(gateway => gateway.Address.Equals(address));
        }
        catch (Exception exception) when (exception is NetworkInformationException or PlatformNotSupportedException)
        {
            return true;
        }
    }
}
