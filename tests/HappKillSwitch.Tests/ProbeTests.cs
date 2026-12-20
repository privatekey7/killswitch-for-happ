using System.Net.Sockets;

namespace HappKillSwitch.Tests;

public class ProbeTests
{
    [Theory]
    [InlineData(SocketError.AccessDenied, ProbeOutcome.Blocked)]   // WFP refused the connect: WSAEACCES 10013
    [InlineData(SocketError.Success, ProbeOutcome.Connected)]
    [InlineData(SocketError.TimedOut, ProbeOutcome.TimedOut)]
    [InlineData(SocketError.NetworkUnreachable, ProbeOutcome.Failed)]
    [InlineData(SocketError.ConnectionRefused, ProbeOutcome.Failed)]
    public void Socket_errors_map_to_outcomes(SocketError error, ProbeOutcome expected)
    {
        Assert.Equal(expected, Probe.Classify(error));
    }

    [Fact]
    public void Dns_query_is_a_valid_standard_query_for_one_a_record()
    {
        var query = DnsQuery.Build(0x1234, "www.gstatic.com");

        Assert.Equal(new byte[] { 0x12, 0x34, 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 }, query[..12]);
        Assert.Equal("\u0003www\u0007gstatic\u0003com\0"u8.ToArray(), query[12..^4]);
        Assert.Equal(new byte[] { 0, 1, 0, 1 }, query[^4..]);
    }

    [Fact]
    public void Dns_answer_must_echo_the_query_id_and_be_a_response()
    {
        byte[] answer = [0x12, 0x34, 0x81, 0x80, 0, 1, 0, 1, 0, 0, 0, 0];

        Assert.True(DnsQuery.IsAnswerTo(0x1234, answer));
        Assert.False(DnsQuery.IsAnswerTo(0x4321, answer));
        Assert.False(DnsQuery.IsAnswerTo(0x1234, [0x12, 0x34, 0x01, 0x00]));
    }
}
