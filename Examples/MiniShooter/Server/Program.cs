using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using LiteEntitySystem;
using LiteEntitySystem.Transport;
using LiteNetLib;
using Microsoft.Extensions.FileProviders;
using MiniShooter;

const int udpPort = 14572;
const string connectionKey = Arena.Key;
if (args is ["--check"])
{
    GameCheck.Run();
    return;
}
int Option(string name, int maximum)
{
    var index = Array.IndexOf(args,name);
    if (index < 0) return 0;
    if (index+1 < args.Length && int.TryParse(args[index+1],out var value) && value >= 0 && value <= maximum) return value;
    throw new ArgumentException($"{name} expects 0..{maximum}");
}
var delay = Option("--delay-ms",1000);
var loss = Option("--loss-percent",100);
var peers = new Dictionary<AbstractNetPeer,AbstractNetPeer>();
var bundle = args.FirstOrDefault(a => !a.StartsWith("--") && Directory.Exists(a)) ?? Path.Combine(AppContext.BaseDirectory, "../../../../Client/Browser/bin/Release/net10.0-browser/browser-wasm/AppBundle");
var builder = WebApplication.CreateSlimBuilder();
builder.WebHost.UseUrls("http://127.0.0.1:14571");
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 65536);
var app = builder.Build();
using var files = Directory.Exists(bundle) ? new PhysicalFileProvider(Path.GetFullPath(bundle)) : null;
if (files != null)
{
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = files, ServeUnknownFileTypes = true });
}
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

var server = new ServerEntityManager(Arena.Types(), Arena.Header, Arena.Rate, ServerSendRate.EqualToFPS);
var browserPeers = new Dictionary<WebRtcNetPeer, bool>();
var udpEvents = new EventBasedLiteNetListener();
var udp = new LiteNetManager(udpEvents) { AutoRecycle = true };
udpEvents.ConnectionRequestEvent += request => request.AcceptIfKey(connectionKey);
udpEvents.PeerConnectedEvent += peer => Join(new LiteNetLibNetPeer(peer, true));
udpEvents.PeerDisconnectedEvent += (peer, _) => Leave(peer.GetLiteNetLibNetPeerFromTag());
udpEvents.NetworkReceiveEvent += (peer, reader, _) =>
{
    if (server.Deserialize(peers[peer.GetLiteNetLibNetPeerFromTag()], reader.GetRemainingBytesSpan()) != DeserializeResult.Done)
        peer.Disconnect();
};

void Join(AbstractNetPeer peer)
{
    var route = delay == 0 && loss == 0 ? peer : new SimulatedPeer(peer,delay,loss);
    peers.Add(peer,route);
    var player = server.AddPlayer(route);
    var pawn = server.AddEntity<Player>();
    server.AddController<Controller>(player, pawn);
    pawn.Spawn();
    Console.WriteLine($"JOIN {peer.GetType().Name} owner={player.Id}");
}
void Leave(AbstractNetPeer peer)
{
    if (peers.Remove(peer,out var route)) server.RemovePlayer(route);
    Console.WriteLine($"LEAVE {peer.GetType().Name}");
}

if (!udp.Start(IPAddress.Loopback, IPAddress.IPv6Loopback, udpPort))
    throw new IOException("Cannot bind LiteNetLib server port");
try
{
    await app.StartAsync();
    Console.WriteLine("MiniShooter ready: UDP 14572, HTTP 14571");
    while (!app.Lifetime.ApplicationStopping.IsCancellationRequested)
    {
        udp.PollEvents();
        while (accepted.TryDequeue(out var incoming)) browserPeers.Add(incoming, false);
        foreach (var (wire, joined) in browserPeers.ToArray())
        {
            if (!joined && wire.IsOpen) { Join(wire); browserPeers[wire] = true; }
            bool valid = true;
            if (wire.Poll(packet => valid &= peers.TryGetValue(wire,out var route) && server.Deserialize(route, packet.Span) == DeserializeResult.Done) && valid) continue;
            if (browserPeers[wire]) Leave(wire);
            browserPeers.Remove(wire);
            wire.Dispose();
            slots.Release();
        }
        foreach (var route in peers.Values) if (route is SimulatedPeer sim) sim.Pump();
        server.Update();
        await Task.Delay(2);
    }
}
finally
{
    await app.StopAsync();
    foreach (var wire in browserPeers.Keys) wire.Dispose();
    while (accepted.TryDequeue(out var wire)) wire.Dispose();
    udp.Stop();
}
