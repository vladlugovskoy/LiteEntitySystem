using System.Diagnostics;

namespace LiteEntitySystem.Transport;

/// <summary>One WebRTC association. Poll, send and dispose on the LES update loop.</summary>
public sealed partial class WebRtcNetPeer : AbstractNetPeer, IDisposable
{
    public const int MaxUnreliable = 1200;
    public const int MaxReliable = 256 * 1024;
    internal const int QueueBytes = 1024 * 1024;
    internal const int QueuePackets = 256;
    // Unreliable world states are rebuilt from the last ack. Keeping seconds of them
    // makes a stalled browser play old movement after it resumes. Reliable data still uses QueueBytes.
    internal const int UnreliableQueueBytes = MaxUnreliable * 4;
    private long _lastReceive = Stopwatch.GetTimestamp();
    private volatile string? _error;
    private bool _disposed;
    public string? Error => _error;
    public bool IsOpen => !_disposed && _error == null && ChannelsOpen();
    public override int GetMaxUnreliablePacketSize() => MaxUnreliable;
    public override void TriggerSend() { }
    public override void SendReliableOrdered(ReadOnlySpan<byte> data) => Send(data, true);
    public override void SendUnreliable(ReadOnlySpan<byte> data) => Send(data, false);

    private void Send(ReadOnlySpan<byte> data, bool reliable)
    {
        if (_disposed || _error != null) return;
        if (data.IsEmpty || data.Length > (reliable ? MaxReliable : MaxUnreliable))
        {
            _error = "LES packet exceeds data channel limit";
            return;
        }
        SendPacket(data, reliable);
    }

    /// <summary>Delivers pending binary packets on the calling thread. False means remove the player and dispose.</summary>
    public bool Poll(Action<ReadOnlyMemory<byte>> receive)
    {
        if (_disposed || _error != null) return false;
        if (ChannelError() is string channelError) _error = channelError;
        for (int i = 0; i < QueuePackets && !_disposed && _error == null; i++)
        {
            var packet = NextPacket();
            if (packet == null) break;
            _lastReceive = Stopwatch.GetTimestamp();
            receive(packet);
        }
        if (Stopwatch.GetElapsedTime(_lastReceive) > TimeSpan.FromSeconds(15))
            _error = "WebRTC session timed out";
        return !_disposed && _error == null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseChannels();
    }
}
