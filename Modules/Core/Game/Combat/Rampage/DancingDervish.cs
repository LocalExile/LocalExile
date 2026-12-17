using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    public const string ManifestDancingDervishesEffect = "ManifestDancingDervishes";
    public const string DancingDervishVarietyId = "Metadata/Monsters/AnimatedItem/UniqueAnimatedWeapon";
    const int DancingDervishMinTierKills = 15;
    const double DancingDervishAttackRange = 18.0;

    sealed class DancingDervishState(GameArea area, long epoch)
    {
        public readonly GameArea Area = area;
        public readonly long Epoch = epoch;
        public readonly List<uint> ActorIds = [];
        public double NextAttackAt;
    }

    static readonly RuleTable<Player, DancingDervishState> DancingDervishStates = new();

    /// <summary>Whether the player currently has Dancing Dervishes manifested (weapons disabled, Onslaught granted).</summary>
    public static bool DancingDervishManifested(Player player) =>
        DancingDervishStates.TryGetValue(player, out _);

    internal static IEnumerable<UtilityFlasks.Source> DancingDervishOnslaughtSources(Player player, Func<uint, int> character) =>
        DancingDervishManifested(player) && ItemsFor(player).Onslaught is { } onslaught
            ? UtilityFlasks.OnslaughtSources(onslaught,
                Math.Max(0, 1 + character(Stat.OnslaughtEffectPlusPct) / 100.0)) : [];
    internal static void ApplyDancingDervishStats(Player player, StatMap stats)
    {
        if (!DancingDervishManifested(player)) return;
        stats[Stat.DisableWeapons] = 1;
    }

    const string DancingDervishFallbackBaseId = "Metadata/Items/Weapons/TwoHandWeapons/TwoHandSwords/TwoHandSword15";
    const string DancingDervishFallbackVisualId = "UniqueTwoHandSword9";
    const double DancingDervishFollowDistance = 25.0;
    static readonly byte[] DancingDervishWeaponRows =
    [
        PlayerInventories.Weapon1, PlayerInventories.Offhand1,
        PlayerInventories.Weapon2, PlayerInventories.Offhand2,
    ];

    static PlayerSkillSource? FindDancingDervishSourceLocked(Player player) =>
        PlayerSkillSourcesLocked(player).FirstOrDefault(s => s.Active
            && s.WornGrant is { } grant && grant.EffectId == ManifestDancingDervishesEffect
            && !IsInactive(player, grant.Host));

    // UniqueAnimatedWeapon uses AnimatedItemDedicated.ao (no base drawcalls) with empty MonsterVarieties weapons:
    // the client renders the sword solely from its Inventories slot 0 and picks its TwoHandSword stance from 0x02bc.
    internal static IReadOnlyList<VisibleItem>? DancingDervishLooks(Player player, PlayerSkillSource source)
    {
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        Item? weapon = null;
        if (source.WornGrant is { Host: > 0 } grant)
        {
            foreach (byte row in DancingDervishWeaponRows)
            {
                foreach (var entry in items.Items(row))
                    if (entry.Id == grant.Host) { weapon = entry.Item; break; }
                if (weapon is not null) break;
            }
        }
        weapon ??= items.Items(PlayerInventories.Weapon1).FirstOrDefault()?.Item;

        var type = weapon is not null ? catalog.ByHash(weapon.TypeHash) : null;
        ushort visual = weapon is not null && catalog.IsVisual(weapon.VisualIdentity)
            ? weapon.VisualIdentity
            : type is not null ? type.VisualIdentity : (ushort)0;

        if (type is null || type.Stance == 0xff || visual == 0)
        {
            type = catalog.Find(DancingDervishFallbackBaseId);
            visual = catalog.Visual(DancingDervishFallbackVisualId) ?? type?.VisualIdentity ?? 0;
        }
        if (type is null || visual == 0) return null;

        byte itemType = type.ClassRow is >= 0 and < 255 ? (byte)(type.ClassRow + 1) : (byte)1;
        var look = new VisibleItem(0, visual, type.Stance, itemType);
        if (weapon?.SkinTransferSource is { } skin && catalog.ByHash(skin.TypeHash) is { } skinType)
        {
            ushort skinVisual = catalog.IsVisual(skin.VisualIdentity)
                ? skin.VisualIdentity
                : skinType.VisualIdentity;
            if (skinVisual != 0) look = look with { SkinVisual = skinVisual };
        }
        return [look];
    }

    // S-415 (ManifestDancingDervishes): manifests 2 Dancing Dervishes on Rampage, disables weapons,
    // and grants 25% Rampage kill on Rare/Unique hits to sustain Rampage.
    internal static async Task AdvanceDancingDervishes(Player player, double now)
    {
        if (!CurrentRampageWork || player.Closed || player.LeavingArea || player.Paused) return;
        var source = FindDancingDervishSourceLocked(player);
        bool rampageReady = player.Rampage.Current.Active && player.Rampage.Current.Stacks >= DancingDervishMinTierKills;

        if (source is null || !rampageReady || player.PlayerLife == 0 || InTown(player))
        {
            await DespawnDancingDervishes(player);
            return;
        }

        DancingDervishState? state = null;
        if (DancingDervishStates.TryGetValue(player, out var existing))
        {
            if (existing.Epoch == player.RampageWorld.Epoch && ReferenceEquals(existing.Area, player.Area))
                state = existing;
            else
                await DespawnDancingDervishes(player);
        }

        // Clean any dead/missing dervish IDs
        if (state is not null && state.ActorIds.RemoveAll(id =>
            {
                if (player.Area.Monsters.TryGetValue(id, out var m) && !m.Dead) return false;
                player.MinionOrigins.TryRemove(id, out _);
                return true;
            }) > 0)
        {
            MarkPlayerStats(player, PlayerStatStep.Sources);
            MarkPlayerStats(player, PlayerStatStep.Golems);
        }

        if (state is null || state.ActorIds.Count == 0)
        {
            if (Monsters.Find(DancingDervishVarietyId) is not { Supported: true } variety) return;
            int extraCopies = 1; // The Dancing Dervish manifests 2 Dervishes (1 base + 1 ManifestExtraDancingDervishCopiesUnique__1_)
            int count = 1 + extraCopies;
            var origin = player.Walk.Position(now);
            byte level = (byte)Math.Clamp(player.Pools.Level, 1, 100);
            uint life = (uint)Math.Max(1, Monsters.BaseLife(variety, level) ?? 100);
            var looks = DancingDervishLooks(player, source);
            var created = new List<uint>(count);

            for (int i = 0; i < count; i++)
            {
                int ox = origin.X + (i == 0 ? 5 : -5);
                int oy = origin.Y + (i == 0 ? 3 : -3);
                if (!player.Layout.WalkableFor(ox, oy, 0)) (ox, oy) = origin;
                uint id = await SpawnMonster(player, variety, level, MonsterRarity.Normal,
                    ox, oy, friendly: true, log: false, scripted: true, nonBlocking: true,
                    placement: MonsterPlacement.Established,
                    movement: new MonsterMovement { SpeedFactor = 1.3, ThroughBodies = true },
                    ownedLooks: looks,
                    shape: m => m with { IsMinion = true },
                    ownedCurrent: () => CurrentRampageWork && !player.Closed && !player.LeavingArea && player.PlayerLife > 0,
                    owned: (_, actor) =>
                    {
                        actor.NoRewards = true;
                        actor.EntranceGrace = true;
                        actor.Life = life;
                        actor.MaxLife = life;
                    });
                if (id != 0) created.Add(id);
            }

            if (created.Count > 0)
            {
                state = new DancingDervishState(player.Area, player.RampageWorld.Epoch) { NextAttackAt = now };
                state.ActorIds.AddRange(created);
                DancingDervishStates.AddOrUpdate(player, state);
                DancingDervishEquipmentChanged(player);
            }
            else if (state is not null)
                await DespawnDancingDervishes(player);
            return;
        }

        if (now < state.NextAttackAt) return;
        List<(uint ActorId, byte[] Packet)>? moves = null;
        using (ProjectileMutation(player, advance: false))
        {
            if (!CurrentRampageWork || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
            var gemNow = SupportedSkill(player, source.Id);
            var playerStats = CharacterPlayerStats(player);
            long attackSpeedPct = (long)gemNow.Stats.GetValueOrDefault(Stat.AttackSpeedPlusPct, 25)
                + playerStats.GetValueOrDefault(Stat.MinionAttackSpeedPlusPct);
            int damagePct = gemNow.Stats.GetValueOrDefault(Stat.AttackDamagePlusPct, 110);
            int rareRampageChance = gemNow.Stats.GetValueOrDefault(Stat.MinionGrantsRampageKillToParentOnHittingRareOrUniqueEnemyPct, 25);
            double interval = Math.Max(0.25, 0.75 / Math.Max(0.2, 1 + attackSpeedPct / 100.0));
            state.NextAttackAt = now + interval;

            int Get(uint key) => playerStats.GetValueOrDefault(key);
            var conversion = new DamageConversion()
                .AddGlobal(DamageType.Physical, DamageType.Fire, Get(Stat.MinionBasePhysicalDamagePctToConvertToFire))
                .AddGlobal(DamageType.Physical, DamageType.Cold, Get(Stat.MinionBasePhysicalDamagePctToConvertToCold))
                .AddGlobal(DamageType.Physical, DamageType.Lightning, Get(Stat.MinionBasePhysicalDamagePctToConvertToLightning))
                .AddGlobal(DamageType.Physical, DamageType.Chaos, Get(Stat.MinionBasePhysicalDamagePctToConvertToChaos))
                .AddGain(DamageType.Physical, DamageType.Cold, Get(Stat.MinionPhysicalDamagePctToAddAsCold));
            double minionMult = RampageMinionDamageFactor(playerStats) * Math.Max(0.1, 1 + damagePct / 100.0);
            var rng = AreaRng(player);

            foreach (uint actorId in state.ActorIds.ToArray())
            {
                if (!player.Area.Monsters.TryGetValue(actorId, out var actor) || actor.Dead) continue;
                var from = actor.Walk.Position(now);
                var target = player.Area.Monsters
                    .Where(p => p.Value.Hostile && !p.Value.Dead && p.Value.Life > 0 && !p.Value.Invulnerable
                        && p.Value.OwnerId is null && MonsterFlight.IsMeleeReachable(p.Value))
                    .OrderBy(p => Dist(from, p.Value.Walk.Position(now)))
                    .FirstOrDefault();
                if (target.Value is null)
                {
                    var ownerAt = player.Walk.Position(now);
                    if (Dist(from, ownerAt) > DancingDervishFollowDistance)
                    {
                        actor.Walk.Order(ownerAt.X, ownerAt.Y, now);
                        (moves ??= []).Add((actorId, InstanceProtocol.ActionStarted(actorId, from.X, from.Y,
                            ownerAt.X, ownerAt.Y, 0x2909, 0xffff, player.MonsterOrderFlags)));
                    }
                    continue;
                }
                var to = target.Value.Walk.Position(now);
                if (Dist(from, to) > DancingDervishAttackRange)
                {
                    actor.Walk.Order(to.X, to.Y, now);
                    (moves ??= []).Add((actorId, InstanceProtocol.ActionStarted(actorId, from.X, from.Y,
                        to.X, to.Y, 0x2909, 0xffff, player.MonsterOrderFlags)));
                    continue;
                }

                actor.Walk.Order(from.X, from.Y, now);
                (moves ??= []).Add((actorId, InstanceProtocol.ActionStartedNow(actorId, from.X, from.Y,
                    to.X, to.Y, actor.Attack?.SkillId ?? SkillCatalog.FirstSkillId, 0xffff, player.MonsterOrderFlags, target.Key)));

                var baseDmg = actor.Variety is { } v ? Monsters.BaseDamage(v, actor.Level) ?? (20, 35) : (20, 35);
                var packet = conversion.Apply(DamagePacket.Of(DamageType.Physical, baseDmg.Item1, baseDmg.Item2)).Scale(minionMult);
                var rolled = packet.Roll(rng);
                if (playerStats.GetValueOrDefault(Stat.MinionDealNoNonColdDamage) != 0)
                    rolled = ColdOnlyMinionHit(rolled);
                var (damage, _, resisted, takenRules) = ResolveMonsterHit(target.Value, rolled,
                    critical: false, attack: true, now, HitResistMods(playerStats, null), default, false, rng,
                    trapOrMine: false, spell: false);
                int chaos = MonsterHitChaosDamage(target.Value, resisted, spell: false, now, damage, takenRules);
                // Use the summon for part direction without changing which owner-hit effects apply.
                if (ApplyMonsterHitCoreLocked(player, target.Value, damage, null, playerStats, allyAt: null,
                    cull: Cull.Of(null, gemNow.Stats, false, spell: false).WithAllyCull(MinionCullLocked(player, null, from, now)),
                    cullPlayer: null, chaosDamage: chaos, partOrigin: from) is { } accepted)
                    CommitAcceptedHitLocked(player, target.Key, target.Value, accepted, damage, now, ManifestDancingDervishesEffect,
                        playerKill: false, skill: gemNow.Stats, killerId: actorId);

                if (target.Value.Rarity is MonsterRarity.Rare or MonsterRarity.Unique
                    && rareRampageChance > 0 && rng.Next(100) < rareRampageChance)
                {
                    player.Rampage.MeleeHit(now, enabled: true, alive: player.PlayerLife > 0,
                        active: RampageActive(player), melee: true, hostile: true,
                        durationIncreasePct: MapModsOf(player)?.Get(Stat.MapRampageTimePlusPct) ?? 0);
                }
            }
        }
        if (moves is not null)
            foreach (var (actorId, packet) in moves)
                await SendWorldRecord(player, actorId, packet, null);
    }

    static void DancingDervishEquipmentChanged(Player player)
    {
        InvalidatePlayerStatSources(player);
        MarkPlayerStats(player, PlayerStatStep.Golems);
        MarkPlayerStats(player, PlayerStatStep.Auras);
        MarkPlayerStats(player, PlayerStatStep.Onslaught);
        if (!player.Closed && !player.LeavingArea && player.PlayerLife > 0) RecomputePoolsAndSpeed(player);
    }

    static int LivingDancingDervishes(Player player)
    {
        if (!DancingDervishStates.TryGetValue(player, out var state) || !ReferenceEquals(state.Area, player.Area)
            || player.StandingRampageWorld?.Epoch != state.Epoch) return 0;
        int count = 0;
        foreach (uint id in state.ActorIds)
            if (state.Area.Monsters.TryGetValue(id, out var actor) && !actor.Dead && actor.Life > 0)
                count++;
        return count;
    }

    internal static void ClearDancingDervishes(Player player)
    {
        if (!DancingDervishStates.TryGetValue(player, out var state)) return;
        DancingDervishStates.Remove(player);
        foreach (uint id in state.ActorIds)
        {
            if (state.Area.Monsters.Remove(id, out var actor)) actor.Dead = true;
            player.MinionOrigins.TryRemove(id, out _);
        }
        state.ActorIds.Clear();
        DancingDervishEquipmentChanged(player);
    }

    internal static void ClearAllDancingDervishes()
    {
        foreach (var (player, _) in DancingDervishStates) ClearDancingDervishes(player);
    }

    internal static async Task DespawnDancingDervishes(Player player)
    {
        if (!DancingDervishStates.TryGetValue(player, out var state)) return;
        DancingDervishStates.Remove(player);
        uint[] ids = [.. state.ActorIds];
        state.ActorIds.Clear();
        DancingDervishEquipmentChanged(player);
        bool sameArea = ReferenceEquals(player.Area, state.Area);
        foreach (uint id in ids)
        {
            if (state.Area.Monsters.Remove(id, out var actor)) actor.Dead = true;
            player.MinionOrigins.TryRemove(id, out _);
            if (sameArea)
                await SendWorldRemoval(player, id, $"0x02bd dancing dervish 0x{id:x} despawned");
        }

    }
}
