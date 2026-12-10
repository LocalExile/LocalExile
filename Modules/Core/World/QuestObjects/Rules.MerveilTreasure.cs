using GameServer.Core.Protocol.Instance;

static partial class QuestobjectsRules
{
    // Act 1 Cavern of Anger (1_1_11_2, Merveil's lair): river_boss_1a.arm places 39 server-only gold piles
    // (TreasurePile / TreasurePileAltSound / TreasurePileSpawnerAltSound). State 1 gleams with Merveil's illusion;
    // state 2 plays the dulling transition when Merveil drops her siren form.
    const string MerveilTreasureSpawned = "act1.merveilTreasureSpawned";
    const string MerveilTreasureDulled = "act1.merveilTreasureDulled";
    const string MerveilTreasurePrefix = "Metadata/MiscellaneousObjects/TreasurePile";

    sealed class MerveilTreasureState
    {
        public readonly List<(uint Id, byte TransitionableComponent)> Piles = [];
    }

    static readonly RuleTable<InstanceState, MerveilTreasureState> MerveilTreasures = new();

    internal static async Task SpawnMerveilTreasure(Player player)
    {
        if (player.Layout.Id != Act1Areas.CavernOfAnger || player.Instance is not { } instance
            || player.Layout.Level is not { } level || !instance.SetState(MerveilTreasureSpawned))
            return;

        bool dulled = instance.HasState(MerveilTreasureDulled);
        byte initialState = (byte)(dulled ? 2 : 1);
        var state = MerveilTreasures.GetValue(instance, _ => new());
        var prevView = Program.ViewOf.Value;
        Program.ViewOf.Value = null;
        try
        {
            foreach (var o in level.RoomObjects)
            {
                if (!o.Type.StartsWith(MerveilTreasurePrefix, StringComparison.Ordinal)) continue;
                if (QuestObjectTypes.Find(o.Type) is not { } info || !QuestObject.CanSerialize(info.Components)) continue;
                string? model = string.IsNullOrEmpty(o.Model) ? info.AnimatedModel : o.Model;
                if (string.IsNullOrEmpty(model)) continue;
                float? z = float.IsNaN(o.Z) ? null : o.Z;
                bool flipped = LabyrinthTrials.PlacedMirrored(o.Code, o.Flip);
                uint id = instance.World.TakeObjectId();
                var blob = new QuestObject(o.X, o.Y, info.Components, o.Rotation, z, model, TransitionState: initialState)
                {
                    Scale = o.Scale,
                    Flipped = flipped,
                }.Blob();
                await global::Game.SendWorldCreate(player, id,
                    () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(o.Type), blob),
                    null, wake: true, awaitBirth: false);
                int comp = QuestObject.TransitionableIndex(info.Components);
                if (comp >= 0) state.Piles.Add((id, (byte)comp));
            }
        }
        finally { Program.ViewOf.Value = prevView; }
    }

    internal static void OnMerveilPhaseOrKill(KillContext kill)
    {
        if (kill.Player.Layout.Id != Act1Areas.CavernOfAnger
            || kill.VarietyId is not (Act1Monsters.Merveil or Act1Monsters.MerveilTwisted)
            || kill.Player.Instance is not { } instance
            || !instance.SetState(MerveilTreasureDulled))
            return;
        if (!MerveilTreasures.TryGetValue(instance, out var state) || state.Piles.Count == 0) return;
        var player = kill.Player;
        var piles = state.Piles.ToArray();
        kill.Later(async () =>
        {
            if (LiveAreaPlayer(player, instance) is not { } live) return;
            var prevView = Program.ViewOf.Value;
            Program.ViewOf.Value = null;
            try
            {
                foreach (var (id, comp) in piles)
                {
                    if (live.Closed || live.LeavingArea) break;
                    await global::Game.SendWorldRecord(live, id, InstanceEntities.TransitionableUpdate(id, comp, 2), null);
                }
            }
            finally { Program.ViewOf.Value = prevView; }
        });
    }
}
