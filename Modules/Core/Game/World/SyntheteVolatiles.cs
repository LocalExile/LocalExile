using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

internal static class SyntheteVolatiles
{
    internal const int Spawn = 9833, Activate = 9650;
    const string WaveArt = "Metadata/Effects/Spells/monsters_effects/League_Synthesis/Synthesis_Guardian2/detonate_wave/detonateWave.ao";
    internal static readonly string[] ObjectTypes =
    [
        "Metadata/Projectiles/SynthesisGuardianProjectile1Object",
        "Metadata/Projectiles/SynthesisGuardianProjectile1Object2",
        "Metadata/Projectiles/SynthesisGuardianProjectile1Object3",
    ];
    static readonly StateMachineData Idle = new([0], 0, ["disappear"]);
    static readonly SkillCatalog.MonsterProjectileInfo Shot = new("Metadata/Projectiles/SynthesisGuardianProjectile1", 500, false, 1);
    static readonly Store<InstanceState, Field> Fields = new();

    sealed record Orb(uint Id, (int X, int Y) Position, byte Transition, byte StateMachine);
    sealed class Field
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly List<Orb> Orbs = [];
        public readonly List<CampaignBossHelpers.TimedEffect> Effects = [];
        public SpawnedMonster? Owner;
        public uint Caster;
        public double ReadyAt = double.PositiveInfinity;
        public double RemoveAt;
    }

    internal static bool Handles(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 7586 && effect is Spawn or Activate;

    internal static MonsterKitSkill Skill(SkillCatalog catalog, MonsterCatalog.Variety variety, int effect, ushort id) =>
        new(effect, new MonsterAttack(id, catalog.CastTimeMs(effect) / 1000d, variety.AggroRange, DamagePacket.Empty)
        {
            Effect = effect,
            Spell = true,
            Use = new(MonsterSkillShape.Self, 0, 0, new Dictionary<uint, int>()),
        }, effect == Spawn ? 12 : 3);

    internal static bool CanUse(Player player, SpawnedMonster boss, int effect, double now)
    {
        if (player.Layout.Id != SyntheteMark.Area || player.Instance is not { } instance) return false;
        bool occupied = Fields.TryGetValue(instance, out var field) && field.Owner is not null;
        return effect == Spawn ? !occupied
            : occupied && ReferenceEquals(field!.Owner, boss) && now >= field.ReadyAt && now < field.RemoveAt;
    }

    internal static QuestObject? ObjectAt(string type, (int X, int Y) point)
    {
        if (QuestObjectTypes.Find(type) is not { } info || !QuestObject.CanSerialize(info.Components, haveStateMachine: true)
            || QuestObject.TransitionableIndex(info.Components) < 0 || !info.Components.Contains("StateMachine")) return null;
        return new(point.X, point.Y, info.Components, TransitionState: 1) { Awake = true, StateMachine = Idle };
    }

    public static async Task Execute(Player player, uint id, SpawnedMonster boss, int action, int effect)
    {
        if (player.Layout.Id != SyntheteMark.Area || player.Instance is not { } instance) return;
        var field = Fields.GetValue(instance, _ => new());
        await field.Gate.WaitAsync();
        try
        {
            bool Current() => ReferenceEquals(player.Instance, instance) && MonsterActionCurrent(player, id, boss, action);
            double now = AreaTime(player);
            if (!Current() || !CanUse(player, boss, effect, now)) return;
            var center = boss.Walk.Position(now);
            if (effect == Spawn)
            {
                field.Owner = boss;
                field.Caster = id;
                field.RemoveAt = now + 22;
                double angle = AreaRng(player).NextDouble() * Math.Tau;
                for (int i = 0; i < ObjectTypes.Length && Current(); i++)
                {
                    var spot = CampaignBossHelpers.RingSpot(player, center, angle + i * Math.Tau / ObjectTypes.Length, 22);
                    string type = ObjectTypes[i];
                    if (ObjectAt(type, spot) is not { } obj) continue;
                    uint orbId = player.TakeObjectId();
                    var orb = new Orb(orbId, spot, (byte)QuestObject.TransitionableIndex(obj.Components),
                        (byte)obj.Components.ToList().IndexOf("StateMachine"));
                    byte[] create = InstanceEntities.CreateObject(orbId, InstanceEntities.ObjectTypeHash(type), obj.Blob());
                    if (await SendWorldCreate(player, orbId, () => create, null, Current, wake: true, awaitBirth: false))
                        field.Orbs.Add(orb);
                }
                if (field.Orbs.Count == 0) field.Owner = null;
                else field.ReadyAt = now + 1;
                return;
            }

            field.ReadyAt = double.PositiveInfinity;
            field.RemoveAt = now + 1;
            await CampaignBossHelpers.SpawnTimedEffect(player, field.Effects, center, WaveArt, field.RemoveAt);
            var attack = CampaignBossHelpers.ElementalSpellAttack(boss, DamageType.Fire, 1) with
                { Effect = Activate, Range = 120, Ranged = true, Projectile = Shot };
            foreach (var orb in field.Orbs)
            {
                if (!Current()) break;
                await SendWorldRecord(player, orb.Id, InstanceEntities.TransitionableUpdate(orb.Id, orb.Transition, 2), null);
                await SendWorldRecord(player, orb.Id, InstanceEntities.StateMachineUpdate(orb.Id, orb.StateMachine,
                    Idle.Set("disappear", 1)), null);
                LaunchDetachedMonsterProjectile(player, id, boss, attack, Shot, orb.Position,
                    () => ReferenceEquals(player.Instance, instance) && MonsterPresent(player, id, boss),
                    player.NextActionSequence());
            }
        }
        finally { field.Gate.Release(); }
    }

    internal static void CleanupOnUnload()
    {
        foreach (var (instance, field) in Fields)
            ArenaHazards.RetireObjects(instance.World.Area,
                [.. field.Orbs.Select(o => o.Id), .. field.Effects.Select(e => e.Id)]);
    }

    public static async Task Tick(Player player)
    {
        if (player.Instance is not { } instance || !Fields.TryGetValue(instance, out var field) || !field.Gate.Wait(0)) return;
        try
        {
            if (field.Owner is not { } owner || AreaTime(player) < field.RemoveAt
                && !owner.Dead && MonsterPresent(player, field.Caster, owner)) return;
            field.Owner = null;
            field.ReadyAt = double.PositiveInfinity;
            foreach (var orb in field.Orbs)
                await SendWorldRemoval(player, orb.Id, null);
            field.Orbs.Clear();
            await CampaignBossHelpers.ClearAllEffects(player, field.Effects);
        }
        finally { field.Gate.Release(); }
    }
}
