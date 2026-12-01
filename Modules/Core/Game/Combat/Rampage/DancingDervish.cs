using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    public const string ManifestDancingDervishesEffect = "ManifestDancingDervishes";
    public const string DancingDervishVarietyId = "Metadata/Monsters/AnimatedItem/UniqueAnimatedWeapon";
    const int DancingDervishMinTierKills = 15;
    const double DancingDervishAttackRange = 18.0;

    sealed class DancingDervishState(long epoch)
    {
        public readonly long Epoch = epoch;
        public readonly List<uint> ActorIds = [];
        public double NextAttackAt;
    }

    static readonly RuleTable<Player, DancingDervishState> DancingDervishStates = new();

    /// <summary>Whether the player currently has Dancing Dervishes manifested (weapons disabled, Onslaught granted).</summary>
    public static bool DancingDervishManifested(Player player) =>
        DancingDervishStates.TryGetValue(player, out var state) && state.ActorIds.Count > 0;

    /// <summary>Active Dancing Dervish count currently manifested for <paramref name="player"/>.</summary>
    public static int DancingDervishCount(Player player) =>
        DancingDervishStates.TryGetValue(player, out var state) ? state.ActorIds.Count : 0;

    internal static void ApplyDancingDervishStats(Player player, StatMap stats)
    {
        if (!DancingDervishManifested(player)) return;
        stats[Stat.DisableWeapons] = 1;
        stats[Stat.AttackSpeedPlusPct] = stats.GetValueOrDefault(Stat.AttackSpeedPlusPct) + 20;
        stats[Stat.BaseCastSpeedPlusPct] = stats.GetValueOrDefault(Stat.BaseCastSpeedPlusPct) + 20;
        stats[Stat.BaseMovementVelocityPlusPct] = stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct) + 20;
    }

    static PlayerSkillSource? FindDancingDervishSourceLocked(Player player) =>
        PlayerSkillSourcesLocked(player).FirstOrDefault(s => s.Active
            && s.WornGrant is { } grant && grant.EffectId == ManifestDancingDervishesEffect
            && !IsInactive(player, grant.Host));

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

        var state = DancingDervishStates.TryGetValue(player, out var existing) && existing.Epoch == player.RampageWorld.Epoch
            ? existing : null;

        // Clean any dead/missing dervish IDs
        if (state is not null)
            state.ActorIds.RemoveAll(id => !player.Area.Monsters.TryGetValue(id, out var m) || m.Dead);

        if (state is null || state.ActorIds.Count == 0)
        {
            if (Monsters.Find(DancingDervishVarietyId) is not { Supported: true } variety) return;
            var gem = SupportedSkill(player, source.Id);
            int extraCopies = 1; // The Dancing Dervish manifests 2 Dervishes (1 base + 1 ManifestExtraDancingDervishCopiesUnique__1_)
            int count = 1 + extraCopies;
            var origin = player.Walk.Position(now);
            byte level = (byte)Math.Clamp(player.Pools.Level, 1, 100);
            uint life = (uint)Math.Max(1, Monsters.BaseLife(variety, level) ?? 100);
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
                state = new DancingDervishState(player.RampageWorld.Epoch) { NextAttackAt = now };
                state.ActorIds.AddRange(created);
                DancingDervishStates.AddOrUpdate(player, state);
                MarkPlayerStats(player, PlayerStatStep.Auras);
            }
            return;
        }

        if (now < state.NextAttackAt) return;
        var gemNow = SupportedSkill(player, source.Id);
        int attackSpeedPct = gemNow.Stats.GetValueOrDefault(Stat.AttackSpeedPlusPct, 25);
        int damagePct = gemNow.Stats.GetValueOrDefault(Stat.AttackDamagePlusPct, 110);
        int rareRampageChance = gemNow.Stats.GetValueOrDefault(Stat.MinionGrantsRampageKillToParentOnHittingRareOrUniqueEnemyPct, 25);
        double interval = Math.Max(0.25, 0.75 / Math.Max(0.2, 1 + attackSpeedPct / 100.0));
        state.NextAttackAt = now + interval;

        var playerStats = CharacterPlayerStats(player);
        double minionMult = RampageMinionDamageFactor(playerStats) * Math.Max(0.1, 1 + damagePct / 100.0);
        var rng = AreaRng(player);

        foreach (uint actorId in state.ActorIds.ToArray())
        {
            if (!player.Area.Monsters.TryGetValue(actorId, out var actor) || actor.Dead) continue;
            var from = actor.Walk.Position(now);
            var target = player.Area.Monsters
                .Where(p => p.Value.Hostile && !p.Value.Dead && p.Value.Life > 0 && !p.Value.Invulnerable && p.Value.OwnerId is null)
                .OrderBy(p => Dist(from, p.Value.Walk.Position(now)))
                .FirstOrDefault();
            if (target.Value is null) continue;
            var to = target.Value.Walk.Position(now);
            if (Dist(from, to) > DancingDervishAttackRange)
            {
                actor.Walk.Order(to.X, to.Y, now);
                await SendWorldRecord(player, actorId, InstanceProtocol.ActionStarted(actorId, from.X, from.Y,
                    to.X, to.Y, 0x2909, 0xffff, player.MonsterOrderFlags), null);
                continue;
            }

            var baseDmg = actor.Variety is { } v ? Monsters.BaseDamage(v, actor.Level) ?? (20, 35) : (20, 35);
            var packet = DamagePacket.Of(DamageType.Physical, baseDmg.Item1, baseDmg.Item2).Scale(minionMult);
            var (damage, _, resisted, takenRules) = ResolveMonsterHit(target.Value, packet.Roll(rng),
                critical: false, attack: true, now, HitResistMods(playerStats, null), default, false, rng,
                trapOrMine: false, spell: false);
            int chaos = MonsterHitChaosDamage(target.Value, resisted, spell: false, now, damage, takenRules);
            if (ApplyTypedMonsterHitLocked(player, target.Value, damage, chaos, playerStats: playerStats) is { } accepted)
                CommitAcceptedHitLocked(player, target.Key, target.Value, accepted, damage, now, ManifestDancingDervishesEffect,
                    playerKill: false, skill: gemNow.Stats);

            if (target.Value.Rarity is MonsterRarity.Rare or MonsterRarity.Unique
                && rareRampageChance > 0 && rng.Next(100) < rareRampageChance)
            {
                player.Rampage.MeleeHit(now, enabled: true, alive: player.PlayerLife > 0,
                    active: RampageActive(player), melee: true, hostile: true);
            }
        }
    }

    internal static async Task DespawnDancingDervishes(Player player)
    {
        if (!DancingDervishStates.TryGetValue(player, out var state)) return;
        DancingDervishStates.Remove(player);
        uint[] ids = [.. state.ActorIds];
        state.ActorIds.Clear();
        foreach (uint id in ids)
        {
            if (player.Area.Monsters.Remove(id, out var actor)) actor.Dead = true;
            await SendWorldRemoval(player, id, $"0x02bd dancing dervish 0x{id:x} despawned");
        }
        if (ids.Length > 0) MarkPlayerStats(player, PlayerStatStep.Auras);
    }
}
