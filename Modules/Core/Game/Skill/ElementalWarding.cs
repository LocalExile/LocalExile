using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string ElementalWardingEffect = "ElementalWarding";
    // BuffDefinitions row 1114 (elemental_warding_buff, Stats=['immune_to_curses'], Visual=868).
    public const ushort ElementalWardingBuffRow = 1114;

    sealed class ElementalWardingState
    {
        public double ImmuneUntil = double.NegativeInfinity;
        public ulong Generation;
    }

    static readonly RuleTable<Player, ElementalWardingState> ElementalWardingStates = new();

    /// <summary>Whether the player currently holds Elemental Warding's curse-immunity buff.</summary>
    public static bool ElementalWardingImmunityActive(Player player, double now) =>
        player.PlayerLife > 0
        && ElementalWardingStates.TryGetValue(player, out var state)
        && state.ImmuneUntil > now;

    internal static void ClearElementalWarding(Player player)
    {
        if (!ElementalWardingStates.TryGetValue(player, out var state)) return;
        state.Generation++;
        state.ImmuneUntil = double.NegativeInfinity;
        ElementalWardingStates.Remove(player);
        player.Area?.Buffs.Clear(player.Id, ElementalWardingBuffRow, player.Id);
        MarkPlayerStats(player, PlayerStatStep.Sources);
        MarkPlayerStats(player, PlayerStatStep.SelfVulnerability);
    }

    internal static void ClearAllElementalWarding()
    {
        foreach (var (player, _) in ElementalWardingStates) ClearElementalWarding(player);
    }

    /// <summary>Whether the player is currently affected by at least one active curse (not merely an enemy being cursed).</summary>
    public static bool PlayerIsCursedAt(Player player, double now)
    {
        if (DebuffsOf.TryGetValue(player, out var set) && ReferenceEquals(set.Area, player.Layout))
        {
            foreach (var debuff in set.Active)
                if (debuff.Until > now && IsPlayerCurseRow(debuff.Row))
                    return true;
        }
        return false;
    }

    static void ClearPlayerCursesForWardingLocked(Player player)
    {
        if (!DebuffsOf.TryGetValue(player, out var set) || !ReferenceEquals(set.Area, player.Layout)) return;
        List<PlayerDebuff>? removed = null;
        for (int i = set.Active.Count - 1; i >= 0; i--)
        {
            var debuff = set.Active[i];
            if (!IsPlayerCurseRow(debuff.Row)) continue;
            (removed ??= []).Add(debuff);
            set.Active.RemoveAt(i);
            set.ActiveCurses.Remove(debuff.Row);
        }
        if (removed is null) return;
        foreach (var debuff in removed)
            player.Area.Buffs.Clear(player.Id, debuff.Row, debuff.Caster);
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    // Geofri's Devotion: "Trigger Level 20 Elemental Warding when you Hit an Enemy while Cursed" (melee hit only,
    // 1000 ms cooldown, removes curses, grants 3s curse immunity, and fires a 17-projectile elemental nova).
    internal static bool ReleaseElementalWardingLocked(Player player, ProjectileSession session, ushort skillId,
        uint hostId, (int X, int Y) hitAt, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player) || !session.Active)
            return false;
        if (IsInactive(player, hostId) || !PlayerIsCursedAt(player, now)) return false;

        var gem = SupportedSkill(player, skillId);
        if (gem.WornGrant is not { EffectId: ElementalWardingEffect } grant || grant.Host != hostId) return false;
        int chance = gem.Stats.GetValueOrDefault(Stat.CastOnMeleeHitIfCursedPct);
        if (chance <= 0 || GemSkillInstanceDisabled(player, gem.Effect, skillId, triggered: true) is not null)
            return false;
        if (!RandomRolls.Chance(chance, 100, AreaRng(player))) return false;

        var cooldown = CooldownForSkill(player, skillId);
        if (cooldown is not null)
        {
            if (!TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { }, out var ticket,
                    null, true, null, skillId, null, reserveAttack: false, triggered: true, advanceProjectiles: false,
                    cooldownAt: now)
                || ticket?.TryExecute(player, gem.Effect) != true)
                return false;
            ticket.CommitNativeUse(player, skillId, synchronizeProgress: true);
            session.Enqueue(() => SendNativeCooldownRefresh(player));
        }

        var playerStats = CharacterPlayerStats(player);
        double duration = SkillDurationModifiers.Seconds(gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            playerStats.GetValueOrDefault, gem.Stats.GetValueOrDefault);
        if (duration > 0)
        {
            ClearPlayerCursesForWardingLocked(player);
            var state = ElementalWardingStates.GetOrCreateValue(player);
            state.ImmuneUntil = Math.Max(state.ImmuneUntil, now + duration);
            ulong gen = ++state.Generation;
            player.Area.Buffs.Set(player.Id, new(ElementalWardingBuffRow, player.Id, skillId,
                U68: Buff.Seconds(duration)));
            MarkPlayerStats(player, PlayerStatStep.Sources);
            MarkPlayerStats(player, PlayerStatStep.SelfVulnerability);
            var area = player.Area;
            AfterSeconds(player, duration + 0.05, () =>
            {
                if (!CurrentGameWork || state.Generation != gen || player.Closed || !ReferenceEquals(player.Area, area)) return;
                using (ProjectileMutation(player, advance: false))
                {
                    if (state.Generation != gen || !ReferenceEquals(player.Area, area)) return;
                    area.Buffs.Clear(player.Id, ElementalWardingBuffRow, player.Id);
                }
                MarkPlayerStats(player, PlayerStatStep.Sources);
                MarkPlayerStats(player, PlayerStatStep.SelfVulnerability);
            });
        }

        // Convert 100% of spell base physical damage to a chosen element (Fire / Cold / Lightning) per nova trigger.
        var rng = AreaRng(player);
        var chosenElement = rng.Next(3) switch
        {
            0 => DamageType.Fire,
            1 => DamageType.Cold,
            _ => DamageType.Lightning,
        };
        int minPhys = gem.Stats.GetValueOrDefault(Stat.SpellMinimumBasePhysicalDamage);
        int maxPhys = gem.Stats.GetValueOrDefault(Stat.SpellMaximumBasePhysicalDamage);
        int convertPct = Math.Clamp(gem.Stats.GetValueOrDefault(Stat.ElementalStrikePhysicalDamagePctToConvert), 0, 100);
        double convMin = minPhys * convertPct / 100d, convMax = maxPhys * convertPct / 100d;
        var basePacket = DamagePacket.Of(chosenElement, convMin, convMax);
        if (convertPct < 100)
            basePacket = basePacket.Add(DamageType.Physical, new(minPhys - convMin, maxPhys - convMax));

        var combined = MergeSkillStats(playerStats, gem.Stats);
        int Get(uint stat) => GolemStat(combined, stat);
        var conversion = DamageStats.Conversion(combined, Stats, attack: null);
        var modifiers = gem.Supports.SelectMany(s => s.Stats)
            .Where(s => player.PlayerLife == 0 || s.Key != Stat.CastOnDeathDamagePlusPctFinalWhileDead)
            .Select(s => (s.Key, s.Value)).ToList();
        var types = Supports.Of(gem.Effect)?.Types.ToHashSet() ?? [];
        var packet = PlayerHitDamage.Resolve(basePacket, Get, conversion,
            spell: true, area: false, projectile: true, supportModifiers: modifiers, skillTypes: types);

        var centre = player.Walk.Position(now);
        int novaReach = 45;
        if (!packet.IsZero)
        {
            var hitRolls = HitRollsFor(playerStats).ForSkill(gem.Stats.GetValueOrDefault, spell: true, elementalSkill: true);
            var mods = HitResistMods(playerStats, gem.Stats);
            var penetration = Penetration.Of(playerStats, Stats, true, gem.Stats);
            var criticalRoll = CaptureSkillCriticalRoll(player, skillId);
            foreach (var (id, monster) in player.Area.MonstersNear(centre, novaReach).ToArray())
            {
                if (monster is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, OwnerId: null }
                    || MonsterAsleep(player, id) || Dist(monster.Walk.Position(now), centre) > novaReach
                    || !MonsterPresent(player, id, monster))
                    continue;
                bool critical = RollCriticalStrike(player, 500, gem.Stats, attack: false, criticalRoll, playerStats);
                var (damage, _, resisted, takenRules) = ResolveMonsterHit(monster,
                    hitRolls.RollWithExtraRolls(packet, rng, hitRolls.DamageExtraRolls), critical: critical, attack: false, now, mods,
                    PenetrationAgainst(player, id, now, penetration),
                    hitRolls.InvertsResistance(rng), rng, trapOrMine: false, spell: true);
                int chaos = MonsterHitChaosDamage(monster, resisted, spell: true, now, damage, takenRules);
                if (ApplyTypedMonsterHitLocked(player, monster, damage, chaos, playerStats: playerStats) is not { } accepted)
                    continue;
                if (accepted.StageStarts)
                {
                    CommitProjectileBossStage(session, id, monster, session.Runtime.Now);
                    accepted = accepted with { StageStarts = false };
                }
                CommitAcceptedHitLocked(player, id, monster, accepted, damage, now, "Elemental Warding", playerKill: true, skill: gem.Stats);
            }
        }

        var action = InstanceProtocol.InstantAction(player.Id, skillId, hitAt.X, hitAt.Y,
            sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        session.Enqueue(() => SendWorldRecord(player, player.Id, action, "0x01ce Elemental Warding triggered on melee hit while cursed"));
        return true;
    }
}
