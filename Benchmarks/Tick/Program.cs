using System.Diagnostics;
using LiteEntitySystem;
using LiteEntitySystem.Transport;

var map = new EntityTypesMap<Kind>().Register(Kind.Counter, p => new Counter(p));
var wire = new DirectConnection();
var server = new ServerEntityManager(map,0x42,120,ServerSendRate.EqualToFPS);
var client = new ClientEntityManager(map,wire.ClientPeer,0x42);
var player = server.AddPlayer(wire.ServerPeer);
wire.ServerPeer.PacketReceived += packet => server.Deserialize(player,packet.Span);
wire.ClientPeer.PacketReceived += packet => client.Deserialize(packet.Span);
var counters = Enumerable.Range(0,64).Select(_ => server.AddEntity<Counter>()).ToArray();
double[] samples = new double[360];
long bytes = 0;
for (int i = -120; i < samples.Length; i++)
{
    int tick = server.Tick;
    foreach (var counter in counters) counter.Value.Value++;
    while (true)
    {
        long alloc = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        server.Update();
        if (server.Tick == tick) { Thread.SpinWait(40); continue; }
        wire.Pump();
        client.Update();
        if (i >= 0)
        {
            samples[i] = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            bytes += GC.GetAllocatedBytesForCurrentThread()-alloc;
        }
        break;
    }
}
if (client.GetEntities<Counter>().Count != 64) throw new Exception("Replication failed");
Array.Sort(samples);
Console.WriteLine($"ticks={samples.Length} p50={samples[180]:F2} us p95={samples[342]:F2} us bytes/tick={(double)bytes/samples.Length:F1}");
enum Kind : byte { Counter }
sealed class Counter(EntityParams p) : EntityLogic(p) { public SyncVar<int> Value; }
