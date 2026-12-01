using UsbPcGpuBridge.Protocol;
using UsbPcGpuBridge.Transport;

namespace UsbPcGpuBridge.Protocol.Tests;

public class LoopbackTests
{
    [Fact]
    public async Task Loopback_DeliversInOrderThroughWireCodec()
    {
        var (a, b) = LoopbackTransport.CreatePair();
        var inbox = new MessageInbox(b);
        for (int i = 0; i < 100; i++) a.SendJson(MessageType.Ping, new Ping { Seq = i });
        for (int i = 0; i < 100; i++)
        {
            var f = await inbox.ExpectAsync(MessageType.Ping, TimeSpan.FromSeconds(2));
            Assert.Equal(i, ProtocolJson.Parse<Ping>(f).Seq);
        }
    }

    [Fact]
    public async Task Inbox_ThrowsWhenPeerDisconnects()
    {
        var (a, b) = LoopbackTransport.CreatePair();
        var inbox = new MessageInbox(b);
        a.SendJson(MessageType.Disconnect, new Disconnect { Reason = "usb-removed", Reconnect = true });
        var ex = await Assert.ThrowsAsync<PeerDisconnectedException>(() => inbox.ExpectAsync(MessageType.Auth, TimeSpan.FromSeconds(2)));
        Assert.True(ex.Info.Reconnect);
    }

    [Fact]
    public async Task Inbox_TimesOut()
    {
        var (_, b) = LoopbackTransport.CreatePair();
        var inbox = new MessageInbox(b);
        await Assert.ThrowsAsync<TimeoutException>(() => inbox.ExpectAsync(MessageType.Auth, TimeSpan.FromMilliseconds(100)));
    }
}
