public static partial class Game
{
    sealed record SkitterHex(ushort Skill, string Effect, SupportedGem Gem);
    sealed class SkitterAuraState
    {
        public HashSet<SpawnedMonster> Covered = [];
        public HashSet<SpawnedMonster> Current = [];
        public string? Curse;
        public bool Recovered;
        // "Summoned Skitterbots' Auras affect you as well as Enemies": what the owner has from this bot
        public SkitterHex? OwnerHex;
        public double OwnerMagnitude, OwnerUntil;
    }
    static readonly RuleTable<GolemState.Golem, SkitterAuraState> SkitterAuras = new();

    // The bot's ailment; none for the Scorching one, whose Scorch is an alternate ailment.
    static MonsterElementalAilments.Kind? SkitterAilment(GolemState.Golem fighter) => fighter.Definition.Kind switch
    {
        "SkitterCold" => MonsterElementalAilments.Kind.Chill,
        "SkitterLightning" => MonsterElementalAilments.Kind.Shock,
        "SkitterFire" => null,
        _ => throw new ArgumentOutOfRangeException(nameof(fighter), fighter.Definition.Kind, "unknown Skitterbot kind"),
    };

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

    static bool SkitterAuraCovers(GolemState.Golem fighter, SpawnedMonster monster, double now) =>
        SkitterAuras.TryGetValue(fighter, out var state) && state.Curse is { } curse
            ? monster.Curses.All.ContainsKey((fighter.Id, curse))
            : SkitterAilment(fighter) is { } ailment ? monster.Ailments.Magnitude(ailment, now) > 0
            : monster.RuleAilments.Magnitude((int)AlternateKind.Scorch, now) > 0;

    static int SkitterHexRadius(Player player, SkitterHex hex)
    {
        var area = SkillAreaStats(player, hex.Gem.Stats, hex.Gem.Effect, CharacterPlayerStats(player));
        int Get(uint n) => GolemStat(area, n);
        long increased = (long)Get(SkillArea.BaseIncreased) + Get(Stat.CurseAreaOfEffectPlusPct)
            + Get(Stat.CurseAuraSkillAreaOfEffectPlusPct);
        return SkillArea.Radius(30,
            n => n == SkillArea.BaseIncreased ? ActorScale.Saturate(increased) : Get(n), spell: true);
    }

    // Auras and self-ailments are held for a second and renewed only when less than a quarter second remains; explicit
    // release still clears them at once when the bot, range or stat ends.
    const double SkitterHoldSeconds = 1.0;
    const double SkitterRenewWithinSeconds = .25;

    static void SkitterAuraTickLocked(Player player, GolemState.Golem fighter, double now)
    {
        var ailment = SkitterAilment(fighter);
        bool cold = ailment == MonsterElementalAilments.Kind.Chill;
        var hex = ailment is null ? null : SkitterHexFor(player, cold);
        int AilmentStat(uint stat) => SkitterAilmentStat(fighter, stat);
        var scorch = AlternateAilmentOf(AlternateKind.Scorch);
        if (hex is null && (ailment is not null
                ? MonsterElementalAilments.CannotInflict(cold ? "chill" : "shock", AilmentStat)
                : CannotInflictAlternate(scorch, AilmentStat)))
        {
            ClearSkitterAuraLocked(player, fighter, now);
            return;
        }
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
            else if (ailment is { } elemental)
                monster.Ailments.ApplyAura(elemental, fighter.Id, .5, now, AilmentStat, n => monster.Effects[n],
                    stated: null, coldTakenFromChill: coldTaken);
            else
            {
                double magnitude = monster.EntranceGrace ? 0 : SkitterScorch(scorch, AilmentStat, n => monster.Effects[n]);
                if (magnitude <= 0) continue;
                monster.RuleAilments.Hold((int)scorch.Kind, fighter.Id, now, now + SkitterHoldSeconds, magnitude,
                    player.Id, SkitterRenewWithinSeconds);
            }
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
        SkitterOwnerTickLocked(player, fighter, state, hex, Dist(player.Walk.Position(now), at) <= radius, now);
    }

    static double SkitterScorch(AlternateAilment scorch, Func<uint, int> bot, Func<uint, int> target) =>
        CannotInflictAlternate(scorch, bot) || AlternateImmune(scorch, target) ? 0
            : Math.Min(scorch.Cap, Math.Floor(scorch.WithoutHit * AlternateEffectModifier(scorch, bot, target)));

    // The aura on the bot's own player, held a second at a time and renewed only near its end, so that a bot that
    // stops leaves nothing behind.
    static void SkitterOwnerTickLocked(Player player, GolemState.Golem fighter, SkitterAuraState state, SkitterHex? hex, bool inRange, double now)
    {
        bool reached = inRange && SkitterAurasReachOwner(player);
        state.OwnerHex = reached ? hex : null;   // put on the player with their own curse auras (StepSelfCurseAuras)
        if (!reached || hex is not null)
        {
            ReleaseSkitterOwnerLocked(player, fighter, state, now);
            return;
        }
        var stats = PlayerStatValues(player);
        int Bot(uint stat) => SkitterAilmentStat(fighter, stat);
        double magnitude;
        if (SkitterAilment(fighter) is { } ailment)
        {
            // The effect on the player is applied where the ailment is held.
            bool chill = ailment == MonsterElementalAilments.Kind.Chill;
            magnitude = (chill ? 10 : 15) * Math.Max(0, 1 + Bot(chill ? Stat.VirtualChillEffectPlusPct : Stat.VirtualShockEffectPlusPct) / 100d)
                * Math.Max(0, 1 + Bot(Stat.VirtualNonDamagingAilmentEffectPlusPctFinal) / 100d);
        }
        else magnitude = SkitterScorch(AlternateAilmentOf(AlternateKind.Scorch), Bot, stats.GetValueOrDefault);
        if (magnitude == state.OwnerMagnitude && state.OwnerUntil > now + SkitterRenewWithinSeconds) return;
        bool renewing = state.OwnerMagnitude > 0 && state.OwnerUntil > now;
        if (magnitude <= 0 || !renewing && !MasteryMechanics.AllowsPlayerNonDamagingAilment(player, stats.GetValueOrDefault, now))
        {
            ReleaseSkitterOwnerLocked(player, fighter, state, now);
            return;
        }
        bool changed = magnitude != state.OwnerMagnitude || !renewing;
        // Scorch may have been cleansed while the bot still holds it; re-applying it still marks its resistance stats.
        bool wasScorched = SkitterAilment(fighter) is null && player.RuleAilments.Magnitude((int)AlternateKind.Scorch, now) > 0;
        double until = now + SkitterHoldSeconds;
        (state.OwnerMagnitude, state.OwnerUntil) = (magnitude, until);
        HoldSkitterOwnerLocked(player, fighter, magnitude, until, now);
        if ((changed || !wasScorched) && SkitterAilment(fighter) is null)
            MarkPlayerAlternateAilmentStats(player, AlternateKind.Scorch);
    }

    static void HoldSkitterOwnerLocked(Player player, GolemState.Golem fighter, double magnitude, double until, double now)
    {
        if (SkitterAilment(fighter) is not { } ailment)
        {
            player.RuleAilments.Hold((int)AlternateKind.Scorch, fighter.Id, now, until, magnitude);
            return;
        }
        var kind = ailment == MonsterElementalAilments.Kind.Chill ? PlayerElementalAilments.Kind.Chill : PlayerElementalAilments.Kind.Shock;
        ApplyPlayerAilmentsLocked(player, now, ailments => ailments.HoldNonDamaging(kind,
            Stat.SummonedSkitterbotsAurasAlsoAffectYou, magnitude, until, now, PlayerStatValues(player).GetValueOrDefault));
    }

    static void ReleaseSkitterOwnerLocked(Player player, GolemState.Golem fighter, SkitterAuraState state, double now)
    {
        if (state.OwnerMagnitude <= 0) return;
        bool held = state.OwnerUntil > now;
        (state.OwnerMagnitude, state.OwnerUntil) = (0, 0);
        if (held) HoldSkitterOwnerLocked(player, fighter, 0, now, now);
        if (SkitterAilment(fighter) is null) MarkPlayerAlternateAilmentStats(player, AlternateKind.Scorch);
    }

    static bool SkitterAurasReachOwner(Player player) =>
        CharacterPlayerStats(player).GetValueOrDefault(Stat.SummonedSkitterbotsAurasAlsoAffectYou) != 0
        && player.PlayerLife > 0 && !player.Closed && !player.LeavingArea && !InTown(player) && !InGracePeriod(player);

    static void RemoveSkitterAura(GolemState.Golem bot, SpawnedMonster monster, string? curse, double now)
    {
        if (curse is not null) RemoveEmittedHex(monster, bot.Id, curse, now);
        else if (SkitterAilment(bot) is { } ailment) monster.Ailments.RemoveAura(ailment, bot.Id, now);
        else monster.RuleAilments.Release((int)AlternateKind.Scorch, bot.Id, now);
    }

    static void ClearSkitterAuraLocked(Player player, GolemState.Golem fighter, double now)
    {
        if (!SkitterAuras.TryGetValue(fighter, out var state)) return;
        ReleaseSkitterOwnerLocked(player, fighter, state, now);
        foreach (var monster in state.Covered) RemoveSkitterAura(fighter, monster, state.Curse, now);
        SkitterAuras.Remove(fighter);
    }
}
