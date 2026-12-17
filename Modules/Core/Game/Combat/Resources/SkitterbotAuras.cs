public static partial class Game
{
    sealed record SkitterHex(ushort Skill, string Effect, SupportedGem Gem);
    sealed class SkitterAuraState
    {
        public HashSet<SpawnedMonster> Covered = [];
        public HashSet<SpawnedMonster> Current = [];
        public string? Curse;
        public bool Recovered;
    }
    static readonly RuleTable<GolemState.Golem, SkitterAuraState> SkitterAuras = new();

    static SkitterHex? SkitterHexFor(Player player, bool cold)
    {
        byte row = cold ? PlayerInventories.Ring1 : PlayerInventories.Ring2;
        var ring = ItemsOf(player).Items(row).FirstOrDefault();
        if (ring?.Item is not { } item || !item.Sockets.Any(s => s.Gem is not null)) return null;
        uint replaces = cold ? Stat.LocalLeftRingSocketedCurseReplacesSkitterbotsChillingAura
            : Stat.LocalRightRingSocketedCurseReplacesSkitterbotsShockingAura;
        if (ItemModStats.LocalValue(item, ItemsFor(player).Mods, replaces) == 0) return null;
        foreach (var source in GemSkillEffects(player))
        {
            if (CurseCatalog.HexFamily(SkillsFor(player).EffectId(source.Effect)) is not { } effect) continue;
            var gem = SupportedSkill(player, source.Id);
            if (gem.Host == ring.Id && gem.RequirementsMet && gem.SourceGem is not null)
                return new(source.Id, effect, gem);
        }
        return null;
    }

    static bool SkitterAuraCovers(GolemState.Golem fighter, SpawnedMonster monster, MonsterElementalAilments.Kind ailment, double now) =>
        SkitterAuras.TryGetValue(fighter, out var state) && state.Curse is { } curse
            ? monster.Curses.All.ContainsKey((fighter.Id, curse))
            : monster.Ailments.Magnitude(ailment, now) > 0;

    static int SkitterHexRadius(Player player, SkitterHex hex)
    {
        var area = SkillAreaStats(player, hex.Gem.Stats, hex.Gem.Effect, CharacterPlayerStats(player));
        int Get(uint n) => GolemStat(area, n);
        long increased = (long)Get(SkillArea.BaseIncreased) + Get(Stat.CurseAreaOfEffectPlusPct)
            + Get(Stat.CurseAuraSkillAreaOfEffectPlusPct);
        return SkillArea.Radius(30,
            n => n == SkillArea.BaseIncreased ? ActorScale.Saturate(increased) : Get(n), spell: true);
    }

    static void SkitterAuraTickLocked(Player player, GolemState.Golem fighter, double now)
    {
        bool cold = fighter.Definition.Kind == "SkitterCold";
        var ailment = cold ? MonsterElementalAilments.Kind.Chill : MonsterElementalAilments.Kind.Shock;
        var hex = SkitterHexFor(player, cold);
        var state = SkitterAuras.GetOrCreateValue(fighter);
        if (state.Curse != hex?.Effect)
        {
            foreach (var monster in state.Covered) RemoveSkitterAura(fighter, monster, state.Curse, now);
            state.Covered.Clear();
            state.Curse = hex?.Effect;
            state.Recovered = false;
        }
        int radius = hex is null
            ? SkitterAuraRadius(player, fighter, now)
            : SkitterHexRadius(player, hex);
        var at = fighter.Monster.Walk.Position(now);
        int AilmentStat(uint stat) => SkitterAilmentStat(fighter, stat);
        bool coldTaken = cold && AilmentStat(Stat.SupportChillsAlsoGrantColdDamageTakenPlusPctEqualToSlowAmount) != 0;
        bool freshCurse = false;
        foreach (var (_, monster) in player.Area.MonstersNear(at, radius))
        {
            if (monster is not { Hostile: true, Dead: false, Life: > 0 } || Dist(monster.Walk.Position(now), at) > radius) continue;
            if (hex is not null)
            {
                bool wasCursed = monster.HasCurses && monster.Curses.HasActive(now);
                if (!ApplyCurseDataLocked(player, monster, hex.Skill, hex.Effect, hex.Gem.Stats, now,
                    aura: true, fighter.Player, casterId: fighter.Id))
                    RemoveEmittedHex(monster, fighter.Id, hex.Effect, now);
                else if (!wasCursed) freshCurse = true;
            }
            else monster.Ailments.ApplyAura(ailment, fighter.Id, .5, now, AilmentStat, n => monster.Effects[n],
                stated: null, coldTakenFromChill: coldTaken);
            state.Current.Add(monster);
        }
        if (freshCurse && !state.Recovered)
        {
            state.Recovered = true;
            RecoverOnFreshCurseLocked(player, CharacterPlayerStats(player).GetValueOrDefault);
        }
        foreach (var monster in state.Covered)
            if (!state.Current.Contains(monster)) RemoveSkitterAura(fighter, monster, state.Curse, now);
        (state.Covered, state.Current) = (state.Current, state.Covered);
        state.Current.Clear();
    }

    static void RemoveSkitterAura(GolemState.Golem bot, SpawnedMonster monster, string? curse, double now)
    {
        if (curse is not null) RemoveEmittedHex(monster, bot.Id, curse, now);
        else monster.Ailments.RemoveAura(bot.Definition.Kind == "SkitterCold"
            ? MonsterElementalAilments.Kind.Chill : MonsterElementalAilments.Kind.Shock, bot.Id);
    }

    static void ClearSkitterAuraLocked(GolemState.Golem fighter, double now)
    {
        if (!SkitterAuras.TryGetValue(fighter, out var state)) return;
        foreach (var monster in state.Covered) RemoveSkitterAura(fighter, monster, state.Curse, now);
        SkitterAuras.Remove(fighter);
    }
}
