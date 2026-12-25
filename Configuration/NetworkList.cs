using System.Net;
using System.Net.Sockets;

namespace Jellyfin.Plugin.Lockdown.Configuration;

/// <summary>
/// A list of networks an admin wrote.
/// </summary>
public sealed class NetworkList
{
    private readonly IPNetwork[] _networks;

    /// <summary>
    /// Initializes a new instance of the <see cref="NetworkList"/> class. Entries that cannot be read
    /// are left out, so a mistake lets fewer addresses through, not more.
    /// </summary>
    /// <param name="entries">Networks such as 192.168.1.0/24, or single addresses.</param>
    public NetworkList(IEnumerable<string>? entries)
    {
        _networks = (entries ?? [])
            .Select(entry => TryParse(entry, out var network) ? network : (IPNetwork?)null)
            .OfType<IPNetwork>()
            .ToArray();
    }

    /// <summary>Gets a value indicating whether the list has no networks.</summary>
    public bool IsEmpty => _networks.Length == 0;

    /// <summary>
    /// Reads a network. Unlike .NET's own parser this accepts a single address, and one with bits set
    /// outside the network, such as 192.168.1.20/24.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="network">The network.</param>
    /// <returns><c>true</c> if it is one.</returns>
    public static bool TryParse(string? text, out IPNetwork network)
    {
        network = default;
        var parts = (text ?? string.Empty).Trim().Split('/');

        // IPAddress also reads "1" and "10.1" as addresses, which nobody writing a list means.
        if (parts.Length > 2
            || !IPAddress.TryParse(parts[0], out var address)
            || (address.AddressFamily == AddressFamily.InterNetwork && parts[0].Count(character => character == '.') != 3))
        {
            return false;
        }

        var bytes = address.GetAddressBytes();
        var length = bytes.Length * 8;
        if (parts.Length == 2
            && (!int.TryParse(parts[1], System.Globalization.NumberStyles.None, null, out length) || length > bytes.Length * 8))
        {
            return false;
        }

        for (var bit = length; bit < bytes.Length * 8; bit++)
        {
            bytes[bit / 8] &= (byte)~(0x80 >> (bit % 8));
        }

        network = new IPNetwork(new IPAddress(bytes), length);
        return true;
    }

    /// <summary>
    /// Checks whether an address is on the list.
    /// </summary>
    /// <param name="address">The address, or <c>null</c> if it cannot be trusted.</param>
    /// <returns><c>true</c> if one of the networks holds it.</returns>
    public bool Contains(IPAddress? address) => address is not null && _networks.Any(network => network.Contains(address));
}
