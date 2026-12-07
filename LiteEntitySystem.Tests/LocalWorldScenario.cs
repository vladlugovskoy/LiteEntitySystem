using System.Diagnostics;
using LiteEntitySystem.Extensions;
using LiteEntitySystem.Transport;

namespace LiteEntitySystem.Tests;

internal static class LocalWorldScenario
{
    private enum Kind : byte { Marker, Target, Pawn, Controller }
    private enum Mode : short { Active = 351 }

    private abstract class Counter : SyncableField
    {
        private SyncVar<int> _value;
        public int Value { get => _value.Value; set => _value.Value = value; }
    }

    private sealed class TargetCounter : Counter { }

    private sealed class Target(EntityParams args) : EntityLogic(args)
    {
        // Only LES reflection sees this field. A trimmer dropping it changes the wire schema.
#pragma warning disable CS0169
        private SyncVar<int> _reserved;
#pragma warning restore CS0169
        [SyncVarFlags(SyncFlags.Interpolated | SyncFlags.LagCompensated)]
        public SyncVar<float> Position;
        public readonly SyncList<int> Items = new();
        public readonly Counter Nested = new TargetCounter();
        public SyncVar<Mode> State;
    }

    private sealed class SchemaProbe : IEntitySyncVarInfoPrinter
    {
        public bool Found;
        public void PrintFieldInfo(string fieldName, string fieldValue) =>
            Found |= fieldName == "Target-_reserved";
    }

    private sealed class Controller(EntityParams args) : HumanControllerLogic<int>(args)
    {
        protected override void VisualUpdate() => ModifyPendingInput() = (EntityManager.Tick & 1) == 0 ? 3 : 7;
    }

    private sealed class Pawn(EntityParams args) : PawnLogic(args)
    {
        public SyncVar<int> Position;
        public int PredictedSteps, ReplaySteps;
        public bool ReceivedThree, ReceivedSeven;

        protected override void Update()
        {
            base.Update();
            if (Controller is not Controller controller || controller.CurrentInput == 0)
                return;
            Position.Value += controller.CurrentInput;
            if (IsServer)
            {
                ReceivedThree |= controller.CurrentInput == 3;
                ReceivedSeven |= controller.CurrentInput == 7;
                return;
            }
            if (EntityManager.InRollBackState)
                ReplaySteps++;
            else if (++PredictedSteps == 1)
                Position.Value += 100000; // Force a visible error that only reconciliation can undo.
        }
    }

    private sealed class ScenarioLogger : ILogger
    {
        public void Log(string message) { }
        public void LogWarning(string message) => Console.WriteLine(message);
        public void LogError(string message) => throw new InvalidOperationException(message);
    }

    public static async Task<string> Run()
    {
        var previousLogger = Logger.LoggerImpl;
        Logger.LoggerImpl = new ScenarioLogger();
        try { return await RunWorld(); }
        finally { Logger.LoggerImpl = previousLogger; }
    }

    private static async Task<string> RunWorld()
    {
        var map = new EntityTypesMap<Kind>()
            .Register(Kind.Marker, args => new TestEntity(args))
            .Register(Kind.Target, args => new Target(args))
            .Register(Kind.Pawn, args => new Pawn(args))
            .Register(Kind.Controller, args => new Controller(args));
        var wire = new DirectConnection();
        var server = new ServerEntityManager(map, 0x42, 30, ServerSendRate.EqualToFPS);
        var client = new ClientEntityManager(map, wire.ClientPeer, 0x42);
        var player = server.AddPlayer(wire.ServerPeer);
        wire.ServerPeer.PacketReceived += packet => CheckPacket(server.Deserialize(wire.ServerPeer, packet.Span));
        wire.ClientPeer.PacketReceived += packet => CheckPacket(client.Deserialize(packet.Span));

        var marker = server.AddEntity<TestEntity>();
        marker.SetValue();
        var target = server.AddEntity<Target>();
        var schema = new SchemaProbe();
        server.GetEntitySyncVarInfo(target, schema);
        if (!schema.Found)
            throw new InvalidOperationException("LES failed to discover Target._reserved through reflection.");
        target.Items.Add(771);
        var pawn = server.AddEntity<Pawn>();
        server.AddController<Controller>(player, pawn);
        bool baseline = false, interpolated = false, rewound = false;
        int collections = 0;
        ushort previousTick = 0;
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(15))
        {
            server.Update();
            wire.Pump();
            client.Update();
            if (server.Tick != previousTick)
            {
                previousTick = server.Tick;
                target.Position.Value = previousTick;
                if (previousTick % 8 == 0)
                {
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
                    collections++;
                }
            }
            var replica = client.GetEntityById<Target>(target);
            if (replica?.IsConstructed == true)
            {
                float visual = replica.Position.InterpolatedValue;
                interpolated |= visual > 1 && visual < target.Position.Value && visual != MathF.Truncate(visual);
                if (!baseline && pawn.ReceivedThree && pawn.ReceivedSeven &&
                    replica.Items.Count == 1 && replica.Items[0] == 771 &&
                    client.GetEntityById<TestEntity>(marker)?.CheckValue() == true)
                {
                    baseline = true;
                    target.Nested.Value = 731;
                    target.State.Value = Mode.Active;
                    target.Items.Add(882); // SyncableField RPC after the compressed baseline.
                    marker.Destroy();
                }
            }
            var predicted = client.GetEntityById<Pawn>(pawn);
            if (pawn.Position.Value > 0 && !rewound)
            {
                float present = target.Position.Value;
                pawn.EnableLagCompensationForOwner();
                float historical = target.Position.Value;
                pawn.DisableLagCompensationForOwner();
                if (target.Position.Value != present)
                    throw new InvalidOperationException("Lag compensation failed to restore the current value.");
                rewound = historical > 0 && historical < present;
            }
            if (baseline && interpolated && rewound && collections >= 3 &&
                client.GetEntityById<TestEntity>(marker) == null &&
                replica?.Items.Count == 2 && replica.Items[1] == 882 &&
                replica.Nested.Value == 731 && replica.State.Value == Mode.Active &&
                predicted is { PredictedSteps: > 1, ReplaySteps: > 0 } &&
                predicted.Position.Value > 0 && predicted.Position.Value < 100000)
                return $"PASS {IntPtr.Size * 8}-bit: schema={server.ClassDataHash:X16}, tick={server.Tick}, predict={predicted.PredictedSteps}, replay={predicted.ReplaySteps}, GC={collections}";
            await Task.Delay(4);
        }
        var lastPawn = client.GetEntityById<Pawn>(pawn);
        throw new TimeoutException($"tick={server.Tick}, baseline={baseline}, interpolation={interpolated}, rewind={rewound}, " +
            $"serverPosition={pawn.Position.Value}, clientPosition={lastPawn?.Position.Value}, predict={lastPawn?.PredictedSteps}, replay={lastPawn?.ReplaySteps}, GC={collections}");
    }

    private static void CheckPacket(DeserializeResult result)
    {
        if (result != DeserializeResult.Done)
            throw new InvalidDataException($"Deserialize returned {result}");
    }
}
