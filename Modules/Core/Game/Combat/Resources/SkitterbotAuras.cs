public static partial class Game
{
    sealed record SkitterHex(ushort Skill, string Effect, SupportedGem Gem);
    sealed class SkitterAuraState
    {
        public HashSet<SpawnedMonster> Covered = [];
        public HashSet<SpawnedMonster> Current = [];
        public string? Curse;
        public double OwnerAuraUntil;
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

    static MonsterElementalAilments.Kind? SkitterAuraKind(GolemState.Golem fighter) => fighter.Definition.Kind switch
    {
        "SkitterCold" => MonsterElementalAilments.Kind.Chill,
        "SkitterLightning" => MonsterElementalAilments.Kind.Shock,
        _ => null,
    };

    static bool SkitterAuraCovers(GolemState.Golem fighter, SpawnedMonster monster, double now) =>
        SkitterAuras.TryGetValue(fighter, out var state) && state.Curse is { } curse
            ? monster.Curses.All.ContainsKey((fighter.Id, curse))
            : SkitterAuraKind(fighter) is { } kind ? monster.Ailments.Magnitude(kind, now) > 0
                : monster.RuleAilments.Magnitude((int)AlternateKind.Scorch, now) > 0;

    static void SkitterAuraTickLocked(Player player, GolemState.Golem fighter, double now)
    {
        var ailment = SkitterAuraKind(fighter);
        bool cold = ailment == MonsterElementalAilments.Kind.Chill;
        var hex = ailment is not null ? SkitterHexFor(player, cold) : null;
        var state = SkitterAuras.GetOrCreateValue(fighter);
        if (state.Curse != hex?.Effect)
        {
            foreach (var monster in state.Covered) RemoveSkitterAura(fighter, monster, state.Curse);
            state.Covered.Clear();
            state.Curse = hex?.Effect;
        }
        int radius = SkitterAuraRadius(fighter);
        var at = fighter.Monster.Walk.Position(now);
        int AilmentStat(uint stat) => SkitterAilmentStat(fighter, stat);
        bool coldTaken = cold && AilmentStat(Stat.SupportChillsAlsoGrantColdDamageTakenPlusPctEqualToSlowAmount) != 0;
        foreach (var (_, monster) in player.Area.MonstersNear(at, radius))
        {
            if (monster is not { Hostile: true, Dead: false, Life: > 0 } || Dist(monster.Walk.Position(now), at) > radius) continue;
            if (hex is not null)
            {
                if (!ApplyCurseDataLocked(player, monster, hex.Skill, hex.Effect, hex.Gem.Stats, now,
                    aura: true, fighter.Player, casterId: fighter.Id))
                    RemoveEmittedHex(monster, fighter.Id, hex.Effect);
            }
            else if (ailment is { } kind)
                monster.Ailments.ApplyAura(kind, fighter.Id, .5, now, AilmentStat, n => monster.Effects[n],
                    stated: null, coldTakenFromChill: coldTaken);
            else
                monster.RuleAilments.Hold((int)AlternateKind.Scorch, fighter.Id, now, now + .5,
                    monster.EntranceGrace ? 0 : SkitterScorch(AilmentStat, n => monster.Effects[n]));
            state.Current.Add(monster);
        }
        foreach (var monster in state.Covered)
            if (!state.Current.Contains(monster)) RemoveSkitterAura(fighter, monster, state.Curse);
        (state.Covered, state.Current) = (state.Current, state.Covered);
        state.Current.Clear();

        bool coversOwner = hex is null && player.PlayerLife > 0 && Dist(player.Walk.Position(now), at) <= radius
            && CharacterPlayerStats(player).GetValueOrDefault(Stat.SummonedSkitterbotsAurasAlsoAffectYou) != 0;
        if (coversOwner || state.OwnerAuraUntil > 0)
            UpdateOwnerSkitterAuraLocked(player, fighter, state, now, coversOwner, AilmentStat);
    }

    static int SkitterScorch(Func<uint, int> attacker, Func<uint, int> target)
    {
        var scorch = AlternateAilmentOf(AlternateKind.Scorch);
        return CannotInflictAlternate(scorch, attacker) || AlternateImmune(scorch, target) ? 0
            : (int)Math.Min(scorch.Cap, Math.Floor(scorch.WithoutHit * AlternateEffectModifier(scorch, attacker, target)));
    }

    static void UpdateOwnerSkitterAuraLocked(Player player, GolemState.Golem fighter, SkitterAuraState state,
        double now, bool covers, Func<uint, int> source)
    {
        var stats = PlayerStatValues(player);
        double until = covers ? now + .5 : now;
        if (SkitterAuraKind(fighter) is { } ordinary)
        {
            bool cold = ordinary == MonsterElementalAilments.Kind.Chill;
            var kind = cold ? PlayerElementalAilments.Kind.Chill : PlayerElementalAilments.Kind.Shock;
            double magnitude = (cold ? 10d : 15d) * DamageFactor(source(cold ? Stat.VirtualChillEffectPlusPct : Stat.VirtualShockEffectPlusPct))
                * DamageFactor(source(Stat.VirtualNonDamagingAilmentEffectPlusPctFinal));
            if (covers)
                ApplyPlayerAilmentsLocked(player, now,
                    ailments => ailments.HoldNonDamagingAura(kind, fighter.Id, magnitude, until, now, stats.GetValueOrDefault), stats);
            else
            {
                double previousAction = player.ElementalAilments.ActionFactor(now);
                player.ElementalAilments.HoldNonDamagingAura(kind, fighter.Id, 0, now, now, stats.GetValueOrDefault);
                if (!player.LeavingArea && !player.Closed) PlayerAilmentsChangedLocked(player, previousAction, now);
            }
            state.OwnerAuraUntil = covers ? until : 0;
        }
        else
        {
            const int kind = (int)AlternateKind.Scorch;
            bool canApply = covers && (state.OwnerAuraUntil > now
                || MasteryMechanics.AllowsPlayerNonDamagingAilment(player, stats.GetValueOrDefault, now));
            int magnitude = canApply ? SkitterScorch(source, stats.GetValueOrDefault) : 0;
            double old = player.RuleAilments.Magnitude(kind, now);
            player.RuleAilments.Hold(kind, fighter.Id, now, until, magnitude);
            state.OwnerAuraUntil = magnitude > 0 ? until : 0;
            if (old != player.RuleAilments.Magnitude(kind, now)) MarkPlayerAlternateAilmentStats(player, AlternateKind.Scorch);
        }
    }

    static void RemoveSkitterAura(GolemState.Golem bot, SpawnedMonster monster, string? curse)
    {
        if (curse is not null) RemoveEmittedHex(monster, bot.Id, curse);
        else if (SkitterAuraKind(bot) is { } kind) monster.Ailments.RemoveAura(kind, bot.Id);
        else monster.RuleAilments.Release((int)AlternateKind.Scorch, bot.Id);
    }

    static void ClearSkitterAuraLocked(Player player, GolemState.Golem fighter, double now)
    {
        if (!SkitterAuras.TryGetValue(fighter, out var state)) return;
        foreach (var monster in state.Covered) RemoveSkitterAura(fighter, monster, state.Curse);
        if (state.OwnerAuraUntil > 0) UpdateOwnerSkitterAuraLocked(player, fighter, state, now, covers: false, _ => 0);
        SkitterAuras.Remove(fighter);
    }
}
