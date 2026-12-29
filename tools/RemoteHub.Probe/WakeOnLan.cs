using System.Net;
using System.Net.Sockets;

namespace RemoteHub.Probe;

public static class WakeOnLan
{
    private static readonly int[] Ports = [9, 7];

    public static async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        if (args.Length is < 1 or > 2)
        {
            throw new UsageException("Aufruf: wol <mac> [broadcast-adresse]");
        }

        var mac = ParseMac(args[0]);
        var target = args.Length == 2 ? IPAddress.Parse(args[1]) : IPAddress.Broadcast;
        var packet = BuildMagicPacket(mac);

        using var udp = new UdpClient { EnableBroadcast = true };
        foreach (var port in Ports)
        {
            await udp.SendAsync(packet, new IPEndPoint(target, port), ct);
        }

        Console.WriteLine($"Magic Packet für {Convert.ToHexString(mac)} an {target} gesendet (Ports {string.Join(", ", Ports)}).");
        return 0;
    }

    private static byte[] ParseMac(string text)
    {
        var hex = text.Replace(":", "").Replace("-", "");
        if (hex.Length != 12)
        {
            throw new UsageException($"Ungültige MAC-Adresse: {text}");
        }

        return Convert.FromHexString(hex);
    }

    /// <summary>6 × 0xFF, danach 16 × die MAC-Adresse.</summary>
    private static byte[] BuildMagicPacket(byte[] mac)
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
