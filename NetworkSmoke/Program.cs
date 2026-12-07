using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using LiteEntitySystem;
using LiteEntitySystem.Transport;
using LiteNetLib;
using Microsoft.Extensions.FileProviders;
using NetworkSmoke;

const int udpPort = 14572;
const string connectionKey = "LES-network-smoke";
if (args is ["local"])
{
    Console.WriteLine(await LiteEntitySystem.Tests.LocalWorldScenario.Run());
    return;
}
if (args is ["client"])
{
    var events = new EventBasedLiteNetListener();
    var net = new LiteNetManager(events) { AutoRecycle = true };
    ClientEntityManager? client = null;
    string? disconnected = null;
    events.PeerConnectedEvent += peer => client = new ClientEntityManager(NetworkWorld.Types(),
        new LiteNetLibNetPeer(peer, true), NetworkWorld.Header);
    events.NetworkReceiveEvent += (_, reader, _) =>
    {
        if (client?.Deserialize(reader.GetRemainingBytesSpan()) != DeserializeResult.Done)
            throw new InvalidDataException("Native client rejected LES packet");
    };
    events.PeerDisconnectedEvent += (_, info) => disconnected = info.Reason.ToString();
    if (!net.Start()) throw new IOException("Cannot start LiteNetLib client");
    try
    {
        net.Connect("127.0.0.1", udpPort, connectionKey);
        var clock = Stopwatch.StartNew();
        int round = 1;
        while (true)
        {
            net.PollEvents();
            if (disconnected != null) throw new IOException(disconnected);
            client?.Update();
            if (round > 2 && client?.GetEntities<Pawn>().Count == 1) break;
            if (round <= 2 && client != null && NetworkWorld.Verified(client, round, out string report))
            {
                client.GetEntities<Controller>().Single().AcknowledgedRound = round;
                Console.WriteLine("LiteNetLib " + report);
                round++;
            }
            if (clock.Elapsed.TotalSeconds > 90) throw new TimeoutException("Native observer");
            await Task.Delay(4);
        }
    }
    finally { net.Stop(); }
    return;
}

if (args is not ["server", var bundle] || !File.Exists(Path.Combine(bundle, "main.js")))
    throw new ArgumentException("Use 'local', 'server <AppBundle directory>' or 'client'.");

var builder = WebApplication.CreateSlimBuilder();
builder.WebHost.UseUrls("http://127.0.0.1:14571");
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 65536);
var app = builder.Build();
using var files = new PhysicalFileProvider(Path.GetFullPath(bundle));
app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
app.UseStaticFiles(new StaticFileOptions { FileProvider = files, ServeUnknownFileTypes = true });
using var slots = new SemaphoreSlim(8);
var accepted = new ConcurrentQueue<WebRtcNetPeer>();
app.MapPost("/offer", async (HttpContext http) =>
{
    if (http.Request.ContentType != "application/sdp") return Results.StatusCode(415);
    if (!slots.Wait(0)) return Results.StatusCode(503);
    try
    {
        using var reader = new StreamReader(http.Request.Body);
        string offer = await reader.ReadToEndAsync(http.RequestAborted);
        var (peer, answer) = await WebRtcNetPeer.AcceptAsync(offer, bindAddress: "127.0.0.1",
            cancellationToken: http.RequestAborted);
        accepted.Enqueue(peer); // Session capacity is released when the simulation removes this peer.
        return Results.Text(answer, "application/sdp");
    }
    catch { slots.Release(); throw; }
});

var server = new ServerEntityManager(NetworkWorld.Types(), NetworkWorld.Header, 30, ServerSendRate.EqualToFPS);
var world = server.AddEntity<World>();
world.Seed.Value = Random.Shared.Next(1000, 10000);
var pawns = new Dictionary<AbstractNetPeer, Pawn>();
var browserPeers = new Dictionary<WebRtcNetPeer, ImpairedPeer?>();
var udpEvents = new EventBasedLiteNetListener();
var udp = new LiteNetManager(udpEvents) { AutoRecycle = true };
udpEvents.ConnectionRequestEvent += request => request.AcceptIfKey(connectionKey);
udpEvents.PeerConnectedEvent += peer => Join(new LiteNetLibNetPeer(peer, true));
udpEvents.PeerDisconnectedEvent += (peer, _) => Leave(peer.GetLiteNetLibNetPeerFromTag());
udpEvents.NetworkReceiveEvent += (peer, reader, _) =>
{
    if (server.Deserialize(peer.GetLiteNetLibNetPeerFromTag(), reader.GetRemainingBytesSpan()) != DeserializeResult.Done)
        peer.Disconnect();
};

void Join(AbstractNetPeer peer)
{
    var player = server.AddPlayer(peer);
    var pawn = server.AddEntity<Pawn>();
    server.AddController<Controller>(player, pawn);
    pawns.Add(peer, pawn);
    Console.WriteLine($"JOIN {peer.GetType().Name} owner={player.Id} clients={pawns.Count}");
}
void Leave(AbstractNetPeer peer)
{
    if (!pawns.Remove(peer)) return;
    server.RemovePlayer(peer);
    Console.WriteLine($"LEAVE {peer.GetType().Name} clients={pawns.Count}");
}

if (!udp.Start(IPAddress.Loopback, IPAddress.IPv6Loopback, udpPort))
    throw new IOException("Cannot bind LiteNetLib server port");
try
{
    await app.StartAsync();
    Console.WriteLine($"READY world={world.Seed.Value} schema={server.ClassDataHash:X16}");
    int round = 0;
    while (!app.Lifetime.ApplicationStopping.IsCancellationRequested)
    {
        udp.PollEvents();
        while (accepted.TryDequeue(out var incoming)) browserPeers.Add(incoming, null);
        foreach (var (wire, current) in browserPeers.ToArray())
        {
            var peer = current;
            if (peer == null && wire.IsOpen)
            {
                peer = new ImpairedPeer(wire);
                browserPeers[wire] = peer;
                Join(peer);
                round++;
                foreach (var p in pawns.Values) p.FrozenRound.Value = 0;
            }
            bool valid = true;
            bool live = wire.Poll(packet =>
            {
                if (peer == null || packet.Length < 2 || server.Deserialize(peer, packet.Span) != DeserializeResult.Done)
                    valid = false;
            });
            if (!valid || !live)
            {
                if (peer != null)
                {
                    Console.WriteLine($"IMPAIRMENT dropped={peer.Dropped} reordered={peer.Reordered} blackout={peer.BlackoutDrops}");
                    Leave(peer);
                }
                Console.WriteLine($"RTC closed: {wire.Error ?? "invalid packet"}");
                browserPeers.Remove(wire);
                wire.Dispose();
                slots.Release();
                continue;
            }
            peer?.Pump();
            if (peer == null || world.Results.Count >= round || pawns.Count != 2 ||
                pawns.Values.Any(p => p.Inputs < 30) || peer.Dropped == 0 || peer.Reordered == 0) continue;

            peer.BeginBlackout();
            foreach (var p in pawns.Values)
            {
                p.FrozenRound.Value = round;
                p.Position.Value = NetworkWorld.FinalPosition(world.Seed.Value, round, p.OwnerId);
            }
            world.Results.Add(world.Seed.Value + round);
            Console.WriteLine($"FREEZE round={round} dropped={peer.Dropped} reordered={peer.Reordered}");
        }
        foreach (var (peer, pawn) in pawns)
            if (peer is LiteNetLibNetPeer && pawn.ObserverAck == round)
                world.ObserverRound.Value = round;
        server.Update();
        await Task.Delay(4);
    }
}
finally
{
    await app.StopAsync();
    foreach (var wire in browserPeers.Keys) wire.Dispose();
    while (accepted.TryDequeue(out var wire)) wire.Dispose();
    udp.Stop();
}
