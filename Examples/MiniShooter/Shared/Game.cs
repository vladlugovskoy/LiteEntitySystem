using LiteEntitySystem;
using Jitter2.LinearMath;

namespace MiniShooter;

public static class Arena
{
    public const int Width = 800, Height = 500, Radius = 10;
    public const byte Header = 0x41, Rate = 30;
    public const string Key = "MiniShooter";
    public static readonly JBoundingBox[] Walls = [
        Box(205, 110, 30, 190), Box(375, 260, 100, 30), Box(565, 190, 30, 190)
    ];
    public static JBoundingBox Box(float x, float y, float w, float h) =>
        new(new JVector(x,y,-1), new JVector(x+w,y+h,1));
    public static bool Fits(float x, float y)
    {
        if (x < Radius || x > Width-Radius || y < Radius || y > Height-Radius) return false;
        var body = Box(x-Radius,y-Radius,2*Radius,2*Radius);
        foreach (var wall in Walls)
            if (!JBoundingBox.Disjoint(body, wall)) return false;
        return true;
    }
    private enum Kind : byte { Player, Controller }
    public static EntityTypesMap Types() => new EntityTypesMap<Kind>()
        .Register(Kind.Player, p => new Player(p)).Register(Kind.Controller, p => new Controller(p));
}

public struct Input
{
    public sbyte X, Y;
    public short AimX, AimY;
    public ushort Shot;
    public int Stamp;
}

public sealed class Controller(EntityParams p) : HumanControllerLogic<Input>(p)
{
    public Input Sample;
    protected override void VisualUpdate() => ModifyPendingInput() = Sample;
}

public abstract class MovingPawn(EntityParams p) : PawnLogic(p)
{
    [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.LagCompensated)] public SyncVar<float> X, Y;
}

public sealed class Player(EntityParams p) : MovingPawn(p)
{
    public SyncVar<int> Health, Echo;
    private static RemoteCall _hit;
    public long FlashUntil;
    private ushort _lastShot;
    private int _deadTicks, _cooldown;
    public void Spawn()
    {
        X.Value = 60 + (OwnerId % 8) * 90;
        Y.Value = 65 + ((OwnerId / 8) % 2) * 360;
        Health.Value = 100;
    }
    protected override void RegisterRPC(ref RPCRegistrator r)
    {
        base.RegisterRPC(ref r);
        r.CreateRPCAction<Player>(e => e.FlashUntil = Environment.TickCount64 + 150, ref _hit, ExecuteFlags.SendToAll);
    }
    protected override void Update()
    {
        base.Update();
        if (Controller is not Controller c) return;
        var input = c.CurrentInput;
        if (IsServer && EntityManager.Tick % 10 == 0) Echo.Value = input.Stamp;
        if (Health.Value <= 0)
        {
            if (IsServer && --_deadTicks <= 0) Spawn();
            return;
        }
        var step = 5f * (input.X != 0 && input.Y != 0 ? 0.7071068f : 1);
        var x = X.Value + Math.Sign(input.X)*step;
        var y = Y.Value + Math.Sign(input.Y)*step;
        if (Arena.Fits(x,Y.Value)) X.Value = x;
        if (Arena.Fits(X.Value,y)) Y.Value = y;
        if (!IsServer) return;
        if (_cooldown > 0) _cooldown--;
        if (input.Shot == _lastShot) return;
        _lastShot = input.Shot;
        if (_cooldown > 0) return;
        _cooldown = 5;
        var origin = new JVector(X.Value,Y.Value,0);
        var dir = new JVector(input.AimX-X.Value,input.AimY-Y.Value,0);
        if (dir.LengthSquared() < 1) return;
        float limit = float.PositiveInfinity;
        foreach (var wall in Arena.Walls)
            if (wall.RayIntersect(origin,dir,out var d)) limit = Math.Min(limit,d);
        Player? victim = null;
        EnableLagCompensationForOwner();
        try
        {
            foreach (var other in EntityManager.GetEntities<Player>())
            {
                if (other == this || other.Health.Value <= 0) continue;
                var box = Arena.Box(other.X.Value-10,other.Y.Value-10,20,20);
                if (!box.RayIntersect(origin,dir,out var d) || d >= limit) continue;
                limit = d;
                victim = other;
            }
        }
        finally { DisableLagCompensationForOwner(); }
        if (victim == null) return;
        victim.Health.Value -= 25;
        victim.ExecuteRPC(_hit);
        if (victim.Health.Value == 0) victim._deadTicks = Arena.Rate * 2;
    }
}
