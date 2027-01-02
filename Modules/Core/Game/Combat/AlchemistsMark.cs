using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryAlchemistsMark = 12211;
    internal const ushort AlchemistsMarkPlayerRow = 2093;
    const int AlchemistGroundBaseRadius = 22;

    static readonly RuleTable<SpawnedMonster, AlchemistMarkCooldowns> MonsterAlchemistMarkTimers = new();

    sealed class AlchemistMarkCooldowns
    {
        public GameArea? Area;
        public double FlaskReady = double.NegativeInfinity, FireReady = double.NegativeInfinity, ChaosReady = double.NegativeInfinity;

        public void SyncArea(GameArea area)
        {
            if (ReferenceEquals(Area, area)) return;
            Area = area;
            FlaskReady = FireReady = ChaosReady = double.NegativeInfinity;
        }
    }

    static readonly RuleTable<Player, AlchemistMarkCooldowns> AlchemistMarkTimers = new();
    static readonly string[] AlchemistsMarkGroundDpsInputs = ["ailment_dps", "mark_pct"];

    sealed class NonUniqueFlaskChargeCooldown
    {
        public GameArea? Area;
        public double ReadyAt = double.NegativeInfinity;
    }

    static readonly RuleTable<Player, NonUniqueFlaskChargeCooldown> NonUniqueFlaskChargeTimers = new();

    internal static double NonUniqueFlaskChargeReadyAtFor(Player player) =>
        NonUniqueFlaskChargeTimers.TryGetValue(player, out var state) && ReferenceEquals(state.Area, player.Area)
            ? state.ReadyAt : double.NegativeInfinity;

    static (int Radius, double Seconds, int FireArt, int CausticArt) AlchemistGroundFor(Player player,
        IReadOnlyDictionary<uint, int> skill, IReadOnlyDictionary<uint, int> caster)
    {
        int radius = skill.GetValueOrDefault(Stat.AlchemistsMarkTotalRadius);
        if (radius <= 0)
            radius = SkillRadius(player, AlchemistGroundBaseRadius, skill, spell: true, SkillsFor(player).EffectRow("AlchemistsMark"), caster);
        double seconds = SkillDurationModifiers.Seconds(skill.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            caster.GetValueOrDefault, skill.GetValueOrDefault);
        return (radius, seconds, skill.GetValueOrDefault(Stat.AlchemistsMarkGroundFireArtVariation),
            skill.GetValueOrDefault(Stat.AlchemistsMarkGroundCausticArtVariation));
    }

    static MonsterCurses.Curse? AlchemistMarkAt(SpawnedMonster target, uint stat, double now)
    {
        if (!target.HasCurses || target.Curses[stat] <= 0) return null;
        MonsterCurses.Curse? best = null;
        int bestValue = 0;
        foreach (var mark in target.Curses.All.Values)
            if (mark.Effect == "AlchemistsMark" && mark.IsActiveAt(now) && mark.Stats.GetValueOrDefault(stat) is var value
                && value > bestValue)
            {
                best = mark;
                bestValue = value;
            }
        return best;
    }

    static void AlchemistChargeOnHitLocked(Player player, SpawnedMonster target, double now)
    {
        const uint stat = Stat.AlchemistsMarkGrantAttackerXFlaskChargesWhenHitOncePer3s;
        if (target is not { Hostile: true, Invulnerable: false } || AlchemistMarkAt(target, stat, now) is not { } mark) return;
        var timers = AlchemistMarkTimers.GetOrCreateValue(player);
        timers.SyncArea(player.Area);
        if (now < timers.FlaskReady) return;
        timers.FlaskReady = now + 3;
        int charges = mark.Stats.GetValueOrDefault(stat);
        EnqueueAlchemistFlaskCharges(player, charges);
    }

    static void EnqueueAlchemistFlaskCharges(Player player, int charges) =>
        ProjectilesFor(player).EnqueueLater(() => player.Closed || player.LeavingArea ? Task.CompletedTask
            : GainFlaskCharges(player, (_, _) => charges, "Alchemist's Mark"));

    static void NonUniqueFlaskChargeOnHitLocked(Player player, SpawnedMonster target,
        IReadOnlyDictionary<uint, int>? playerStats, double now)
    {
        if (player.PlayerLife == 0 || target is not { Hostile: true, Invulnerable: false }
            || target.Rarity == GameServer.Core.Protocol.Instance.MonsterRarity.Unique) return;
        int charges = (playerStats ?? StatSourceValues(player)).GetValueOrDefault(Stat.FlasksGainXChargesOnHitOncePerSecondVsNonUnique);
        if (charges <= 0) return;
        var state = NonUniqueFlaskChargeTimers.GetOrCreateValue(player);
        if (!ReferenceEquals(state.Area, player.Area))
        {
            state.Area = player.Area;
            state.ReadyAt = double.NegativeInfinity;
        }
        if (now < state.ReadyAt) return;
        state.ReadyAt = now + 1;
        EnqueueNonUniqueFlaskCharges(player, charges);
    }

    static void EnqueueNonUniqueFlaskCharges(Player player, int charges) =>
        ProjectilesFor(player).EnqueueLater(() => player.Closed || player.LeavingArea ? Task.CompletedTask
            : GainFlaskCharges(player, (_, _) => charges, "non-unique hit"));

    static void MercenaryAlchemistGroundOnAilmentLocked(Player player, uint sourceId, DamageType type, double now,
        IReadOnlyDictionary<uint, int> victimStats)
    {
        var area = player.Area;
        if (!DebuffsOf.TryGetValue(player, out var debuffs)) return;
        PlayerDebuff? mark;
        lock (debuffs)
        {
            if (!ReferenceEquals(debuffs.GameArea, area)) return;
            if (!debuffs.ActiveCurses.TryGetValue(AlchemistsMarkPlayerRow, out mark)
                || mark.Until <= now
                || !ContainsActiveRef(debuffs, mark))
                mark = StrongestPlayerCurse(debuffs, AlchemistsMarkPlayerRow, now);
            if (mark is null) return;
        }
        if (PlayerUnaffectedByCurse(player, victimStats.GetValueOrDefault, AlchemistsMarkPlayerRow)
            || !area.Monsters.TryGetValue(mark.Caster, out var caster) || !caster.Hostile
            || sourceId != mark.Caster || !area.Monsters.TryGetValue(sourceId, out var source) || !ReferenceEquals(source, caster)
            || !source.Hostile || !source.CanFight(player) || !caster.CanFight(player)
            || MonsterDamageSuppressed(caster, now)) return;
        bool fire = type == DamageType.Fire;
        uint stat = fire ? Stat.AlchemistsMarkIgniterCreatesBurningGroundPctIgniteDamage
            : Stat.AlchemistsMarkPoisonerCreatesCausticGroundPctPoisonDamage;
        int ratio = mark.Stats.GetValueOrDefault(stat);
        if (ratio <= 0) return;
        var timers = MonsterAlchemistMarkTimers.GetOrCreateValue(caster);
        timers.SyncArea(area);
        ref double ready = ref (fire ? ref timers.FireReady : ref timers.ChaosReady);
        if (now < ready) return;
        var native = NativeMonsterSkillStats(SkillsFor(player), MercenaryAlchemistsMark, caster.Level);
        int Get(uint key) => NativeMonsterStat(native, key);
        uint artStat = fire ? Stat.AlchemistsMarkGroundFireArtVariation : Stat.AlchemistsMarkGroundCausticArtVariation;
        int variation = mark.Stats.GetValueOrDefault(artStat) is var markedVariation && markedVariation != 0
            ? markedVariation : Get(artStat);
        if (GroundKindOf(fire ? "Fire" : "CausticCloud", variation) is not { } kind) return;
        double strongest = fire ? player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Ignite, now)
            : player.IncomingAilments.StrongestPoisonPerSecond(now);
        int perMinute = ActorScale.Saturate((long)Math.Round(strongest * (ratio / 100d) * 60));
        double seconds = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration),
            key => caster.Effects[key], Get);
        if (perMinute <= 0 || seconds <= 0) return;
        ready = now + 1;
        int totalRadius = mark.Stats.GetValueOrDefault(Stat.AlchemistsMarkTotalRadius);
        double radius = totalRadius > 0
            ? totalRadius
            : SkillArea.Radius(AlchemistGroundBaseRadius, Get, spell: true) * caster.Effects.AreaScaleFactor;
        var at = player.Walk.Position(now);
        var stats = new Dictionary<uint, int>
            { [fire ? Stat.BaseFireDamageTakenPerMinute : Stat.BaseChaosDamageTakenPerMinute] = perMinute };
        var participants = caster.CombatParticipants;
        ProjectilesFor(player).EnqueueLater(() => PlaceHostileGround(player, caster.ObjectId, kind, stats, at, radius, seconds,
            combatParticipants: participants, expectedArea: area));
    }

    static void AlchemistGroundOnAilmentLocked(Player player, SpawnedMonster target, DamageType type, double now)
    {
        bool fire = type == DamageType.Fire;
        uint stat = fire ? Stat.AlchemistsMarkIgniterCreatesBurningGroundPctIgniteDamage
            : Stat.AlchemistsMarkPoisonerCreatesCausticGroundPctPoisonDamage;
        if (target is not { Hostile: true, Invulnerable: false } || AlchemistMarkAt(target, stat, now) is not { } mark
            || mark.AlchemistGround is not { Radius: > 0, Seconds: > 0 } ground) return;
        var timers = AlchemistMarkTimers.GetOrCreateValue(player);
        timers.SyncArea(player.Area);
        ref double ready = ref (fire ? ref timers.FireReady : ref timers.ChaosReady);
        if (now < ready) return;
        double strongest = fire ? target.Ignites.StrongestDamagePerSecond(now)
            : target.Poisons.Strongest(now)?.DamagePerSecond ?? 0;
        if (strongest <= 0) return;
        ready = now + 1;
        var at = target.Walk.Position(now);
        double markPct = mark.Stats.GetValueOrDefault(stat);
        double groundDps = strongest * markPct / 100d;
        if (Quantities.HasOverrides)
            groundDps = Quantities.OfDouble("alchemists_mark_ground_dps", groundDps,
                AlchemistsMarkGroundDpsInputs, [strongest, markPct], LeagueFor(player));
        ProjectilesFor(player).PlaceDamageGround(new(at.X, at.Y), ground.Radius, ground.Seconds, type,
            groundDps, ProjectileRuntime.Time(now),
            fire ? ground.FireArt : ground.CausticArt, loot: KillLootSupport.Read(mark.Stats));
    }
}
