using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace FintechBlockchain;

public static class LocalPeerAddress
{
    public static string Get()
    {
        foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
            .OrderByDescending(adapter => adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211))
        {
            IPInterfaceProperties properties = adapter.GetIPProperties();
            if (!properties.GatewayAddresses.Any(gateway => gateway.Address.AddressFamily == AddressFamily.InterNetwork)) continue;
            IPAddress? address = properties.UnicastAddresses.Select(item => item.Address)
                .FirstOrDefault(address => address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address));
            if (address is not null) return address.ToString();
        }
        return IPAddress.Loopback.ToString();
    }
}
