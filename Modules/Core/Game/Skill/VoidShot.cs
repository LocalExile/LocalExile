using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string VoidShotEffect = "VoidShot";
    // BuffDefinitions row 33 (void_arrow, ShowCount=1, Visual=46).
    public const ushort VoidArrowBuffRow = 33;

    sealed class VoidArrowState
    {
        public int Held;
        public int Maximum;
        public double IntervalSeconds;
        public double LastAccruedAt = double.NegativeInfinity;
        public object? Area;
    }

    static readonly RuleTable<Player, VoidArrowState> VoidArrowStates = new();

    static int ReconcileVoidArrows(Player player, IReadOnlyDictionary<uint, int> stats, double now,
        bool scheduleStatChange = false, bool schedulePresentation = false)
    {
        int max = Math.Max(0, stats.GetValueOrDefault(Stat.MaximumVoidArrows));
        int intervalMs = stats.GetValueOrDefault(Stat.GrantVoidArrowEveryXMs);
        if (max <= 0 || intervalMs <= 0 || player.PlayerLife == 0 || InTown(player))
        {
            if (VoidArrowStates.TryGetValue(player, out var existing))
            {
                existing.Held = 0;
                existing.Maximum = 0;
                existing.IntervalSeconds = 0;
                existing.LastAccruedAt = double.NegativeInfinity;
            }
            return 0;
        }

        double interval = intervalMs / 1000d;
        var state = VoidArrowStates.GetOrCreateValue(player);
        if (!ReferenceEquals(state.Area, player.Area) || state.Maximum <= 0 || !double.IsFinite(state.LastAccruedAt))
        {
            state.Area = player.Area;
            state.Held = 0;
            state.Maximum = max;
            state.IntervalSeconds = interval;
            state.LastAccruedAt = now;
        }
        else
        {
            state.Maximum = max;
            state.IntervalSeconds = interval;
            if (state.Held > max) state.Held = max;
            if (state.Held < max && now >= state.LastAccruedAt + interval)
            {
                int gained = (int)Math.Floor((now - state.LastAccruedAt) / interval);
                if (gained > 0)
                {
                    state.Held = Math.Min(max, state.Held + gained);
                    state.LastAccruedAt = state.Held >= max ? now : state.LastAccruedAt + gained * interval;
                }
            }
        }

        if (state.Held < max)
        {
            double remaining = Math.Max(0.05, state.LastAccruedAt + interval - now);
            if (scheduleStatChange) StatsChangeIn(remaining);
            if (schedulePresentation) PresentIn(player, remaining);
        }
        return state.Held;
    }

    /// <summary>Inspects the player's current Void Arrow charge count at <paramref name="now"/>.</summary>
    public static int CurrentVoidArrowCount(Player player, double now) =>
        ReconcileVoidArrows(player, CharacterPlayerStats(player), now);

    static void ApplyVoidArrowStats(Player player, StatMap stats)
    {
        int held = ReconcileVoidArrows(player, stats, AreaTime(player), scheduleStatChange: true);
        if (held > 0) stats[Stat.CurrentVoidArrows] = held;
    }

    static Task SendVoidArrows(Player player) =>
        SendWorldRecords(player, player.Id, () => VoidArrowPresentationRecords(player));

    static byte[][]? VoidArrowPresentationRecords(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.RageRetired) return null;
        int held = ReconcileVoidArrows(player, CharacterPlayerStats(player), AreaTime(player), schedulePresentation: true);
        if (held <= 0)
            player.Area.Buffs.Clear(player.Id, VoidArrowBuffRow, player.Id);
        else
            player.Area.Buffs.Keep(player.Id, new(VoidArrowBuffRow, player.Id,
                Stacks: (ushort)Math.Clamp(held, 0, ushort.MaxValue)));
        return null;
    }

    // Voidfletcher: when you fire an arrow with a Bow attack while holding at least 1 Void Arrow, consume 1 Void Arrow
    // and trigger Void Shot toward the aim point (50% physical converted to cold, +100% more area damage).
    static void TriggerVoidShotOnBowAttackLocked(Player player, ushort driverSkill, int driverEffect, (int X, int Y) aim, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player))
            return;
        if (!WeaponProfileFor(player, activeSet: true).Bow) return;
        if (driverEffect >= 0 && SkillsFor(player).EffectId(driverEffect) == VoidShotEffect) return;

        using var mutation = ProjectileMutation(player, advance: false);
        var session = ProjectilesFor(player);
        if (!session.Active) return;

        var source = PlayerSkillSourcesLocked(player).FirstOrDefault(s => s.Active && s.Id != driverSkill
            && s.WornGrant is { EffectId: VoidShotEffect } grant && !IsInactive(player, grant.Host));
        if (source is null) return;

        var playerStats = CharacterPlayerStats(player);
        int held = ReconcileVoidArrows(player, playerStats, now);
        if (held <= 0) return;

        var gem = SupportedSkill(player, source.Id);
        int chance = gem.Stats.GetValueOrDefault(Stat.TriggerOnSkillUsePctIfYouHaveAVoidArrow);
        if (chance <= 0 || GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null)
            return;
        if (!RandomRolls.Chance(chance, 100, AreaRng(player))) return;

        // Consume one Void Arrow and restart accrual timer if we were capped.
        var state = VoidArrowStates.GetOrCreateValue(player);
        bool wasFull = state.Held >= state.Maximum;
        state.Held = Math.Max(0, state.Held - 1);
        if (wasFull) state.LastAccruedAt = now;
        MarkPlayerStats(player, PlayerStatStep.SpiritCharges);
        PresentStats(player);

        ApplyWeaponAreaTriggerHitLocked(player, session, source.Id, gem, aim, baseRadius: 18, now,
            AttackHand.Main, "Void Shot");

        var action = InstanceProtocol.InstantAction(player.Id, source.Id, aim.X, aim.Y,
            sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        session.Enqueue(() => SendWorldRecord(player, player.Id, action, "0x01ce Void Shot triggered on bow attack"));
    }

    // Shared attack-damage area hit helper for item-triggered attack payloads (Void Shot, Tentacle Whip, Fiery Impact).
    internal static int ApplyWeaponAreaTriggerHitLocked(Player player, ProjectileSession session, ushort skillId,
        SupportedGem gem, (int X, int Y) centre, int baseRadius, double now, AttackHand hand, string label,
        bool useSkillCoefficients = false) =>
        ApplyWeaponAreaTriggerHitsLocked(player, session, skillId, gem, [centre], baseRadius, now, hand, label,
            useSkillCoefficients);

    static int ApplyWeaponAreaTriggerHitsLocked(Player player, ProjectileSession session, ushort skillId,
        SupportedGem gem, ReadOnlySpan<(int X, int Y)> centres, int baseRadius, double now, AttackHand hand,
        string label, bool useSkillCoefficients = false)
    {
        var playerStats = CharacterPlayerStats(player);
        var combined = MergeSkillStats(playerStats, gem.Stats);
        int Get(uint stat) => GolemStat(combined, stat);
        var weapon = hand == AttackHand.Off
            ? WeaponIn(player, ActiveOffHand(player)) ?? WeaponFor(player)
            : WeaponFor(player);
        var baseDamage = weapon.HitDamage(playerStats);
        if (useSkillCoefficients)
        {
            var coefficients = SkillsFor(player).DamageCoefficients(gem.Effect, gem.Level);
            baseDamage = SupportedAttackDamage.Raw(weapon, Get, new(0), coefficients.Base, coefficients.Added, melee: true);
        }
        if (baseDamage.IsZero) return 0;

        int radius = SkillRadius(player, baseRadius, gem.Stats, spell: false, gem.Effect, playerStats);
        var conversion = DamageStats.Conversion(combined, Stats, attack: true);
        var modifiers = gem.Supports.SelectMany(s => s.Stats)
            .Where(s => player.PlayerLife == 0 || s.Key != Stat.CastOnDeathDamagePlusPctFinalWhileDead)
            .Select(s => (s.Key, s.Value)).ToList();
        var types = Supports.Of(gem.Effect)?.Types.ToHashSet() ?? [];
        var packet = PlayerHitDamage.Resolve(baseDamage, Get, conversion,
            spell: false, area: true, projectile: SkillsFor(player).HasType(gem.Effect, "Projectile"),
            supportModifiers: modifiers, skillTypes: types);
        int areaMorePct = gem.Stats.GetValueOrDefault(Stat.ActiveSkillAreaDamagePlusPctFinal);
        if (areaMorePct != 0) packet = packet.Scale(Math.Max(0, 1 + areaMorePct / 100d));
        if (packet.IsZero) return 0;

        var rng = AreaRng(player);
        var hitRolls = HitRollsFor(playerStats).ForSkill(gem.Stats.GetValueOrDefault, spell: false,
            elementalSkill: IsElementalSkill(player, gem.Effect), area: true);
        var mods = HitResistMods(playerStats, gem.Stats);
        var penetration = Penetration.Of(playerStats, Stats, false, gem.Stats);
        var criticalRoll = CaptureSkillCriticalRoll(player, skillId);
        int critChance = SupportedCriticalChanceFor(player, gem, release: false, extraIncrease: 0,
            weaponCritical: hand == AttackHand.Off ? HandWeaponCritical(player, hand) : null, extraBaseCrit: 0, caster: playerStats);
        int baseCritMult = SupportedCriticalMultiplier(player, gem, weapon, playerStats, hand);
        int hits = 0;

        foreach (var centre in centres)
        {
            foreach (var (id, monster) in player.Area.MonstersNear(centre, radius).ToArray())
            {
                if (monster is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, OwnerId: null }
                    || MonsterAsleep(player, id) || Dist(monster.Walk.Position(now), centre) > radius
                    || !MonsterPresent(player, id, monster))
                    continue;

                if (ApplyItemHitLocked(player, id, monster, now, playerStats, gem, true, critChance,
                    baseCritMult, criticalRoll, hitRolls, packet, mods, penetration, rng, out int damage) is not { } accepted)
                    continue;
                if (accepted.StageStarts)
                {
                    CommitProjectileBossStage(session, id, monster, session.Runtime.Now);
                    accepted = accepted with { StageStarts = false };
                }
                CommitAcceptedHitLocked(player, id, monster, accepted, damage, now, label, playerKill: true, skill: gem.Stats);
                hits++;
            }
        }
        return hits;
    }
}
