using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using static Game;
using static Program;

/// <summary>
/// The kinds of monster skill a kit plays beyond a hit (BossKits): auras up from the spawn, travel skills that carry the
/// monster to the player, war cries and buffs on itself, and curses on the player. A skill's stats are its granted
/// effect's at the monster's level (GolemData.Skill), named as the monster mods name them; its look is the
/// BuffDefinitions row of its family (the player's aura and curse rows, AuraCatalog, else the row of its snake-case
/// name). A Rogue Exile's archetype is its variety's GrantedEffectsKeys: Hatred and Rain of Arrows for Orra Greengate,
/// Leap Slam, Shield Charge and Enduring Cry for the Marauders.
/// </summary>
public static partial class MonsterSkills
{
    const int MercenaryArcticArmour = 2335, HailrakeArcticArmour = 2337, DrenchedArcticArmour = 2339;
    public const int MercenaryLeapSlam = 110, MercenaryFireSlam = 8910;
    static bool LeavesArcticTrail(int? effect) => effect is MercenaryArcticArmour or HailrakeArcticArmour;
    internal const int MercenaryCyclone = 2529;
    internal const int Brambleback = 8557, BramblebackEnrage = 8153, BramblebackEnragedLeap = 871;
    const int BramblebackLeap = 870;
    // Mods[6468] StanceHarvestBrambleHulkRun supplies the final movement multiplier.
    static readonly IReadOnlyDictionary<uint, int> BramblebackRunning = new Dictionary<uint, int>
    {
        [Stat.StanceMovementSpeedPlusPctFinal] = 130,
    };
    const int FleshrendRaiseZombie = 679, FleshrendMassRaiseWindup = 8067;
    internal const int FleshrendRaisePayload = 9668;
    const double FleshrendMassRaiseRadius = 22;
    static readonly SkillCatalog.MonsterSummonInfo FleshrendZombie = new(2246, 1, 0, true, 0, 0);

    // 8067 is the cast. Its ExecuteGEAL child (9668) triggers the same RaiseZombie on selected corpses.
    internal static bool IsFleshrendRaise(int effect) => effect is FleshrendRaiseZombie or FleshrendMassRaiseWindup;

    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadMonsterSkillsData()
    {
        CorpseSkills = LoadCorpseSkills();
        BuffRows = LoadBuffRows();
        Dashes = LoadDashes();
    }

    /// <summary>How long a buff or curse lasts when its skill names no duration.</summary>
    const double SelfSeconds = 4, CurseSeconds = 8;
    const double ThornsAllyReach = 45;

    internal const int HydraTeleportShot = 6052;

    const int MolluscIllusoryWarp = 4008;
    internal const int BlackguardTeleportStrike = 6690;
    internal static bool UseNativeCooldown(int effect) =>
        effect is BlackguardTeleportStrike or MolluscIllusoryWarp or DrenchedArcticArmour || AllyThornsRow(effect) != 0;

    /// <summary>How far a travel skill reaches and the nearest the player must be for it (cells, ours): within the
    /// nearer, the monster walks or swings.</summary>
    public const double TravelReach = 45, TravelMinRange = 14;

    /// <summary>The radius a travel's landing hits within, and where it lands short of the player (cells, ours).</summary>
    const double LandingRadius = 12, LandShort = 4;

    /// <summary>The GrantedEffects rows of the Dash action (ActiveSkills <c>dash</c>): the player's Dash and the monsters'
    /// (ExileQuickDodge, DashMercenary, MonsterQuickDodgeRun …).</summary>
    static HashSet<int> Dashes = [];

    static HashSet<int> LoadDashes()
    {
        var skills = ClientTables.Table("ActiveSkills");
        int dash = skills.Select(r => r.Text("Id")).ToList().IndexOf("dash");
        return [.. ClientTables.Table("GrantedEffects").Where(e => dash >= 0 && e.IntOrNull("ActiveSkill") == dash).Select(e => e.Index)];
    }

    static bool IsDash(int effect) => Dashes.Contains(effect);

    // Goatman: leave_ground at 233 ms and hit_ground at 866 ms of 1233 ms. Scale the selected clip
    // to the admitted action duration. Without a takeoff cue, estimate one fifth of the action.
    internal static (double Leave, double Land) LeapCues(SkillCatalog.MonsterClipContact? clip, double contact)
    {
        double land = clip is { LengthMs: > 0 } && clip.FirstEvent("hit_ground") is { Ms: > 0 } hit
            ? Math.Min(1, (double)hit.Ms / clip.LengthMs) : contact;
        double leave = clip is { LengthMs: > 0 } && clip.FirstEvent("leave_ground") is { Ms: >= 0 } start
            ? (double)start.Ms / clip.LengthMs : .2;
        return (leave < land ? leave : land / 3, land);
    }

    /// <summary>The skill's own skill_travel_distance_+% at the monster's level (ExileQuickDodge's 20: its Dash goes 36
    /// cells, where the player's base Dash goes 30). StatsOf leaves skill_ stats out of a use's stats.</summary>
    static int TravelPct(Player player, int effect, byte level) =>
        Stat.SkillTravelDistancePlusPct is var key
            ? GolemData.Skill(SkillsFor(player), effect, level).Stats.GetValueOrDefault(key) : 0;

    /// <summary>Whether an effect is a charge-rally warcry/roar (MassFrenzy, GrapplerMassFrenzy, MassPower, MassEndurance).</summary>
    public static ChargeType? RallyChargeOf(SkillCatalog skills, int effect) =>
        SkillCatalog.ActionTypeId(effect) switch
        {
            "MassFrenzy" => ChargeType.Frenzy,
            "MassPower" => ChargeType.Power,
            "MassEndurance" => ChargeType.Endurance,
            _ => null,
        };

    const int MercenaryVaalVitality = 1976, MercenaryVaalGrace = 1993;
    internal static bool TemporaryExileAura(int effect) =>
        effect is 1964 or 1965 or 1966 or MercenaryVaalVitality or MercenaryVaalGrace or 1995 or 1996;
    internal const int ProximityShieldEffect = 2830, LegionProximityShieldEffect = 2831, MercenaryProximityShield = 2843;
    internal const int MonsterSmokeMineEffect = 2806;
    const int AxisLeapSlamFireEffect = 817, AxisLeapSlamFireDamageEffect = 818, AxisLeapSlamBurningGroundEffect = 5724;
    internal static bool IsCastProximityShield(int? effect) => effect is ProximityShieldEffect or LegionProximityShieldEffect or MercenaryProximityShield;

    /// <summary>What the skill does beyond a hit; null for a plain hit or a permanent spawn aura.</summary>
    public static MonsterSkillShape? ShapeOf(SkillCatalog skills, int effect)
    {
        if (effect == Game.MercenaryVaalArcticArmour) return MonsterSkillShape.Self;
        if (effect is MercenaryBaneEffect or MercenaryBlightEffect or MercenaryBladeVortexEffect or MercenaryStaticBallEffect
            or MercenaryChargedDash or MercenarySmokeMine or MercenaryLightningWarpTrap or MercenaryElementalTornado) return null;
        if (Game.IsMonsterAegis(effect)) return MonsterSkillShape.Self;
        if (effect == 11461 || TemporaryExileAura(effect) || IsCastProximityShield(effect) || effect == BramblebackEnrage) return MonsterSkillShape.Self;
        if (IsFleshrendRaise(effect) || IsNonPlayerOffering(effect) || effect == MercenaryRaiseSpectre)
            return MonsterSkillShape.Corpse;
        if (AllyThornsRow(effect) != 0 || effect is IceElementalColdThorns or GrennTempestShield
            or MercenaryTempestShield or Game.PerandusTempestShield or Game.MonsterTempestShield)
            return MonsterSkillShape.Self;
        if (effect is MercenaryMoltenShell or MercenaryWitheringStep) return MonsterSkillShape.Self;
        if (effect is MolluscIllusoryWarp or BlackguardTeleportStrike or MonsterSmokeMineEffect) return MonsterSkillShape.Travel;
        if (effect is MercenaryArcticArmour or HailrakeArcticArmour or DrenchedArcticArmour || skills.EffectId(effect) == "MonsterPhaseRun") return MonsterSkillShape.Self;
        if (IsMercenaryArrowClone(effect)) return null;
        if (effect == MercenaryCallOfSteel) return MonsterSkillShape.Self;
        if (effect is MercenarySpiderAspect or MercenaryFrostShield) return MonsterSkillShape.Self;
        if (MercenaryHeraldRow(effect) != 0) return MonsterSkillShape.Self;
        if (skills.IsAura(effect)) return null;
        if (skills.EffectId(effect) == "RestoreEnergyShield") return MonsterSkillShape.Self;
        if (TargetsMonsterAlly(effect)) return MonsterSkillShape.Self;
        if (SkillCatalog.ActionTypeId(effect) == "CastGroundEffect") return null;
        if (RallyChargeOf(skills, effect) is not null) return MonsterSkillShape.Self;
        if (ActionClasses.OfEffect(effect)?.SelfBuff is not null) return MonsterSkillShape.Self;
        // A skill on a corpse: Bodyswap travels to one, Volatile Dead, Cremation and Detonate Dead hit from them. One that
        // raises a minion from it is no hit (the server raises none).
        if (IsCorpseSkill(effect))
            return skills.HasType(effect, "Minion") ? null : skills.IsTravel(effect) ? MonsterSkillShape.Travel : MonsterSkillShape.Corpse;
        if (skills.HasType(effect, "Hex") || MonsterMark(effect) != 0) return MonsterSkillShape.Curse;
        // Classic non-channelled monster Cyclone (ActionType Cyclone, 0x00c8) spins along a walk to the target.
        if (IsCyclone(effect) && (effect == MercenaryCyclone || !skills.IsChannelled(effect))) return MonsterSkillShape.Travel;
        // A travel that summons or channels plays as no simple move (Blink Arrow's clone, Charged Dash's hold).
        if (skills.IsTravel(effect) && !skills.IsChannelled(effect) && !skills.HasType(effect, "Minion")) return MonsterSkillShape.Travel;
        // A boss's own teleport and a monster-only movement skill carry it the same way (BossMoves).
        if (BossMoves.IsMove(skills, effect)) return MonsterSkillShape.Travel;
        if (skills.IsWarcry(effect)) return MonsterSkillShape.Self;
        if (skills.HasType(effect, "Buff") && !skills.IsAttack(effect) && !skills.IsProjectile(effect)
            && !(skills.HasType(effect, "DamageOverTime") && skills.HasType(effect, "AreaSpell")))
            return MonsterSkillShape.Self;
        return null;
    }

    /// <summary>A Cyclone that spins along a walk to its target, or a whirling charge, the same walk over a longer way.</summary>
    internal static bool IsCyclone(int effect) => effect == MercenaryCyclone || SkillCatalog.ActionTypeId(effect) == "Cyclone" || IsWhirlingCharge(effect);

    /// <summary>The action WhirlingCharge: the Bone Stalkers' and the Vaal constructs' spin, Vagan's, Kirac's, the Guardian of the
    /// Phoenix' and the Cyclone of Lunaris and her sisters.</summary>
    internal static bool IsWhirlingCharge(int effect) => SkillCatalog.ActionTypeId(effect) == "WhirlingCharge";

    /// <summary>Its use, with its stats at the monster's level and its look; null when the skill is a plain hit.</summary>
    public static MonsterSkillUse? UseOf(SkillCatalog skills, int effect, byte level)
    {
        if (effect == 11461)
            return new(MonsterSkillShape.Self, 0, 8, GolemData.Skill(skills, effect, level).Stats, Radius: 30);
        if (effect == TrialmasterTether.Effect) return TrialmasterTether.Use(skills, level);
        if (effect is MercenaryTrarthusBladefall or MercenarySpiderAspect)
            return new(MonsterSkillShape.Self, 0, double.PositiveInfinity, GolemData.Skill(skills, effect, level).Stats);
        if (TargetDebuffOf(skills.EffectId(effect)) is { } targetDebuff) return targetDebuff;
        if (effect == AtlasSpiderWebEffect) return SpiderWebUse(skills, effect, level);
        if (ShapeOf(skills, effect) is not { } shape) return null;
        // shortcut: use the ordinary self-buff duration until the server-side enrage duration is known.
        if (effect == BramblebackEnrage)
            return new(shape, BuffRows.GetValueOrDefault("harvest_hulk_enrage"), SelfSeconds, BramblebackRunning);

        if (IsNonPlayerOffering(effect))
        {
            var offeringStats = GolemData.Skill(skills, effect, level).Stats;
            return new(shape, NonPlayerOfferingBuffRow(effect),
                offeringStats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d, offeringStats, OnCorpse: true,
                Radius: SkillArea.Radius(OfferingBaseRadius, offeringStats.GetValueOrDefault, spell: true), Corpses: 5);
        }
        if (IsMercenaryAllyProtection(effect)) return MercenaryAllyProtectionOf(skills, effect, level, shape);
        if (IsFleshrendRaise(effect))
        {
            var raise = GolemData.Skill(skills, FleshrendRaiseZombie, level).Stats;
            int cap = raise.GetValueOrDefault(Stat.BaseNumberOfZombiesAllowed);
            return new(shape, 0, 0, raise, OnCorpse: true, Radius: FleshrendMassRaiseRadius,
                Corpses: effect == FleshrendMassRaiseWindup ? cap : 1);
        }
        if (effect == MercenaryRaiseSpectre)
            return new(shape, 0, 0, GolemData.Skill(skills, effect, level).Stats, OnCorpse: true);
        if (effect is MercenaryWitheringStep or MercenaryMoltenShell or MercenaryCallOfSteel or MercenaryFrostShield)
            return new(shape, 0, 0, GolemData.Skill(skills, effect, level).Stats);
        var (stats, seconds) = StatsOf(skills, effect, level);
        if (Game.IsMonsterAegis(effect)) return new(shape, 0, double.PositiveInfinity, stats);
        if (MercenaryHeraldRow(effect) is > 0 and var herald)
            return new(shape, herald, double.PositiveInfinity, stats);
        if (effect == MercenaryTempestShield)
        {
            System.Diagnostics.Debug.Assert(stats.GetValueOrDefault(Stat.NumberOfChains) == 1);
            stats[Stat.BaseSpellBlockPct] = stats.GetValueOrDefault(Stat.ShieldSpellBlockPct);
            stats[Stat.BaseCannotBeShocked] = 1;
            return new(shape, AuraCatalog.BuffRow("TempestShield"), double.PositiveInfinity, stats);
        }
        if (effect == 6193 && stats.Remove(Stat.RestoreSkillLifeRegenerationRatePerMinutePct, out int regen))
            stats[Stat.LifeRegenerationRatePerMinutePct] = regen;
        // The Empowering Howl's share of physical damage as extra fire is a stat of the use itself, and the hit
        // reads PhysicalDamagePctToAddAsFire from its buffs, so the two are added here rather than replacing each other.
        if (stats.TryGetValue(Stat.EmpoweringCryPhysicalDamageAddedAsFireDamagePct, out int howlFire) && howlFire != 0)
        {
            // The howl itself deals no damage. Its recipients can still inflict ailments and ground damage.
            stats.Remove(Stat.BaseDealNoDamage);
            stats[Stat.PhysicalDamagePctToAddAsFire] = stats.GetValueOrDefault(Stat.PhysicalDamagePctToAddAsFire) + howlFire;
        }
        if (RallyChargeOf(skills, effect) is ChargeType rally)
        {
            var raw = GolemData.Skill(skills, effect, level).Stats;
            uint countStat = rally switch
            {
                ChargeType.Frenzy => Stat.NumberOfFrenzyChargesToGain,
                ChargeType.Power => Stat.NumberOfPowerChargesToGain,
                ChargeType.Endurance => Stat.NumberOfEnduranceChargesToGain,
                _ => 0,
            };
            int count = Math.Max(1, raw.GetValueOrDefault(countStat));
            return new(MonsterSkillShape.Self, 0, Math.Max(seconds ?? 8.0, 4.0), stats, Radius: 45,
                RallyCharge: rally, RallyCount: count);
        }
        if (effect == MercenaryFlameLink)
        {
            var linkStats = GolemData.Skill(skills, effect, level).Stats;
            return new(shape, 0, linkStats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d, linkStats);
        }
        if (IsCorpseSkill(effect)) return CorpseUseOf(skills, effect, level, shape, stats, seconds);
        ushort row = shape == MonsterSkillShape.Curse && stats.ContainsKey(Stat.TemporalChainsActionSpeedPlusPctFinal)
            ? AuraCatalog.BuffRow("TemporalChains")
            : ActionClasses.OfEffect(effect)?.SelfBuff is { } buff && BuffRows.TryGetValue(buff(skills, effect), out ushort own)
                ? own : BuffRowOf(skills.EffectId(effect) ?? "", shape);
        if (TemporaryExileAura(effect))
        {
            row = BuffRows.GetValueOrDefault(effect switch
            {
                MercenaryVaalVitality => "vaal_aura_life_regen",
                MercenaryVaalGrace or 1995 or 1996 => "vaal_aura_dodge",
                _ => "vaal_aura_speed",
            });
            stats.Remove(Stat.BaseDealNoDamage);
            if (stats.Remove(Stat.CastSpeedPlusPct, out int cast))
                stats[Stat.BaseCastSpeedPlusPct] = cast;
            if (effect is MercenaryVaalVitality or MercenaryVaalGrace)
            {
                var native = GolemData.Skill(skills, effect, level).Stats;
                return new(shape, row, seconds ?? SelfSeconds, stats,
                    Radius: SkillArea.Radius(45, native.GetValueOrDefault, spell: true));
            }
        }
        if (IsCastProximityShield(effect))
        {
            var native = GolemData.Skill(skills, effect, level).Stats;
            int radius = effect == MercenaryProximityShield
                ? SkillArea.Radius(MonsterCastShieldRadius, native.GetValueOrDefault, spell: true)
                : MonsterCastShieldRadius;
            return new(shape, BuffRows.GetValueOrDefault("proximity_shield_aura"), seconds ?? SelfSeconds, stats, Radius: radius);
        }
        // AddBuffToTarget of the Abberath goat shamans and of the Solaris casters: the same stats, the same buff.
        if (effect is 6823 or 6824) row = BuffRows.GetValueOrDefault("abberath_minion_buff");
        if (shape == MonsterSkillShape.Self && row != 0 && BuffRows.GetValueOrDefault("immortal_call") == row)
        {
            stats[Stat.PhysicalImmunity] = 1;
            return new(shape, row, seconds is > 0 ? seconds.Value : SelfSeconds, stats);
        }
        // A variant the family name misses (NecromancerEnfeeble): without its curse row every cast stacked, unseen and unblockable.
        if (shape == MonsterSkillShape.Curse && row == 0 && skills.EffectId(effect) is { } curseId)
            foreach (var (name, curse) in CurseCatalog.All)
                if (curseId.Contains(name, StringComparison.Ordinal)) { row = curse.Buff; break; }
        if (MonsterMark(effect) is > 0 and var markRow) row = markRow;
        if (AllyThornsRow(effect) is > 0 and var thornsRow) row = thornsRow;
        if (effect == IceElementalColdThorns) row = ColdThornsBuffRow;
        // Grenn's and the Perandus variant are the same ActiveSkill (tempest_shield); their family names do not say so.
        if (effect is Game.GrennTempestShield or Game.PerandusTempestShield or Game.MonsterTempestShield)
            row = AuraCatalog.BuffRow("TempestShield");
        if (effect is MercenaryArcticArmour or HailrakeArcticArmour or DrenchedArcticArmour) row = BuffRows.GetValueOrDefault("new_arctic_armour");
        return shape switch
        {
            MonsterSkillShape.Travel => new(shape, 0, seconds ?? 0, stats,
                IsCyclone(effect) ? 0 : TravelMinRange),
            MonsterSkillShape.Curse => new(shape, row, seconds ?? CurseSeconds, stats),
            // The Burning Man's heal holds for its own 0.5 s: at 3000% a minute a one-second floor would double it.
            _ => new(shape, row, Math.Max(seconds ?? SelfSeconds, effect == MinerLanternHeal ? 0 : 1), stats)
            {
                SelfEnduranceCharges = skills.EffectId(effect) is "MonsterEnduringCry" or "EnduringCryMercenary"
                    ? stats.GetValueOrDefault(Stat.EnduringCryGrantsXAdditionalEnduranceCharges) : 0,
            },
        };
    }

    // ExecuteGEAL 69 and 71 apply these buffs directly to the actor that triggers the roar.
    static MonsterSkillUse? TargetDebuffOf(string? effectId)
    {
        (string Buff, double Seconds, uint StatId, int Value)? descriptor = effectId switch
        {
            "HarvestNessaCrabScreech" => ("harvest_crab_screech_debuff", 6, Stat.ColdDamageTakenPlusPct, 20),
            "HarvestBeastT3Roar" => ("harvest_beast_roar_debuff", 4, Stat.ActionSpeedMinusPct, 40),
            _ => null,
        };
        return descriptor is { } spec && BuffRows.TryGetValue(spec.Buff, out ushort row)
            ? new(MonsterSkillShape.TargetDebuff, row, spec.Seconds, new Dictionary<uint, int> { [spec.StatId] = spec.Value })
            : null;
    }
    internal static ushort MonsterMark(int effect) => effect switch
    {
        1181 => 74, 1216 => 78, MercenaryAlchemistsMark => AlchemistsMarkPlayerRow, _ => 0,
    };
    internal static ushort AllyThornsRow(int effect) => effect switch { 2442 => 192, 2443 => 898, _ => 0 };

    // ---- Corpses --------------------------------------------------------------------------------------------------------

    /// <summary>How far a corpse's orbs and projectiles reach the player from it (cells, ours), and how fast they fly.</summary>
    const double CorpseShotReach = 40, CorpseShotSpeed = 30;
    internal const int BirdmanConsumeCorpse = 2621;

    internal static MonsterKitSkill BirdmanCorpseSkill(Player player, MonsterCatalog.Variety variety, byte level, ushort skill)
    {
        var catalog = SkillsFor(player);
        var use = new MonsterSkillUse(MonsterSkillShape.Corpse, 0, 0, new Dictionary<uint, int>(),
            OnCorpse: true, Reach: variety.AttackRange, Corpses: 1);
        var attack = new MonsterAttack(skill, catalog.CastTimeMs(BirdmanConsumeCorpse) / 1000d,
            Math.Min(variety.AggroRange, 45), DamagePacket.Empty)
        {
            Effect = BirdmanConsumeCorpse,
            Spell = true,
            Use = use,
            Release = new("consumecorpse", 433d / 2666, null, false),
        };
        double cooldown = catalog.CooldownMs(BirdmanConsumeCorpse, catalog.MonsterEffectLevel(BirdmanConsumeCorpse, level)) / 1000d;
        return new(BirdmanConsumeCorpse, attack, cooldown);
    }

    /// <summary>A skill that targets a corpse (ActiveSkills ActiveSkillTargetTypes 6: Detonate Dead, Raise Zombie,
    /// Volatile Dead, Cremation, Bodyswap). Without one it does nothing in the client.</summary>
    // The encounter variant shares the gem's corpse target type but explicitly waives the corpse cost.
    public static bool IsCorpseSkill(int effect) => effect != MercenaryGigaRaiseZombie && CorpseSkills.Contains(effect);

    static bool HasFlag(SkillCatalog skills, int effect, uint stat)
    {
        foreach (var (key, value) in skills.EffectStats(effect, 1))
            if (key == stat) return value != 0;
        return false;
    }

    // The boss kits have no consumed-corpse path, so Droolmaw's pillar stays an ordinary boss move.
    const int DroolmawSummonPillar = 3460;

    /// <summary>Whether the effect waits for a consumed corpse (cast_on_corpse_consume): no kit picks it.</summary>
    public static bool WaitsForCorpseConsume(SkillCatalog skills, int effect) =>
        effect != DroolmawSummonPillar && HasFlag(skills, effect, Stat.CastOnCorpseConsume);

    /// <summary>A skill cast when its user's corpse skill takes a corpse (cast_on_corpse_consume beside a
    /// corpse_skill_has_triggers skill in the same variety: the Stationary Abyss Grub's brood, the Bestiary Kiweth
    /// minion's geyser). It is no move of its own. Only summons are cast: the client draws nothing for a geyser cast
    /// this way (real-client bench, 3.29.3c), so the Kiweth one would be unseen damage.</summary>
    public static bool CastOnConsume(SkillCatalog skills, IReadOnlyList<int> effects, int effect) =>
        WaitsForCorpseConsume(skills, effect)
        && effects.Any(other => HasFlag(skills, other, Stat.CorpseSkillHasTriggers));

    static async Task CastConsumeTriggers(Player player, uint id, SpawnedMonster m, (int X, int Y) at)
    {
        var skills = SkillsFor(player);
        foreach (var entry in m.Kit)
        {
            if (!entry.ContinuationOnly || !HasFlag(skills, entry.Effect, Stat.CastOnCorpseConsume)) continue;
            if (entry.Attack.Summon is { } summon && SummonReadyLocked(player, id, m, entry.Attack, AreaTime(player)))
                await MonsterSummon(player, id, m, summon, at);
        }
    }

    const int MercenaryBodyswap = 8868, ExileCorpseWarp = 8874;

    static bool CanSwapToLivingTarget(int? effect) => effect is MercenaryBodyswap or ExileCorpseWarp;

    static HashSet<int> CorpseSkills = default!;

    static HashSet<int> LoadCorpseSkills()
    {
        HashSet<int> effects = [];
        if (ClientTables.TableOrNull("ActiveSkills") is not { } active || ClientTables.TableOrNull("GrantedEffects") is not { } granted) return effects;
        HashSet<int> skills = [];
        int i = 0;
        foreach (var a in active) { if (a.Ints("ActiveSkillTargetTypes").Contains(6)) skills.Add(i); i++; }
        i = 0;
        foreach (var e in granted) { if (e.IntOrNull("ActiveSkill") is int a && skills.Contains(a)) effects.Add(i); i++; }
        return effects;
    }

    /// <summary>A corpse skill's use from its stats: its area (active_skill_base_area_of_effect_radius), the corpses it
    /// takes (volatile_dead_base_number_of_corpses_to_consume), and a geyser's bursts (Cremation: one every
    /// cremation_base_fires_projectile_every_x_ms for its duration). An orb or a projectile reaches the player from the
    /// corpse; an explosion only its area.</summary>
    static MonsterSkillUse CorpseUseOf(SkillCatalog skills, int effect, byte level, MonsterSkillShape shape, Dictionary<uint, int> stats, double? seconds)
    {
        var raw = GolemData.Skill(skills, effect, level).Stats;
        int Raw(uint key) => raw.GetValueOrDefault(key);
        double radius = Raw(Stat.ActiveSkillBaseAreaOfEffectRadius) is > 0 and var r ? r : LandingRadius;
        bool shoots = skills.IsProjectile(effect) || skills.HasType(effect, "Orb");
        int corpses = Math.Max(1, Raw(Stat.VolatileDeadBaseNumberOfCorpsesToConsume));
        int every = Raw(Stat.CremationBaseFiresProjectileEveryXMs);
        int pulses = every > 0 && seconds is > 0 ? Math.Max(1, (int)(seconds.Value * 1000 / every)) : 1;
        return new(shape, 0, seconds ?? 0, stats, shape == MonsterSkillShape.Travel ? TravelMinRange : 0, OnCorpse: true,
            Radius: radius, Reach: shape == MonsterSkillShape.Travel ? radius : shoots ? CorpseShotReach : radius,
            Corpses: corpses, Pulses: pulses, PulseSeconds: every / 1000.0);
    }

    // Chunked 32×32 spatial index for dead monsters (corpses) per GameArea, lazily rebuilt when MonstersVersion,
    // MonsterMotionRevision, or DeadMonstersRevision changes. Avoids O(all corpses) scans in CorpseFor, cremation, and General's Cry.
    sealed class CorpseGrid
    {
        const int Shift = 5;
        readonly Dictionary<long, List<(uint Id, SpawnedMonster Corpse)>> chunks = [];
        readonly Stack<List<(uint Id, SpawnedMonster Corpse)>> pool = [];
        int syncedMonstersVersion = -1;
        long syncedMotionRevision = -1;
        int syncedDeadRevision = -1;
        double syncedAt = double.NaN;
        double maxCorpseArrivesAt = double.NegativeInfinity;

        public void Sync(GameArea area, List<(uint Id, SpawnedMonster Monster)> dead, double now)
        {
            if (syncedMonstersVersion == area.MonstersVersion
                && syncedMotionRevision == area.MonsterMotionRevision
                && syncedDeadRevision == area.DeadMonstersRevision
                && !(now != syncedAt && (maxCorpseArrivesAt > syncedAt || maxCorpseArrivesAt > now))) return;
            foreach (var list in chunks.Values)
            {
                list.Clear();
                pool.Push(list);
            }
            chunks.Clear();
            double latestArrival = double.NegativeInfinity;
            for (int i = 0; i < dead.Count; i++)
            {
                var (id, corpse) = dead[i];
                var at = corpse.Walk.Position(now);
                if (corpse.Walk.ArrivesAt > latestArrival) latestArrival = corpse.Walk.ArrivesAt;
                long key = ChunkKey(at.X >> Shift, at.Y >> Shift);
                if (!chunks.TryGetValue(key, out var list))
                    chunks[key] = list = pool.Count > 0 ? pool.Pop() : [];
                list.Add((id, corpse));
            }
            syncedMonstersVersion = area.MonstersVersion;
            syncedMotionRevision = area.MonsterMotionRevision;
            syncedDeadRevision = area.DeadMonstersRevision;
            syncedAt = now;
            maxCorpseArrivesAt = latestArrival;
        }

        public void Query((int X, int Y) center, double radius, List<(uint Id, SpawnedMonster Corpse)> output)
        {
            output.Clear();
            if (chunks.Count == 0) return;
            if (!double.IsFinite(radius) || radius >= int.MaxValue - 4)
            {
                foreach (var list in chunks.Values)
                    for (int i = 0; i < list.Count; i++) output.Add(list[i]);
                return;
            }
            long r = (long)Math.Ceiling(Math.Max(0, radius)) + 4;
            long cx0 = ((long)center.X - r) >> Shift, cx1 = ((long)center.X + r) >> Shift;
            long cy0 = ((long)center.Y - r) >> Shift, cy1 = ((long)center.Y + r) >> Shift;
            long spanX = cx1 - cx0 + 1, spanY = cy1 - cy0 + 1;
            if (spanX > chunks.Count || spanY > chunks.Count || spanX * spanY > chunks.Count)
            {
                foreach (var list in chunks.Values)
                    for (int i = 0; i < list.Count; i++) output.Add(list[i]);
                return;
            }
            for (int cx = (int)cx0; cx <= (int)cx1; cx++)
            {
                long hi = (long)cx << 32;
                for (int cy = (int)cy0; cy <= (int)cy1; cy++)
                {
                    if (!chunks.TryGetValue(hi | (uint)cy, out var list)) continue;
                    for (int i = 0; i < list.Count; i++) output.Add(list[i]);
                }
            }
        }

        static long ChunkKey(int cx, int cy) => (long)cx << 32 | (uint)cy;
    }

    static readonly RuleTable<GameArea, CorpseGrid> CorpseGrids = new();

    internal static void CollectCorpsesNear(GameArea area, (int X, int Y) center,
        double radius, double now, List<(uint Id, SpawnedMonster Corpse)> output, bool livingAlreadySynced = false)
    {
        output.Clear();
        if (!livingAlreadySynced) area.SyncLivingMonsters();
        if (!area.HasDeadMonsters) return;
        var dead = area.SyncDeadMonsters(livingAlreadySynced: true);
        if (dead.Count == 0) return;
        if (dead.Count <= 24)
        {
            for (int i = 0; i < dead.Count; i++) output.Add(dead[i]);
            return;
        }
        var grid = CorpseGrids.GetOrCreateValue(area);
        grid.Sync(area, dead, now);
        grid.Query(center, radius, output);
    }

    static bool IsCorpse(SpawnedMonster m) =>
        m.Dead && m.Life == 0 && !m.CorpseConsumed && CorpseTypeAllowsUse(m);

    /// <summary>The corpse a monster uses the skill on, in the area's frame: for a travel, the one nearest the player
    /// that is within its reach and brings it nearer; for a spell, the one nearest the player whose hits reach the player.
    /// Null when there is none.</summary>
    public static (uint Id, SpawnedMonster Corpse, (int X, int Y) At)? CorpseFor(Player player, SpawnedMonster m, MonsterAttack a, double now) =>
        CorpseFor(player, m, a, now, cachedAreaLists: false);

    internal static (uint Id, SpawnedMonster Corpse, (int X, int Y) At)? CorpseFor(Player player, SpawnedMonster m, MonsterAttack a, double now, bool cachedAreaLists)
    {
        if (a.Use is not { OnCorpse: true } use) return null;
        var here = m.Walk.Position(now);
        double maxSearch = Math.Max(a.Range, use.Reach);
        var dead = new List<(uint Id, SpawnedMonster Corpse)>();
        CollectCorpsesNear(player.Area, here, maxSearch, now, dead, livingAlreadySynced: cachedAreaLists);
        if (dead.Count == 0) return null;
        var playerAt = player.Walk.Position(now);
        double near = Dist(here, playerAt);
        bool eats = a.Effect == BirdmanConsumeCorpse;
        bool raises = a.Effect is int effect && IsFleshrendRaise(effect);
        bool spectre = a.Effect == MercenaryRaiseSpectre;
        bool offering = IsNonPlayerOffering(a.Effect);
        bool revives = IsReviveSkill(a.Effect);
        bool necromancy = IsNecromancerRevive(a.Effect);
        (uint, SpawnedMonster, (int, int))? best = null;
        double bestDistance = double.MaxValue;
        uint bestId = uint.MaxValue;
        for (int i = 0; i < dead.Count; i++)
        {
            var (id, corpse) = dead[i];
            if (spectre ? !MercenarySpectreCorpse(corpse, use)
                : raises || eats ? !UsableHostileCorpse(corpse) || raises && Game.MapRevives(player.Area, id)
                : necromancy ? !NecromancerRaisable(player.Area, m, corpse)
                : revives ? !RevivableCorpse(player.Area, corpse)
                : offering ? !MercenaryOfferingCorpse(corpse) : !IsCorpse(corpse)) continue;
            var at = corpse.Walk.Position(now);
            double fromMonster = Dist(here, at), fromPlayer = Dist(at, playerAt);
            bool fits = use.Shape == MonsterSkillShape.Travel
                ? fromMonster <= a.Range && fromPlayer < near - use.MinRange / 2
                : eats ? fromMonster <= use.Reach
                : fromMonster <= a.Range && (raises || offering || spectre || revives || fromPlayer <= use.Reach);
            double priority = eats || offering || spectre || revives ? fromMonster : fromPlayer;
            if (!fits || priority > bestDistance || (priority == bestDistance && id >= bestId)) continue;
            (best, bestDistance, bestId) = ((id, corpse, at), priority, id);
        }
        return best;
    }

    /// <summary>Whether the kit may choose this attack now (BossKits.Choose): a corpse skill only with a corpse for it, a
    /// summon only while its summoner has fewer of its monsters than the skill's limit (a totem is placed when there is
    /// none, not again over the one that stands). In the area's frame.</summary>
    public static bool Usable(Player player, uint id, SpawnedMonster m, MonsterAttack a, double now) =>
        Usable(player, id, m, a, now, cachedAreaLists: false);

    internal static bool BramblebackSkillReady(SpawnedMonster monster, int? effect, double now)
    {
        if (effect is not (BramblebackLeap or BramblebackEnragedLeap or BramblebackEnrage) || monster.Variety?.Row != Brambleback)
            return true;
        return (effect == BramblebackEnragedLeap) == (ActiveSkillBuff(monster, BramblebackEnrage, now) is not null);
    }

    internal static int BramblebackRunningPct(SpawnedMonster monster, double now) =>
        monster.Variety?.Row == Brambleback
            ? ActiveSkillBuff(monster, BramblebackEnrage, now)?.GetValueOrDefault(Stat.StanceMovementSpeedPlusPctFinal) ?? 0
            : 0;

    internal static bool Usable(Player player, uint id, SpawnedMonster m, MonsterAttack a, double now, bool cachedAreaLists) =>
        !ChimeraSmokeOwnsSkill(player, m, a.Effect)
        && (!LioneyeRetractArrows.Handles(m.Variety, a.Effect) || LioneyeRetractArrows.HasArrows(m, now))
        && !Game.IsMonsterAegis(a.Effect)
        && BramblebackSkillReady(m, a.Effect, now)
        && (a.Effect != MercenaryTempestShield || ActiveSkillBuff(m, MercenaryTempestShield, now) is null)
        && (a.Effect != MercenaryWitheringStep || m.Effects[Stat.AffectedByElusive] == 0)
        && (a.Effect is not int herald || MercenaryHeraldRow(herald) == 0 || ActiveSkillBuff(m, herald, now) is null)
        && (a.Effect != MercenaryTrarthusBladefall || MercenaryTrarthusReady(m, now))
        && (a.Effect != MercenarySpiderAspect || !MonsterSpiderAspectActive(m))
        && (!a.IsDischarge || HasAnyMonsterCharge(m))
        && (a.Use is not { BuffRow: > 0 } || a.Effect is not int rage || !Enraged(m, rage, now))
        && (a.Effect != DrenchedArcticArmour || ActiveSkillBuff(m, DrenchedArcticArmour, now) is null)
        && (!IsWickerRighteousFire(m.Variety, a.Effect) || !WickerRighteousFireActive(player.Area, m))
        && (a.Effect is not int allyBuff || !TargetsMonsterAlly(allyBuff) || BuffRecipient(player, id, m, allyBuff, now) is not null)
        && (a.Effect is not int volatileEffect || !SyntheteVolatiles.Handles(m.Variety, volatileEffect)
            || SyntheteVolatiles.CanUse(player, m, volatileEffect, now))
        && (!(a.Use?.Stats.GetValueOrDefault(Stat.RestoreSkillEsPct) > 0)
            || MonsterEnergyShieldOf(m) is var shield && shield.Current < shield.Max)
        && (a.Effect != MercenaryRaiseSpectre || a.Use is { } spectralUse && CanRaiseMercenarySpectre(m, spectralUse, now))
        && (!IsNonPlayerOffering(a.Effect) || MercenaryOfferingHasSummons(player.Area, id, cachedAreaLists))
        && (a.Use is not { OnCorpse: true } || a.Effect == ExileCorpseWarp || CanSwapToLivingTarget(a.Effect)
            || CorpseFor(player, m, a, now, cachedAreaLists) is not null)
        // An ally's chosen skill is its strike, which raises nothing and here deals nothing: it keeps attacking.
        && (!IsReviveSkill(a.Effect) || !m.FightsForPlayers)
        && (a.Effect is not int effect || AllyThornsRow(effect) == 0 || ThornsAlly(player, id, m.Walk.Position(now), now) != 0)
        && (a.Effect is not int raise || !IsFleshrendRaise(raise)
            || a.Use is { } corpseUse && FleshrendCanRaise(player, id, corpseUse, cachedAreaLists))
        && (a.Summon is not { Limit: > 0 } summon
            || Game.ResolveMonsterSummon(player, m, summon) is var resolved
                && Game.LivingSummonsLocked(player, id, resolved, cachedAreaLists) < resolved.Limit)
        && TowerPair.Allows(player, m, a.Effect, now)
        && Game.SiloStanceAllows(player, id, m, a.Effect)
        // A summon on its cooldown or at the cap of living summons waits too: chosen, the boss stood until it could.
        && Game.SummonReadyLocked(player, id, m, a, now, cachedAreaLists);

    /// <summary>Whether the enrage that the skill gives already stands. The buff does not stack (MergeMode 3), and Y'ara'az has
    /// two skills that give the same one.</summary>
    static bool Enraged(SpawnedMonster monster, int effect, double now) =>
        SkillCatalog.ActionTypeId(effect) is ("Enrage" or "FireEnrage") and var type
        && MonsterBuffs.TryGetValue(monster, out var buffs)
        && buffs.Active.Exists(b => b.Effect is int given && now < b.Until && SkillCatalog.ActionTypeId(given) == type);

    internal const int MonsterAllyBuffRange = 45;

    // The Burning Man's heal (ActiveSkill heal, ActiveSkillTargetTypes 4 itself and 3 an ally).
    const int MinerLanternHeal = 4025;

    // Its regeneration is counted over its own span, not by whether the buff is up when the area steps: 0.5 s holds
    // 16 frames and the area regenerates every 15, so one cast would sometimes count twice.
    internal sealed record LanternHeal(double Since, double Until, int PerMinute);
    internal static readonly RuleTable<SpawnedMonster, LanternHeal> LanternHeals = new();

    /// <summary>Starts the heal's span and gives the buff's stats without the regeneration the span now carries. A heal
    /// cast while one still runs extends it (a buff's strongest copy counts once).</summary>
    static IReadOnlyDictionary<uint, int> StartLanternHeal(SpawnedMonster monster, IReadOnlyDictionary<uint, int> stats,
        double now, double seconds)
    {
        var rest = new Dictionary<uint, int>(stats);
        if (!rest.Remove(Stat.LifeRegenerationRatePerMinutePct, out int perMinute)) return stats;
        if (LanternHeals.TryGetValue(monster, out var old) && old is { } running && running.Until >= now)
            LanternHeals.AddOrUpdate(monster,
                new(running.Since, now + seconds, Math.Max(running.PerMinute, perMinute)));
        else
            LanternHeals.AddOrUpdate(monster, new(now, now + seconds, perMinute));
        return rest;
    }

    internal static bool TargetsMonsterAlly(int effect) =>
        effect is 6193 or 6823 or 6824 or MinerLanternHeal or MercenaryFlameLink || IsMercenaryAllyProtection(effect);

    static (uint Id, SpawnedMonster Monster)? BuffRecipient(Player player, uint casterId, SpawnedMonster caster, int effect, double now)
    {
        bool flameLink = effect == MercenaryFlameLink;
        bool mercenaryAlly = flameLink || IsMercenaryAllyProtection(effect);
        if (flameLink && HasFlameLink(player, caster, now, outgoing: true)) return null;
        // shortcut: it heals itself before an ally; the client's files hold no AI script that picks the target.
        if (effect == MinerLanternHeal && caster.Life < caster.MaxLife) return (casterId, caster);
        int radius = flameLink ? LinkSkills.Range(caster.Effects[Stat.LinkSkillRangePlusPct]) : MonsterAllyBuffRange;
        var from = caster.Walk.Position(now);
        (uint Id, SpawnedMonster Monster)? best = null;
        double bestDistance = radius;
        foreach (var (id, ally) in player.Area.MonstersNear(from, radius + 4))
        {
            if (ReferenceEquals(ally, caster) || !ally.Hostile || ally.Dead || ally.Life == 0 || ally.EntranceGrace) continue;
            if (mercenaryAlly && !MercenaryAllyInParty(caster, casterId, ally, id)) continue;
            if (flameLink && (!CanReceiveFlameLink(player, casterId, caster, id, ally, now)
                || HasFlameLink(player, ally, now, outgoing: false))) continue;
            if (IsMercenaryAllyProtection(effect)
                && !CanReceiveMercenaryProtection(player, casterId, caster, id, ally, effect, now)) continue;
            if (effect == MinerLanternHeal && ally.Life >= ally.MaxLife) continue;
            if (effect == 6193 && (ally.Life >= ally.MaxLife
                || ally.Variety?.Id.StartsWith("Metadata/Monsters/Skeletons/", StringComparison.Ordinal) != true)) continue;
            double distance = Dist(from, ally.Walk.Position(now));
            if (distance > bestDistance || distance == bestDistance && best is { } previous && id >= previous.Id) continue;
            best = (id, ally);
            bestDistance = distance;
        }
        return best;
    }

    static bool UsableHostileCorpse(SpawnedMonster corpse) =>
        IsCorpse(corpse) && corpse.Hostile && corpse.OwnerId is null && !corpse.Ailments.Shattered;

    static bool FleshrendCanRaise(Player player, uint id, MonsterSkillUse use, bool cachedAreaLists = false) =>
        use.Stats.GetValueOrDefault(Stat.BaseNumberOfZombiesAllowed) > 0
        && LivingSummonsLocked(player, id, FleshrendZombie, cachedAreaLists) < use.Stats.GetValueOrDefault(Stat.BaseNumberOfZombiesAllowed);

    static async Task FleshrendRaise(Player player, uint id, SpawnedMonster caster, int action, uint corpseId, MonsterSkillUse use)
    {
        if (Monsters.Find(FleshrendZombie.Variety.ToString()) is not { Supported: true } zombie
            || !player.Area.Monsters.TryGetValue(corpseId, out var first) || !UsableHostileCorpse(first)) return;

        double now = AreaTime(player);
        var centre = first.Walk.Position(now);
        var bodies = player.Area.Monsters.Where(entry => UsableHostileCorpse(entry.Value)
            && !Game.MapRevives(player.Area, entry.Key))
            .Select(entry => (entry.Key, Corpse: entry.Value, At: entry.Value.Walk.Position(now)))
            .Where(body => body.Key == corpseId || Dist(body.At, centre) <= use.Radius)
            .OrderBy(body => body.Key == corpseId ? 0 : 1)
            .ThenBy(body => Dist(body.At, centre)).ThenBy(body => body.Key).Take(use.Corpses).ToArray();
        var modifiers = MonsterModSet.None with
        {
            Effects = MonsterModEffects.None
                .Plus(MonsterModCatalog.EncounterLifeStat, use.Stats.GetValueOrDefault(Stat.ActiveSkillMinionLifePlusPctFinal))
                .Plus(Stat.MonsterRarityDamagePlusPctFinal, use.Stats.GetValueOrDefault(Stat.ActiveSkillMinionDamagePlusPctFinal)),
        };
        (uint, int)[] size = [(Stat.BaseActorScalePlusPct, use.Stats.GetValueOrDefault(Stat.BaseActorScalePlusPct))];
        bool Current() => MonsterActionCurrent(player, id, caster, action);
        foreach (var (bodyId, corpse, at) in bodies)
        {
            if (!Current() || !FleshrendCanRaise(player, id, use)) break;
            uint spawned = await SpawnMonster(player, zombie, caster.Level, MonsterRarity.Normal, at.X, at.Y,
                unrisen: false, extraStats: size, extraMods: modifiers, ownedCurrent: Current,
                extraKit: BossKits.SummonKit(player, zombie, caster.Level),
                ownedAdmission: () => Current() && FleshrendCanRaise(player, id, use)
                    && player.Area.Monsters.TryGetValue(bodyId, out var held) && ReferenceEquals(held, corpse)
                    && UsableHostileCorpse(corpse)
                    && !Game.MapRevives(player.Area, bodyId),
                owned: (raisedId, raised) =>
                {
                    RegisterMonsterSummonLocked(raised, id, caster, FleshrendZombie);
                    Game.MarkRaised(player.Area, bodyId, raisedId);
                    corpse.CorpseConsumed = true;
                    player.Area.Monsters.Remove(bodyId);
                });
            if (spawned != 0)
                await SendWorldRemoval(player, bodyId, $"0x02bd corpse 0x{bodyId:x} raised by 0x{id:x}");
        }
    }

    static bool HasAnyMonsterCharge(SpawnedMonster m)
    {
        var (e, f, p) = MonsterChargesOf(m);
        return e + f + p > 0;
    }

    /// <summary>Whether a corpse skill derives damage from the consumed corpse's maximum life
    /// (<c>corpse_explosion_monster_life_*</c>).</summary>
    public static bool HasCorpseExplosionLifeDamage(SkillCatalog skills, int effect, byte level)
    {
        var stats = GolemData.Skill(skills, effect, level).Stats;
        return stats.GetValueOrDefault(Stat.CorpseExplosionMonsterLifePct) > 0
            || stats.GetValueOrDefault(Stat.CorpseExplosionMonsterLifePermillageFire) > 0
            || stats.GetValueOrDefault(Stat.CorpseExplosionMonsterLifePctLightning) > 0;
    }

    /// <summary>Computes a monster corpse-detonation hit by combining the skill's base spell hit (if any) with the
    /// corpse's <paramref name="corpseMaxLife"/> explosion share (Fire / Chaos / Lightning) scaled by
    /// <paramref name="mods"/>.</summary>
    public static DamagePacket CorpseExplosionDamage(SkillCatalog skills, int effect, byte level,
        MonsterModEffects mods, uint corpseMaxLife, DamagePacket baseDamage, int physicalToCold = 0)
    {
        if (corpseMaxLife == 0) return baseDamage;
        var stats = GolemData.Skill(skills, effect, level).Stats;
        int perMille = stats.GetValueOrDefault(Stat.CorpseExplosionMonsterLifePermillageFire);
        double fireShare = perMille > 0 ? perMille / 1000.0
            : Math.Max(0, stats.GetValueOrDefault(Stat.CorpseExplosionMonsterLifePct)) / 100.0;
        double lightShare = Math.Max(0, stats.GetValueOrDefault(Stat.CorpseExplosionMonsterLifePctLightning)) / 100.0;
        if (fireShare <= 0 && lightShare <= 0) return baseDamage;
        var explosion = DamagePacket.Empty;
        if (fireShare > 0)
        {
            double rawFire = corpseMaxLife * fireShare;
            double toChaos = Math.Clamp(stats.GetValueOrDefault(Stat.Of("skill_fire_damage_%_to_convert_to_chaos")), 0, 100) / 100.0;
            if (toChaos < 1.0)
                explosion = explosion.Add(DamageType.Fire, new(rawFire * (1 - toChaos), rawFire * (1 - toChaos)));
            if (toChaos > 0)
                explosion = explosion.Add(DamageType.Chaos, new(rawFire * toChaos, rawFire * toChaos));
        }
        if (lightShare > 0)
        {
            double rawLight = corpseMaxLife * lightShare;
            explosion = explosion.Add(DamageType.Lightning, new(rawLight, rawLight));
        }
        if (explosion.IsZero) return baseDamage;
        var scaled = mods.Hit(explosion, level, physicalToCold);
        if (baseDamage.IsZero) return scaled;
        var combined = DamagePacket.Empty;
        foreach (var type in DamageTypes.ConversionOrder)
        {
            var sum = baseDamage[type].Add(scaled[type]);
            if (!sum.IsZero) combined = combined.Add(type, sum);
        }
        return combined;
    }

    /// <summary>Takes the corpse and, for a skill that takes several, others within its radius: they leave the client
    /// (0x2bd) and every corpse use. Returns where each was and its maximum life.</summary>
    static async Task<List<((int X, int Y) At, uint MaxLife)>> Consume(Player player, uint corpseId, MonsterSkillUse use,
        Func<SpawnedMonster, bool>? canTake = null, bool offering = false)
    {
        bool Usable(SpawnedMonster corpse) => offering ? MercenaryOfferingCorpse(corpse) : IsCorpse(corpse);
        List<(uint Id, string Label, (int X, int Y) At, uint MaxLife)> taken = [];
        using (ProjectileMutation(player))
        {
            double now = AreaTime(player);
            if (!player.Area.Monsters.TryGetValue(corpseId, out var first) || !Usable(first) || canTake?.Invoke(first) == false)
                return [];
            var centre = first.Walk.Position(now);
            if (use.Corpses == 1)
            {
                first.CorpseConsumed = true;
                player.Area.Monsters.Remove(corpseId);
                player.Instance?.World.MonsterOrigins.TryRemove(corpseId, out _);
                taken.Add((corpseId, first.Label, centre, first.MaxLife));
            }
            else foreach (var (id, corpse) in player.Area.Monsters.ToArray()
                .Where(p => Usable(p.Value) && (p.Key == corpseId || Dist(p.Value.Walk.Position(now), centre) <= use.Radius))
                .OrderBy(p => p.Key == corpseId ? 0 : 1).ThenBy(p => offering ? Dist(p.Value.Walk.Position(now), centre) : 0).Take(use.Corpses))
            {
                corpse.CorpseConsumed = true;
                player.Area.Monsters.Remove(id);
                player.Instance?.World.MonsterOrigins.TryRemove(id, out _);
                taken.Add((id, corpse.Label, corpse.Walk.Position(now), corpse.MaxLife));
            }
        }
        foreach (var (id, label, _, _) in taken)
            await SendWorldRemoval(player, id, $"0x02bd corpse 0x{id:x} ({label}) consumed by a monster's skill");
        return [.. taken.Select(t => (t.At, t.MaxLife))];
    }

    /// <summary>A hit on the player from a point (a corpse's explosion, orb or geyser), if the player is within reach of
    /// it when it lands.</summary>
    static async Task HitFrom(Player player, uint id, SpawnedMonster m, int action, ushort seq, MonsterAttack a, (int X, int Y) from, double reach)
    {
        MonsterHitOutcome? outcome = null;
        var hit = a with { Range = reach, Use = null };
        if (!await SendMonsterAction(player, id, m, action, () =>
        {
            if (InGracePeriod(player) || m.Dead) return null;
            double now = Math.Max(ProjectileWorldTime(player), AreaTime(player));
            outcome = CommitMonsterHitLocked(player, id, m, hit, now, player.Walk.Position(now), from, checkRange: true, sequence: seq, areaHit: true);
            return outcome?.HitPacket;
        }, $"0x01af monster 0x{id:x} hit on the player from ({from.X}, {from.Y})")) return;
        if (outcome is not null) await PresentMonsterHit(player, id, outcome);
    }

    static async Task MercenaryBodyswapHits(Player player, uint id, SpawnedMonster monster, int action, ushort sequence,
        MonsterAttack attack, (int X, int Y) from, (int X, int Y) target, uint? corpseLife = null)
    {
        var skills = SkillsFor(player);
        var stats = GolemData.Skill(skills, MercenaryBodyswap, monster.Level).Stats;
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        int basis = Get(Stat.ActiveSkillBaseAreaOfEffectRadius);
        double more = corpseLife.HasValue
            ? Math.Max(0, 1 + Get(Stat.CorpseWarpAreaOfEffectPlusPctFinalWhenConsumingCorpse) / 100d) : 1;
        double radius = SkillArea.Radius(basis > 0 ? basis : CorpseBodyswapBaseRadius, Get, spell: true, more)
            * monster.Effects.AreaScaleFactor;
        var hit = attack with { Use = null, AreaHitsAllPlayers = true };
        if (!hit.Damage.IsZero)
        {
            await MonsterAreaHit(player, id, monster, hit, action, from, radius, sequence);
            await MonsterAreaHit(player, id, monster, hit, action, target, radius, sequence);
        }
        if (corpseLife is not uint life) return;
        var damage = CorpseExplosionDamage(skills, MercenaryBodyswap, monster.Level, monster.Effects,
            life, DamagePacket.Empty, attack.SkillPhysicalToCold);
        if (!damage.IsZero)
            await MonsterAreaHit(player, id, monster, hit with { Damage = damage, Secondary = true },
                action, target, radius, sequence);
    }

    /// <summary>The auras a monster's skills keep up: their stats together and the BuffDefinitions rows that draw them.</summary>
    public static (Dictionary<uint, int> Stats, List<ushort> Rows) Auras(SkillCatalog skills, MonsterCatalog.Variety variety, byte level) =>
        Auras(skills, variety, level, -1);

    public static (Dictionary<uint, int> Stats, List<ushort> Rows) Auras(SkillCatalog skills, MonsterCatalog.Variety variety, byte level,
        int auraEffect = -1)
    {
        Dictionary<uint, int> stats = [];
        List<ushort> rows = [];
        IEnumerable<int> effects = variety.GrantedEffects ?? [];
        if (auraEffect >= 0 && !effects.Contains(auraEffect)) effects = effects.Append(auraEffect);
        foreach (int effect in effects)
        {
            if (effect < 0 || effect == MercenarySpiderAspect || MercenaryHeraldRow(effect) != 0
                || !skills.IsAura(effect) || TemporaryExileAura(effect) || IsCastProximityShield(effect)
                // Its stats are its totem's, not the caster's.
                || effect == Game.MonsterRejuvenationTotemEffect) continue;
            var auraStats = StatsOf(skills, effect, level).Stats;
            auraStats.Remove(Stat.BaseDealNoDamage);
            foreach (var (name, value) in auraStats) stats[name] = stats.GetValueOrDefault(name) + value;
            if (BuffRowOf(skills.EffectId(effect) ?? "", null) is > 0 and var row && !rows.Contains(row)) rows.Add(row);
        }
        return (stats, rows);
    }

    /// <summary>A skill's stats at the level, renamed to the monster mods' names ("…_granted_from_skill" is the plain
    /// stat), without those that only shape the skill; and its duration (base_skill_effect_duration), if it names one.</summary>
    static (Dictionary<uint, int> Stats, double? Seconds) StatsOf(SkillCatalog skills, int effect, byte level)
    {
        Dictionary<uint, int> stats = [];
        double? seconds = null;
        foreach (var (key, value) in GolemData.Skill(skills, effect, level).Stats)
        {
            string name = Stats.Name(key);
            if (key == Stat.BaseSkillEffectDuration) { seconds = value / 1000.0; continue; }
            // Skill-delivery prohibitions only say this use deals no hit of that kind; they must not become
            // buff stats (a monster's warcry would otherwise suppress its own attacks and spells while active).
            if (key is Stat.BaseDealNoAttackDamage or Stat.BaseDealNoSpellDamage or Stat.BaseDealNoSecondaryDamage
                or Stat.BaseDealNoMainHandDamage or Stat.BaseDealNoOffHandDamage) continue;
            if (name.StartsWith("active_skill_", StringComparison.Ordinal) || name.Contains("area_of_effect", StringComparison.Ordinal)
                || name.StartsWith("skill_", StringComparison.Ordinal) || name.StartsWith("display_", StringComparison.Ordinal)) continue;
            name = name.Replace("_granted_from_skill", "", StringComparison.Ordinal);
            uint id = Stat.Of(name); stats[id] = stats.GetValueOrDefault(id) + value;
        }
        return (stats, seconds);
    }

    /// <summary>The skill's family: its id without the monster prefixes and variant suffixes (ExileVaalHaste2 → Haste,
    /// ExileDuelistBlinkArrow → BlinkArrow, ExileImmortalCallOnDamageTaken → ImmortalCall).</summary>
    public static string Family(string effectId)
    {
        string id = Prefix().Replace(effectId, "");
        if (id.StartsWith("Vaal", StringComparison.Ordinal)) id = id[4..];
        return Suffix().Replace(id, "");
    }

    [GeneratedRegex("^(Dark)?(Exile|Monster|GladiatorBoss)(Duelist|Ranger|Templar|Shadow|Marauder|Witch|Scion|Elite|Leader|Support)?")]
    private static partial Regex Prefix();

    [GeneratedRegex("(OnDamageTaken|Weak|Fast|Stun)?[0-9]*$")]
    private static partial Regex Suffix();

    /// <summary>The BuffDefinitions row that draws the skill on its target: the player's aura or curse row for its
    /// family (AuraCatalog), else the row named as the family in snake case ("curse_" first for a curse,
    /// "new_arctic_armour" for Arctic Armour); 0 when there is none.</summary>
    static ushort BuffRowOf(string effectId, MonsterSkillShape? shape)
    {
        if (effectId == "ExilePhysicalDamageAura") return AuraCatalog.PrideBuffRow;
        if (effectId == "WrathMercenaryEncounter") return AuraCatalog.BuffRow("Wrath");
        if (shape == MonsterSkillShape.Curse && effectId.EndsWith("Mercenary", StringComparison.Ordinal)
            && effectId[..^"Mercenary".Length] is { } curse && CurseCatalog.All.ContainsKey(curse))
            return CurseCatalog.All[curse].Buff;
        string family = Family(effectId);
        if (AuraCatalog.Supported(family)) return AuraCatalog.BuffRow(family);
        string snake = Snake(family);
        string[] names = shape == MonsterSkillShape.Curse ? ["curse_" + snake, snake] : [snake, "new_" + snake];
        foreach (string name in names)
            if (BuffRows.TryGetValue(name, out ushort row)) return row;
        return 0;
    }

    static string Snake(string pascal)
    {
        var text = new StringBuilder();
        foreach (char c in pascal)
        {
            if (char.IsUpper(c) && text.Length > 0) text.Append('_');
            text.Append(char.ToLowerInvariant(c));
        }
        return text.ToString();
    }

    internal static ushort AbyssalCryRow => BuffRows.GetValueOrDefault("abyssal_cry");
    static Dictionary<string, ushort> BuffRows = default!;

    static Dictionary<string, ushort> LoadBuffRows()
    {
        Dictionary<string, ushort> rows = new(StringComparer.Ordinal);
        if (ClientTables.TableOrNull("BuffDefinitions") is not { } table) return rows;
        foreach (var b in table)
            if (b.Text("Id") is { } id) rows.TryAdd(id, (ushort)b.Index);
        return rows;
    }

    /// <summary>Sends the aura looks of a monster just created.</summary>
    public static async Task ShowAuras(Player player, uint id, IReadOnlyList<ushort> rows, bool log)
    {
        foreach (ushort row in rows)
        {
            player.Area.Buffs.Set(id, global::BuffRows.Spec(row, id, null) with { AuraSource = true });
        }
    }

    // ---- Playing a kit skill ------------------------------------------------------------------------------------------

    /// <summary>Plays a kit skill that is no plain hit: the action, then at its contact what it does.</summary>
    public static async Task Play(Player player, uint id,
        SpawnedMonster m, int action, MonsterAttack a, MonsterSkillUse use)
    {
        // The skill goes on its cooldown here too: its order may come from a walk-up the kit's choice did not consume.
        BossKits.Consume(m, a, AreaTime(player));
        var instance = player.Instance;
        bool trialmasterTether = TrialmasterTether.Handles(m.Variety, a.Effect);
        bool resetCasterMode = false;
        if (trialmasterTether)
        {
            await SetMonsterStateAsync(player, id, m, "npctransform", 1);
            await SetMonsterStateAsync(player, id, m, "castermode", 1);
            resetCasterMode = true;
        }
        try
        {
            await PlayAction(player, id, m, action, a, use, trialmasterTether);
        }
        finally
        {
            if (resetCasterMode && instance is not null && LiveAreaPlayer(player, instance) is { } live
                && MonsterPresent(live, id, m) && !m.Dead)
            {
                try { await SetMonsterStateAsync(live, id, m, "castermode", 0); }
                catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { }
            }
        }
    }

    static async Task PlayAction(Player player, uint id,
        SpawnedMonster m, int action, MonsterAttack a, MonsterSkillUse use, bool trialmasterTether)
    {
        bool blackguardStrike = m.Variety?.Row == 5219 && a.Effect == BlackguardTeleportStrike;
        bool corpseWarp = CanSwapToLivingTarget(a.Effect);
        if (use.OnCorpse && (await OnCorpse(player, id, m, action, a, use) || !corpseWarp)) return;
        int chargePct = use.Shape == MonsterSkillShape.Travel ? use.Stats.GetValueOrDefault(ChargeStat) : 0;
        bool isShieldCharge = use.Shape == MonsterSkillShape.Travel
            && (chargePct > 0 || use.Stats.GetValueOrDefault(Stat.ShieldChargeExtraDistance) > 0
                || (a.Effect is int ce && SkillCatalog.ActionTypeId(ce) is "ShieldCharge" or "NewShieldCharge" or "NewNewShieldCharge"));
        if (isShieldCharge)
        {
            int throughDistance = use.Stats.GetValueOrDefault(Stat.ShieldChargeContinuePastTarget) != 0
                ? Math.Max(1, use.Stats.GetValueOrDefault(Stat.ShieldChargeExtraDistance)) : 0;
            await Charge(player, id, m, action, a, chargePct > 0 ? chargePct : 75, throughDistance, use.Stats);
            return;
        }
        bool isCyclone = use.Shape == MonsterSkillShape.Travel
            && a.Effect is int cycEffect && MonsterSkills.IsCyclone(cycEffect);
        if (TowerProjectiles(m.Variety, a.Effect))
        {
            await PlayTowerProjectiles(player, id, m, action, a, use.Seconds);
            return;
        }
        if (AhuatotliBloodMeteors(m.Variety, a.Effect))
        {
            await PlayAhuatotliBloodMeteors(player, id, m, action, a, use.Seconds);
            return;
        }
        if (TowerLevitation(m.Variety, a.Effect))
        {
            await PlayTowerLevitation(player, id, m, action, a);
            return;
        }
        if (TowerWallHook(m.Variety, a.Effect))
        {
            await PlayTowerWallHook(player, id, m, action, a);
            return;
        }
        if (TowerPair.EmpowerSkill(m.Variety, a.Effect))
        {
            await TowerPair.Play(player, id, m, action, a, use.Seconds);
            return;
        }
        if (StrandBladeFlurry(m.Variety, a.Effect))
        {
            await PlayStrandBladeFlurry(player, id, m, action, a, use.Stats);
            return;
        }
        if (JeineiCloneArrows.Handles(m.Variety, a.Effect))
        {
            await JeineiCloneArrows.Play(player, id, m, action, a);
            return;
        }
        if (isCyclone)
        {
            await MonsterCyclone(player, id, m, action, a);
            return;
        }
        string? effectId = a.Effect is int effectRow && use.Shape == MonsterSkillShape.Travel
            ? SkillsFor(player).EffectId(effectRow) : null;
        bool lyciaSlam = a.Effect == MonsterCandidateCues.LyciaDashSlam && MonsterCandidateCues.IsLycia(m.Variety);
        MonsterAttack? landingHit = lyciaSlam
            ? m.Kit.FirstOrDefault(s => s.Effect == MonsterCandidateCues.LyciaSlamImpact)?.Attack
            : a.Effect == MonsterNativeCombatCues.HillockLeap && MonsterNativeCombatCues.IsHillock(m.Variety)
            ? m.Kit.FirstOrDefault(s => s.Effect == MonsterNativeCombatCues.HillockLeapExplosion)?.Attack : null;
        bool memoryPhase = m.Variety is { } variety && DistantMemory.IsGuardianArea(player.Layout.Id, variety.Row)
            && a.Effect is int memoryEffect && DistantMemory.IsPhaseEffect(variety, memoryEffect);
        bool delayedWarp = use.Shape == MonsterSkillShape.Travel && a.Effect is int warpEffect
            && SkillCatalog.ActionTypeId(warpEffect) == "LightningWarp";
        double startedAt = 0, seconds = a.Seconds, warpDelay = 0;
        ushort seq = player.NextActionSequence();
        (int X, int Y) from = default, target = default;
        (uint Id, SpawnedMonster Monster)? recipient = null;
        bool isDash = use.Shape == MonsterSkillShape.Travel && a.Effect is int dashEffect && IsDash(dashEffect);
        bool timedLeap = use.Shape == MonsterSkillShape.Travel && !isDash && !corpseWarp && a.Effect is int leapEffect
            && SkillCatalog.ActionTypeId(leapEffect) is "LeapSlam" or "DashToTarget" or "WhirlingLeap";
        using var leapMotion = timedLeap && m.Binding is { } visit ? new LeapMotion(m, action, visit, player.Frames) : null;
        if (timedLeap && leapMotion is null) return;
        double Contact() => CustomAnimationContact(player, m, a, seq)
            ?? (string.IsNullOrEmpty(a.AnimationKey)
                ? blackguardStrike && m.Variety is { } blackguard
                    ? SkillsFor(player).MonsterContact(blackguard.Id, "DoubleSlash", seq)?.ContactFraction ?? .6
                    : a.Effect == AxisLeapSlamFireEffect ? 700d / 1000
                    : landingHit is null ? StanceContact(player, m, a, seq) ?? .6
                    : lyciaSlam ? 1647d / 3000 : MonsterNativeCombatCues.HillockLeapContact // dash_slam_01, slam
                : .6);
        bool allyThorns = a.Effect is int thornsEffect && AllyThornsRow(thornsEffect) != 0;
        if (!await SendMonsterAction(player, id, m, action, () =>
        {
            double now = AreaTime(player);
            if (a.Effect is int allyEffect && TargetsMonsterAlly(allyEffect) && (recipient = BuffRecipient(player, id, m, allyEffect, now)) is null)
                return null;
            if (leapMotion is not null && !ReferenceEquals(m.Binding, leapMotion.Binding)) return null;
            (int X, int Y) preTarget = default;
            if (use.Shape == MonsterSkillShape.Travel)
            {
                double preStart = LockstepOrderStart(player, now);
                (int X, int Y) preFrom = m.Walk.Position(preStart), prePlayer = player.Walk.Position(preStart);
                if (isDash)
                {
                    preTarget = Game.DashLanding(player.Layout, player.Barrier, preFrom,
                        prePlayer, TravelPct(player, a.Effect!.Value, m.Level), false, m.Variety?.ObjectSize ?? 1,
                        player.SightBarrier);
                }
                else
                {
                    if (Landing(player, m, preFrom, prePlayer) is not { } land) return null;
                    preTarget = land;
                }
                // Refuse travels whose straight line crosses a solid wall, closed door, or (for ground-sliding
                // movement attacks like Whirling Blades) unwalkable floor before locking BusyUntil.
                if (player.Layout.Sight is { } sight
                    && GameServer.Core.World.ClientPathfinder.LineBelow(preFrom, preTarget, sight, 1))
                    return null;
                bool groundSlide = a.Effect is int slideEffect
                    && SkillCatalog.ActionTypeId(slideEffect) is "BladeFlurry" or "WhirlingBlades"
                        or "ShieldCharge" or "NewShieldCharge" or "NewNewShieldCharge";
                var travelBarrier = isDash ? player.SightBarrier : player.Barrier;
                foreach (var cell in GameServer.Core.World.ClientPathfinder.Line(preFrom, preTarget))
                {
                    if (travelBarrier.Contains(cell)) return null;
                    if (groundSlide && cell != preFrom && !m.Walk.Floor(cell.X, cell.Y)) return null;
                }
                if (delayedWarp && (m.Walk.Speed <= 0 || preFrom == preTarget)) return null;
            }
            // The AI selected this leap as its ordinary attack. Use the same action speed as the planner.
            bool nativeLeap = !lyciaSlam && (timedLeap || landingHit is not null) && ReferenceEquals(a, m.Attack);
            if (MonsterSwingOrderLocked(player, m, a, action, nativeLeap, seconds, now, seq) is not { } order) return null;
            (startedAt, seconds, seq) = (order.StartedAt, order.Seconds, order.Sequence);
            from = order.From;
            target = use.Shape == MonsterSkillShape.Travel ? preTarget
                : recipient is { } selected ? selected.Monster.Walk.Position(startedAt)
                : use.Shape == MonsterSkillShape.Self && !IsTravelSpin(m.Variety, a.Effect) ? from : order.Player;
            // The client's action carries its copy to the target once it starts, whatever the server does after: the
            // estimate goes there with the order, not at the contact a retarget or a death can skip.
            // A Dash's copy crosses its line over the action's time, not at once: Ainsley Varrich's 36 cells take the
            // 0.25 s action on the client (sync trace 2026-11-17: a slide over the action is 6 cells RMS off the drawn
            // position mid-Dash, the jump at the order 17).
            if (delayedWarp)
            {
                var own = GolemData.Skill(SkillsFor(player), a.Effect!.Value, m.Level).Stats;
                int walkMs = (int)Math.Min(int.MaxValue, 1000 * Dist(from, target) / m.Walk.Speed);
                warpDelay = .1 + SkillDurationModifiers.Seconds(walkMs, key => m.Effects[key], key => own.GetValueOrDefault(key));
            }
            else if (isDash)
            {
                m.ClientActionWalkStop = null;
                m.Walk.Slide(target.X, target.Y, seconds, startedAt);
            }
            else if (leapMotion is not null)
            {
                var clip = m.Variety is { } leaper ? SkillsFor(player).MonsterContact(leaper.Id,
                    string.IsNullOrEmpty(a.AnimationKey) ? "LeapSlam" : a.AnimationKey, seq, "LeapSlam") : null;
                var (leave, land) = LeapCues(clip, Contact());
                if (!leapMotion.Begin(target, startedAt, seconds, leave, land, MonsterActionFactor(m, now),
                    player.LockstepActionTail)) return null;
            }
            else if (use.Shape == MonsterSkillShape.Travel) m.Walk.Teleport(target.X, target.Y, startedAt);
            if (use.Shape == MonsterSkillShape.Travel && a.Effect == MercenaryWhirlingBlades)
                ScheduleHostileVenomGyreRelease(player, id, m, action, from, target, startedAt, seconds);
            uint? targetObject = recipient?.Id
                ?? (use.Shape is MonsterSkillShape.Curse or MonsterSkillShape.TargetDebuff || corpseWarp || blackguardStrike ? player.Id : (uint?)null);
            // FireShield reads the target's Life component at contact even when the caster shields itself.
            if (allyThorns)
            {
                uint allyId = ThornsAlly(player, id, from, startedAt);
                if (allyId == 0 || !player.Area.Monsters.TryGetValue(allyId, out var ally)) return null;
                target = ally.Walk.Position(startedAt);
                recipient = (allyId, ally);
                targetObject = allyId;
            }
            else if (use.Shape == MonsterSkillShape.Self && (use.Stats.GetValueOrDefault(Stat.RestoreSkillEsPct) > 0
                || a.Effect is int effect && SkillCatalog.ActionTypeId(effect) is "FireShield" or "RalakeshBlessing"))
                targetObject = id;
            if (use.Shape == MonsterSkillShape.Travel) NotifyEnemyTravelLocked(player, m, from, startedAt);
            return InstanceProtocol.ActionStarted(id, from.X, from.Y, target.X, target.Y, a.SkillId, seq, player.MonsterOrderFlags,
                targetObjectId: targetObject);
        }, $"0x01ab monster 0x{id:x} ({m.Label}) uses {use.Shape} skill 0x{a.SkillId:x4}, {seconds:0.00} s")) return;
        if (m.Variety?.Row == 5114 && a.Effect == MolluscIllusoryWarp)
        {
            if (use.Seconds > 0 && GroundKindOf("Ice", variation: 6) is { } ice)
            {
                var own = GolemData.Skill(SkillsFor(player), MolluscIllusoryWarp, m.Level).Stats;
                int radius = SkillArea.Radius(16, own.GetValueOrDefault, spell: true);
                var chill = new Dictionary<uint, int>
                {
                    [Stat.ActionSpeedMinusPctFromChill] = Math.Max(0, -use.Stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct)),
                };
                await PlaceHostileGround(player, id, ice, chill, from, radius, use.Seconds);
                if (target != from)
                    await PlaceHostileGround(player, id, ice, chill, target, radius, use.Seconds);
            }
            return;
        }
        if (m.Variety?.Row == 5176 && a.Effect == HydraTeleportShot && from != target && player.Layout.Id == "MapWorldsHydra")
        {
            // The movement is committed by ActionStarted. The reflection occupies the departure cell.
            var reflection = new SkillCatalog.MonsterSummonInfo(5181, 1, 0, NoRewards: true, 0, 0)
            {
                DiesWithParent = true,
                DiesWhenParentDeleted = true,
            };
            await MonsterSummon(player, id, m, reflection, from);
            return;
        }
        if (IsTravelSpin(m.Variety, a.Effect))
        {
            await TravelSpin(player, id, m, action, a, startedAt, seconds, seq, target);
            return;
        }
        if (leapMotion is not null)
        {
            // The slide and its landing belong to the area even when the original target leaves.
            // A speed change can move the landing earlier than the current wait.
            uint originalTarget = player.Id;
            do
            {
                double until = Math.Min(leapMotion.LandsAt, AreaTime(player) + FrameMs / 2000d);
                if (!leapMotion.Continue(ref player, await WaitSharedMonsterAction(player, id, m, action,
                    until, leapMotion.Binding))) return;
            } while (AreaTime(player) < leapMotion.LandsAt);
            SelectTravelRecipient(ref player, originalTarget, m, target);
        }
        else if (!await WaitMonsterActionTime(player, id, m, action, startedAt + seconds * Contact() + warpDelay)) return;
        switch (use.Shape)
        {
            case MonsterSkillShape.Travel:
                if (delayedWarp)
                {
                    await LandMonsterWarp(player, id, m, action, a, target, seq);
                    break;
                }
                if (a.Effect == MonsterSmokeMineEffect)
                {
                    await LayMonsterSmokeMineCloud(player, id, m, from);
                    break;
                }
                if (a.Effect == AxisLeapSlamFireEffect && m.Variety is { } leaper)
                {
                    await LandAxisLeapSlamFire(player, id, m, leaper, action, target, seq);
                    break;
                }
                if (a.Effect is int flameDash && effectId is ("FemaleCannibalBossFlameDash" or "FlameDashMercenary" or "GigaFlameDashMercenary"))
                    await LayMonsterFlameDashGround(player, id, m, flameDash, from, target);
                await LayMonsterBoilingBlood(player, id, m, a, from, target);
                if (a.Effect == MercenaryFrostblink)
                    await LayMercenaryFrostblinkGround(player, id, m, from, target);
                if (a.Effect == MercenaryConsecratedPathEffect)
                    await LayMercenaryConsecratedPathGround(player, id, m, action, target);
                await PlaceWhirlingTrail(player, id, from, target, use.Stats, use.Seconds);
                // before the strike: a slam that kills its target leaves its ground too
                if (a.Effect is int leap) await LeaveLeapSlamGround(player, id, m, leap, target);
                if (use.Stats.GetValueOrDefault(Stat.LeapSlamAlwaysKnockbackWithinRange) != 0)
                    await DisplaceAtMonsterLeapSlam(player, id, m, action, from, target,
                        (a.AreaRadius > 0 ? a.AreaRadius : LandingRadius) * m.Effects.AreaScaleFactor);
                if (landingHit is { } landing)
                {
                    if (await MonsterNativeCombatCues.TriggerGeometry(player, id, m, action, landing, target, seq))
                    {
                        double radius = lyciaSlam ? landing.AreaRadius
                            : a.AreaRadius > 0 ? a.AreaRadius : MonsterNativeCombatCues.HillockLeapRadius;
                        await MonsterAreaHit(player, id, m, landing, action, target, radius * m.Effects.AreaScaleFactor, seq);
                    }
                }
                else if (!a.Damage.IsZero)
                {
                    if (a.Effect == MercenaryBodyswap)
                        await MercenaryBodyswapHits(player, id, m, action, seq, a, from, target);
                    else if (corpseWarp)
                    {
                        await HitFrom(player, id, m, action, seq, a, from, use.Reach);
                        await HitFrom(player, id, m, action, seq, a, target, use.Reach);
                    }
                    else if (a.Effect == 351) // KitavaDemonWhirlingBlades
                    {
                        double radius = (a.AreaRadius > 0 ? a.AreaRadius : 5) * m.Effects.AreaScaleFactor;
                        var instance = player.Instance;
                        var victims = player.Frames.Players().Where(p => p.PlayerLife > 0
                            && ReferenceEquals(p.Instance, instance)).ToArray();
                        foreach (var victim in victims)
                            await MonsterAreaHit(victim, id, m, a with { Use = null }, action, target, radius, seq, pathFrom: from);
                    }
                    else if (blackguardStrike)
                        await MonsterContact(player, id, m, action, seq, a with { Range = m.Variety!.AttackRange, Use = null });
                    else if (a.AreaRadius > 0)
                        await MonsterAreaHit(player, id, m, a with { Use = null }, action, target, a.AreaRadius * m.Effects.AreaScaleFactor, seq);
                    else
                        await MonsterContact(player, id, m, action, seq, a with { Range = LandingRadius, Use = null });
                }
                // After the strike: each spawn waits for the client (a frame each on a lockstep one).
                if (a.Effect is int spawner) await SummonLeapSlamZombies(player, id, m, spawner, target);
                if (a.Effect == MercenaryLeapSlam && a.ComboSteps is [var landingStep])
                    await MonsterCombos.FireComboStepAsync(player, id, m, MercenaryLeapSlam, action, seq,
                        landingStep, target, target, target, facingAngle: 0);
                if (a.Ground is not null && (a.Damage.IsZero || a.AreaRadius <= 0)
                    && MonsterActionCurrent(player, id, m, action))
                    await LeaveSkillGround(player, id, a, target);
                break;
            case MonsterSkillShape.Self:
                if (memoryPhase)
                {
                    if (await WaitMonsterActionTime(player, id, m, action, startedAt + seconds))
                        await DistantMemory.BeginWave(player, id, m);
                    return;
                }
                if (a.Effect is int volatileEffect && SyntheteVolatiles.Handles(m.Variety, volatileEffect))
                {
                    if (await WaitMonsterActionTime(player, id, m, action, startedAt + seconds))
                        await SyntheteVolatiles.Execute(player, id, m, action, volatileEffect);
                    return;
                }
                if (a.Effect == 11461)
                {
                    await PlaceEnemySigil(player, m, use);
                    break;
                }
                if (a.Effect == MercenaryWitheringStep)
                {
                    await SendMonsterAction(player, id, m, action, () =>
                    {
                        StartMercenaryWitheringStep(player, id, m, a, use.Stats);
                        return null;
                    }, null);
                }
                else if (a.Effect == MercenaryAbyssalCryEffect)
                    await AbyssalCry(player, id, m, use, mercenary: true);
                else if (a.Effect == MercenaryFlameLink && recipient is { } linked)
                    await SendMonsterAction(player, id, m, action, () =>
                    {
                        StartHostileFlameLink(player, id, m, linked.Id, linked.Monster, a, use);
                        return null;
                    }, null);
                else if (IsMercenaryAllyProtection(a.Effect) && recipient is { } protectedAlly)
                    await SendMonsterAction(player, id, m, action, () =>
                    {
                        double now = AreaTime(player);
                        if (MonsterPresent(player, protectedAlly.Id, protectedAlly.Monster)
                            && CanReceiveMercenaryProtection(player, id, m, protectedAlly.Id, protectedAlly.Monster, a.Effect!.Value, now))
                            ApplyMercenaryAllyProtection(player, id, m, protectedAlly.Id, protectedAlly.Monster, use, a.Effect.Value, now);
                        return null;
                    }, null);
                else if (recipient is { } selected)
                {
                    if (!selected.Monster.Dead && selected.Monster.Life > 0 && MonsterPresent(player, selected.Id, selected.Monster))
                        ApplyBuff(player, selected.Id, selected.Monster, id, use, a.Effect);
                }
                else if (a.Effect is int heraldEffect && MercenaryHeraldRow(heraldEffect) != 0)
                    await SendMonsterAction(player, id, m, action, () =>
                    {
                        if (ActiveSkillBuff(m, heraldEffect, AreaTime(player)) is null)
                            ApplyBuff(player, id, m, id, use, heraldEffect);
                        return null;
                    });
                else if (a.Effect == MercenaryMoltenShell)
                    await SendMonsterAction(player, id, m, action, () =>
                    {
                        StartMercenaryMoltenShell(player, id, m, a.SkillId, use.Stats);
                        return null;
                    }, null);
                else if (a.Effect == MercenaryIntimidatingCry)
                    await ApplyMercenaryIntimidatingCry(player, id, m, action);
                else if (a.Effect == MercenaryRallyingCry)
                    await SendMonsterAction(player, id, m, action, () =>
                    {
                        ApplyMercenaryRallyingCry(player, id, m);
                        return null;
                    });
                else if (a.Effect == MercenaryCallOfSteel)
                    await CallMercenarySteel(player, id, m, action, use);
                else if (a.Effect == MercenaryTrarthusBladefall)
                    await SendMonsterAction(player, id, m, action, () =>
                    {
                        StartMercenaryTrarthusLocked(player, id, m, a, use, seq);
                        return null;
                    }, null);
                else if (a.Effect == MercenaryFrostShield)
                    await SendMonsterAction(player, id, m, action, () =>
                    {
                        StartMercenaryFrostShieldLocked(player, id, m, target, use.Stats);
                        return null;
                    }, null);
                else if (a.Effect == AtlasSpiderWebEffect)
                {
                    // No record of its own: the web is made only while the action still stands.
                    bool stands = false;
                    var area = player.Area;
                    var instance = player.Instance;
                    await SendMonsterAction(player, id, m, action, () =>
                    {
                        stands = true;
                        return null;
                    }, null);
                    if (stands) await SpiderWeb(player, m, id, use, area, instance);
                }
                else if (a.Effect == MercenarySpiderAspect)
                    await SendMonsterAction(player, id, m, action, () =>
                    {
                        StartMonsterSpiderAspectLocked(player, id, m, a.SkillId, use.Stats);
                        return null;
                    }, null);
                else if (a.Effect == 4885)
                    await AbyssalCry(player, id, m, use);
                else if (a.Effect == MercenaryBattlemagesCry)
                    await SendMonsterAction(player, id, m, action, () =>
                    {
                        ApplyMercenaryBattlemagesCry(player, id, m, use);
                        return null;
                    });
                else if (IsCastProximityShield(a.Effect))
                    await SendMonsterAction(player, id, m, action, () =>
                    {
                        double now = AreaTime(player);
                        if (a.Effect == MercenaryProximityShield)
                        {
                            var native = GolemData.Skill(SkillsFor(player), MercenaryProximityShield, m.Level).Stats;
                            double duration = SkillDurationModifiers.Seconds(
                                native.GetValueOrDefault(Stat.BaseSkillEffectDuration), key => m.Effects[key],
                                native.GetValueOrDefault);
                            int radius = NonPlayerSkillRadius(player, MonsterCastShieldRadius, native, spell: true,
                                MercenaryProximityShield, m.Effects.Stats);
                            StartMonsterCastProximityShieldLocked(player.Area, id, m, now, duration, radius: radius);
                        }
                        else
                            StartMonsterCastProximityShieldLocked(player.Area, id, m, now, use.Seconds, radius: (int)use.Radius);
                        return null;
                    }, null);
                else if (use.RallyCharge is ChargeType rallyType)
                    RallyAllies(player, id, m, rallyType, Math.Max(1, use.RallyCount), use.Radius > 0 ? use.Radius : 45);
                else if (a.Effect == MercenaryVaalArcticArmour)
                    StartMonsterArcticArmour(player, id, m, a, use);
                else if (use.Stats.GetValueOrDefault(Stat.RestoreSkillEsPct) is > 0 and var percent)
                    await SendMonsterAction(player, id, m, action, () =>
                    {
                        if (!m.Dead && m.Life > 0) RestoreMonsterEnergyShieldLocked(player.Area, id, m, percent);
                        return null;
                    }, null);
                else
                {
                    if (m.Variety?.Row == 6688 && a.Effect == SiloEnrageEffect && player.Layout.Id == "MapWorldsSilo")
                    {
                        await SendMonsterAction(player, id, m, action, () => ApplySiloEnrage(player, id, m),
                            $"0x01b5 Renkarr 0x{id:x} enraged stance");
                        break;
                    }
                    if (use.SelfEnduranceCharges > 0 && MonsterPresent(player, id, m) && !m.Dead && m.Life > 0)
                        GrantMonsterChargeLocked(player.Area, id, m, ChargeType.Endurance, AreaTime(player), use.SelfEnduranceCharges);
                    ApplyBuff(player, id, m, id, use, a.Effect);
                    // A warcry's buff also reaches the hostile monsters allied to the howler within the warcry's
                    // radius (the warcry page: warcries buff the user and nearby allies). The radius is the warcry
                    // base 60 scaled by the monster's own area stats, as the mercenary warcries read it.
                    if (a.Effect is int warcry && SkillsFor(player).IsWarcry(warcry) && !SkillsFor(player).IsVariantOf(warcry, "abyssal_cry"))
                    {
                        var own = GolemData.Skill(SkillsFor(player), warcry, m.Level).Stats;
                        double radius = NonPlayerSkillRadius(player, Game.WarcryRadius, own, spell: false, warcry, m.Effects.Stats);
                        BuffNearbyAllies(player, id, m, use, warcry, radius);
                    }
                    if (a.Effect is int auraEffect && TemporaryExileAura(auraEffect))
                    {
                        var allyUse = use;
                        if (auraEffect == MercenaryVaalGrace)
                        {
                            var allyStats = new Dictionary<uint, int>(use.Stats);
                            allyStats.Remove(Stat.DamageTakenFromSuppressedHitsIsUnlucky);
                            allyUse = use with { Stats = allyStats };
                        }
                        double radius = auraEffect is MercenaryVaalVitality or MercenaryVaalGrace ? use.Radius : 45;
                        BuffNearbyAllies(player, id, m, allyUse, auraEffect, radius);
                    }
                }
                break;
            case MonsterSkillShape.TargetDebuff when SyntheteMark.Handles(m.Variety, a.Effect):
                double markAt = AreaTime(player);
                if (player.PlayerLife > 0 && !InGracePeriod(player)
                    && Dist(player.Walk.Position(markAt), m.Walk.Position(markAt)) <= a.Range)
                    await SyntheteMark.Start(player, id, m, action, use);
                break;
            case MonsterSkillShape.Curse:
                if (a.Effect == MercenaryEnfeebleEffect)
                    await SendMonsterAction(player, id, m, action, () =>
                    {
                        StartMercenaryEnfeebleAuraLocked(player, m);
                        return null;
                    }, null);
                else
                    await Curse(player, id, use);
                break;
            case MonsterSkillShape.TargetDebuff:
                double contactAt = AreaTime(player);
                if (player.PlayerLife > 0 && !InGracePeriod(player)
                    && Dist(player.Walk.Position(contactAt), m.Walk.Position(contactAt)) <= a.Range)
                {
                    if (trialmasterTether)
                        await TrialmasterTether.Start(player, id, m, action, a, use);
                    else
                        await AddPlayerDebuff(player, use.BuffRow, id, use.Stats, use.Seconds);
                }
                break;
        }
    }

    static async Task LandMonsterWarp(Player player, uint id, SpawnedMonster monster, int action, MonsterAttack attack,
        (int X, int Y) destination, ushort sequence)
    {
        (int X, int Y) departure = default;
        if (!await SendMonsterAction(player, id, monster, action, () =>
        {
            if (!player.Layout.WalkableFor(destination.X, destination.Y, 0) || player.Barrier.Contains(destination)) return null;
            double now = AreaTime(player);
            departure = monster.Walk.Position(now);
            monster.Walk.Teleport(destination.X, destination.Y, now);
            return MonsterPositionCorrection(id, monster, destination);
        })) return;
        await LayMonsterBoilingBlood(player, id, monster, attack, departure, destination);
        if (attack.Damage.IsZero) return;
        double radius = (attack.AreaRadius > 0 ? attack.AreaRadius : 16) * monster.Effects.AreaScaleFactor;
        var hit = attack with { Use = null };
        await MonsterAreaHit(player, id, monster, hit, action, departure, radius, sequence);
        await MonsterAreaHit(player, id, monster, hit, action, destination, radius, sequence);
    }

    const int MercenaryFrostblink = 10655;

    static async Task LayMercenaryFrostblinkGround(Player player, uint id, SpawnedMonster source,
        (int X, int Y) from, (int X, int Y) to)
    {
        if (!source.Hostile || GroundKindOf("Ice") is not { } ice) return;
        var area = player.Area;
        var own = GolemData.Skill(SkillsFor(player), MercenaryFrostblink, source.Level).Stats;
        double radius = SkillArea.Radius(FrostblinkGroundBaseRadius, own.GetValueOrDefault, spell: true)
            * source.Effects.AreaScaleFactor;
        double duration = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            key => source.Effects[key], own.GetValueOrDefault);
        await PlaceHostileGround(player, id, ice, MonsterChilledGroundStats, from, radius, duration,
            combatParticipants: source.CombatParticipants, expectedArea: area);
        if (from != to)
            await PlaceHostileGround(player, id, ice, MonsterChilledGroundStats, to, radius, duration,
                combatParticipants: source.CombatParticipants, expectedArea: area);
    }

    internal const int MercenaryBoilingBlood = 5760;

    static Task LayMonsterBoilingBlood(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        (int X, int Y) from, (int X, int Y) to)
    {
        if (from == to || !attack.LeavesBoilingBlood
            || attack.Effect is not int effect || !SkillsFor(player).IsTravel(effect)) return Task.CompletedTask;
        var area = player.Area;
        var own = GolemData.Skill(SkillsFor(player), MercenaryBoilingBlood, monster.Level).Stats;
        int Get(uint key) => own.GetValueOrDefault(key);
        if (GroundKindOf("Blood", Get(Stat.GroundBloodArtVariation)) is not { } kind) return Task.CompletedTask;
        int baseDamage = Get(Stat.BasePhysicalDamageToDealPerMinute);
        System.Diagnostics.Debug.Assert(baseDamage > 0 && Get(Stat.BaseSkillEffectDuration) > 0);
        int damage = (int)Math.Clamp(Math.Round(monster.Effects.OverTime(baseDamage, DamageType.Physical)), 0, int.MaxValue);
        double duration = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), key => monster.Effects[key], Get);
        double radius = SkillArea.Radius((int)Math.Round(kind.ArtCells), Get, spell: true) * monster.Effects.AreaScaleFactor;
        // shortcut: place the pool at the committed destination, verify its anchor in the live mercenary encounter.
        return PlaceHostileGround(player, id, kind, new Dictionary<uint, int> { [Stat.BasePhysicalDamageTakenPerMinute] = damage },
            to, radius, duration, combatParticipants: monster.CombatParticipants, expectedArea: area);
    }

    static async Task LandAxisLeapSlamFire(Player player, uint id, SpawnedMonster monster, MonsterCatalog.Variety variety,
        int action, (int X, int Y) target, ushort sequence)
    {
        var catalog = SkillsFor(player);
        var slam = BossKits.TriggeredHit(player, monster, variety, AxisLeapSlamFireDamageEffect) with
        {
            AreaHitsAllPlayers = true,
            AreaRadius = 15,
        };
        if (!slam.Damage.IsZero)
            await MonsterAreaHit(player, id, monster, slam, action, target, slam.AreaRadius * monster.Effects.AreaScaleFactor, sequence);
        if (variety.GrantedEffects?.Contains(AxisLeapSlamBurningGroundEffect) != true || GroundKindOf("Fire") is not { } fire)
            return;
        var own = GolemData.Skill(catalog, AxisLeapSlamBurningGroundEffect, monster.Level).Stats;
        int baseDpm = own.GetValueOrDefault(Stat.BaseFireDamageToDealPerMinute);
        double duration = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration, 5500),
            key => monster.Effects[key], key => own.GetValueOrDefault(key));
        if (baseDpm <= 0 || duration <= 0) return;
        int dpm = Math.Max(1, MonsterGroundDamage(player, monster, baseDpm, DamageType.Fire));
        await PlaceHostileGround(player, id, fire, new Dictionary<uint, int> { [Stat.BaseFireDamageTakenPerMinute] = dpm },
            target, 14 * monster.Effects.AreaScaleFactor, duration);
    }

    /// <summary>The burning ground or the caustic cloud that a leap slam leaves where it lands, whether or not somebody
    /// stood there: the skill's own damage per minute, duration and radius (GrantedEffects 834 to 845).</summary>
    static async Task LeaveLeapSlamGround(Player player, uint id, SpawnedMonster monster, int effect, (int X, int Y) at)
    {
        if (NativeMonsterSkillStats(SkillsFor(player), effect, monster.Level) is not { } own) return;
        int fire = own.GetValueOrDefault(Stat.LeapSlamBaseGroundFireDamageToDealPerMinute);
        int caustic = own.GetValueOrDefault(Stat.LeapSlamBaseCausticCloudDamageToDealPerMinute);
        if (fire <= 0 && caustic <= 0) return;
        double duration = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            key => monster.Effects[key], key => own.GetValueOrDefault(key));
        double radius = SkillArea.Radius(own.GetValueOrDefault(Stat.ActiveSkillBaseAreaOfEffectRadius, 15),
            key => own.GetValueOrDefault(key), spell: false) * monster.Effects.AreaScaleFactor;
        if (duration <= 0 || radius <= 0) return;
        if (fire > 0)
            await Leave(GroundKindOf("Fire", own.GetValueOrDefault(Stat.GroundFireArtVariation)),
                Stat.BaseFireDamageTakenPerMinute, MonsterGroundDamage(player, monster, fire, DamageType.Fire));
        if (caustic > 0)
            await Leave(GroundKindOf("CausticCloud", own.GetValueOrDefault(Stat.GroundCausticArtVariation)),
                Stat.BaseChaosDamageTakenPerMinute, MonsterGroundDamage(player, monster, caustic, DamageType.Chaos));

        Task Leave(GroundKind? kind, uint taken, int damage) => kind is not { } ground || damage <= 0 ? Task.CompletedTask
            : PlaceHostileGround(player, id, ground, new Dictionary<uint, int> { [taken] = damage }, at, radius, duration);
    }

    const int UnstableAberrationCeiling = 30;

    /// <summary>The Unstable Aberrations (MonsterVarieties 1225) that a leap slam with
    /// <c>leap_slam_spawn_X_zombies_on_impact</c> brings where it lands. The client's tables name no limit on them;
    /// the ceiling is our own safety value, and past it the oldest make room.</summary>
    static async Task SummonLeapSlamZombies(Player player, uint id, SpawnedMonster monster, int effect,
        (int X, int Y) at)
    {
        int zombies = NativeMonsterStat(NativeMonsterSkillStats(SkillsFor(player), effect, monster.Level),
            Stat.LeapSlamSpawnXZombiesOnImpact);
        if (zombies > 0)
            await MonsterSummon(player, id, monster, new SkillCatalog.MonsterSummonInfo(1225,
                Math.Min(zombies, UnstableAberrationCeiling), 0, NoRewards: true, 0, 0)
            {
                // Our value: buried bodies do not block each other, so without a ring they all stack;
                // 0 is the usual 20 cells.
                PlacementRadiusPercent = 0,
                Limit = UnstableAberrationCeiling, DiesWithParent = true, DiesWhenParentDeleted = true,
            }, at);
    }

    // The damage per minute of a ground that a monster's skill leaves, with the monster's own modifiers.
    internal static int MonsterGroundDamage(Player player, SpawnedMonster monster, int perMinute, DamageType type) =>
        (int)Math.Clamp(Math.Round(monster.Mods.Effects.OverTime(perMinute, type,
            monster.Effects[MonsterModEffects.FightDamagePlusPct])
            * SigilEnemyDamageFactor(player, monster, AreaTime(player))), 0, int.MaxValue);

    static async Task LayMonsterSmokeMineCloud(Player player, uint id, SpawnedMonster monster, (int X, int Y) departure)
    {
        if (GroundKindOf("Smoke") is not { } smoke) return;
        var own = GolemData.Skill(SkillsFor(player), MonsterSmokeMineEffect, monster.Level).Stats;
        double duration = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration, 3000),
            key => monster.Effects[key], key => own.GetValueOrDefault(key));
        if (duration <= 0) return;
        double radius = Math.Max(8, SkillArea.Radius(20, own.GetValueOrDefault, spell: true) * monster.Effects.AreaScaleFactor);
        await PlaceHostileGround(player, id, smoke, new Dictionary<uint, int>(), departure, radius, duration);
    }

    static async Task LayMonsterFlameDashGround(Player player, uint id, SpawnedMonster monster, int effect,
        (int X, int Y) from, (int X, int Y) to)
    {
        if (from == to || GroundKindOf("Fire") is not { } kind) return;
        var own = GolemData.Skill(SkillsFor(player), effect, monster.Level).Stats;
        int baseDamage = own.GetValueOrDefault(Stat.BaseFireDamageToDealPerMinute);
        if (baseDamage <= 0) return;
        int damage = MonsterGroundDamage(player, monster, baseDamage, DamageType.Fire);
        double duration = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            key => monster.Effects[key], key => own.GetValueOrDefault(key));
        if (damage <= 0 || duration <= 0) return;
        var stats = new Dictionary<uint, int> { [Stat.BaseFireDamageTakenPerMinute] = damage };
        int steps = Math.Max(1, (int)Math.Ceiling(Dist(from, to) / 5));
        var area = player.Area;
        for (int i = 0; i <= steps; i++)
        {
            if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area)) break;
            double fraction = (double)i / steps;
            var at = (from.X + (int)Math.Round((to.X - from.X) * fraction),
                from.Y + (int)Math.Round((to.Y - from.Y) * fraction));
            await PlaceHostileGround(player, id, kind, stats, at, 7, duration);
        }
    }

    internal static async Task PlaceWhirlingTrail(Player player, uint id, (int X, int Y) from, (int X, int Y) to,
        IReadOnlyDictionary<uint, int> stats, double seconds)
    {
        if (from == to) return;
        int fire = stats.GetValueOrDefault(Stat.WhirlingBladesBaseGroundFireDamageToDealPerMinute);
        int chaos = stats.GetValueOrDefault(Stat.WhirlingBladesBaseGroundChaosDamageToDealPerMinute);
        if (seconds <= 0 || fire <= 0 && chaos <= 0) return;
        var instance = player.Instance;
        if (fire > 0 && GroundKindOf("Fire", stats.GetValueOrDefault(Stat.GroundFireArtVariation)) is { } burning)
            await Place(burning, Stat.BaseFireDamageTakenPerMinute, fire);
        if (chaos > 0 && GroundKindOf("CausticCloud", stats.GetValueOrDefault(Stat.GroundCausticArtVariation)) is { } caustic)
            await Place(caustic, Stat.BaseChaosDamageTakenPerMinute, chaos);

        async Task Place(GroundKind kind, uint damageStat, int damage)
        {
            var groundStats = new Dictionary<uint, int> { [damageStat] = damage };
            foreach (var peer in player.Frames.Players())
                if (ReferenceEquals(peer.Instance, instance) && !peer.Closed && !peer.LeavingArea)
                    await PlaceHostileGround(peer, id, kind, groundStats, from, kind.ArtCells, seconds, trailEnd: to);
        }
    }

    static uint ThornsAlly(Player player, uint caster, (int X, int Y) from, double now)
    {
        uint closest = 0;
        double closestDistance = ThornsAllyReach;
        foreach (var (id, ally) in player.Area.MonstersNear(from, ThornsAllyReach))
        {
            if (id == caster || !ally.Hostile || ally.Dead || ally.Life == 0 || StagedAttack.HeldGeneral(ally)) continue;
            double distance = Dist(from, ally.Walk.Position(now));
            if (distance > closestDistance || (distance == closestDistance && closest != 0 && id >= closest)) continue;
            (closest, closestDistance) = (id, distance);
        }
        return closest;
    }

    static void RallyAllies(Player player, uint id, SpawnedMonster caster, ChargeType type, int count, double radius)
    {
        if (player.Closed || player.LeavingArea || caster.Dead || caster.Life == 0 || !caster.Hostile) return;
        double now = AreaTime(player);
        var origin = caster.Walk.Position(now);
        double r2 = radius * radius;
        if (type != ChargeType.Endurance) GrantMonsterChargeLocked(player.Area, id, caster, type, now, count);
        foreach (var (allyId, ally) in player.Area.MonstersNear(origin, (int)Math.Ceiling(radius) + 4))
        {
            if (allyId == id || !ally.Hostile || ally.Dead || ally.Life == 0) continue;
            var at = ally.Walk.Position(now);
            double dx = at.X - origin.X, dy = at.Y - origin.Y;
            if (dx * dx + dy * dy <= r2)
                GrantMonsterChargeLocked(player.Area, allyId, ally, type, now, count);
        }
    }

    static async Task AbyssalCry(Player player, uint caster, SpawnedMonster monster, MonsterSkillUse use, bool mercenary = false)
    {
        double now = AreaTime(player);
        var origin = monster.Walk.Position(now);
        double radius = SkillArea.Radius(38, use.Stats.GetValueOrDefault, spell: false) * monster.Effects.AreaScaleFactor;
        var targets = CampaignBossHelpers.ActivePlayers(player).Where(p => p.PlayerLife > 0 && !InGracePeriod(p)
            && monster.CanFight(p) && Dist(origin, p.Walk.Position(AreaTime(p))) <= radius).ToArray();
        int speed = use.Stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct)
            + use.Stats.GetValueOrDefault(Stat.AbyssalCryMovementVelocityPlusPctPerOneHundredNearbyEnemies) * targets.Length / 100;
        ushort row = BuffRows.GetValueOrDefault("abyssal_cry");
        int lifePercent = mercenary ? use.Stats.GetValueOrDefault(Stat.AbyssalCryPctMaxLifeAsChaosOnDeath) : 0;
        double seconds = SkillDurationModifiers.Seconds((int)Math.Round(use.Seconds * 1000),
            key => monster.Effects[key], use.Stats.GetValueOrDefault);
        if (row == 0 || seconds <= 0 || speed >= 0 && lifePercent <= 0) return;
        var modifiers = new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = Math.Min(0, speed) };
        if (lifePercent > 0) modifiers[Stat.AbyssalCryPctMaxLifeAsChaosOnDeath] = lifePercent;
        foreach (var target in targets)
            await AddPlayerDebuff(target, row, caster, modifiers, seconds);
    }

    /// <summary>A corpse skill: the action aimed at the corpse (its object as the target), then at its contact the corpse
    /// taken. Bodyswap carries the monster onto it and explodes around it; a spell hits from each corpse it took, an
    /// explosion at once, a flying orb's hit or a geyser's projectile volleys.</summary>
    static async Task<bool> OnCorpse(Player player, uint id,
        SpawnedMonster m, int action, MonsterAttack a, MonsterSkillUse use)
    {
        double startedAt = 0, seconds = a.Seconds;
        ushort seq = player.NextActionSequence();
        uint corpseId = 0;
        (int X, int Y) corpseAt = default, origin = default;
        if (!await SendMonsterAction(player, id, m, action, () =>
        {
            if (CorpseFor(player, m, a, AreaTime(player)) is not { } corpse) return null;
            if (MonsterSwingOrderLocked(player, m, a, action, false, seconds, AreaTime(player), seq) is not { } order) return null;
            (startedAt, seconds, seq) = (order.StartedAt, order.Seconds, order.Sequence);
            origin = order.From;
            (corpseId, corpseAt) = (corpse.Id, corpse.At);
            return InstanceProtocol.ActionStarted(id, order.From.X, order.From.Y, corpseAt.X, corpseAt.Y, a.SkillId, seq,
                player.MonsterOrderFlags, targetObjectId: a.Effect == FleshrendMassRaiseWindup ? 0u : corpseId);
        }, $"0x01ab monster 0x{id:x} ({m.Label}) uses {use.Shape} skill 0x{a.SkillId:x4} on a corpse, {seconds:0.00} s")) return false;
        double? customAnimContact = CustomAnimationContact(player, m, a, seq);
        double contact = customAnimContact
            ?? (string.IsNullOrEmpty(a.AnimationKey)
                ? a.Effect == BirdmanConsumeCorpse && a.Release is { } release
                    ? release.Fraction : StanceContact(player, m, a, seq) ?? .6
                : .6);
        if (!await WaitMonsterActionTime(player, id, m, action, startedAt + seconds * contact)) return true;
        if (a.Effect is int effect && IsFleshrendRaise(effect))
        {
            await FleshrendRaise(player, id, m, action, corpseId, use);
            return true;
        }
        if (a.Effect == RevenantReviveUndead)
        {
            await RevenantRevive(player, id, m, action, corpseId, a);
            return true;
        }
        if (IsNecromancerRevive(a.Effect))
        {
            await NecromancerRevive(player, id, m, action, corpseId);
            return true;
        }
        if (a.Effect == MercenaryRaiseSpectre)
        {
            await RaiseMercenarySpectre(player, id, m, action, corpseId, use);
            return true;
        }
        bool offering = IsNonPlayerOffering(a.Effect);
        if (offering && !MercenaryOfferingHasSummons(player.Area, id, cached: false)) return true;
        if (offering && a.Effect is int offeringEffect)
        {
            var native = GolemData.Skill(SkillsFor(player), offeringEffect, m.Level).Stats;
            use = use with
            {
                Radius = NonPlayerSkillRadius(player, OfferingBaseRadius, native, spell: true, offeringEffect, m.Effects.Stats),
            };
        }
        var area = player.Area;
        var corpses = await Consume(player, corpseId, use, a.Effect == BirdmanConsumeCorpse
            ? corpse => MonsterActionCurrent(player, id, m, action) && UsableHostileCorpse(corpse)
                && Dist(m.Walk.Position(AreaTime(player)), corpse.Walk.Position(AreaTime(player))) <= use.Reach
            : null, offering);
        if (corpses.Count == 0) return true;
        if (offering)
        {
            if (ReferenceEquals(player.Area, area) && MonsterPresent(player, id, m))
                GrantMercenaryOffering(area, id, m, a.Effect!.Value, use, corpses.Count, AreaTime(player));
            return true;
        }
        // Eating the corpse leeches a part of the eater's maximum life (Inti of the Blood Moon's side-area row).
        if (use.Stats.GetValueOrDefault(Stat.KiwethConsumeLeechPctMaxLife) is > 0 and var leechPct
            && MonsterAreaAlive(area, id, m) && !Enervated(m, area.Time))
            GrantMonsterLifeLeech(m, area.Time, m.MaxLife * (leechPct / 100d));
        byte casterLevel = (byte)Math.Clamp((int)m.Level, 1, 100);
        var skills = SkillsFor(player);
        if (a.Effect is int consumer && HasFlag(skills, consumer, Stat.CorpseSkillHasTriggers))
        {
            await CastConsumeTriggers(player, id, m, corpses[0].At);
            if (player.Closed || m.Dead) return true;
        }
        bool hasCorpseLife = a.Effect is int ceEffect && HasCorpseExplosionLifeDamage(skills, ceEffect, casterLevel);
        MonsterAttack AttackForCorpse(uint corpseMaxLife) => hasCorpseLife && a.Effect is int eff
            ? a with
            {
                Damage = CorpseExplosionDamage(skills, eff, casterLevel, m.Effects, corpseMaxLife, a.Damage, a.SkillPhysicalToCold),
                Secondary = true,
            }
            : a;
        if (use.Shape == MonsterSkillShape.Travel)
        {
            m.Walk.Teleport(corpseAt.X, corpseAt.Y, AreaTime(player));
            await LayMonsterBoilingBlood(player, id, m, a, origin, corpseAt);
            if (a.Effect == MercenaryBodyswap)
            {
                await MercenaryBodyswapHits(player, id, m, action, seq, a, origin, corpseAt, corpses[0].MaxLife);
                return true;
            }
            var travelHit = AttackForCorpse(corpses[0].MaxLife);
            if (!travelHit.Damage.IsZero)
            {
                if (a.Effect == ExileCorpseWarp) await HitFrom(player, id, m, action, seq, travelHit, origin, use.Reach);
                await HitFrom(player, id, m, action, seq, travelHit, corpseAt, use.Reach);
            }
            return true;
        }
        if (a.Damage.IsZero && !hasCorpseLife) return true;
        if (a.Effect == KirmesCremation)
        {
            using (ProjectileMutation(player))
                ProjectilesFor(player).ReleaseMonsterCremation(id, m, a, corpses[0].At, action, seq);
            return true;
        }
        bool shots = use.Reach > use.Radius;
        for (int pulse = 0; pulse < use.Pulses; pulse++)
        {
            if (pulse > 0) await AreaDelay(player, use.PulseSeconds);
            if (player.Closed || m.Dead) return true;
            foreach (var (from, maxLife) in corpses)
            {
                var hitAttack = AttackForCorpse(maxLife);
                if (hitAttack.Damage.IsZero) continue;
                if (!shots) { await HitFrom(player, id, m, action, seq, hitAttack, from, use.Reach); continue; }
                // An orb or a projectile flies to where the player is, and hits if the player is still near it.
                double flight = Dist(from, player.Walk.Position(AreaTime(player))) / CorpseShotSpeed;
                var corpse = from;
                _ = AreaFrames.Start(async () =>
                {
                    await AreaDelay(player, flight);
                    var playerAt = player.Walk.Position(AreaTime(player));
                    if (Dist(corpse, playerAt) <= use.Reach) await HitFrom(player, id, m, action, seq, hitAttack, playerAt, LandingRadius);
                });
            }
        }
        return true;
    }

    /// <summary>The stat that makes a travel a charge: its user's movement speed while it runs (Shield Charge's).</summary>
    internal const uint ChargeStat = Stat.BaseMovementVelocityPlusPct;

    /// <summary>A charge's farthest run and the radius its end hits within (cells; the player's: ShieldCharge.cs).</summary>
    internal const int ChargeDistance = 75, ChargeEndRadius = 16;

    /// <summary>How much later than its order a lockstep client's monster starts its charge (seconds, measured).</summary>
    internal const double ChargeStartDelay = .085;

    internal static bool TravelPending(SpawnedMonster m) =>
        m.SharedActionGeneration == m.ActionGeneration && m.Walk.DisplacementAction == m.ActionGeneration;

    // Between stun and TakeHit the attack is invalid but the old displacement still owns
    // the walk. A runner change or a new viewer must follow it through its last checked step.
    static TravelMotion? TravelHistory(SpawnedMonster m) =>
        m.Walk.DisplacementHistoryOwner is int owner && m.Binding is { } binding
        && Travels.TryGetValue(binding, out var motion) && motion.Action == owner && !motion.NewerAction
            ? motion : null;

    static TravelMotion? TravelPath(SpawnedMonster m) =>
        TravelHistory(m) is { } motion && (m.Walk.DisplacementAction == motion.Action || motion.Stopping)
            ? motion : null;

    internal static bool CarryTravel(SpawnedMonster m) =>
        TravelPending(m) || TravelPath(m) is { } motion && (motion.Stopping || motion.Action != m.ActionGeneration);

    // Capture the order before a Predictive stop or a charge windup cancellation places
    // the walker. A longer stun can also replace a recovery that hasn't been sent yet.
    internal static TravelMotion? TravelForFlinch(SpawnedMonster m) =>
        TravelHistory(m) is { } motion
        && (m.Walk.DisplacementAction == motion.Action || motion.PendingFlinch is not null)
            ? motion : null;

    internal static bool InterruptedTravel(SpawnedMonster m) =>
        m.Walk.DisplacementAction is int owner && owner != m.ActionGeneration && TravelHistory(m)?.Action == owner;

    internal static bool ReplayTravel(SpawnedMonster m, Player viewer, (int X, int Y) at)
    {
        bool standing = m.Walk.Destination == at;
        var motion = standing ? TravelHistory(m) : TravelPath(m);
        if (motion is null || standing && motion.PendingFlinch is null) return false;
        motion.Join(viewer.Id, at);
        return true;
    }

    // A frame-bound stop can commit after the travel wait has already finished.
    internal static void TravelStopped(SpawnedMonster m, int action, double now, bool placed = false)
    {
        if (m.Binding is not { } binding || !Travels.TryGetValue(binding, out var motion) || motion.Action != action) return;
        if (motion is ChargeMotion && (m.Dead || m.Life == 0)) motion.Release(now);
        motion.WithdrawMoves();
        if (placed) motion.PositionPublished = true;
        else motion.Stop(now);
    }

    // A Lockstep stop retains this tick's steps but clears pass-through. The movement pass
    // can still cut that path short, even after TakeHit or life zero has gone on the wire.
    static readonly Store<GameArea, List<TravelMotion>> StoppingTravels = new();

    internal static void SettleTravelStops(GameArea area, double steppedTo)
    {
        if (!StoppingTravels.TryGetValue(area, out var stops)) return;
        for (int i = stops.Count - 1; i >= 0; i--)
            if (stops[i].SettleStop(steppedTo)) stops.RemoveAt(i);
    }

    internal static void CancelDisplacedTravel(GameArea area, SpawnedMonster m, int action)
    {
        if (m.ActionGeneration != action || m.SharedActionGeneration != action) return;
        m.ActionGeneration++;
        CancelMonsterAction(area, m);
        m.SharedActionGeneration = null;
        m.LastTarget = null;
    }

    // The contact wait can end before recovery. Keep one owner of the visit's travel
    // history until another order replaces it or the body leaves the area's clock.
    static readonly RuleTable<SpawnedMonster.AreaBinding, TravelMotion> Travels = new();

    internal static void RemoveMonsterTravelOnUnload()
    {
        // The host stopped the lifetime first. An admission that saw it active must
        // finish registering before this snapshot, even if it was laying the path.
        KeyValuePair<SpawnedMonster.AreaBinding, TravelMotion>[] snapshot;
        lock (Travels) snapshot = [.. Travels];
        foreach (var (binding, motion) in snapshot)
        {
            var area = binding.Area;
            if (area.Driven && !area.Owned) area.Defer(motion.OnUnload);
            else motion.OnUnload(area);
        }
    }

    internal abstract class TravelMotion(SpawnedMonster monster, int action, SpawnedMonster.AreaBinding binding,
        AreaFrames frames)
    {
        protected readonly SpawnedMonster m = monster;
        public int Action { get; } = action;
        public SpawnedMonster.AreaBinding Binding { get; } = binding;
        public TravelFlinch? PendingFlinch { get; private set; }
        public bool PositionPublished { get; set; }
        bool projectileInterrupted;
        protected double until, otherUntil;

        protected bool OwnPath(double startedAt)
        {
            m.SharedActionGeneration = Action;
            m.Walk.DisplacementAction = Action;
            lock (Travels)
            {
                if (CurrentGameRules)
                {
                    if (Travels.TryGetValue(Binding, out var previous)) previous.Unsubscribe();
                    Travels.AddOrUpdate(Binding, this);
                    Binding.Ended += OnLeave;
                    return true;
                }
            }
            // The path was laid while the module retired. No order or movement stat
            // has gone out yet, so unwind it without publishing a stop or subscribing.
            EndTravel(startedAt, TravelEnd.Detach);
            Release(startedAt, replaced: true);
            return false;
        }

        sealed class ReplayState((int X, int Y) at)
        {
            public (int X, int Y) KnownAt = at;
            public double Until;
            public byte[]? Move;
            public bool Moved;

            // A queued move can still be waiting for this viewer's frame. A speed
            // change replaces only that packet, never a move already on the wire.
            public void Withdraw(AreaDelta delta)
            {
                if (Move is null) return;
                if (!delta.DiscardMove(Move)) Moved = true;
                Move = null;
            }
        }

        Dictionary<uint, ReplayState>? replays;

        // A Predictive stop can reconcile the late viewers inside TryFlinch. Keep their
        // updated cells for unload without registering anything on a failed stun roll.
        public readonly struct Interruption(TravelMotion motion)
        {
            readonly Dictionary<uint, ReplayState>? viewers = motion.replays;

            public TravelFlinch Queue(double until, float seconds, ProjectileSession session)
            {
                motion.replays ??= viewers;
                motion.m.Walk.RememberStoppedDisplacement(motion.Action);
                motion.projectileInterrupted = true;
                return motion.PendingFlinch = new(motion, motion.m.ActorActionGeneration, until, seconds, session);
            }
        }

        public Interruption CaptureInterruption() => new(this);

        public void RetireFlinch()
        {
            PendingFlinch = null;
            if (!Stopping && m.Walk.DisplacementAction != Action) replays = null;
        }

        public void Join(uint viewer, (int X, int Y) at) => (replays ??= [])[viewer] = new(at);

        public void WithdrawMoves()
        {
            if (replays is not null)
                foreach (var replay in replays.Values) replay.Withdraw(Binding.Area.Delta);
        }

        public bool NewerAction => m.SwingGeneration is { } swing && swing != Action
            || m.QueuedActionGeneration is { } queued && queued != Action;

        public bool Stopping { get; private set; }

        public void Stop(double now)
        {
            if (m.Walk.DisplacementHistoryOwner == Action && !m.Walk.SettledSince(now))
            {
                Stopping = true;
                StoppingTravels.GetOrCreateValue(Binding.Area).Add(this);
            }
            else StopReplay();
        }

        public bool SettleStop(double steppedTo)
        {
            if (!ReferenceEquals(m.Binding, Binding) || !ReferenceEquals(TravelPath(m), this)) return true;
            if (m.Walk.ArrivesAt > steppedTo) return false;
            Stopping = false;
            StopReplay();
            return true;
        }

        // TakeHit and death carry no coordinates. A late viewer that missed the move
        // needs the checked cell. If unload retired an unsent TakeHit, existing viewers
        // also need a stop. Address each separately so it waits for that viewer's frame.
        void StopReplay(bool includeMoving = false)
        {
            if (m.WorldHidden || NewerAction || !includeMoving && replays is null) return;
            var viewers = replays;
            // A collision can settle while projectile output is still pending.
            if (PendingFlinch is null) replays = null;
            var at = m.Walk.Destination;
            byte[]? packet = null;
            foreach (var viewer in frames.Players())
            {
                if (!InstancePresence.IsInGame(viewer)) continue;
                var replay = viewers?.GetValueOrDefault(viewer.Id);
                if (replay is { Moved: false } ? replay.KnownAt == at : !includeMoving) continue;
                packet ??= MonsterPositionCorrection(Binding.Id, m, at);
                Binding.Area.Delta.Add(Binding.Id, packet, only: viewer);
                if (replay is not null) replay.KnownAt = at;
            }
        }

        // A pull can replace the path without stunning the attacker. Check the order itself
        // before replaying movement or applying effects, even at the same destination.
        public bool Continue(ref Player player, Player? next)
        {
            if (!ContinueMonsterAction(ref player, next) || m.ActionGeneration != Action) return false;
            if (m.Walk.DisplacementAction != Action)
            {
                CancelDisplacedTravel(player.Area, m, Action);
                return false;
            }
            if (replays is not null && !m.WorldHidden) Replay(player, replays);
            return true;
        }

        // The shared wait follows takeoff and changes of speed. A late viewer gets the
        // remaining flight, then the actual landing, without restarting the skill.
        void Replay(Player player, Dictionary<uint, ReplayState> viewers)
        {
            double now = AreaTime(player), arrival = m.Walk.ArrivesAt;
            bool landed = now >= arrival;
            if (!landed && !m.Walk.Moving(now)) return;
            var to = m.Walk.Destination;
            foreach (var viewer in player.Instance.PlayersSnapshot)
            {
                if (!viewers.TryGetValue(viewer.Id, out var sent) || !InstancePresence.IsInGame(viewer)
                    || !ReferenceEquals(viewer.Frames, player.Frames)) continue;
                // A move ordered in the create frame would start one frame late.
                if (!landed && (sent.Until == arrival || Binding.Area.Delta.Holds(Binding.Id, viewer))) continue;
                sent.Withdraw(Binding.Area.Delta);
                var packet = landed ? MonsterPositionCorrection(Binding.Id, m, to)
                    : InstanceProtocol.MoveTo(Binding.Id, to.X, to.Y, (float)(arrival - now), InstanceProtocol.FollowTerrain);
                Binding.Area.Delta.Add(Binding.Id, packet, only: viewer);
                if (!landed) (sent.Move, sent.Until) = (packet, arrival);
            }
            if (landed) replays = null;
        }

        void Unsubscribe() => Binding.Ended -= OnLeave;

        // Once this module is gone there is no listener to retire the old path on transfer.
        public void OnUnload(GameArea area)
        {
            Unsubscribe();
            if (!ReferenceEquals(m.Binding, Binding)) return;
            EndTravel(area.Time, TravelEnd.Unload);
            Release(area.Time);
        }

        void OnLeave(bool replaced)
        {
            EndTravel(Binding.Area.Time, TravelEnd.Detach);
            Release(Binding.Area.Time, replaced);
            Travels.Remove(Binding);
        }

        public void Finish(double now)
        {
            if (!ReferenceEquals(m.Binding, Binding) || !Travels.TryGetValue(Binding, out var current)
                || !ReferenceEquals(current, this)) return;
            EndTravel(now, TravelEnd.Wait);
            Release(now);
            if (m.Walk.DisplacementHistoryOwner != Action && m.BusyUntil != until)
            {
                Unsubscribe();
                Travels.Remove(Binding);
            }
        }

        public virtual void Release(double now, bool replaced = false)
        {
            if (m.SharedActionGeneration == Action) m.SharedActionGeneration = null;
        }

        enum TravelEnd { Wait, Detach, Unload }

        void EndTravel(double now, TravelEnd reason)
        {
            WithdrawMoves();
            bool newerAction = NewerAction;
            // A stop or replacement order has already taken over the path. A pending
            // flinch or death owns its own stop frame even before it changes the walk.
            bool ownsPath = m.Walk.DisplacementAction == Action && !newerAction;
            bool ownsStop = ownsPath && !projectileInterrupted && !m.Dead && m.Life > 0 && now >= m.FlinchUntil;
            if (reason == TravelEnd.Wait && (!ownsStop || m.ActionGeneration == Action)) return;
            // A runner can replace the walker during recovery. Conversely, a newer stationary
            // swing can leave the old path intact. Retire each only while we still own it.
            if (!newerAction && m.BusyUntil == until) m.BusyUntil = otherUntil > now ? otherUntil : 0;
            if (m.SwingGeneration == Action) m.SwingGeneration = null;
            if (m.QueuedActionGeneration == Action) m.QueuedActionGeneration = null;
            if (m.Walk.DisplacementHistoryOwner != Action) return;
            // The last living player can die and still watch the monster. Like a reload,
            // this cancels contact without a client order to stop the unfinished travel.
            bool publishStop = reason != TravelEnd.Detach && ownsStop && !m.WorldHidden && !m.Walk.SettledSince(now)
                && frames.Players().Any(InstancePresence.IsInGame);
            bool unsent = reason == TravelEnd.Unload && PendingFlinch?.Current(m) == true;
            var at = GroundedMonsterCell(m, m.Walk.Position(now));
            m.Walk.Place(at.X, at.Y, 0);
            if (unsent)
            {
                if (!m.WorldHidden && !PositionPublished)
                {
                    Binding.Area.Delta.DiscardActions(Binding.Id);
                    StopReplay(includeMoving: true);
                }
                RetireFlinch();
            }
            else if (publishStop)
            {
                Binding.Area.Delta.DiscardActions(Binding.Id);
                Binding.Area.Delta.Add(Binding.Id, MonsterPositionCorrection(Binding.Id, m, at));
            }
            else if (reason != TravelEnd.Detach && (Stopping || ownsPath && !projectileInterrupted)) StopReplay();
        }
    }

    internal static void RetimeTravel(SpawnedMonster m, double now, int actionSpeedPercent)
    {
        if (m.Binding is not { } binding || !Travels.TryGetValue(binding, out var motion)) return;
        double rate = Math.Max(.01, 1 + actionSpeedPercent / 100d);
        if (motion is LeapMotion leap) leap.Retime(now, rate);
        else if (motion is ChargeMotion charge) charge.RetimeWindup(now, rate);
    }

    sealed class LeapMotion(SpawnedMonster monster, int action, SpawnedMonster.AreaBinding binding, AreaFrames frames)
        : TravelMotion(monster, action, binding, frames), IDisposable
    {
        public double LandsAt { get; private set; }
        ActionTimeClock? clock;
        double contact, duration, tail;

        public bool Begin((int X, int Y) target, double startedAt, double seconds, double leave, double land,
            double initialRate, double recoveryTail)
        {
            // The admitted duration already includes action speed. Settle subsequent changes
            // in animation time, leaving the network tail in area seconds.
            double rate = Math.Max(.01, Math.Round(initialRate * 100) / 100);
            clock = new(startedAt, rate);
            contact = seconds * land * rate;
            LandsAt = clock.Deadline(contact);
            until = m.BusyUntil;
            tail = recoveryTail;
            duration = (until - startedAt - tail) * rate;
            m.ClientActionWalkStop = null;
            m.Walk.SlideAfter(target.X, target.Y, seconds * leave, seconds * (land - leave), startedAt);
            // Even a leap in place owns its landing until contact.
            return OwnPath(startedAt);
        }

        public void Retime(double now, double rate)
        {
            if (clock is null || m.ActionGeneration != Action || m.SwingGeneration != Action
                || m.Dead || clock.Elapsed(now) >= duration || clock.Rate == rate) return;
            double scale = clock.Rate / rate;
            clock.SetRate(now, rate);
            if (now < LandsAt && m.Walk.DisplacementAction == Action)
            {
                m.Walk.RetimeSlide(now, scale);
                LandsAt = clock.Deadline(contact);
            }
            if (m.BusyUntil != until) otherUntil = m.BusyUntil;
            m.BusyUntil = until = Math.Max(otherUntil, clock.Deadline(duration) + tail);
        }

        public void Dispose() => Finish(Binding.Area.Time);
    }

    // ownPct is read at release time: Berserking can grow the speed between a stun ending the run
    // and the write that restores it.
    sealed class ChargeMotion(SpawnedMonster monster, int action, SpawnedMonster.AreaBinding binding, AreaFrames frames,
        double scale, double tail, Func<int> ownPct) : TravelMotion(monster, action, binding, frames)
    {
        public double Baseline { get; set; }

        // Berserking can grow the movement percent between admission and the gate, so Charge
        // refreshes this there; SetSpeed below reads it instead of the admission-time value.
        public double Scale { get; set; } = scale;

        // Hinder can make the product fractional. Apply the same rounded modifier as
        // the packet without folding the charge bonus into the ordinary walk factor.
        public int SetSpeed(int pct, double walk, double now)
        {
            int shown = (int)Math.Round((100 + pct) * Scale) - 100;
            if (walk > 0) m.Walk.SetSpeed(Baseline * walk * MonsterMovementRatio(m, pct, shown), now);
            else m.WalkSpeedAtZeroFactor = Baseline;
            return shown;
        }

        double runsFrom, windupRate, swingUntil;

        public bool Begin(double startedAt, double delay, double rate)
        {
            runsFrom = startedAt + delay;
            windupRate = rate;
            swingUntil = until = m.BusyUntil;
            return OwnPath(startedAt);
        }

        // Only a ChargeStart clip uses action time. The fallback delay is in area
        // seconds. The walk speed update that follows also refreshes recovery.
        public void RetimeWindup(double now, double rate)
        {
            if (windupRate == 0 || windupRate == rate || now >= runsFrom || m.Dead
                || m.ActionGeneration != Action || m.Walk.DisplacementAction != Action) return;
            runsFrom = now + (runsFrom - now) * windupRate / rate;
            windupRate = rate;
            m.Walk.RetimeChargeStart(now, runsFrom);
        }

        // The swing and any independent hold are floors. Only our own travel deadline can
        // shrink when a slow expires, even if another hold was later overtaken by the charge.
        public double Retime()
        {
            double arrival = Math.Max(runsFrom, m.Walk.ArrivesAt);
            if (m.BusyUntil != until) otherUntil = m.BusyUntil;
            m.BusyUntil = until = Math.Max(Math.Max(swingUntil, otherUntil), arrival + tail);
            return arrival;
        }

        public override void Release(double now, bool replaced = false)
        {
            // A flinch can already have returned the borrowed speed while the stop frame is pending.
            if (m.SharedActionGeneration != Action || m.SwingGeneration is { } swing && swing != Action) return;
            bool dead = m.Dead || m.Life == 0;
            if ((dead || m.ActionGeneration != Action) && m.Walk.DisplacementAction == Action && m.Walk.ChargesThrough)
            {
                // Death need not change the generation. Cancel a windup before clearing
                // ChargesThrough, but keep an active run's speed until the death frame.
                var frame = m.Walk.FrameOf?.Invoke(now);
                double at = frame?.Start ?? now;
                if (m.Walk.Moving(at))
                {
                    if (dead && frame.HasValue) return;
                }
                else if (at < m.Walk.ArrivesAt) m.Walk.Cancel(now);
            }
            m.SharedActionGeneration = null;
            if (m.ActionGeneration != Action && m.BusyUntil == until)
                m.BusyUntil = until = Math.Max(swingUntil, otherUntil);
            if (m.Ailments.WalkFactor > 0)
                m.Walk.SetSpeed(Baseline * m.Ailments.WalkFactor, now);
            else m.WalkSpeedAtZeroFactor = Baseline;
            m.Walk.ChargesThrough = false;
            if (!m.Dead && !replaced)
                Binding.Area.Stats.Set(Binding.Id, Stat.MovementVelocityPlusPct,
                    m.MaimedMovementShown ? m.MaimedMovementShownPct : ownPct());
        }
    }

    // A stun can be committed a frame before TakeHit. No queued replay should
    // start in between. A charge also returns its borrowed speed before a new swing.
    internal static void InterruptTravel(SpawnedMonster m, double now)
    {
        if (m.SharedActionGeneration is null || m.Binding is not { } binding
            || !Travels.TryGetValue(binding, out var motion) || motion.Action == m.ActionGeneration) return;
        motion.WithdrawMoves();
        if (motion is ChargeMotion charge) charge.Release(now);
    }

    internal static int? SyncChargeMovement(SpawnedMonster m, int pct, double walk, double now)
    {
        if (!m.Walk.ChargesThrough || m.Binding is not { } binding || !Travels.TryGetValue(binding, out var motion)
            || motion is not ChargeMotion charge || charge.Action != m.ActionGeneration) return null;
        int shown = charge.SetSpeed(pct, walk, now);
        charge.Retime();
        return shown;
    }

    /// <summary>The stun threshold reduction of a Shield Charge that ran from one cell to another.</summary>
    public static int ChargeStunReduction(IReadOnlyDictionary<uint, int>? stats,
        (int X, int Y) from, (int X, int Y) at) =>
        (int)Math.Round((stats?.GetValueOrDefault(
            Stat.ShieldChargeScalingStunThresholdReductionPlusPctAtMaximumRange) ?? 0)
            * Math.Clamp(Dist(from, at) / ChargeDistance, 0, 1));

    /// <summary>A charge (Shield Charge): the client runs it as a walk at the actor's own movement speed (0x141e827a0
    /// reads movement_velocity_+% from its Stats), so its length is the distance over that speed, not the attack time.
    /// The skill's movement bonus goes to the client as the monster's movement_velocity_+% (0xf5) while it runs, the
    /// server's walk charges at the same speed (PlayerWalk.Charge), and the hit lands where and when the walk arrives.</summary>
    static async Task Charge(Player player, uint id,
        SpawnedMonster m, int action, MonsterAttack a, int bonusPct, int throughDistance, IReadOnlyDictionary<uint, int> stats)
    {
        if (m.Binding is not { } binding) return;
        uint originalTarget = player.Id;
        int OwnPct() => m.Mods.Effects.MovementPct
            + global::Game.MonsterBerserkingStat(m, Stat.BaseMovementVelocityPlusPct);
        int ownPct = OwnPct();
        double ChargeScale() => Math.Max(1, 100 + ownPct + bonusPct) / (double)Math.Max(1, 100 + ownPct);
        var motion = new ChargeMotion(m, action, binding, player.Frames,
            ChargeScale(), player.LockstepActionTail, OwnPct);
        double startedAt = 0, arrives = 0;
        ushort seq = player.NextActionSequence();
        (int X, int Y) from = default, target = default;
        byte[]? Order()
        {
            if (!ReferenceEquals(m.Binding, binding)) return null;
            if (MonsterSwingOrderLocked(player, m, a, action, false, a.Seconds, AreaTime(player), seq) is not { } order) return null;
            (startedAt, seq) = (order.StartedAt, order.Sequence);
            from = order.From;
            var landing = throughDistance > 0
                ? ChargeThroughLanding(player, m, from, order.Player, throughDistance)
                : Landing(player, m, from, order.Player);
            if (landing is not { } chargeTarget) return null;
            target = chargeTarget;
            // The client drops a charge whose straight line meets terrain: its monster stays where it stands, so there is
            // no charge to send (sync trace 2026-11-17: Jonah Unchained stood still on five lines past a pillar that the
            // server's run stopped at, 1 to 10 cells along).
            foreach (var cell in GameServer.Core.World.ClientPathfinder.Line(from, target))
                if (player.Barrier.Contains(cell) || (cell != from && !m.Walk.Floor(cell.X, cell.Y))) return null;
            // Only apply the charge movement bonus once the charge is actually admitted at the gate.
            ownPct = OwnPct();
            // Berserking may have grown the percent since admission; rebuild the ratio from the fresh value.
            motion.Scale = ChargeScale();
            // Sample the unmodified speed at admission so a slow that changes during the run
            // is applied to the original walking speed when this action releases it.
            double walkSpeed = m.Walk.Speed;
            motion.Baseline = m.Ailments.WalkFactor > 0 ? walkSpeed / m.Ailments.WalkFactor
                : m.WalkSpeedAtZeroFactor > 0 ? m.WalkSpeedAtZeroFactor : walkSpeed;
            int movement = m.MaimedMovementShown ? m.MaimedMovementShownPct : ownPct;
            int shown = motion.SetSpeed(movement, m.Ailments.WalkFactor, startedAt);
            // A lockstep client starts the run later than the order (ten charges, sync trace 2026-11-17: it left its cell
            // and arrived 85 ms after the server's walk on average, 12-169 ms), so the walk and the impact wait for it.
            // A Predictive target shares the same path and collision with Lockstep observers.
            bool lockstep = HasLockstepViewer(player);
            double delay = lockstep ? ChargeStartDelay : 0, rate = 0;
            if (lockstep && m.Variety is { } charger
                && SkillsFor(player).MonsterContact(charger.Id, "ChargeStart", seq) is { LengthMs: > 0 } clip)
            {
                rate = Math.Max(.01, Math.Round(MonsterActionFactor(m, startedAt) * 100) / 100);
                delay = clip.LengthMs / 1000d / rate;
            }
            m.ClientActionWalkStop = null;
            m.Walk.ChargeAfter(target.X, target.Y, ChargeDistance, startedAt, delay);
            // The client runs a monster's charge past other bodies; terrain still ends it (sync traces 2026-11-17, Jonah
            // Unchained: with walk body checks 22 of 23 charges ended 2-25 cells from the client's, run through 15 of 19
            // matched and the rest were within 4 cells but one).
            m.Walk.ChargesThrough = true;
            if (!motion.Begin(startedAt, delay, rate)) return null;
            arrives = motion.Retime();
            SetStats(player, id, [(Stat.MovementVelocityPlusPct, shown)]);
            NotifyEnemyTravelLocked(player, m, from, startedAt + delay);
            return InstanceProtocol.ActionStarted(id, from.X, from.Y, target.X, target.Y, a.SkillId, seq, player.MonsterOrderFlags);
        }

        try
        {
            if (!await SendMonsterAction(player, id, m, action, Order,
                $"0x01ab monster 0x{id:x} ({m.Label}) charges with skill 0x{a.SkillId:x4} at {ownPct + bonusPct:+0;-0}% movement speed"))
                return;
            Console.WriteLine($"[gateway] monster 0x{id:x} ({m.Label}) charge from {from} to {target}: arrives in {arrives - startedAt:0.00} s");
            // Unlike a fixed contact, a slow expiring can bring arrival forward on any frame.
            // Wake on the next frame, including while waiting for the final step pass.
            while (true)
            {
                double now = AreaTime(player);
                double until = Math.Min(now + FrameMs / 2000d, now < arrives ? arrives : arrives + .25);
                if (!motion.Continue(ref player, await WaitSharedMonsterAction(player, id, m, action, until, binding)))
                    return;
                arrives = motion.Retime();
                now = AreaTime(player);
                if (now < arrives) continue;
                // In Predictive the monster runner steps the shared path. The living player
                // hosting this wait may have no movement of their own to advance.
                var runner = player.Instance?.World.Runner ?? player;
                if (runner.WalkersSteppedTo >= arrives || now >= arrives + .25) break;
            }
        }
        finally
        {
            motion.Finish(AreaTime(player));
        }

        if (!a.Damage.IsZero && ReferenceEquals(m.Binding, binding) && MonsterActionCurrent(player, id, m, action))
        {
            var landing = m.Walk.Position(AreaTime(player));
            SelectTravelRecipient(ref player, originalTarget, m, landing);
            double fraction = Math.Clamp(Dist(from, landing) / ChargeDistance, 0, 1);
            double more = Math.Max(0, 1 + stats.GetValueOrDefault(Stat.ShieldChargeDamagePlusPctMaximum) * fraction / 100);
            await MonsterContact(player, id, m, action, seq, a with
            {
                Range = ChargeEndRadius,
                Use = null,
                Damage = a.Damage.Scale(more),
                StunDurationIncrease = stats.GetValueOrDefault(Stat.ShieldChargeStunDurationPlusPctMaximum) * fraction,
                StunThresholdReductionPct = (int)Math.Round(stats.GetValueOrDefault(
                    Stat.ShieldChargeScalingStunThresholdReductionPlusPctAtMaximumRange) * fraction),
                // The same stat also removes knockback; a monster's charge hit applies none here.
                CannotStun = a.CannotStun || stats.GetValueOrDefault(Stat.ShieldChargeRemoveStunAndKnockback) != 0,
            }, hammerAim: null, binding: binding);
        }
    }

    static (int X, int Y)? ChargeThroughLanding(Player player, SpawnedMonster m,
        (int X, int Y) from, (int X, int Y) aimed, int extra)
    {
        double distance = Dist(from, aimed);
        if (distance < 1) return Landing(player, m, from, aimed);
        double scale = Math.Min(ChargeDistance, distance + extra) / distance;
        var end = (from.X + (int)Math.Round((aimed.X - from.X) * scale),
            from.Y + (int)Math.Round((aimed.Y - from.Y) * scale));
        int size = Math.Max(0, LivingCollision.Size(m));
        var last = from;
        foreach (var cell in GameServer.Core.World.ClientPathfinder.Line(from, end))
        {
            if (cell == from) continue;
            if (player.Barrier.Contains(cell) || !player.Layout.WalkableFor(cell.X, cell.Y, size)) break;
            last = cell;
        }
        return last == from ? null : last;
    }

    public const int CycloneMaxDistance = 35;
    const int CycloneMinDistance = 8, CycloneOvershoot = 6;
    /// <summary>A whirling charge whose aim is nearer goes this far along the line to it, through whoever stands there
    /// (3.29.3c <c>0x141c296b0</c>: dx² + dy² below 0x900).</summary>
    public const int WhirlingChargeDistance = 48;

    static void NotifyEnemyTravelLocked(Player player, SpawnedMonster enemy, (int X, int Y) from, double now)
    {
        if (!enemy.Hostile) return;
        foreach (var peer in (player.Instance?.PlayersExcept(player.Id) ?? []).Prepend(player))
            if (ReferenceEquals(peer.Area, player.Area) && CompanionAliveInArea(peer, peer.Companion))
                peer.Companion?.OnEnemyTravelLocked?.Invoke(enemy, from, now);
    }

    /// <summary>Classic non-channelled monster Cyclone (<c>ActionType Cyclone</c>, 0x00c8): the client pathfinds and
    /// spins along a straight walk to the aim cell (3.29.3c <c>0x141d46760</c> / <c>0x1414b5b90</c>), so the server
    /// drives the monster's walk at its cyclone speed and applies melee area hits along the path.</summary>
    static async Task MonsterCyclone(Player player, uint id, SpawnedMonster m, int action, MonsterAttack a)
    {
        var own = a.Effect is int eff ? GolemData.Skill(SkillsFor(player), eff, m.Level).Stats : null;
        int CycloneStat(uint key) => ActorScale.Add(key, own?.GetValueOrDefault(key) ?? 0, m.Effects[key]);
        int speedMore = CycloneStat(Stat.CycloneMovementSpeedPlusPctFinal);
        bool channelled = a.Effect == MercenaryCyclone;
        double radius = SkillArea.Radius(channelled ? SkillArea.BaseRadius("Cyclone", CycloneStat) : 16, CycloneStat, spell: false);
        bool whirl = a.Effect is int spin && IsWhirlingCharge(spin);
        // Whom the spin reaches takes its first blow harder (ESTIMATED: counted for each target, not for the spin).
        int firstMore = CycloneStat(Stat.ComboAttackFirstHitDamagePlusPctFinal);
        double hitInterval = Math.Clamp(MonsterBuffedSkillSeconds(m, a, a.Seconds) * 0.5, 0.22, 0.5);
        double startedAt = 0, arrives = 0, baselineSpeed = 0;
        ushort seq = player.NextActionSequence();
        (int X, int Y) from = default, target = default;
        var area = player.Area;
        bool sent = await SendMonsterAction(player, id, m, action, () =>
        {
            double now = AreaTime(player);
            double preStart = LockstepOrderStart(player, now);
            (int X, int Y) preFrom = m.Walk.Position(preStart), prePlayer = player.Walk.Position(preStart);
            if (CycloneDestination(player, m, preFrom, prePlayer, whirl) is not { } dest) return null;
            if (MonsterSwingOrderLocked(player, m, a, action, false, a.Seconds, now, seq) is not { } order) return null;
            (startedAt, seq) = (order.StartedAt, order.Sequence);
            from = order.From;
            target = dest;
            double currentFactor = m.Ailments.WalkFactor;
            baselineSpeed = currentFactor > 0
                ? m.Walk.Speed / currentFactor
                : (m.WalkSpeedAtZeroFactor > 0 ? m.WalkSpeedAtZeroFactor : m.Walk.Speed);
            double cycloneSpeed = Math.Max(4.0, m.Walk.Speed * Math.Max(0.25, 1 + speedMore / 100.0));
            m.Walk.SetSpeed(cycloneSpeed, startedAt);
            m.Walk.Charge(target.X, target.Y, whirl ? (int)Dist(from, target) + 1 : CycloneMaxDistance, startedAt);
            m.Walk.ChargesThrough = true;
            arrives = Math.Max(m.Walk.ArrivesAt, startedAt + Math.Max(.45, hitInterval * 2));
            m.BusyUntil = Math.Max(m.BusyUntil, arrives + player.LockstepActionTail);
            NotifyEnemyTravelLocked(player, m, from, startedAt);
            return InstanceProtocol.ActionStarted(id, from.X, from.Y, target.X, target.Y, a.SkillId, seq, player.MonsterOrderFlags);
        }, $"0x01ab monster 0x{id:x} ({m.Label}) cyclones with skill 0x{a.SkillId:x4}");
        if (!sent) return;
        try
        {
            var hitAttack = a with
            {
                Use = null, AreaAtSelf = true, AreaHitsAllPlayers = true, AreaRadius = radius,
                FrenzyChargeOnHitPct = channelled ? CycloneStat(Stat.AddFrenzyChargeOnSkillHitPct) : 0,
                FirstBlow = firstMore != 0 ? new(firstMore) : null,
            };
            var trail = a.Effect is int skill ? CycloneTrailOf(player, id, m, skill, from) : null;
            bool frozen = false;
            for (double nextHit = startedAt + hitInterval * 0.5; nextHit <= arrives + 0.05; nextHit += hitInterval)
            {
                if (!await WaitMonsterActionTime(player, id, m, action, Math.Min(nextHit, arrives))) return;
                if (channelled && MonsterActionFactor(m, AreaTime(player)) == 0)
                {
                    frozen = true;
                    break;
                }
                var currentAt = m.Walk.Position(AreaTime(player));
                if (trail is not null) await trail.Follow(currentAt);
                if (!a.Damage.IsZero)
                {
                    await MonsterAreaHit(player, id, m, hitAttack, action, currentAt, radius, seq);
                }
                await CastCycloneSpells(player, id, m, action, seq);
                if (nextHit >= arrives) break;
            }
            if (!frozen && !await WaitMonsterActionTime(player, id, m, action, arrives)) return;
            if (!frozen && trail is not null)
                await trail.Follow(m.Walk.Position(AreaTime(player)));
            if (channelled)
                await SendMonsterAction(player, id, m, action, () =>
                {
                    double now = AreaTime(player);
                    var at = m.Walk.Position(now);
                    m.Walk.Teleport(at.X, at.Y, now);
                    return InstanceProtocol.ActionEnded(id);
                });
        }
        finally
        {
            void Restore(GameArea targetArea)
            {
                // Knockback and stun can both invalidate one spin before its next action-time check.
                if (m.StageRunning || m.SwingGeneration is int swing && swing != action) return;
                m.Walk.ChargesThrough = false;
                if (baselineSpeed > 0)
                {
                    double factor = m.Ailments.WalkFactor;
                    double now = ReferenceEquals(player.Area, targetArea) && !player.Closed
                        ? AreaTime(player)
                        : targetArea.Time;
                    if (factor > 0) m.Walk.SetSpeed(baselineSpeed * factor, now);
                    else m.WalkSpeedAtZeroFactor = baselineSpeed;
                }
            }
            if (area.Driven && !area.Owned) area.Defer(Restore);
            else Restore(area);
        }
    }

    public static (int X, int Y)? CycloneDestination(Player player, SpawnedMonster m, (int X, int Y) from, (int X, int Y) playerAt) =>
        CycloneDestination(player, m, from, playerAt, whirl: false);

    public static (int X, int Y)? CycloneDestination(Player player, SpawnedMonster m, (int X, int Y) from, (int X, int Y) playerAt,
        bool whirl)
    {
        double dx = playerAt.X - from.X, dy = playerAt.Y - from.Y;
        double d = Math.Sqrt(dx * dx + dy * dy);
        if (d < 0.5) (dx, dy, d) = (1, 0, 1);
        double desired = whirl ? Math.Max(d, WhirlingChargeDistance) : Math.Clamp(d + CycloneOvershoot, CycloneMinDistance, CycloneMaxDistance);
        var intended = (from.X + (int)Math.Round(dx / d * desired), from.Y + (int)Math.Round(dy / d * desired));
        (int X, int Y)? lastValid = null;
        int size = Math.Max(0, LivingCollision.Size(m));
        foreach (var cell in GameServer.Core.World.ClientPathfinder.Line(from, intended))
        {
            if (cell == from) continue;
            if (player.Barrier.Contains(cell) || !player.Layout.WalkableFor(cell.X, cell.Y, size)) break;
            lastValid = cell;
        }
        return lastValid is { } dest && Dist(from, dest) >= 3 ? dest : null;
    }

    /// <summary>Where a travel lands: short of the player on the line from the monster, on a walkable cell outside
    /// barriers; null when no valid cell exists (cancelling the travel).</summary>
    internal static (int X, int Y)? Landing(Player player, SpawnedMonster m, (int X, int Y) from, (int X, int Y) playerAt)
    {
        int size = Math.Max(0, LivingCollision.Size(m));
        double dx = from.X - playerAt.X, dy = from.Y - playerAt.Y, d = Math.Sqrt(dx * dx + dy * dy);
        if (d < 1)
            return player.Layout.WalkableFor(playerAt.X, playerAt.Y, size) && !player.Barrier.Contains(playerAt)
                ? playerAt : null;
        for (double back = LandShort; back >= 0; back--)
        {
            int x = playerAt.X + (int)Math.Round(dx / d * back), y = playerAt.Y + (int)Math.Round(dy / d * back);
            if (player.Layout.WalkableFor(x, y, size) && !player.Barrier.Contains((x, y))) return (x, y);
        }
        return null;
    }

    sealed class Buffs
    {
        public readonly List<(ushort Buff, ushort Row, uint Caster, IReadOnlyDictionary<uint, int> Stats, double Until, int? Effect)> Active = [];
        public (int X, int Y) TrailAt;
        public double TrailUntil;
        public double TrailSeconds;
    }
    // RuleTable so a module unload drops the entries; the area buff rows and BuffStats are cleared explicitly on
    // death and unload (infinite self-buffs such as Aegis and Tempest Shield have no finite EndBuff).
    static readonly RuleTable<SpawnedMonster, Buffs> MonsterBuffs = new();
    static volatile bool AnyMonsterBuffs;
    internal static bool AnyBuffs => AnyMonsterBuffs;

    /// <summary>Clears a monster's self-buffs and their presentation rows (death or re-kit): a dead or reloaded
    /// monster keeps no stale BuffStats, active entry or client buff row.</summary>
    internal static void ClearMonsterBuffsLocked(GameArea area, uint id, SpawnedMonster monster)
    {
        ClearMonsterArcticArmourLocked(area, id, monster);
        LanternHeals.Remove(monster);
        if (!MonsterBuffs.TryGetValue(monster, out var buffs)) return;
        bool webbed = buffs.Active.Exists(b => b.Effect == AtlasSpiderWebEffect);
        foreach (var buff in buffs.Active)
            if (buff.Row > 0 && id != 0) area.Buffs.Clear(id, buff.Row, buff.Caster, tag: buff.Buff);
        buffs.Active.Clear();
        monster.BuffStats = null;
        MonsterBuffs.Remove(monster);
        if (webbed && id != 0)
            LivingCollision.PublishPhasing(area, id, monster);
    }

    /// <summary>Unload cleanup for self-buffs held in <see cref="MonsterBuffs"/>: removes the rows already sent to
    /// clients and clears BuffStats left on actors that outlive the module. RuleTables.Empty follows.</summary>
    internal static void RemoveMonsterSelfBuffsOnUnload()
    {
        List<(SpawnedMonster Monster, Buffs Buffs)> all = [];
        foreach (var (monster, buffs) in MonsterBuffs) all.Add((monster, buffs));
        foreach (var (monster, buffs) in all)
        {
            if (monster.ActiveArea is { } area && monster.ObjectId is var id && id != 0)
            {
                // Copy the rows before the list is cleared below, so the deferred clear still clears what the
                // monster had; the gateway method defers on a driven, not-owned area (no module delegate stored).
                var rows = buffs.Active.Where(b => b.Row > 0)
                    .Select(b => (b.Row, b.Caster, b.Buff)).ToArray();
                LivingCollision.ClearBuffRows(area, id, rows);
            }
            buffs.Active.Clear();
            monster.BuffStats = null;
            // A web buff can have expired with its phasing still published (the web's next check does that), so
            // every monster that held a buff publishes its own value again.
            if (monster.ActiveArea is { } webArea && monster.ObjectId != 0)
                LivingCollision.RetirePhasing(webArea, monster.ObjectId, monster);
        }
        MonsterBuffs.Clear();
        LanternHeals.Clear();
        AnyMonsterBuffs = false;
    }

    const double ArcticTrailRadius = 5;
    internal static readonly IReadOnlyDictionary<uint, int> MonsterChilledGroundStats = new Dictionary<uint, int>
    {
        [Stat.ActionSpeedMinusPctFromChill] = 10,
    };

    internal static double SampleArcticTrail(SpawnedMonster monster, (int X, int Y) at, double now)
    {
        if (monster.BuffStats is not { Count: > 0 } || !monster.Hostile || !monster.Walk.Moving(now)
            || !MonsterBuffs.TryGetValue(monster, out var buffs)
            || now >= buffs.TrailUntil || Dist(at, buffs.TrailAt) < ArcticTrailRadius)
            return 0;
        buffs.TrailAt = at;
        return buffs.TrailSeconds;
    }

    internal static Task PlaceArcticTrail(Player player, uint owner, (int X, int Y) at, double seconds) =>
        GroundKindOf("Ice", variation: 6) is { } ice
            ? PlaceHostileGround(player, owner, ice, MonsterChilledGroundStats, at, ArcticTrailRadius, seconds)
            : Task.CompletedTask;

    const uint PhaseRunMeleeStat = Stat.PhaseRunMeleePhysicalDamagePlusPctFinal;

    static int PhaseRunMeleeSource(SpawnedMonster monster, double now, out Buffs? buffs)
    {
        buffs = null;
        return monster.BuffStats?.GetValueOrDefault(PhaseRunMeleeStat) is > 0
            && MonsterBuffs.TryGetValue(monster, out buffs)
            ? buffs.Active.FindLastIndex(b => now < b.Until && b.Stats.GetValueOrDefault(PhaseRunMeleeStat) > 0)
            : -1;
    }

    internal static int PhaseRunMeleeBonus(SpawnedMonster monster, double now)
    {
        int source = PhaseRunMeleeSource(monster, now, out var buffs);
        return source < 0 ? 0 : buffs!.Active[source].Stats[PhaseRunMeleeStat];
    }

    internal static void ConsumePhaseRunMeleeLocked(Player player, uint id, SpawnedMonster monster, double now)
    {
        int source = PhaseRunMeleeSource(monster, now, out var buffs);
        if (source < 0 || buffs is null) return;
        var phase = buffs.Active[source];
        buffs.Active.RemoveAt(source);
        monster.BuffStats = ActiveBuffStats(buffs);
        if (BuffRows.GetValueOrDefault("phase_run") is > 0 and var row)
            player.Area.Buffs.Clear(id, row, id, tag: phase.Buff);
    }

    internal static IReadOnlyDictionary<uint, int>? ActiveSkillBuff(SpawnedMonster monster, int effect, double now)
    {
        if (!AnyMonsterBuffs || !MonsterBuffs.TryGetValue(monster, out var buffs)) return null;
        IReadOnlyDictionary<uint, int>? best = null;
        foreach (var buff in buffs.Active)
            if (buff.Effect == effect && now < buff.Until && (best is null || BuffStrength(buff.Stats) >= BuffStrength(best)))
                best = buff.Stats;
        return best;
    }

    static void ApplyMercenaryBattlemagesCry(Player player, uint id, SpawnedMonster source, MonsterSkillUse use)
    {
        double now = AreaTime(player);
        if (MonsterDamageSuppressed(source, now)) return;
        var own = GolemData.Skill(SkillsFor(player), MercenaryBattlemagesCry, source.Level).Stats;
        int Get(uint stat) => own.GetValueOrDefault(stat);
        int radius = MercenaryWarcryRadius(source, Get);
        int power = MercenaryEnemyWarcryPower(player, source, now, source.Walk.Position(now), radius);
        double seconds = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), key => source.Effects[key], Get);
        double buffEffect = Math.Max(0, 1 + (source.Effects[Stat.WarcryBuffEffectPlusPct]
            + source.Effects[Stat.BattlemagesCryBuffEffectPlusPct] + Get(Stat.SkillBuffEffectPlusPct)) / 100d);
        if (seconds <= 0 || WarcryBuffStats("BattlemagesCry", power, buffEffect, Get) is not { } stats) return;
        var cryUse = use with
        {
            BuffRow = BattlemagesCryBuffRow, Seconds = seconds, Stats = stats.ToDictionary(stat => stat.Key, stat => stat.Value),
        };
        ApplyBuff(player, id, source, id, cryUse, MercenaryBattlemagesCry);
        // The cry also empowers the caster's hostile allies within its warcry radius (the wiki: grants the user and
        // allies a critical strike chance buff), through the same BuffNearbyAllies the Empowering Howl uses.
        BuffNearbyAllies(player, id, source, cryUse, MercenaryBattlemagesCry, radius);
    }

    static ushort ApplyBuff(Player player, uint id, SpawnedMonster m, uint caster, MonsterSkillUse use, int? effect)
    {
        AnyMonsterBuffs = true;
        var buffs = MonsterBuffs.GetValue(m, _ => new());
        ushort buff;
        double until;
        buff = player.NextBuff++;
        until = AreaTime(player) + use.Seconds;
        var held = effect == MinerLanternHeal ? StartLanternHeal(m, use.Stats, AreaTime(player),
            use.Seconds) : use.Stats;
        buffs.Active.Add((buff, use.BuffRow, caster, held, until, effect));
        if (LeavesArcticTrail(effect))
        {
            buffs.TrailAt = m.Walk.Position(AreaTime(player));
            buffs.TrailUntil = until;
            buffs.TrailSeconds = use.Seconds;
        }
        m.BuffStats = ActiveBuffStats(buffs);
        // Each use is a buff of its own (its tag), with its countdown and any definition-required tail/behaviour data.
        if (use.BuffRow > 0)
            player.Area.Buffs.Set(id, global::BuffRows.Spec(use.BuffRow, caster, use.Stats, use.Seconds, tag: buff));
        if (double.IsFinite(use.Seconds))
            _ = EndBuff(player, id, m, caster, use, buffs, buff, player.Layout);
        return buff;
    }

    static void BuffNearbyAllies(Player player, uint casterId, SpawnedMonster caster, MonsterSkillUse use, int? effect, double radius)
    {
        if (player.Closed || player.LeavingArea || caster.Dead || caster.Life == 0 || !caster.Hostile) return;
        double now = AreaTime(player);
        var origin = caster.Walk.Position(now);
        double r2 = radius * radius;
        foreach (var (allyId, ally) in player.Area.MonstersNear(origin, (int)Math.Ceiling(radius) + 4))
        {
            if (allyId == casterId || !ally.Hostile || ally.Dead || ally.Life == 0 || ally.EntranceGrace) continue;
            var at = ally.Walk.Position(now);
            double dx = at.X - origin.X, dy = at.Y - origin.Y;
            if (dx * dx + dy * dy <= r2)
                ApplyBuff(player, allyId, ally, casterId, use, effect);
        }
    }

    static async Task EndBuff(Player player, uint id, SpawnedMonster m, uint caster, MonsterSkillUse use, Buffs buffs, ushort buff, object area)
    {
        await AreaDelay(player, use.Seconds);
        var entry = buffs.Active.Find(b => b.Buff == buff);
        buffs.Active.RemoveAll(b => b.Buff == buff);
        m.BuffStats = buffs.Active.Count == 0 ? null : ActiveBuffStats(buffs);
        ushort row = entry.Row != 0 ? entry.Row : use.BuffRow;
        if (row > 0 && !player.Closed && !m.Dead && ReferenceEquals(area, player.Layout))
            player.Area.Buffs.Clear(id, row, entry.Caster != 0 ? entry.Caster : caster, tag: buff);
    }

    // Compare the whole buff, including reductions, without letting the caster's animation timing decide.
    static long BuffStrength(IReadOnlyDictionary<uint, int> stats)
    {
        long strength = 0;
        foreach (var (key, value) in stats)
            if (key is not (Stat.BaseSpellCastTimeMs or Stat.VirtualBaseSpellCastTimeMs or Stat.HundredTimesCastsPerSecond))
                strength += Math.Abs((long)value);
        return strength;
    }

    static Dictionary<uint, int> ActiveBuffStats(Buffs buffs)
    {
        if (buffs.Active.Count == 1) return new(buffs.Active[0].Stats);
        Dictionary<uint, int> sum = [];
        Dictionary<long, IReadOnlyDictionary<uint, int>> strongest = [];
        foreach (var buff in buffs.Active)
        {
            // A definition is shared by its variants. Without one, group only copies of the same skill.
            long? key = buff.Row != 0 ? buff.Row : buff.Effect is int effect ? (1L << 32) + effect : null;
            if (key is not long k) { Add(buff.Stats); continue; }
            if (!strongest.TryGetValue(k, out var best) || BuffStrength(buff.Stats) >= BuffStrength(best))
                strongest[k] = buff.Stats;
        }
        foreach (var stats in strongest.Values) Add(stats);
        return sum;

        void Add(IReadOnlyDictionary<uint, int> stats)
        {
            foreach (var (key, value) in stats) sum[key] = sum.GetValueOrDefault(key) + value;
        }
    }

    // ---- Curses on the player -------------------------------------------------------------------------------------------

    /// <summary>A curse on the player for its time: its look, and its stats on the player's sheet (Game.PlayerDebuffs). A
    /// curse of the same look replaces the one there.</summary>
    static Task Curse(Player player, uint caster, MonsterSkillUse use)
    {
        var stats = CursePlayerStats(use.Stats);
        if (use.BuffRow == AlchemistsMarkPlayerRow)
            stats.Remove(Stat.BaseDealNoDamage);
        return AddPlayerDebuff(player, use.BuffRow, caster, stats, use.Seconds);
    }

    /// <summary>A curse's stats as the player's: the reductions a curse names for its target are the player's own
    /// (physical_damage_taken_+%, the resistances); the curse's own mechanics without a player stat are left out.</summary>
    public static Dictionary<uint, int> CursePlayerStats(IReadOnlyDictionary<uint, int> stats)
    {
        Dictionary<uint, int> player = [];
        foreach (var (name, value) in stats)
            if (!Stats.Name(name).StartsWith("curse_", StringComparison.Ordinal)) player[name] = value;
        return player;
    }
}
