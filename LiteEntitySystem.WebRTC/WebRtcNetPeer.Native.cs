using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using DataChannelDotnet.Bindings;
using static DataChannelDotnet.Bindings.Rtc;

namespace LiteEntitySystem.Transport;

public sealed partial class WebRtcNetPeer
{
    private int _pc = -1, _reliable = -1, _unreliable = -1;
    private GCHandle _self;
    private volatile bool _gathered;
    private readonly Queue<byte[]> _inbox = new();
    private int _bytes;
    private WebRtcNetPeer() { }

    /// <summary>Accept a non-trickle SDP offer. Return the answer to the caller, then poll until IsOpen.</summary>
    public static async Task<(WebRtcNetPeer Peer, string Answer)> AcceptAsync(string offer,
        string? bindAddress = null, string[]? iceServers = null, ushort portBegin = 0, ushort portEnd = 0,
        CancellationToken cancellationToken = default)
    {
        if (offer.Length is 0 or > 65536 || offer.Contains('\0')) throw new ArgumentException("Invalid SDP offer.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var peer = new WebRtcNetPeer();
        try
        {
            peer.Initialize(offer, bindAddress, iceServers ?? [], portBegin, portEnd);
            while (!peer._gathered)
                await Task.Delay(10, deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            return (peer, peer.ReadAnswer());
        }
        catch { peer.Dispose(); throw; }
    }

    private unsafe void Initialize(string offer, string? address, string[] ice, ushort begin, ushort end)
    {
        var urls = new nint[ice.Length];
        nint bind = Marshal.StringToCoTaskMemUTF8(address);
        try
        {
            for (int i = 0; i < ice.Length; i++) urls[i] = Marshal.StringToCoTaskMemUTF8(ice[i]);
            fixed (nint* list = urls)
            {
                rtcConfiguration config = new() { disableAutoNegotiation = 1, maxMessageSize = MaxReliable,
                    bindAddress = (sbyte*)bind, portRangeBegin = begin, portRangeEnd = end,
                    iceServers = (sbyte**)list, iceServersCount = urls.Length };
                _pc = Check(rtcCreatePeerConnection(&config));
            }
        }
        finally
        {
            foreach (var url in urls) Marshal.FreeCoTaskMem(url);
            Marshal.FreeCoTaskMem(bind);
        }
        _self = GCHandle.Alloc(this);
        rtcSetUserPointer(_pc, (void*)GCHandle.ToIntPtr(_self));
        Check(rtcSetGatheringStateChangeCallback(_pc, &OnGathering));
        _reliable = CreateChannel(0);
        _unreliable = CreateChannel(1);
        fixed (byte* sdp = Encoding.UTF8.GetBytes(offer + "\0"), type = "offer\0"u8, answer = "answer\0"u8)
        {
            Check(rtcSetRemoteDescription(_pc, (sbyte*)sdp, (sbyte*)type));
            Check(rtcSetLocalDescription(_pc, (sbyte*)answer));
        }
    }

    private unsafe int CreateChannel(ushort stream)
    {
        byte lossy = (byte)stream;
        rtcDataChannelInit options = new() { negotiated = 1, manualStream = 1, stream = stream,
            reliability = new() { unordered = lossy, unreliable = lossy, maxRetransmits = 0 } };
        fixed (byte* label = stream == 0 ? "les-reliable\0"u8 : "les-unreliable\0"u8)
        {
            int channel = Check(rtcCreateDataChannelEx(_pc, (sbyte*)label, &options));
            rtcSetUserPointer(channel, (void*)GCHandle.ToIntPtr(_self));
            try { Check(rtcSetMessageCallback(channel, &OnMessage)); }
            catch { rtcDeleteDataChannel(channel); throw; }
            return channel;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void OnGathering(int id, rtcGatheringState state, void* context)
    {
        if (state == rtcGatheringState.RTC_GATHERING_COMPLETE)
            ((WebRtcNetPeer)GCHandle.FromIntPtr((nint)context).Target!)._gathered = true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void OnMessage(int id, sbyte* data, int length, void* context)
    {
        var peer = (WebRtcNetPeer)GCHandle.FromIntPtr((nint)context).Target!;
        bool reliable = id == peer._reliable;
        lock (peer._inbox)
        {
            if (peer._error != null) return;
            if (length <= 0 || length > (reliable ? MaxReliable : MaxUnreliable))
                peer._error = "Invalid data channel message";
            else if (peer._inbox.Count >= QueuePackets || peer._bytes + length > QueueBytes)
            {
                if (reliable) peer._error = "Reliable receive queue full";
            }
            else
            {
                peer._inbox.Enqueue(new ReadOnlySpan<byte>(data, length).ToArray());
                peer._bytes += length;
            }
        }
    }

    private unsafe string ReadAnswer()
    {
        var bytes = new byte[Check(rtcGetLocalDescription(_pc, null, 0))];
        fixed (byte* p = bytes)
        {
            int size = Check(rtcGetLocalDescription(_pc, (sbyte*)p, bytes.Length));
            return Encoding.UTF8.GetString(bytes, 0, size - 1);
        }
    }

    private static int Check(int result) => result < 0
        ? throw new IOException($"libdatachannel returned {result}") : result;
    private bool ChannelsOpen() => rtcIsOpen(_reliable) != 0 && rtcIsOpen(_unreliable) != 0;
    private string? ChannelError() => rtcIsClosed(_reliable) != 0 || rtcIsClosed(_unreliable) != 0
        ? "Data channel closed" : null;
    private byte[]? NextPacket()
    {
        lock (_inbox)
        {
            if (!_inbox.TryDequeue(out var packet)) return null;
            _bytes -= packet.Length;
            return packet;
        }
    }

    private unsafe void SendPacket(ReadOnlySpan<byte> data, bool reliable)
    {
        int id = reliable ? _reliable : _unreliable;
        int queued = rtcGetBufferedAmount(id);
        if (queued < 0 || data.Length > rtcMaxMessageSize(id)) { _error = "Channel unavailable or message too large"; return; }
        long limit = reliable ? QueueBytes : UnreliableQueueBytes;
        if (queued + (long)data.Length > limit)
        {
            if (reliable) _error = "Reliable send queue full";
            return;
        }
        fixed (byte* p = data)
            if (rtcSendMessage(id, (sbyte*)p, data.Length) < 0) _error = "Data channel send failed";
    }

    private void CloseChannels()
    {
        if (_reliable >= 0) rtcDeleteDataChannel(_reliable);
        if (_unreliable >= 0) rtcDeleteDataChannel(_unreliable);
        if (_pc >= 0) rtcDeletePeerConnection(_pc);
        if (_self.IsAllocated) _self.Free();
    }
}
