using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace LanBuddy.Services;

internal static class LocalPresence
{
    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint SendARP(uint destination, uint source, [Out] byte[] address, ref uint length);

    // Windows MIB_IPNET_ROW2, IPv4 fields of SOCKADDR_INET.
    [StructLayout(LayoutKind.Explicit, Size = 88)]
    private struct Neighbor
    {
        [FieldOffset(0)] public ushort Family;
        [FieldOffset(4)] public uint Address;
        [FieldOffset(28)] public uint Index;
        [FieldOffset(40)] public ulong Mac;
        [FieldOffset(72)] public uint Length;
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint ResolveIpNetEntry2(ref Neighbor row, IntPtr source);

    internal static bool MatchesFreshReply(uint result, uint length, ulong mac, PhysicalAddress expected) =>
        result == 0 && length == 6 && BitConverter.GetBytes(mac).AsSpan(0, 6).SequenceEqual(expected.GetAddressBytes());

    // ResolveIpNetEntry2 flushes the old entry and sends a new request. A cached
    // SendARP result alone is never sufficient when ICMP did not answer.
    private readonly record struct Result(long At, uint Status, uint Length, ulong Mac);
    private static readonly Dictionary<(uint Index, uint Address), Task<Result>> Pending = new();

    private static async Task<bool> ResolveAsync(uint index, uint destination, PhysicalAddress expected,
        CancellationToken token)
    {
        var key = (index, destination);
        Task<Result> probe;
        lock (Pending)
        {
            foreach (var old in Pending.Where(p => p.Value.IsCompleted &&
                         (!p.Value.IsCompletedSuccessfully || Environment.TickCount64 - p.Value.Result.At > 1200))
                     .Select(p => p.Key).ToArray())
                Pending.Remove(old);
            if (!Pending.TryGetValue(key, out probe!))
            {
                probe = Pending[key] = Task.Run(() =>
                {
                    var row = new Neighbor { Family = 2, Address = destination, Index = index };
                    var result = ResolveIpNetEntry2(ref row, IntPtr.Zero);
                    return new Result(Environment.TickCount64, result, row.Length, row.Mac);
                });
            }
        }
        try
        {
            var reply = await probe.WaitAsync(TimeSpan.FromMilliseconds(350), token).ConfigureAwait(false);
            lock (Pending)
                if (Pending.TryGetValue(key, out var current) && current == probe) Pending.Remove(key);
            return MatchesFreshReply(reply.Status, reply.Length, reply.Mac, expected);
        }
        catch (TimeoutException) { return false; }
    }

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
                .SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(a => (Nic: n, Ip: a)))
                .FirstOrDefault(a => a.Ip.Address.AddressFamily == target.AddressFamily &&
                    ((BitConverter.ToUInt32(a.Ip.Address.GetAddressBytes()) ^ destination) &
                        BitConverter.ToUInt32(a.Ip.IPv4Mask.GetAddressBytes())) == 0);
            if (local.Ip == null || target.Equals(local.Ip.Address)) return false;
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(target, TimeSpan.FromMilliseconds(450),
                cancellationToken: token).ConfigureAwait(false);
            if (reply.Status != IPStatus.Success || !target.Equals(reply.Address))
                return await ResolveAsync((uint)local.Nic.GetIPProperties().GetIPv4Properties().Index,
                    destination, expected, token).ConfigureAwait(false);
            var address = new byte[8];
            uint length = (uint)address.Length;
            return SendARP(destination, BitConverter.ToUInt32(local.Ip.Address.GetAddressBytes()), address, ref length) == 0
                && length == 6 && address.AsSpan(0, 6).SequenceEqual(expected.GetAddressBytes());
        }
        catch (Exception ex) when (ex is PingException or NetworkInformationException or System.Net.Sockets.SocketException)
        {
            System.Diagnostics.Trace.TraceWarning("Local presence check failed: {0}", ex.GetType().Name);
            return false;
        }
    }
}
