using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static CampaignBossHelpers;
using static Game;

public static class KosisSwords
{
    public sealed record Hand(string State, string Projectile, string Variety, int ImpactEffect, int SpinEffect);

    static readonly Hand Left = new("hidden_weapon_left", "Metadata/Projectiles/AfflictionBossSwordThrowLeft",
        "Metadata/Monsters/InvisibleFire/AfflictionBossLeftWeapon", 11032, 11056);
    static readonly Hand Right = new("hidden_weapon_right", "Metadata/Projectiles/AfflictionBossSwordThrowRight",
        "Metadata/Monsters/InvisibleFire/AfflictionBossRightWeapon", 11033, 11055);
    static readonly Store<InstanceState, Dictionary<(SpawnedMonster, Hand), Sword>> Throws = new();
    const ushort ImpactSkill = 0x4000, SpinSkill = 0x4001;

    sealed class Sword(uint ownerId, SpawnedMonster owner, Hand hand, int action, double expires)
    {
        public uint OwnerId { get; } = ownerId;
        public SpawnedMonster Owner { get; } = owner;
        public Hand Hand { get; } = hand;
        public int Action { get; } = action;
        public double Expires { get; set; } = expires;
        public uint ActorId { get; set; }
        public SpawnedMonster? Actor { get; set; }
        public MonsterAttack? Spin { get; set; }
        public (int X, int Y) At { get; set; }
        public double PulseAt { get; set; }
    }

    public static Hand? For(MonsterCatalog.Variety? variety, int? effect) => variety?.Row == 8446
        ? effect switch { 11030 => Left, 11031 => Right, _ => null }
        : null;

    public static bool CanThrow(Player player, SpawnedMonster owner, Hand hand) =>
        !Throws.TryGetValue(player.Instance, out var swords) || !swords.ContainsKey((owner, hand));

    static bool OwnerPresent(Player player, Sword sword) => !sword.Owner.Dead && sword.Owner.Life > 0
        && player.Area.Monsters.TryGetValue(sword.OwnerId, out var owner) && owner == sword.Owner;

    public static void Release(Player player, uint id, SpawnedMonster owner, Hand hand, int action, ProjectileSession session)
    {
        var swords = Throws.GetValue(player.Instance, _ => []);
        if (!swords.TryAdd((owner, hand), new(id, owner, hand, action, AreaTime(player) + 5))) return;
        if (MonsterStateMachine.TrySet(player, id, owner, hand.State, 1, out var packet) && packet is not null)
            session.World(id, packet);
    }

    public static async Task Land(Player player, uint ownerId, SpawnedMonster owner, Hand hand, int action, (int X, int Y) end)
    {
        var instance = player.Instance;
        if (!Throws.TryGetValue(instance, out var swords) || !swords.TryGetValue((owner, hand), out var sword)
            || sword.OwnerId != ownerId || sword.Action != action || sword.Actor is not null || !OwnerPresent(player, sword)
            || Monsters.Find(hand.Variety) is not { Supported: true } variety) return;
        var at = WalkableNear(player, end);
        var catalog = SkillsFor(player);
        var impact = BladeAttack(variety, hand.ImpactEffect, ImpactSkill, 22);
        var spin = BladeAttack(variety, hand.SpinEffect, SpinSkill, 14);
        if (catalog.FindByRow(ImpactSkill, hand.ImpactEffect, owner.Level, impact.SkillStats()) is not { } impactSkill
            || catalog.FindByRow(SpinSkill, hand.SpinEffect, owner.Level, spin.SkillStats()) is not { } spinSkill) return;
        await SpawnMonster(player, variety, owner.Level, MonsterRarity.Normal, at.X, at.Y,
            log: false, alone: true, scripted: true, nonBlocking: true, ownedSkills: [impactSkill, spinSkill],
            ownedAdmission: () => ReferenceEquals(player.Instance, instance) && OwnerPresent(player, sword)
                && swords.GetValueOrDefault((owner, hand)) == sword,
            owned: (bladeId, blade) =>
            {
                var now = AreaTime(player);
                blade.DamageImmune = true;
                blade.NoRewards = true;
                sword.ActorId = bladeId;
                sword.Actor = blade;
                sword.At = at;
                sword.Spin = spin;
                sword.PulseAt = now + 1;
                sword.Expires = now + 3;
            });
        if (sword.Actor is { } actor) await Hit(player, sword, actor, impact);

        MonsterAttack BladeAttack(MonsterCatalog.Variety blade, int effect, ushort skillId, double radius) =>
            BossKits.AttackFor(player, blade, owner.Level, effect, skillId) with
            { Effect = effect, Use = null, AreaRadius = radius, AreaHitsAllPlayers = true };
    }

    static async Task Hit(Player player, Sword sword, SpawnedMonster actor, MonsterAttack hit)
    {
        if (!OwnerPresent(player, sword)) return;
        var at = sword.At;
        int action = ++actor.ActionGeneration;
        ushort sequence = KingInMists.SequenceForAction(player, actor, swing: false)!.Value;
        if (await SendMonsterAction(player, sword.ActorId, actor, action, () => InstanceProtocol.ActionStarted(
                sword.ActorId, at.X, at.Y, at.X, at.Y, hit.SkillId, sequence, player.MonsterOrderFlags)))
            await MonsterAreaHit(player, sword.ActorId, actor, hit, action, at, hit.AreaRadius, sequence);
    }

    public static async Task Tick(Player player)
    {
        var instance = player.Instance;
        if (!IsMonsterRunner(player) || !Throws.TryGetValue(instance, out var swords)) return;
        double now = AreaTime(player);
        foreach (var (key, sword) in swords.ToArray())
        {
            bool ownerPresent = OwnerPresent(player, sword);
            if (!ownerPresent || now >= sword.Expires)
            {
                swords.Remove(key);
                if (sword.Actor is not null && player.Area.Monsters.Remove(sword.ActorId))
                {
                    instance.World.MonsterOrigins.TryRemove(sword.ActorId, out _);
                    await SendWorldRemoval(player, sword.ActorId);
                }
                if (ownerPresent)
                    await SetMonsterStateAsync(player, sword.OwnerId, sword.Owner, sword.Hand.State, 0);
            }
            else if (now >= sword.PulseAt && sword.Actor is { } actor && sword.Spin is { } hit)
            {
                sword.PulseAt = now + 1;
                await Hit(player, sword, actor, hit);
            }
        }
    }
}
