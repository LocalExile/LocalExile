using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryCreepingFrostTrap = 2278;

    // MonsterModEffects.OverTime applies the effects-only DoT multiplier; turn that into the merged skill+caster
    // multiplier the player/friendly formulas compute (Dot + typed Dot [+ with-spells]).
    static double OverTimeDotCorrection(MonsterModEffects effects, DamageType type, double desiredPercent)
    {
        string slug = type.ToString().ToLowerInvariant();
        double overTimePercent = (double)effects[Stat.DotMultiplierPlus]
            + effects[Stat.Of(slug + "_dot_multiplier_+")]
            + effects[Stat.Of("damage_over_time_multiplier")]
            + effects[Stat.Of("non_ailment_" + slug + "_damage_over_time_multiplier")];
        double overTimeFactor = Math.Max(0, 1 + overTimePercent / 100d);
        double desiredFactor = Math.Max(0, 1 + desiredPercent / 100d);
        return overTimeFactor > 0 ? desiredFactor / overTimeFactor : 0;
    }

    sealed record MercenaryColdGroundResult(IReadOnlyDictionary<uint, int> Stats, int Radius, double Seconds,
        IReadOnlyDictionary<uint, int> MergedStats);

    // A hostile mercenary's cold ground: the player/friendly ColdGroundDps terms over merged monster effects and
    // skill stats, with MonsterModEffects.OverTime supplying the monster's global, typed, DoT and rarity/map scaling.
    static MercenaryColdGroundResult? MercenaryColdGround(Player player, SpawnedMonster monster, int effect,
        uint extraDurationPctStat, bool trap, bool applySpellDamageMore, bool totem = false)
    {
        var own = NativeMonsterSkillStats(SkillsFor(player), effect, monster.Level);
        if (own is null) return null;
        int Own(uint key) => own.GetValueOrDefault(key);
        int basis = Own(Stat.BaseColdDamageToDealPerMinute);
        if (basis <= 0) return null;
        var effects = monster.Effects;
        var merged = NonPlayerSkillAreaStats(player, own, effect, effects.Stats);
        int Get(uint key) => merged.GetValueOrDefault(key);
        if (DamageStats.ProhibitedOverTime(DamageType.Cold, Get)) return null;
        double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration),
            key => effects[key],
            key => Own(key) + (key == SkillDurationModifiers.IncreasedDuration ? Get(extraDurationPctStat) : 0));
        int secondary = Own(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius);
        int radius = SkillArea.Radius(secondary > 4 ? secondary : 18 + secondary,
            key => Get(key) + (key == SkillArea.BaseIncreased ? Own(Stat.FrostBoltNovaRadiusPlusPct) : 0), spell: true);
        // Increases OverTime does not add: area, spell (when the skill admits spell modifiers), trap/totem and the
        // skill's own copies of the generic/typed/DoT increases.
        int ownIncrease = (int)Math.Round(DamageStats.GlobalDamageIncrease(Own)
            + Own(Stat.ColdDamagePlusPct) + Own(Stat.ElementalDamagePlusPct)
            + Own(Stat.DamageOverTimePlusPct) + Own(Stat.ColdDamageOverTimePlusPct));
        int extraIncrease = ownIncrease
            + (int)Math.Round((double)Get(Stat.AreaDamagePlusPct) + Get(Stat.DamageOverTimePlusPctWithSpells)
                + (Own(Stat.SpellDamageModifiersApplyToSkillDot) != 0 ? DamageStats.SpellIncrease(Get) : 0)
                + (trap ? Get(Stat.TrapDamagePlusPct) + Get(Stat.TrapOrMineDamagePlusPct) : 0)
                + (totem ? Get(Stat.TotemDamagePlusPct) : 0));
        double dps = effects.OverTime(basis, DamageType.Cold, extraIncrease)
            * OverTimeDotCorrection(effects, DamageType.Cold,
                (double)Get(Stat.DotMultiplierPlus) + Get(Stat.ColdDotMultiplierPlus)
                + Get(Stat.DamageOverTimeMultiplierPlusWithSpells));
        double more = 1;
        foreach (uint stat in ColdGroundMore) more *= Math.Max(0, 1 + Own(stat) / 100d);
        if (trap) more *= Math.Max(0, 1 + Get(Stat.SkitterbotsTrapMineDamagePlusPctFinal) / 100d);
        more *= DamageStats.ElementalMore(Get(Stat.OccultistColdDamagePlusPctFinal))
            * DamageStats.ElementalMore(Get(Stat.CombinedElementalDamagePlusPctFinal));
        double dotMore = Game.SupportedDotMore(DamageType.Cold, Get);
        double duplicate = Math.Max(0, 1 + Get(Stat.DeliriumAuraDamageOverTimePlusPctFinal) / 100d)
            * Math.Max(0, 1 + Get(Stat.TricksterDamageOverTimePlusPctFinal) / 100d)
            * Math.Max(0, 1 + Get(Stat.DamagePlusPctFinalPerEquippedItemFromSupporterMap) / 100d);
        if (duplicate > 0) dotMore /= duplicate; else dotMore = 0;
        dps *= more * dotMore;
        dps = new SkillDamageContext(SkillHitKind.Spell, effects.Stats)
            .OverTime(new(DamageType.Cold, dps, duration)).DamagePerSecond;
        if (applySpellDamageMore && Own(Stat.SpellDamageModifiersApplyToSkillDot) != 0)
            dps *= PlayerHitDamage.SpellDamageMore(effects.Stats.GetValueOrDefault, DamageTypeHistory.Cold);
        int perMinute = (int)Math.Clamp(Math.Round(dps), 0, int.MaxValue);
        if (perMinute <= 0 || duration <= 0 || radius <= 0) return null;
        var stats = new Dictionary<uint, int>
        {
            [Stat.BaseColdDamageTakenPerMinute] = perMinute,
            [Stat.ActionSpeedMinusPctFromChill] = 10,
        };
        return new(stats, radius, duration, merged);
    }

    static MercenaryColdGroundResult? MercenaryVortexTrapGround(Player player, SpawnedMonster monster) =>
        MercenaryColdGround(player, monster, MercenaryVortexTrapEffect, Stat.FrostBoltNovaDurationPlusPct,
            trap: true, applySpellDamageMore: false);

    static async Task MercenaryCreepingFrostImpact(Player player, GameArea area, uint id, SpawnedMonster monster,
        MonsterAttack attack, ushort sequence, Func<uint, int> get, double burstRadius, (int X, int Y) at)
    {
        if (!ReferenceEquals(player.Area, area)) return;

        // The projectile runtime hits the connection that triggered the trap and its allied actors.
        foreach (var peer in AreaPlayers(player))
            if (!ReferenceEquals(peer, player))
                await MonsterPeerAreaHit(peer, area, id, monster, attack, at, burstRadius, sequence);

        if (!ReferenceEquals(player.Area, area)) return;
        int limit = get(Stat.ArcticBreathMaximumNumberOfSkullsAllowed);
        if (GroundKindOf("Maelstorm") is not { } maelstrom || limit <= 0
            || MercenaryColdGround(player, monster, MercenaryCreepingFrostTrap,
                Stat.ArcticBreathDurationPlusPct, trap: true, applySpellDamageMore: true) is not { } ground) return;
        double speed = 10 * Math.Max(0, 1 + ((long)ground.MergedStats.GetValueOrDefault(Stat.ArcticBreathChillingAreaMovementVelocityPlusPct)
            + ground.MergedStats.GetValueOrDefault(Stat.ChillingAreaMovementVelocityPlusPct)) / 100d);
        var kind = maelstrom with
        {
            Type = "CreepingFrost", Art = "Metadata/Effects/Spells/arctic_breath_02/aura/arctic_aura.ao",
            ArtRadius = 23 * WorldPerCell, UseEffectObject = true,
        };
        System.Diagnostics.Debug.Assert(burstRadius > 0 && ground.Radius > 0 && ground.Seconds > 0);
        await PlaceHostileGround(player, id, kind, ground.Stats, at, ground.Radius, ground.Seconds,
            combatParticipants: monster.CombatParticipants, moveSpeed: speed, moveLimit: limit, expectedArea: area);
    }
}
