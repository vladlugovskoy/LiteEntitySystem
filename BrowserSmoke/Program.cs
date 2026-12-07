using LiteEntitySystem.Tests;
using LiteEntitySystem;
using LiteEntitySystem.Transport;
using NetworkSmoke;
using System.Diagnostics;

if (!OperatingSystem.IsBrowser() || IntPtr.Size != 4)
    throw new PlatformNotSupportedException("Run the browser-wasm bundle in a browser.");

try
{
    if (args.Length == 0) Console.WriteLine(await LocalWorldScenario.Run());
    else
    {
        for (int round = 1; round <= 2; round++)
        {
            using var peer = await WebRtcNetPeer.ConnectAsync(args[0]);
            var client = new ClientEntityManager(NetworkWorld.Types(), peer, NetworkWorld.Header);
            try
            {
                var elapsed = Stopwatch.StartNew();
                while (true)
                {
                    if (!peer.Poll(packet =>
                    {
                        if (client.Deserialize(packet.Span) != DeserializeResult.Done)
                            throw new InvalidDataException("Browser rejected LES packet");
                    })) throw new IOException(peer.Error);
                    client.Update();
                    if (NetworkWorld.Verified(client, round, out string report) &&
                        client.GetEntities<World>().Single().ObserverRound.Value == round)
                    {
                        Console.WriteLine("WebRTC " + report);
                        break;
                    }
                    if (elapsed.Elapsed.TotalSeconds > 35) throw new TimeoutException($"Browser round {round}");
                    await Task.Delay(4);
                }
            }
            finally { client.Reset(); }
        }
    }
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    return 1;
}
