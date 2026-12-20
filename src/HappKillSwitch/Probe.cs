using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace HappKillSwitch;

public enum ProbeOutcome
{
    /// <summary>WFP refused the connection at once (WSAEACCES 10013): the kill switch holds.</summary>
    Blocked,

    /// <summary>The connection was made.</summary>
    Connected,

    /// <summary>No answer in time: the network may be down, this proves nothing.</summary>
    TimedOut,

    /// <summary>Any other error (unreachable, refused): proves nothing either.</summary>
    Failed,
}

public static class Probe
{
    public static ProbeOutcome Classify(SocketError error) => error switch
    {
        SocketError.AccessDenied => ProbeOutcome.Blocked,
        SocketError.Success => ProbeOutcome.Connected,
        SocketError.TimedOut => ProbeOutcome.TimedOut,
        _ => ProbeOutcome.Failed,
    };

    /// <summary>
    /// TCP connect to <paramref name="remote"/>, bound to <paramref name="local"/> when given:
    /// a socket bound to the physical adapter's address goes out past the tunnel.
    /// </summary>
    public static async Task<ProbeOutcome> ConnectAsync(IPAddress? local, IPEndPoint remote, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(remote);
        using var socket = new Socket(remote.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            if (local is not null)
            {
                socket.Bind(new IPEndPoint(local, 0));
            }

            await socket.ConnectAsync(remote, cts.Token).ConfigureAwait(false);
            return ProbeOutcome.Connected;
        }
        catch (OperationCanceledException)
        {
            return ProbeOutcome.TimedOut;
        }
        catch (SocketException e)
        {
            return Classify(e.SocketErrorCode);
        }
    }

    /// <summary>True when <paramref name="server"/> answers a DNS query over UDP 53.</summary>
    public static async Task<bool> DnsAnswersAsync(IPAddress server, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(server);
        ushort id = (ushort)Random.Shared.Next(1, ushort.MaxValue);
        using var udp = new UdpClient(server.AddressFamily);
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            await udp.SendAsync(DnsQuery.Build(id, "www.gstatic.com"), new IPEndPoint(server, 53), cts.Token).ConfigureAwait(false);
            while (true)
            {
                var r = await udp.ReceiveAsync(cts.Token).ConfigureAwait(false);
                if (DnsQuery.IsAnswerTo(id, r.Buffer))
                {
                    return true;
                }
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException)
        {
            // Timeout, refused or blocked by WFP: the server did not answer.
            return false;
        }
    }
}

/// <summary>Minimal DNS query for one A record (RFC 1035): enough to see whether a server answers.</summary>
public static class DnsQuery
{
    public static byte[] Build(ushort id, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var q = new List<byte>(32);
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(header, id);
        header[2] = 0x01;   // recursion desired
        header[5] = 1;      // one question
        q.AddRange(header.ToArray());
        foreach (var label in name.Split('.'))
        {
            q.Add((byte)label.Length);
            q.AddRange(Encoding.ASCII.GetBytes(label));
        }

        q.AddRange([0, 0, 1, 0, 1]);   // end of name, type A, class IN
        return [.. q];
    }

    public static bool IsAnswerTo(ushort id, ReadOnlySpan<byte> answer) =>
        answer.Length >= 12 && BinaryPrimitives.ReadUInt16BigEndian(answer) == id && (answer[2] & 0x80) != 0;
}
