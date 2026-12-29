using System.Net;
using System.Net.Sockets;

namespace RemoteHub.Core.Network;

/// <summary>Wake-on-LAN: „Magic Packet“ per UDP-Broadcast (6 × 0xFF, danach 16 × die MAC-Adresse).</summary>
public static class WakeOnLan
{
    private static readonly int[] Ports = [9, 7];

    public static async Task SendAsync(string macAddress, IPAddress? broadcast, CancellationToken ct)
    {
        var packet = BuildMagicPacket(ParseMac(macAddress));
        using var udp = new UdpClient { EnableBroadcast = true };
        foreach (var port in Ports)
        {
            await udp.SendAsync(packet, new IPEndPoint(broadcast ?? IPAddress.Broadcast, port), ct);
        }
    }

    public static byte[] ParseMac(string text)
    {
        var hex = text.Replace(":", "").Replace("-", "");
        if (hex.Length != 12 || !hex.All(char.IsAsciiHexDigit))
        {
            throw new FormatException($"Ungültige MAC-Adresse: {text}");
        }
        return Convert.FromHexString(hex);
    }

    public static byte[] BuildMagicPacket(byte[] mac)
    {
        var packet = new byte[6 + 16 * mac.Length];
        packet.AsSpan(0, 6).Fill(0xFF);
        for (var i = 0; i < 16; i++)
        {
            mac.CopyTo(packet, 6 + i * mac.Length);
        }
        return packet;
    }
}
