using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryBaneEffect = 10472;
    const ushort BaneDebuffRow = 1267;

    static async Task ApplyMercenaryBane(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        (int X, int Y) centre)
    {
        var area = player.Area;
        double now = AreaTime(player);
        var catalog = SkillsFor(player);
        var own = GolemData.Skill(catalog, MercenaryBaneEffect, monster.Level).Stats;
        int Own(uint key) => own.GetValueOrDefault(key);
        var effects = monster.Effects;
        var merged = MergeSkillStats(effects.Stats, own);
        int Get(uint key) => merged.GetValueOrDefault(key);
        // Guard the whole application (including the per-target awaits below) against a dead/left caster or a
        // superseded action generation.
        int action = monster.ActionGeneration;
        bool Current() => ReferenceEquals(player.Area, area) && MonsterActionCurrent(player, id, monster, action);
        if (!Current()) return;
        int increased = (int)Math.Round(DamageStats.GlobalDamageIncrease(Own) + Own(Stat.ChaosDamagePlusPct)
            + Own(Stat.DamageOverTimePlusPct) + Own(Stat.ChaosDamageOverTimePlusPct)
            + (Get(Stat.SpellDamageModifiersApplyToSkillDot) != 0 ? DamageStats.SpellIncrease(Get) : 0)
            + Get(Stat.DamageOverTimePlusPctWithSpells) + Get(Stat.DarkRitualDamagePlusPct));
        double baseDamage = MonsterDamageSuppressed(monster, now) ? 0
            : effects.OverTime(Get(Stat.BaseChaosDamageToDealPerMinute), DamageType.Chaos, increased)
                * OverTimeDotCorrection(effects, DamageType.Chaos,
                    (double)Get(Stat.DotMultiplierPlus) + Get(Stat.ChaosDotMultiplierPlus)
                    + Get(Stat.DamageOverTimeMultiplierPlusWithSpells));
        if (baseDamage > 0)
        {
            baseDamage = new SkillDamageContext(SkillHitKind.Spell, merged)
                .OverTime(new(DamageType.Chaos, baseDamage, 1)).DamagePerSecond;
            if (Get(Stat.SpellDamageModifiersApplyToSkillDot) != 0)
                baseDamage *= PlayerHitDamage.SpellDamageMore(Get, DamageTypeHistory.Chaos);
        }
        double radius = attack.AreaRadius * effects.AreaScaleFactor;
        var hexes = monster.Kit.Where(k => catalog.HasType(k.Effect, "Hex")
            && k.Attack.Use is { Shape: MonsterSkillShape.Curse, BuffRow: > 0 })
            .Select(k => (Use: k.Attack.Use!, Effect: catalog.EffectId(k.Effect) ?? ""))
            .DistinctBy(hex => hex.Use.BuffRow).ToArray();
        var targets = AreaPlayers(player).Where(target => !target.Closed && !target.LeavingArea && !target.Paused
            && ReferenceEquals(target.Area, area) && monster.CanFight(target) && target.PlayerLife > 0
            && !InGracePeriod(target) && Dist(centre, target.Walk.Position(now)) <= radius).ToArray();
        await Task.WhenAll(targets.Select(target => target.PlayerUpdatesState is PlayerUpdatesState updates
            ? AsPlayer(target, updates, () => Apply(target)) : Task.CompletedTask));

        async Task Apply(Player target)
        {
            int applied = 0;
            foreach (var hex in hexes)
            {
                if (!Current() || !ReferenceEquals(target.Area, area)) return;
                // Caster curse effect (mercenary gear/curse-effect stats) scales the hexes Bane applies.
                int casterIncreased = CasterCurseEffect(hex.Effect, false, merged, hex.Use.Stats)
                    + Get(Stat.DarkRitualLinkedCurseEffectPlusPct);
                double casterMore = CurseSupportEffect(hex.Use.Stats)
                    * Math.Max(0, 1 + Get(Stat.CursePillarCurseEffectPlusPctFinal) / 100d)
                    * Math.Max(0, 1 + Get(Stat.SupportBaneCurseEffectPlusPctFinal) / 100d);
                if (await ApplyPlayerDebuff(target, hex.Use.BuffRow, id, MonsterSkills.CursePlayerStats(hex.Use.Stats),
                    hex.Use.Seconds, holder: null, casterIncreased: casterIncreased, casterMore: casterMore)) applied++;
            }
            if (!Current() || !ReferenceEquals(target.Area, area)) return;
            double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => effects[key],
                key => Own(key) + (key == SkillDurationModifiers.IncreasedDuration
                    ? applied * Get(Stat.DarkRitualSkillEffectDurationPlusPctPerCurseApplied) : 0));
            int perMinute = (int)Math.Clamp(baseDamage * DamageFactor(applied * Get(Stat.DarkRitualDamagePlusPctFinalPerCurseApplied)),
                0, int.MaxValue);
            if (perMinute > 0 && seconds > 0)
                await AddPlayerDebuff(target, BaneDebuffRow, id,
                    new Dictionary<uint, int> { [Stat.BaseChaosDamageTakenPerMinute] = perMinute }, seconds);
        }
    }

    static bool IsBaneEffect(string? effect) => effect is "Bane" or "BaneAltX";

    static bool IsBane(Player player, int effect) => IsBaneEffect(SkillsFor(player).EffectId(effect));

    static bool IsBaneLinkedHex(Player player, SupportedGem hex)
    {
        if (hex.SourceGem is null || hex.Host == 0) return false;
        foreach (var source in PlayerSkillSourcesLocked(player))
            if (source.Active && source.SourceGem is not null && source.Identity.Host == hex.Host && IsBane(player, source.Effect)
                && BaneSupportsHex(player, SupportedSkill(player, source.Id), hex))
                return true;
        return false;
    }

    // Bane's support half (SupportDarkRitual): a linked gem whose types fit its allowed and excluded types (a Hex, not one
    // made a trap, mine, totem or Blasphemy aura) and whose level requirement is no higher than Bane's.
    static bool BaneSupportsHex(Player player, SupportedGem bane, SupportedGem hex)
    {
        var catalog = SkillsFor(player);
        int supportRow = BaneSupportRow(player, bane);
        if (bane.Host == 0 || bane.Group < 0 || hex.Host != bane.Host || hex.Group != bane.Group
            || !bane.RequirementsMet || !hex.RequirementsMet
            || hex.SourceGem is not { } source || Supports.Of(supportRow) is not { } support
            || Supports.Of(hex.Effect) is not { } target) return false;
        int cap = catalog.EffectStats(supportRow, bane.Level, bane.Quality)
            .FirstOrDefault(stat => stat.Item1 == Stat.LocalSupportGemMaxSkillLevelRequirementToSupport).Item2;
        if (cap <= 0) cap = catalog.PlayerLevelReq(bane.Effect, bane.Level);
        if (catalog.PlayerLevelReq(hex.Effect, ItemsFor(player).GemLevel(source)) > cap) return false;
        var types = target.Types.Concat(hex.Supports.SelectMany(s => s.Effect.Added)).ToHashSet();
        return GemSupports.Compatible(support, types, [], null);
    }

    static int BaneSupportRow(Player player, SupportedGem bane) => SkillsFor(player).EffectRow(
        SkillsFor(player).EffectId(bane.Effect) == "BaneAltX" ? "SupportDarkRitualAltX" : "SupportDarkRitual");

    static async Task CastBane(Player player, ushort skill, SupportedGem gem, (int X, int Y) from, (int X, int Y) to,
        int repeat, double radiusMore, Func<bool> current)
    {
        if (CastMs(player, gem.Effect, skill) is not int milliseconds) return;
        double delay = milliseconds / 1000d
            * (repeat + Animations.SpellAreaRelease(VisualClassFor(player).AnimatedObject));
        double contact = AreaTime(player) + delay;
        while (player.Paused || AreaTime(player) < contact)
        {
            if (player.Closed || player.LeavingArea || !current()) return;
            await AreaWait(PlayerUpdateRole.Minions, 25);
        }
        {
            var live = SupportedSkill(player, skill);
            if (player.Closed || player.LeavingArea || !current() || !SameLinkedSkillSource(gem, live)) return;
            BaneContactLocked(player, skill, live, SpellCentre(player, gem.Effect, from, to), radiusMore, ProjectileWorldTime(player));
        }
    }

    static double BaneDps(Player player, ushort skill, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int> own, double now)
    {
        int Own(uint key) => GolemStat(own, key);
        int PlayerStat(uint key) => GolemStat(playerStats, key);
        int Get(uint key) => Own(key) + PlayerStat(key);
        double baseDps = Own(Stat.BaseChaosDamageToDealPerMinute) / 60d;
        double increased = DamageStats.GlobalDamageIncrease(Get) + DamageStats.SpellIncrease(Get) + Get(Stat.ChaosDamagePlusPct)
            + Get(Stat.DamageOverTimePlusPct) + Get(Stat.ChaosDamageOverTimePlusPct) + Get(Stat.DarkRitualDamagePlusPct)
            + Get(Stat.DamageOverTimePlusPctWithSpells);
        double more = ChaosAreaSpellDotMore(player, PlayerStat, Own, now, areaDamage: false);
        double dps = DamageStats.ProhibitedOverTime(DamageType.Chaos, Get) ? 0 : baseDps * Math.Max(0, 1 + increased / 100d)
            * more * Math.Max(0, 1 + ((double)Get(Stat.DotMultiplierPlus) + Get(Stat.ChaosDotMultiplierPlus)
                + Get(Stat.DamageOverTimeMultiplierPlusWithSpells)) / 100d)
            * GhorrDotMore(player, skill)
            * Game.SupportedDotMore(DamageType.Chaos, Get);
        return new SkillDamageContext(SkillHitKind.Spell, playerStats)
            .OverTime(new(DamageType.Chaos, dps, 1)).DamagePerSecond;
    }

    internal static void BaneContactLocked(Player player, ushort skill, SupportedGem gem, (int X, int Y) centre,
        double radiusMore, double now)
    {
        var playerStats = CharacterPlayerStats(player);
        int Own(uint key) => GolemStat(gem.Stats, key);
        int PlayerStat(uint key) => GolemStat(playerStats, key);
        int Get(uint key) => Own(key) + PlayerStat(key);
        double dps = BaneDps(player, skill, playerStats, gem.Stats, now);
        int radius = (int)Math.Round(SkillRadius(player, gem.Stats, spell: true, gem.Effect) * radiusMore);
        var hexes = BaneHexes(player, gem);
        // The support half's stats at Bane's level and quality: its less effect, and its quality's increased curse effect.
        var support = SkillsFor(player).EffectStats(BaneSupportRow(player, gem), gem.Level, gem.Quality)
            .GroupBy(s => s.Item1).ToDictionary(g => g.Key, g => g.Sum(s => s.Item2));
        int Support(uint key) => GolemStat(support, key);
        int addedEffect = Get(Stat.DarkRitualLinkedCurseEffectPlusPct) + Support(Stat.CurseEffectPlusPct);
        double curseMultiplier = Math.Max(0, 1 + Support(Stat.SupportBaneCurseEffectPlusPctFinal) / 100d);
        var loot = KillLootSupport.Read(gem.Stats);
        var chillStats = Get(Stat.EnemiesChilledByBaneAndContagion) != 0 ? MergeSkillStats(playerStats, gem.Stats) : null;
        // The end trigger depends only on the hex gem, not on the monster, so build it once per hex before the loop.
        var hexTriggers = hexes
            .Select(h => (Id: h.Item1, Hex: h.Item2, Trigger: DoomBlastForCastLocked(player, h.Item2)))
            .ToList();
        foreach (var monster in player.Area.Monsters.Values)
        {
            if (!monster.Hostile || monster.Dead || monster.Life == 0 || monster.OwnerId is not null || monster.NonTargetable
                || Dist(monster.Walk.Position(now), centre) > radius) continue;

            int count = 0;
            foreach (var t in hexTriggers)
                ApplyCurseLocked(player, monster, t.Id, now, false, t.Hex, playerStats, addedEffect, curseMultiplier,
                    endTrigger: t.Trigger);
            foreach (var (id, _, effect) in hexes)
                if (monster.Curses.FindApplication(player.Id, effect, false) is { } applied
                    && applied.Skill == id && applied.Applied == now && !applied.Aura) count++;

            double damage = dps * Math.Max(0, 1 + count * Own(Stat.DarkRitualDamagePlusPctFinalPerCurseApplied) / 100d);
            int ExtraDuration(uint key) => Own(key) + (key == SkillDurationModifiers.IncreasedDuration
                ? count * Own(Stat.DarkRitualSkillEffectDurationPlusPctPerCurseApplied) : 0);
            double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), PlayerStat, ExtraDuration);
            if (damage > 0 && duration > 0)
                ApplyRecipientChaosDebuff(monster, monster.Bane ??= new(), now,
                    new(damage, duration, radius, SpreadMore: 0, SkillId: skill, Caster: player)
                    { Loot = loot, ChillStats = chillStats });
        }
    }

    static List<(ushort Id, SupportedGem Hex, string Effect)> BaneHexes(Player player, SupportedGem bane)
    {
        var result = new List<(ushort, SupportedGem, string)>();
        if (bane.Host == 0 || bane.Group < 0) return result;
        var catalog = SkillsFor(player);
        foreach (var source in PlayerSkillSourcesLocked(player).Where(s => s.Active && s.SourceGem is not null
            && s.Identity.Host == bane.Host).OrderBy(s => s.Identity.Socket))
        {
            if (CurseCatalog.HexFamily(catalog.EffectId(source.Effect)) is not { } effect || result.Any(r => r.Item3 == effect))
                continue;
            var linked = SupportedSkill(player, source.Id);
            if (GolemStat(linked.Stats, Stat.CannotCastCurses) == 0 && BaneSupportsHex(player, bane, linked))
                result.Add((source.Id, linked, effect));
        }
        return result;
    }
}
