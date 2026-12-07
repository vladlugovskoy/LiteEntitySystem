using LiteEntitySystem.Transport;

namespace MiniShooter;

// Only outgoing unreliable game messages are impaired. Reliable state and signaling bypass the queue.
internal sealed class SimulatedPeer(AbstractNetPeer wire, int delay, int loss) : AbstractNetPeer
{
    private readonly Queue<(long Due, byte[] Packet)> _queue = new();
    public void Pump()
    {
        while (_queue.TryPeek(out var next) && next.Due <= Environment.TickCount64)
            wire.SendUnreliable(_queue.Dequeue().Packet);
    }
    public override void SendUnreliable(ReadOnlySpan<byte> data)
    {
        if (Random.Shared.Next(100) < loss) return;
        if (delay == 0) wire.SendUnreliable(data);
        else if (_queue.Count < 1024) _queue.Enqueue((Environment.TickCount64+delay,data.ToArray()));
    }
    public override void TriggerSend() => wire.TriggerSend();
    public override void SendReliableOrdered(ReadOnlySpan<byte> data) => wire.SendReliableOrdered(data);
    public override int GetMaxUnreliablePacketSize() => wire.GetMaxUnreliablePacketSize();
}
