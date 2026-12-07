using LiteEntitySystem;
using LiteEntitySystem.Transport;
using MiniShooter;
using System.Diagnostics;

internal static class GameCheck
{
    internal static void Run()
    {
        var server = new ServerEntityManager(Arena.Types(),Arena.Header,Arena.Rate,ServerSendRate.EqualToFPS);
        var links = new List<(DirectConnection Wire,ClientEntityManager Client,Player Pawn)>();
        for (int i = 0; i < 2; i++)
        {
            var wire = new DirectConnection();
            var client = new ClientEntityManager(Arena.Types(),wire.ClientPeer,Arena.Header);
            if (client.Deserialize([]) == DeserializeResult.Done ||
                client.Deserialize([Arena.Header]) != DeserializeResult.Error)
                throw new InvalidDataException("Incomplete client header accepted");
            var user = server.AddPlayer(wire.ServerPeer);
            var pawn = server.AddEntity<Player>();
            server.AddController<Controller>(user,pawn);
            pawn.Spawn();
            wire.ClientPeer.PacketReceived += p => client.Deserialize(p.Span);
            wire.ServerPeer.PacketReceived += p => server.Deserialize(user,p.Span);
            if (server.Deserialize(user, ReadOnlySpan<byte>.Empty) == DeserializeResult.Done)
                throw new InvalidDataException("Empty packet accepted");
            links.Add((wire,client,pawn));
        }
        var shooter = links[0].Pawn;
        var target = links[1].Pawn;
        var initial = shooter.X.Value;
        GC.Collect(2,GCCollectionMode.Forced,true,true);
        var timer = Stopwatch.StartNew();
        ushort shot = 0, last = 0;
        bool damaged = false, dead = false, moved = false;
        while (timer.Elapsed.TotalSeconds < 12)
        {
            server.Update();
            if (server.Tick > 20 && server.Tick-last >= 8 && !dead) { shot++; last = server.Tick; }
            foreach (var (wire,client,pawn) in links)
            {
                wire.Pump();
                foreach (var c in client.GetEntities<Controller>())
                    if (pawn == shooter) c.Sample = new Input { X = (sbyte)(server.Tick < 17 ? 1 : 0), AimX=(short)target.X.Value,AimY=(short)target.Y.Value,Shot=shot };
                client.Update();
            }
            var replica = links[0].Client.GetEntityById<Player>(target);
            var observer = links[1].Client.GetEntityById<Player>(shooter);
            moved |= observer != null && observer.X.Value > initial && shooter.X.Value > initial;
            damaged |= replica?.Health.Value is > 0 and < 100;
            dead |= replica?.Health.Value == 0 && target.Health.Value == 0;
            if (dead && damaged && moved && replica?.Health.Value == 100 && target.Health.Value == 100 && shooter.Health.Value == 100)
            {
                Console.WriteLine("PASS two clients: movement, inherited fields after GC, damage, death and respawn");
                return;
            }
            Thread.Sleep(2);
        }
        throw new TimeoutException($"movement={moved}, damage={damaged}, death={dead}, HP={target.Health.Value}");
    }
}
