static partial class Game
{
    public const string WitherEffect = "Wither";

    sealed class WitherChannel(ushort skill, int generation, (int X, int Y) aim)
    {
        public ushort Skill { get; } = skill;
        public int Generation { get; } = generation;
        public (int X, int Y) Aim = aim;
    }

    static readonly RuleTable<Player, WitherChannel> WitherChannels = new();

    static WitherChannel? ActiveWitherChannel(Player player) =>
        WitherChannels.TryGetValue(player, out var channel) && player.ChannelSkill == channel.Skill
        && player.ChannelGeneration == channel.Generation ? channel : null;

    static void WitherPulseLocked(Player player, SupportedGem skill, (int X, int Y) centre, double now,
        bool totem = false)
    {
        var caster = CharacterPlayerStats(player);
        if (totem) caster = TotemCasterStats(caster);
        int Own(uint stat) => skill.Stats.GetValueOrDefault(stat);
        int Get(uint stat) => Own(stat) + caster.GetValueOrDefault(stat);
        int slow = Math.Max(0, -Own(Stat.BaseMovementVelocityPlusPct));
        double hinderSeconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration),
            caster.GetValueOrDefault, Own);
        double witherSeconds = WitherDurationSeconds(
            SkillDurationModifiers.Seconds(Own(Stat.ActiveSkillWitheredBaseDurationMs), caster.GetValueOrDefault, Own), Get);
        int extraChannelAoe = !totem && player.PaidChannel is { } paid && paid.Effect == skill.Effect
            && ChannelCurrent(player, paid.Skill, paid.Action, paid.Generation, now)
            && Get(Stat.WitherAreaOfEffectPlusPctEverySecondWhileChannellingUpToPlus200Pct) is int perSec and > 0
            ? Math.Min(200, (int)Math.Floor(Math.Max(0, now - paid.StartedAt)) * perSec) : 0;
        var areaOwn = extraChannelAoe > 0
            ? new Dictionary<uint, int>(skill.Stats)
            {
                [Stat.BaseSkillAreaOfEffectPlusPct] = Own(Stat.BaseSkillAreaOfEffectPlusPct) + extraChannelAoe,
            }
            : skill.Stats;
        int radius = SkillRadius(player, SkillArea.BaseRadius(WitherEffect, Own), areaOwn, spell: true, skill.Effect, caster);
        ApplyWitherPulseLocked(player, player.Id, centre, radius, witherSeconds, hinderSeconds, slow, Get, now, totem);
    }

    public static void ApplyWitherPulseLocked(Player player, uint source, (int X, int Y) centre, int radius,
        double witherSeconds, double hinderSeconds, int slow, Func<uint, int> Get, double now, bool totem = false)
    {
        foreach (var (_, monster) in player.Area.MonstersNear(centre, radius))
        {
            if (!monster.Hostile || monster.Dead || monster.Life == 0 || monster.WorldHidden || monster.Invulnerable
                || ArenaHazards.Untargetable(player, monster)
                || Dist(centre, monster.Walk.Position(now)) > radius) continue;
            ApplyWitherStacksLocked(monster, 1, witherSeconds, Get, now, totem ? null : source, AreaRng(player), applyResistances: true, reflectTo: totem || source != player.Id ? null : player);
            if (hinderSeconds <= 0 || slow == 0 || monster.Effects[Stat.ImmuneToHinder] != 0
                || monster.Effects[Stat.YouCannotBeHindered] != 0) continue;
            int pct = (int)Math.Clamp(Math.Round(slow * (1 + monster.Effects[Stat.HinderEffectOnSelfPlusPct] / 100d)), 0, 100);
            if (pct == 0) continue;
            var hinders = monster.WitherHinders ??= [];
            double until = now + hinderSeconds / monster.RecipientDebuffRate;
            int same = hinders.FindIndex(h => h.Pct == pct);
            if (same < 0) hinders.Add((until, pct));
            else hinders[same] = (Math.Max(until, hinders[same].Until), pct);
            RecordHinderRegeneration(monster, now, until, Get(Stat.EnemiesYouHinderHaveLifeRegenerationRatePlusPct));
            RecordHinderChaosTakenLocked(monster, now, until - now, Get(Stat.HinderEnemyChaosDamageTakenPlusPct));
            monster.PresentationChanged?.Invoke();
        }
    }

    static int WitherHinder(SpawnedMonster monster, double now)
    {
        int strongest = 0;
        if (monster.WitherHinders is { } hinders)
            foreach (var (until, pct) in hinders)
                if (until > now) strongest = Math.Max(strongest, pct);
        return Math.Max(strongest, CurseHinder(monster, now).Pct);
    }

    /// <summary>The hinder a curse on the monster applies while it lasts (Curse Mastery), scaled by the monster's
    /// hinder effect and none against immunity, and the end of that curse.</summary>
    internal static (double Until, int Pct) CurseHinder(SpawnedMonster monster, double now)
    {
        if (!monster.HasCurses) return (double.NegativeInfinity, 0);
        var (until, raw) = monster.Curses.Hinder(now);
        if (raw == 0 || monster.Effects[Stat.ImmuneToHinder] != 0 || monster.Effects[Stat.YouCannotBeHindered] != 0)
            return (double.NegativeInfinity, 0);
        return (until, (int)Math.Clamp(Math.Round(raw * (1 + monster.Effects[Stat.HinderEffectOnSelfPlusPct] / 100d)), 0, 100));
    }
}
