#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Wino.Core.Domain.Models.Connectivity;

namespace Wino.Core.Services;

/// <summary>
/// Asks the DNS servers the operating system is configured with, over UDP and over TCP for a truncated answer. A
/// lookup stays on the user's own network path: no outside resolver learns which domains are set up or who writes.
/// The hosts file is not read, as with any direct DNS query.
/// </summary>
internal sealed class SystemDnsResolver
{
    private const int DnsPort = 53;
    private const int HeaderLength = 12;
    private const int MaxPointerJumps = 32;

    private static readonly TimeSpan ServerTimeout = TimeSpan.FromSeconds(2);
    private static readonly long ServerListLifetimeMilliseconds = 30_000;
    private static readonly IdnMapping Idn = new();

    private readonly object _lock = new();
    private IReadOnlyList<IPAddress> _servers = [];
    private long _serversReadAt = long.MinValue;

    /// <summary>False where the platform does not tell its DNS servers.</summary>
    public bool HasServers => Servers().Count > 0;

    /// <summary>
    /// The records of <paramref name="wireType"/> for <paramref name="name"/>, each written the way the callers parse
    /// them ("10 mx.example.org." for MX, "0 1 443 host.example.org." for SRV, the joined text for TXT).
    /// Unanswered when no server gave a usable answer.
    /// </summary>
    public async Task<DnsAnswer> QueryAsync(string name, ushort wireType, CancellationToken cancellationToken)
    {
        if (!TryBuildQuery(name, wireType, out var query, out var id))
            return DnsAnswer.Unanswered;

        foreach (var server in Servers())
        {
            cancellationToken.ThrowIfCancellationRequested();

            var response = await AskAsync(server, query, id, cancellationToken).ConfigureAwait(false);
            if (response is not null && TryReadAnswer(response, wireType, out var answer) && answer.Answered)
                return answer;
        }

        return DnsAnswer.Unanswered;
    }

    private IReadOnlyList<IPAddress> Servers()
    {
        lock (_lock)
        {
            var now = Environment.TickCount64;
            if (_serversReadAt != long.MinValue && now - _serversReadAt < ServerListLifetimeMilliseconds)
                return _servers;

            _servers = ReadServers();
            _serversReadAt = now;
            return _servers;
        }
    }

    /// <summary>The servers of the interfaces that are up, those of an interface with a gateway first.</summary>
    private static IReadOnlyList<IPAddress> ReadServers()
    {
        var routed = new List<IPAddress>();
        var others = new List<IPAddress>();

        try
        {
            foreach (var networkInterface in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (networkInterface.OperationalStatus != OperationalStatus.Up ||
                    networkInterface.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                var properties = networkInterface.GetIPProperties();
                var target = HasGateway(properties) ? routed : others;

                foreach (var address in properties.DnsAddresses)
                {
                    // Windows lists fec0:0:0:ffff::1 to ::3 on an interface without a configured server; nothing answers there.
                    if (address.IsIPv6SiteLocal || IPAddress.Any.Equals(address) || IPAddress.IPv6Any.Equals(address))
                        continue;

                    if (!routed.Contains(address) && !others.Contains(address))
                        target.Add(address);
                }
            }
        }
        catch (Exception exception) when (exception is NetworkInformationException or PlatformNotSupportedException or NotSupportedException)
        {
            return [];
        }

        routed.AddRange(others);
        return routed;
    }

    private static bool HasGateway(IPInterfaceProperties properties)
    {
        try { return properties.GatewayAddresses.Count > 0; }
        catch (PlatformNotSupportedException) { return false; }
    }

    private static async Task<byte[]?> AskAsync(IPAddress server, byte[] query, ushort id, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ServerTimeout);
        var endpoint = new IPEndPoint(server, DnsPort);

        try
        {
            using var udp = new Socket(server.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            await udp.ConnectAsync(endpoint, timeout.Token).ConfigureAwait(false);
            await udp.SendAsync(query, SocketFlags.None, timeout.Token).ConfigureAwait(false);

            var buffer = new byte[4096];
            while (true)
            {
                var read = await udp.ReceiveAsync(buffer, SocketFlags.None, timeout.Token).ConfigureAwait(false);
                if (!IsResponseTo(buffer.AsSpan(0, read), id))
                    continue;

                var isTruncated = (buffer[2] & 0x02) != 0;
                return isTruncated
                    ? await AskOverTcpAsync(endpoint, query, id, timeout.Token).ConfigureAwait(false)
                    : buffer.AsSpan(0, read).ToArray();
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
            return null;
        }
    }

    private static async Task<byte[]?> AskOverTcpAsync(IPEndPoint endpoint, byte[] query, ushort id, CancellationToken cancellationToken)
    {
        using var tcp = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        await tcp.ConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);

        var framed = new byte[query.Length + 2];
        BinaryPrimitives.WriteUInt16BigEndian(framed, (ushort)query.Length);
        query.CopyTo(framed, 2);
        await tcp.SendAsync(framed, SocketFlags.None, cancellationToken).ConfigureAwait(false);

        var lengthPrefix = new byte[2];
        if (!await ReadExactlyAsync(tcp, lengthPrefix, cancellationToken).ConfigureAwait(false))
            return null;

        var response = new byte[BinaryPrimitives.ReadUInt16BigEndian(lengthPrefix)];
        if (!await ReadExactlyAsync(tcp, response, cancellationToken).ConfigureAwait(false))
            return null;

        return IsResponseTo(response, id) ? response : null;
    }

    private static async Task<bool> ReadExactlyAsync(Socket socket, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await socket.ReceiveAsync(buffer.AsMemory(offset), SocketFlags.None, cancellationToken).ConfigureAwait(false);
            if (read == 0)
                return false;

            offset += read;
        }

        return true;
    }

    private static bool IsResponseTo(ReadOnlySpan<byte> message, ushort id)
        => message.Length >= HeaderLength &&
           BinaryPrimitives.ReadUInt16BigEndian(message) == id &&
           (message[2] & 0x80) != 0;

    private static bool TryBuildQuery(string name, ushort wireType, out byte[] query, out ushort id)
    {
        query = [];
        id = 0;

        var trimmed = name.Trim().TrimEnd('.');
        if (trimmed.Length == 0 || wireType == 0)
            return false;

        string ascii;
        try
        {
            ascii = Idn.GetAscii(trimmed);
        }
        catch (ArgumentException)
        {
            return false;
        }

        if (ascii.Length > 253)
            return false;

        var labels = ascii.Split('.');
        var message = new byte[HeaderLength + ascii.Length + 2 + 4];
        id = (ushort)RandomNumberGenerator.GetInt32(ushort.MaxValue + 1);
        BinaryPrimitives.WriteUInt16BigEndian(message, id);
        message[2] = 0x01; // recursion desired
        message[5] = 1;    // one question

        var offset = HeaderLength;
        foreach (var label in labels)
        {
            if (label.Length is 0 or > 63)
                return false;

            message[offset++] = (byte)label.Length;
            offset += Encoding.ASCII.GetBytes(label, message.AsSpan(offset));
        }

        message[offset++] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(offset), wireType);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(offset + 2), 1); // class IN
        query = message;
        return true;
    }

    /// <summary>False for a message that cannot be read. NOERROR and NXDOMAIN are answers; other codes are not.</summary>
    private static bool TryReadAnswer(byte[] message, ushort wireType, out DnsAnswer answer)
    {
        answer = DnsAnswer.Unanswered;
        if (message.Length < HeaderLength)
            return false;

        var responseCode = message[3] & 0x0F;
        if (responseCode is not (0 or 3))
            return true;

        var questionCount = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(4));
        var answerCount = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(6));
        var offset = HeaderLength;

        for (var index = 0; index < questionCount; index++)
        {
            if (!TryReadName(message, ref offset, out _) || offset + 4 > message.Length)
                return false;

            offset += 4;
        }

        var values = new List<string>();
        for (var index = 0; index < answerCount; index++)
        {
            if (!TryReadName(message, ref offset, out _) || offset + 10 > message.Length)
                return false;

            var recordType = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(offset));
            var dataLength = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(offset + 8));
            var dataOffset = offset + 10;
            if (dataOffset + dataLength > message.Length)
                return false;

            // A CNAME chain comes back in the same answer section; only records of the asked type count.
            if (recordType == wireType && FormatRecord(message, wireType, dataOffset, dataLength) is { Length: > 0 } value)
                values.Add(value);

            offset = dataOffset + dataLength;
        }

        answer = new DnsAnswer(true, values);
        return true;
    }

    private static string? FormatRecord(byte[] message, ushort wireType, int offset, int length)
    {
        var data = message.AsSpan(offset, length);

        switch (wireType)
        {
            case 1 when length == 4:
            case 28 when length == 16:
                return new IPAddress(data).ToString();

            case 5:
                return TryReadName(message, ref offset, out var alias) ? alias + "." : null;

            case 15 when length > 2:
            {
                var preference = BinaryPrimitives.ReadUInt16BigEndian(data);
                var nameOffset = offset + 2;
                return TryReadName(message, ref nameOffset, out var exchange)
                    ? string.Create(CultureInfo.InvariantCulture, $"{preference} {exchange}.")
                    : null;
            }

            case 33 when length > 6:
            {
                var priority = BinaryPrimitives.ReadUInt16BigEndian(data);
                var weight = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
                var port = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
                var nameOffset = offset + 6;
                return TryReadName(message, ref nameOffset, out var target)
                    ? string.Create(CultureInfo.InvariantCulture, $"{priority} {weight} {port} {target}.")
                    : null;
            }

            case 16:
            {
                // One record holds one or more strings of at most 255 bytes; together they are the text.
                var text = new StringBuilder();
                var position = 0;
                while (position < data.Length)
                {
                    var chunk = data[position];
                    if (position + 1 + chunk > data.Length)
                        return null;

                    text.Append(Encoding.UTF8.GetString(data.Slice(position + 1, chunk)));
                    position += 1 + chunk;
                }

                return text.ToString();
            }

            default:
                return null;
        }
    }

    /// <summary>
    /// Reads a possibly compressed name at <paramref name="offset"/> and moves the offset past it (past the pointer
    /// when the name ends in one). The root name is the empty string.
    /// </summary>
    private static bool TryReadName(byte[] message, ref int offset, out string name)
    {
        name = string.Empty;
        var text = new StringBuilder();
        var position = offset;
        var jumps = 0;
        var end = -1;

        while (true)
        {
            if (position >= message.Length)
                return false;

            var length = message[position];
            if (length == 0)
            {
                position++;
                break;
            }

            if ((length & 0xC0) == 0xC0)
            {
                if (position + 1 >= message.Length || ++jumps > MaxPointerJumps)
                    return false;

                if (end < 0)
                    end = position + 2;

                position = ((length & 0x3F) << 8) | message[position + 1];
                continue;
            }

            if ((length & 0xC0) != 0 || position + 1 + length > message.Length)
                return false;

            if (text.Length > 0)
                text.Append('.');

            text.Append(Encoding.ASCII.GetString(message, position + 1, length));
            position += 1 + length;
        }

        offset = end >= 0 ? end : position;
        name = text.ToString();
        return true;
    }
}
