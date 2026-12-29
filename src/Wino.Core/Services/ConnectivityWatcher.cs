#nullable enable
using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Wino.Core.Services;

/// <summary>
/// Notices that the computer woke up, or that it reaches the network from another address than before, on every
/// platform and without a system service. Connections opened earlier are then dead, often without an error.
/// </summary>
internal sealed class ConnectivityWatcher(TimeProvider timeProvider)
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SleepThreshold = TimeSpan.FromSeconds(30);

    // Documentation addresses (RFC 5737, RFC 3849). Connecting a UDP socket only asks for the route; nothing is sent.
    private static readonly IPEndPoint RouteProbeV4 = new(IPAddress.Parse("192.0.2.1"), 9);
    private static readonly IPEndPoint RouteProbeV6 = new(IPAddress.Parse("2001:db8::1"), 9);

    /// <summary>Calls <paramref name="changed"/> after a wake or a network change, once a network is there again.</summary>
    public async Task RunAsync(Action<string> changed, CancellationToken cancellationToken)
    {
        var address = GetRouteAddress();
        var checkedAt = timeProvider.GetUtcNow();
        var hasWoken = false;

        using var timer = new PeriodicTimer(CheckInterval, timeProvider);
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            // The timer stands still while the computer sleeps, the wall clock does not.
            var now = timeProvider.GetUtcNow();
            hasWoken |= now - checkedAt > CheckInterval + SleepThreshold;
            checkedAt = now;

            var previous = address;
            address = GetRouteAddress();

            if (address != null && (hasWoken || !address.Equals(previous)))
            {
                var reason = hasWoken ? "the computer woke up" : previous == null ? "the network is back" : "the network changed";
                hasWoken = false;
                changed(reason);
            }
        }
    }

    /// <summary>The local address the system would use to leave this network, or null without a network.</summary>
    private static IPAddress? GetRouteAddress() => GetRouteAddress(RouteProbeV4) ?? GetRouteAddress(RouteProbeV6);

    private static IPAddress? GetRouteAddress(IPEndPoint target)
    {
        try
        {
            using var socket = new Socket(target.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(target);
            return (socket.LocalEndPoint as IPEndPoint)?.Address;
        }
        catch (SocketException)
        {
            return null;
        }
    }
}
