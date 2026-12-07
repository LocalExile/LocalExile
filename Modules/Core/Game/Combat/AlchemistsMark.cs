using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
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
            radius = SkillRadius(player, 22, skill, spell: true, SkillsFor(player).EffectRow("AlchemistsMark"), caster);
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
            if (mark.Effect == "AlchemistsMark" && mark.Until > now && mark.Stats.GetValueOrDefault(stat) is var value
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
        ProjectilesFor(player).EnqueueLater(() => player.Closed || player.LeavingArea ? Task.CompletedTask
            : GainFlaskCharges(player, (_, _) => charges, "Alchemist's Mark"));
    }

    static void NonUniqueFlaskChargeOnHitLocked(Player player, SpawnedMonster target,
        IReadOnlyDictionary<uint, int>? hitSources, double now) =>
        NonUniqueFlaskChargeOnHitLocked(player, target, ref hitSources, now);

    static void NonUniqueFlaskChargeOnHitLocked(Player player, SpawnedMonster target,
        ref IReadOnlyDictionary<uint, int>? hitSources, double now)
    {
        if (player.PlayerLife == 0 || target is not { Hostile: true, Invulnerable: false }
            || target.Rarity == GameServer.Core.Protocol.Instance.MonsterRarity.Unique) return;
        var area = player.Area;
        if (NonUniqueFlaskChargeTimers.TryGetValue(player, out var state)
            && ReferenceEquals(state.Area, area) && now < state.ReadyAt) return;
        if (ItemsOf(player).Items(PlayerInventories.Flask).Count == 0) return;
        hitSources ??= StatsPublishedByFrame(player) ? PlayerStatValues(player) : StatSourceValues(player);
        int charges = hitSources.GetValueOrDefault(Stat.FlasksGainXChargesOnHitOncePerSecondVsNonUnique);
        if (charges <= 0) return;
        state ??= NonUniqueFlaskChargeTimers.GetOrCreateValue(player);
        state.Area = area;
        state.ReadyAt = now + 1;
        ProjectilesFor(player).EnqueueLater(() => player.Closed || player.LeavingArea ? Task.CompletedTask
            : GainFlaskCharges(player, (_, _) => charges, "non-unique hit"));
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
        ProjectilesFor(player).PlaceDamageGround(new(at.X, at.Y), ground.Radius, ground.Seconds, type,
            strongest * mark.Stats.GetValueOrDefault(stat) / 100d, ProjectileRuntime.Time(now),
            fire ? ground.FireArt : ground.CausticArt, loot: KillLootSupport.Read(mark.Stats));
    }
}
