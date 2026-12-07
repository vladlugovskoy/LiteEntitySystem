using LiteEntitySystem;
using LiteEntitySystem.Transport;
using MiniShooter;
using Raylib_cs;
using LiteNetLib;

ClientEntityManager? game = null;
#if BROWSER
using var wire = await WebRtcNetPeer.ConnectAsync(args[0]);
game = new ClientEntityManager(Arena.Types(),wire,Arena.Header);
const string transport = "WebRTC";
#else
var events = new EventBasedLiteNetListener();
var net = new LiteNetManager(events) { AutoRecycle = true };
events.PeerConnectedEvent += p => game = new ClientEntityManager(Arena.Types(),new LiteNetLibNetPeer(p,true),Arena.Header);
events.NetworkReceiveEvent += (_,reader,_) => game?.Deserialize(reader.GetRemainingBytesSpan());
events.PeerDisconnectedEvent += (_,_) => game = null;
if (!net.Start()) throw new IOException("UDP unavailable");
net.Connect("127.0.0.1",14572,Arena.Key);
const string transport = "LiteNetLib";
#endif
Raylib.InitWindow(Arena.Width,Arena.Height,"MiniShooter");
ushort shot = 0;
int lastEcho = 0, ping = 0;
try
{
    while (OperatingSystem.IsBrowser() || !Raylib.WindowShouldClose())
    {
#if BROWSER
        if (!wire.Poll(p => game.Deserialize(p.Span))) break;
#else
        net.PollEvents();
#endif
        if (Raylib.IsMouseButtonPressed(MouseButton.Left)) shot++;
        if (game != null)
        {
            foreach (var c in game.GetEntities<Controller>())
                c.Sample = new Input {
                    X = (sbyte)(Convert.ToInt32((bool)Raylib.IsKeyDown(KeyboardKey.D))-Convert.ToInt32((bool)Raylib.IsKeyDown(KeyboardKey.A))),
                    Y = (sbyte)(Convert.ToInt32((bool)Raylib.IsKeyDown(KeyboardKey.S))-Convert.ToInt32((bool)Raylib.IsKeyDown(KeyboardKey.W))),
                    AimX = (short)Raylib.GetMouseX(), AimY = (short)Raylib.GetMouseY(), Shot = shot, Stamp = Environment.TickCount
                };
            game.Update();
        }
        Raylib.BeginDrawing();
        Raylib.ClearBackground(new Color(24,34,43,255));
        foreach (var w in Arena.Walls) Raylib.DrawRectangle((int)w.Min.X,(int)w.Min.Y,(int)(w.Max.X-w.Min.X),(int)(w.Max.Y-w.Min.Y),Color.DarkGray);
        int players = 0;
        if (game != null) foreach (var p in game.GetEntities<Player>())
        {
            players++;
            if (p.IsLocalControlled && p.Echo.Value != 0 && p.Echo.Value != lastEcho)
            {
                lastEcho = p.Echo.Value;
                ping = Math.Max(0,unchecked(Environment.TickCount-lastEcho));
            }
            if (p.Health.Value <= 0) continue;
            int x = (int)(p.IsLocalControlled ? p.X.Value : p.X.InterpolatedValue);
            int y = (int)(p.IsLocalControlled ? p.Y.Value : p.Y.InterpolatedValue);
            Raylib.DrawRectangle(x-10,y-10,20,20,p.FlashUntil > Environment.TickCount64 ? Color.White : p.IsLocalControlled ? Color.SkyBlue : Color.Orange);
            Raylib.DrawText($"{p.Health.Value} HP",x-18,y-25,12,Color.White);
        }
        Raylib.DrawText($"{Raylib.GetFPS()} FPS   ping ~{ping} ms   {players} players   {transport}   {Arena.Rate} Hz",10,10,16,Color.White);
        Raylib.EndDrawing();
#if BROWSER
        await Task.Delay(12);
#else
        Thread.Sleep(8);
#endif
    }
}
finally
{
    Raylib.CloseWindow();
#if !BROWSER
    net.Stop();
#endif
}
