using LiteEntitySystem;
using LiteEntitySystem.Extensions;

namespace NetworkSmoke;

internal sealed class World(EntityParams args) : EntityLogic(args)
{
    public SyncVar<int> Seed;
    public SyncVar<int> ObserverRound;
    public readonly SyncList<int> Results = new();
}

internal sealed class Controller(EntityParams args) : HumanControllerLogic<int>(args)
{
    public int AcknowledgedRound { get; set; }
    protected override void VisualUpdate() =>
        ModifyPendingInput() = AcknowledgedRound > 0 && GetControlledEntity<Pawn>()?.FrozenRound.Value == AcknowledgedRound
            ? 10 + AcknowledgedRound : 3;
}

internal sealed class Pawn(EntityParams args) : PawnLogic(args)
{
    public SyncVar<int> Position;
    public SyncVar<int> FrozenRound;
    public int Predictions, Replays, Inputs;
    public int ObserverAck;
    public bool CorrectedWhileMoving;

    protected override void Update()
    {
        base.Update();
        if (Controller is not Controller controller) return;
        if (IsServer && controller.CurrentInput > 10) ObserverAck = controller.CurrentInput - 10;
        if (controller.CurrentInput != 3) return;
        if (IsServer) Inputs++;
        if (FrozenRound.Value != 0) return;
        Position.Value += controller.CurrentInput;
        if (IsServer) return;
        if (EntityManager.InRollBackState) Replays++;
        else if (++Predictions == 1) Position.Value += 100000;
        else if (Replays > 0 && Position.Value < 100000) CorrectedWhileMoving = true;
    }
}

internal static class NetworkWorld
{
    internal const byte Header = 0x42;
    private enum Kind : byte { World, Controller, Pawn }
    internal static EntityTypesMap Types() => new EntityTypesMap<Kind>()
        .Register(Kind.World, p => new World(p))
        .Register(Kind.Controller, p => new Controller(p))
        .Register(Kind.Pawn, p => new Pawn(p));

    internal static int FinalPosition(int seed, int round, byte owner) => seed + round * 128 + owner;

    // Both clients check the same server-selected values, including the other player's pawn.
    internal static bool Verified(ClientEntityManager client, int round, out string report)
    {
        report = "";
        var world = client.GetEntities<World>().FirstOrDefault();
        if (world == null || world.Seed.Value == 0 || world.Results.Count < round ||
            world.Results[round - 1] != world.Seed.Value + round || client.GetEntities<Pawn>().Count != 2)
            return false;
        Pawn? local = null;
        foreach (var pawn in client.GetEntities<Pawn>())
        {
            if (pawn.FrozenRound.Value != round ||
                pawn.Position.Value != FinalPosition(world.Seed.Value, round, pawn.OwnerId)) return false;
            if (pawn.IsLocalControlled) local = pawn;
        }
        if (local is not { Predictions: > 1, Replays: > 0, CorrectedWhileMoving: true }) return false;
        report = $"round={round} world={world.Seed.Value} schema={client.ClassDataHash:X16} owner={local.OwnerId} " +
            $"position={local.Position.Value} predictions={local.Predictions} replays={local.Replays}";
        return true;
    }
}
