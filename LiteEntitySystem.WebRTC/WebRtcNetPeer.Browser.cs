using System.Runtime.InteropServices.JavaScript;

namespace LiteEntitySystem.Transport;

public sealed partial class WebRtcNetPeer
{
    private const string Module = "LiteEntitySystem.WebRTC";
    private readonly JSObject _session;
    private WebRtcNetPeer(JSObject session) => _session = session;

    /// <summary>POST an SDP offer to the specified URL and await both data channels.</summary>
    public static async Task<WebRtcNetPeer> ConnectAsync(string offerUrl, string moduleUrl = "../les-webrtc.js",
        string iceServersJson = "[]")
    {
        await JSHost.ImportAsync(Module, moduleUrl);
        var session = await Connect(offerUrl, iceServersJson, MaxReliable, MaxUnreliable, QueueBytes, QueuePackets);
        return new WebRtcNetPeer(session);
    }

    private bool ChannelsOpen() => Open(_session);
    private string? ChannelError() => GetError(_session);
    private byte[]? NextPacket() => Receive(_session);
    private void SendPacket(ReadOnlySpan<byte> data, bool reliable) => SendBytes(_session, data.ToArray(), reliable);
    private void CloseChannels()
    {
        Close(_session);
        _session.Dispose();
    }

    [JSImport("connect", Module)]
    private static partial Task<JSObject> Connect(string url, string ice, int reliable, int unreliable, int bytes, int count);
    [JSImport("isOpen", Module)] private static partial bool Open(JSObject session);
    [JSImport("error", Module)] private static partial string? GetError(JSObject session);
    [JSImport("receive", Module)] private static partial byte[]? Receive(JSObject session);
    [JSImport("send", Module)] private static partial void SendBytes(JSObject session, byte[] data, bool reliable);
    [JSImport("close", Module)] private static partial void Close(JSObject session);
}
