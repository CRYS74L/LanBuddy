using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace LanPod.Services;

internal static class LocalPresence
{
    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint SendARP(uint destination, uint source, [Out] byte[] address, ref uint length);

    // An ARP cache hit alone cannot establish liveness. Require an echo from
    // the last known local address and check its identity before accepting it.
    internal static async Task<bool> ConfirmAsync(string ip, string mac, CancellationToken token)
    {
        if (!IPAddress.TryParse(ip, out var target) ||
            target.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
            !PhysicalAddress.TryParse(mac, out var expected)) return false;
        var bytes = target.GetAddressBytes();
        if (bytes is not ([10, ..] or [172, >= 16 and <= 31, ..] or [192, 168, ..])) return false;
        try
        {
            var destination = BitConverter.ToUInt32(bytes);
            var local = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                    n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .FirstOrDefault(a => a.Address.AddressFamily == target.AddressFamily &&
                    ((BitConverter.ToUInt32(a.Address.GetAddressBytes()) ^ destination) &
                        BitConverter.ToUInt32(a.IPv4Mask.GetAddressBytes())) == 0);
            if (local == null || target.Equals(local.Address)) return false;
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(target, TimeSpan.FromMilliseconds(450),
                cancellationToken: token).ConfigureAwait(false);
            if (reply.Status != IPStatus.Success || !target.Equals(reply.Address)) return false;
            var address = new byte[8];
            uint length = (uint)address.Length;
            return SendARP(destination, BitConverter.ToUInt32(local.Address.GetAddressBytes()), address, ref length) == 0
                && length == 6 && address.AsSpan(0, 6).SequenceEqual(expected.GetAddressBytes());
        }
        catch (Exception ex) when (ex is PingException or NetworkInformationException or System.Net.Sockets.SocketException)
        {
            System.Diagnostics.Trace.TraceWarning("Local presence check failed: {0}", ex.GetType().Name);
            return false;
        }
    }
}
