using LiteEntitySystem.Transport;

namespace NetworkSmoke;

// Test-only, after LES serialization and before the actual WebRTC send.
internal sealed class ImpairedPeer(WebRtcNetPeer wire) : AbstractNetPeer
{
    private readonly PriorityQueue<(int Sequence, byte[] Data), (long Due, int Sequence)> _pending = new();
    private int _sequence, _highest;
    private long _blackoutEnd;
    public int Dropped, Reordered, BlackoutDrops;

    public void BeginBlackout()
    {
        Dropped += _pending.Count;
        _pending.Clear();
        _blackoutEnd = Environment.TickCount64 + 350;
    }
    public override int GetMaxUnreliablePacketSize() => wire.GetMaxUnreliablePacketSize();
    public override void TriggerSend() => wire.TriggerSend();
    public override void SendReliableOrdered(ReadOnlySpan<byte> data) => wire.SendReliableOrdered(data);
    public override void SendUnreliable(ReadOnlySpan<byte> data)
    {
        int sequence = ++_sequence;
        long now = Environment.TickCount64;
        if (now < _blackoutEnd) { BlackoutDrops++; return; }
        if (sequence % 5 == 0 || _pending.Count >= 64) { Dropped++; return; }
        _pending.Enqueue((sequence, data.ToArray()), (now + (sequence % 3 == 0 ? 120 : 20), sequence));
    }

    public void Pump()
    {
        long now = Environment.TickCount64;
        while (_pending.TryPeek(out var packet, out var time) && time.Due <= now)
        {
            _pending.Dequeue();
            if (packet.Sequence < _highest) Reordered++;
            _highest = Math.Max(_highest, packet.Sequence);
            wire.SendUnreliable(packet.Data);
        }
    }
}
