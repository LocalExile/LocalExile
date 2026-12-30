using GameServer.Core.World;

public static partial class Game
{
    const ushort ExsanguinateDamageRow = 1794;
    const ushort ReapDamageRow = 1823;
    internal const int MercenaryReapEffect = 11846;
    const int MercenaryExsanguinateEffect = 11812;

    static MonsterDebuffSpec? MercenaryBloodSpellDebuff(Player player, SpawnedMonster monster, int effect)
    {
        var own = NativeMonsterSkillStats(SkillsFor(player), effect, monster.Level);
        int Get(uint key) => NativeMonsterStat(own, key);
        var modifiers = monster.Effects;
        bool tendrils = effect == MercenaryExsanguinateEffect;
        int increased = Get(Stat.SpellDamagePlusPct) + modifiers[Stat.SpellDamagePlusPct]
            + Get(Stat.DamageOverTimePlusPctWithSpells) + modifiers[Stat.DamageOverTimePlusPctWithSpells]
            + (tendrils ? Get(Stat.ExsanguinateDamagePlusPct) + modifiers[Stat.ExsanguinateDamagePlusPct]
                : Get(Stat.AreaDamagePlusPct) + modifiers[Stat.AreaDamagePlusPct]);
        double seconds = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), key =>
            tendrils && key == Stat.SkillEffectDurationPlusPct
                ? modifiers[key] + Get(Stat.ExsanguinateDurationPlusPct) + modifiers[Stat.ExsanguinateDurationPlusPct]
                : modifiers[key], Get,
            effect == MercenaryVaalReapEffect ? SkillDurationModifiers.Kinds.Vaal : SkillDurationModifiers.Kinds.None);
        double dotMultiplier = (double)Get(Stat.DotMultiplierPlus) + modifiers[Stat.DotMultiplierPlus]
            + Get(Stat.PhysicalDotMultiplierPlus) + modifiers[Stat.PhysicalDotMultiplierPlus]
            + Get(Stat.DamageOverTimeMultiplierPlusWithSpells) + modifiers[Stat.DamageOverTimeMultiplierPlusWithSpells];
        int damage = (int)Math.Clamp(modifiers.OverTime(Get(Stat.BasePhysicalDamageToDealPerMinute), DamageType.Physical, increased)
            * OverTimeDotCorrection(modifiers, DamageType.Physical, dotMultiplier), 0, int.MaxValue);
        return damage > 0 && seconds > 0 ? new(tendrils ? ExsanguinateDamageRow : ReapDamageRow,
            new Dictionary<uint, int> { [Stat.BasePhysicalDamageTakenPerMinute] = damage }, seconds) : null;
    }

    static readonly RuleTable<GameArea, Dictionary<uint, SpawnedMonster>> BloodSpellMonsters = new();
    static readonly RuleTable<SpawnedMonster, BloodSpellEffects> BloodSpellDebuffs = new();

    public sealed record BloodSpellCast(Player Caster, ushort Skill, double Dps, double Seconds, bool Reap, bool BloodCharges, DamageType Type, uint? SourceId = null);
    sealed class BloodSpellEffects(double now)
    {
        internal readonly BloodSpellDamage Tendrils = new(now, ExsanguinateDamageRow);
        internal readonly BloodSpellDamage Reap = new(now, ReapDamageRow);
        internal bool Idle => Tendrils.Idle && Reap.Idle;
    }

    sealed class BloodSpellDamage(double at, ushort buffRow)
    {
        internal readonly record struct Application(BloodSpellCast Cast, double From, double Ends);
        internal readonly List<Application> Active = [];
        internal PendingDotDamage Damage;
        internal List<Application>? ExpiredMarks;
        internal bool Idle => Active.Count == 0 && ExpiredMarks is not { Count: > 0 };

        // Ray, Blight and Essence Drain can still kill inside this payment interval.
        // Keep its marks for the rest of the pass, even when the last Reap expired.
        double paidThrough = double.NegativeInfinity;
        internal void FinishPayment(double now)
        {
            if (ExpiredMarks is { } marks)
                for (int i = marks.Count - 1; i >= 0; i--)
                    if (marks[i].Ends <= paidThrough) marks.RemoveAt(i);
            paidThrough = now;
        }
        internal bool HasBurningAt(double now)
        {
            foreach (var application in Active)
                if (application.Cast.Type == DamageType.Fire && application.From <= now && application.Ends > now) return true;
            return false;
        }
        uint shownSource;
        ushort shownSkill;
        int shownStacks;
        double shownUntil;

        internal void Accrue(SpawnedMonster monster, double now)
        {
            while (at < now && Active.Count != 0)
            {
                double end = now, physical = 0, fire = 0, strongest = 0;
                Player? caster = null;
                DamageType strongestType = DamageType.Physical;
                foreach (var application in Active)
                {
                    end = Math.Min(end, application.Ends);
                    if (application.Cast.Type == DamageType.Fire) fire += application.Cast.Dps;
                    else physical += application.Cast.Dps;
                    if (application.Cast.Dps <= strongest) continue;
                    strongest = application.Cast.Dps;
                    strongestType = application.Cast.Type;
                    caster = application.Cast.Caster;
                }
                if (end > at)
                {
                    if (buffRow == ReapDamageRow)
                        Damage.Accrue(monster, at, end, strongestType, strongest, caster);
                    else if (fire == 0 || physical == 0)
                        Damage.Accrue(monster, at, end, strongestType, physical + fire, caster);
                    else
                    {
                        if (MonsterDotTakenBoundaries(monster, at, end) is { } cuts)
                            foreach (double cut in cuts) AccrueMixed(monster, cut);
                        AccrueMixed(monster, end);
                    }
                }
                at = Math.Max(at, end);
                for (int i = Active.Count - 1; i >= 0; --i)
                {
                    if (Active[i].Ends > at) continue;
                    if (Active[i].Cast.BloodCharges) (ExpiredMarks ??= []).Add(Active[i]);
                    Active.RemoveAt(i);
                }
            }
            at = Math.Max(at, now);
        }

        // Exsanguinate can stack physical and converted fire damage. Compare each stack
        // after mitigation so a resisted or immune application cannot take another's kill.
        void AccrueMixed(SpawnedMonster monster, double end)
        {
            double sample = Math.BitDecrement(end);
            double physical = MonsterDotTaken(monster, DamageType.Physical, sample);
            double fire = MonsterDotTaken(monster, DamageType.Fire, sample);
            double total = 0, strongest = 0;
            Player? caster = null;
            foreach (var application in Active)
            {
                var cast = application.Cast;
                double rate = cast.Dps * (cast.Type == DamageType.Fire ? fire : physical);
                total += rate;
                if (rate <= strongest) continue;
                strongest = rate;
                caster = cast.Caster;
            }
            Damage.Add(at, end, total, caster);
            at = end;
        }

        internal void Add(BloodSpellCast cast, double now, double rate)
        {
            double from = now, until = now + cast.Seconds / Math.Max(.25, rate);
            if (cast.Reap)
            {
                // A stronger refresh replaces the damage after accrual, but the same
                // caster's mark was already present during the unpaid interval.
                for (int i = Active.Count - 1; i >= 0; i--)
                {
                    var prior = Active[i];
                    if (!ReferenceEquals(prior.Cast.Caster, cast.Caster) || prior.Cast.SourceId != cast.SourceId
                        || prior.Cast.BloodCharges != cast.BloodCharges || prior.Ends > until || prior.Cast.Dps > cast.Dps) continue;
                    from = Math.Min(from, prior.From);
                    Active.RemoveAt(i);
                }
            }
            else if (Active.Count == 3)
            {
                int first = 0;
                for (int i = 1; i < Active.Count; ++i)
                    if (Active[i].Ends < Active[first].Ends) first = i;
                Active.RemoveAt(first);
            }
            Active.Add(new(cast, from, until));
        }

        internal void Retime(SpawnedMonster monster, double now, double from, double to)
        {
            Accrue(monster, now);
            for (int i = 0; i < Active.Count; ++i)
                Active[i] = Active[i] with { Ends = RecipientEffectTime.RetimedDeadline(Active[i].Ends, now, from, to) };
        }

        internal void Present(GameArea area, uint id, double now)
        {
            Application? visible = null;
            foreach (var application in Active)
                if (visible is null || (buffRow == ReapDamageRow
                    ? application.Cast.Dps > visible.Value.Cast.Dps : application.Ends > visible.Value.Ends))
                    visible = application;
            int stacks = buffRow == ReapDamageRow ? Math.Min(1, Active.Count) : Active.Count;
            uint source = visible?.Cast.SourceId ?? visible?.Cast.Caster.Id ?? 0;
            ushort skill = visible?.Cast.Skill ?? 0;
            double until = visible?.Ends ?? 0;
            if (stacks == shownStacks && source == shownSource && skill == shownSkill && until == shownUntil) return;
            if (shownStacks != 0 && (stacks == 0 || source != shownSource || skill != shownSkill))
                area.Buffs.Clear(id, buffRow, shownSource);
            if (stacks != 0)
                area.Buffs.Set(id, new(buffRow, source, skill, U68: Buff.Seconds(until - now),
                    Stacks: (ushort)stacks, KeepInstance: true));
            (shownSource, shownSkill, shownStacks, shownUntil) = (source, skill, stacks, until);
        }
    }

    static bool IsReap(string? effect) => effect is "Reap" or "ReapAltX" or "ReapAltY" or "ReapRoyale";

    static bool IsBloodSpell(string? effect) => IsReap(effect)
        || effect is "Exsanguinate" or "ExsanguinateAltX" or "ExsanguinateAltY";

    static (double Dps, DamageType Type) BloodSpellDps(Player player, ushort skill, bool reap,
        IReadOnlyDictionary<uint, int> caster, IReadOnlyDictionary<uint, int> own, double more,
        double now, double duration, bool totem = false, bool? mine = null, bool preview = false)
    {
        int Caster(uint k) => caster.GetValueOrDefault(k);
        int Own(uint k) => own.GetValueOrDefault(k);
        int Get(uint k) => ActorScale.Saturate((long)Caster(k) + Own(k));
        double baseDps = Own(Stat.BasePhysicalDamageToDealPerMinute) / 60d;
        bool fire = Get(reap ? Stat.ReapDebuffDealsFireDamageInsteadOfPhysicalDamage
            : Stat.ExsanguinateDebuffDealsFireDamageInsteadOfPhysicalDamage) != 0;
        DamageType type = fire ? DamageType.Fire : DamageType.Physical;
        if (baseDps <= 0 || duration <= 0 || DamageStats.ProhibitedOverTime(type, Get)) return (0, type);
        double increased = DamageStats.GlobalDamageIncrease(Get) + Get(Stat.DamageOverTimePlusPct) + Get(Stat.DamageOverTimePlusPctWithSpells);
        if (fire)
        {
            increased += (double)Get(Stat.FireDamagePlusPct) + Get(Stat.ElementalDamagePlusPct)
                + Get(Stat.FireDamageOverTimePlusPct) + Get(Stat.BurnDamagePlusPct);
            more *= DamageStats.ElementalMore(Get(Stat.CombinedElementalDamagePlusPctFinal));
        }
        else
            increased += (double)Get(Stat.PhysicalDamagePlusPct) + Get(Stat.PhysicalDamageOverTimePlusPct);
        bool spellDamage = Own(Stat.SpellDamageModifiersApplyToSkillDot) != 0;
        if (spellDamage)
        {
            increased += DamageStats.SpellIncrease(Get);
            more *= Factor(Get(Stat.SpellDamageAuraSpellDamagePlusPctFinal))
                * Factor(Get(Stat.RighteousFireSpellDamagePlusPctFinal))
                * Factor(Get(Stat.SpellDamagePlusPctFinalFromArcaneSurge));
            if (Get(Stat.KeystonePainAttunement) != 0 && Get(Stat.OnLowLife) != 0) more *= 1.3;
        }
        if (!reap) increased += Get(Stat.ExsanguinateDamagePlusPct);
        if (reap)
        {
            increased += (double)Get(Stat.AreaDamagePlusPct) + Get(Stat.BloodreapDamagePlusPct);
            int opportunistic = Get(Stat.DamagePlusPctFinalIfThereIsAtMost1RareOrUniqueEnemyNearby);
            if (!preview && opportunistic != 0 && AtMostOneRareEnemy(player, now)) more *= Factor(opportunistic);
            more *= Factor(Own(Stat.SupportAreaConcentrateAreaDamagePlusPctFinal))
                * Factor(Own(Stat.IncAoePlusMoreAreaDamagePlusPctFinal));
        }
        if (totem)
        {
            increased += Get(Stat.TotemDamagePlusPct);
            more *= Factor(Own(Stat.SupportTotemDamagePlusPctFinal)) * Factor(Own(Stat.SupportAdditionalTotemDamagePlusPctFinal));
        }
        if (mine.HasValue)
        {
            increased += Get(mine.Value ? Stat.MineDamagePlusPct : Stat.TrapDamagePlusPct);
            more *= Factor(Caster(Stat.SkitterbotsTrapMineDamagePlusPctFinal))
                * Factor(Own(Stat.SupportTrapAndMineDamagePlusPctFinal));
            more *= mine.Value
                ? Factor(Own(Stat.SupportGemMineDamagePlusPctFinal)) * Factor(Own(Stat.SupportRemoteMine2DamagePlusPctFinal))
                    * Factor(Own(Stat.SupportLocusMineDamagePlusPctFinal))
                : Factor(Own(Stat.SupportTrapDamagePlusPctFinal)) * Factor(Own(Stat.SupportClustertrapDamagePlusPctFinal))
                    * Factor(Own(Stat.SupportMultithrowDamagePlusPctFinal));
        }
        foreach (uint stat in EssenceDrainSupportMore)
            if (stat is not (Stat.SupportVoidManipulationChaosDamagePlusPctFinal
                or Stat.SupportPhysChaosProjectileChaosDamageOverTimePlusPctFinal))
                more *= Factor(Own(stat));
        more *= GhorrDotMore(player, skill)
            * Factor(Own(Stat.SupportCastOnCritSpellDamagePlusPctFinal))
            * Factor(Own(Stat.CastOnDamageTakenDamagePlusPctFinal))
            * Factor(Own(Stat.CastOnWardBreakDamagePlusPctFinal))
            * Factor(player.PlayerLife == 0 ? Own(Stat.CastOnDeathDamagePlusPctFinalWhileDead) : 0)
            * Factor(Own(Stat.SupportCastWhileChannellingTriggeredSkillDamagePlusPctFinal))
            * Factor(Own(Stat.UniqueRingSupportEffectDamagePlusPctFinal));
        if (fire)
            more *= Factor(Own(Stat.SupportBurningDamagePlusPctFinal))
                * Factor(Own(Stat.SupportGemElementalDamagePlusPctFinal))
                * Factor(Own(Stat.SupportChanceToIgniteFireDamagePlusPctFinal));
        else
            more *= Factor(Own(Stat.SupportBrutalityPhysicalDamagePlusPctFinal)) * Factor(Get(Stat.HeraldOfPurityPhysicalDamagePlusPctFinal));
        more *= LifetapDamageOverTimeMore(player, now, Own);
        double multiplier = 1 + ((double)Get(Stat.DotMultiplierPlus) + Get(fire ? Stat.FireDotMultiplierPlus : Stat.PhysicalDotMultiplierPlus)
            + Get(Stat.DamageOverTimeMultiplierPlusWithSpells)) / 100d;
        double dps = baseDps * Factor(increased) * more * Math.Max(0, multiplier)
            * Game.SupportedDotMore(type, Get, spell: spellDamage, includeCharges: true, lifetap: false);
        var damage = new SkillDamageContext(SkillHitKind.Spell, caster).OverTime(new(type, dps, duration));
        return (damage.DamagePerSecond, type);

        static double Factor(double pct) => Math.Max(0, 1 + pct / 100d);
    }

    static BloodSpellCast? CaptureBloodSpell(Player player, ushort skill, bool reap,
        IReadOnlyDictionary<uint, int> caster, IReadOnlyDictionary<uint, int> own, double more,
        double now, bool totem = false, bool? mine = null,
        SkillDurationModifiers.Kinds durationKinds = SkillDurationModifiers.Kinds.None)
    {
        int Caster(uint k) => caster.GetValueOrDefault(k);
        int Own(uint k) => own.GetValueOrDefault(k);
        int Get(uint k) => ActorScale.Saturate((long)Caster(k) + Own(k));
        double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration),
            key => !reap && key == Stat.SkillEffectDurationPlusPct
                ? ActorScale.Saturate((long)Caster(key) + Get(Stat.ExsanguinateDurationPlusPct))
                : Caster(key),
            Own, durationKinds);
        var (dps, type) = BloodSpellDps(player, skill, reap, caster, own, more, now, duration, totem, mine);
        return dps > 0 ? new(player, skill, dps, duration, reap, reap && !totem && mine is null, type) : null;
    }

    public static void ApplyBloodSpellLocked(GameArea area, uint id, SpawnedMonster monster, BloodSpellCast cast, double now)
    {
        if (monster.Dead || monster.Life == 0 || monster.Invulnerable || monster.EntranceGrace) return;
        if (!BloodSpellDebuffs.TryGetValue(monster, out var effects))
        {
            BloodSpellDebuffs.Add(monster, effects = new(now));
            BloodSpellMonsters.GetOrCreateValue(area)[id] = monster;
        }
        var damage = cast.Reap ? effects.Reap : effects.Tendrils;
        damage.Accrue(monster, now);
        damage.Add(cast, now, monster.RecipientDebuffRate);
        damage.Present(area, id, now);
    }

    static bool HasBloodSpellDamage(GameArea area) =>
        BloodSpellMonsters.TryGetValue(area, out var monsters) && monsters.Count != 0;

    static bool BloodSpellBurning(SpawnedMonster monster, double now) =>
        BloodSpellDebuffs.TryGetValue(monster, out var effects)
        && (effects.Tendrils.HasBurningAt(now) || effects.Reap.HasBurningAt(now));

    static void RetimeBloodSpells(GameArea area, uint id, SpawnedMonster monster, double now, double from, double to)
    {
        if (!BloodSpellDebuffs.TryGetValue(monster, out var effects)) return;
        effects.Tendrils.Retime(monster, now, from, to);
        effects.Reap.Retime(monster, now, from, to);
        effects.Tendrils.Present(area, id, now);
        effects.Reap.Present(area, id, now);
    }

    static void SettleReapMarksOnDeathLocked(GameArea area, SpawnedMonster monster, Player? reapHitOwner,
        double? reapDamageEnd)
    {
        if (!BloodSpellDebuffs.TryGetValue(monster, out var effects)) return;
        var marks = effects.Reap.Active;
        if (effects.Reap.ExpiredMarks is { } expired)
        {
            if (reapDamageEnd.HasValue) marks.AddRange(expired);
            expired.Clear();
        }
        // Charge loss is once per marked caster, even when someone else deals the killing blow.
        while (marks.Count > 0)
        {
            var mark = marks[^1];
            marks.RemoveAt(marks.Count - 1);
            var caster = mark.Cast.Caster;
            if (!mark.Cast.BloodCharges || ReferenceEquals(caster, reapHitOwner) || caster.Area != area
                || caster.Closed || caster.LeavingArea || caster.PlayerLife == 0 || caster.BloodCharges == 0) continue;
            double at = reapDamageEnd is { } end ? Math.BitDecrement(end) : ProjectileWorldTime(caster);
            if (at < mark.From || at >= mark.Ends) continue;
            --caster.BloodCharges;
            caster.KillShares.Enqueue(_ => SendBloodCharges(caster, "marked by Reap"));
            marks.RemoveAll(mark => ReferenceEquals(mark.Cast.Caster, caster));
        }
    }
}
