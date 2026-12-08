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
    const int HailrakeArcticArmour = 2337;
    internal const int PredatoryScorpionBurrow = 6097;
    internal const int GraviciusFireTrigger = 2175, GraviciusFirePayload = 5702;
    internal const int BroodLarvaTrigger = 10711, BroodLarvaPayload = 10710;
    const int FleshrendRaiseZombie = 679, CierganRaiseZombie = 681, FleshrendMassRaiseWindup = 8067;
    internal const int FleshrendRaisePayload = 9668;
    const double FleshrendMassRaiseRadius = 22;
    static readonly SkillCatalog.MonsterSummonInfo ThaumaturgyZombie = new(2246, 1, 0, true, 0, 0);

    // 8067 is the cast. Its ExecuteGEAL child (9668) triggers the same RaiseZombie on selected corpses.
    internal static bool IsHostileRaiseZombie(int effect) => effect is FleshrendRaiseZombie or CierganRaiseZombie or FleshrendMassRaiseWindup;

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

    /// <summary>How far a travel skill reaches and the nearest the player must be for it (cells, ours): within the
    /// nearer, the monster walks or swings.</summary>
    internal const int HydraTeleportShot = 6052;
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

    /// <summary>The skill's own skill_travel_distance_+% at the monster's level (ExileQuickDodge's 20: its Dash goes 36
    /// cells, where the player's base Dash goes 30). StatsOf leaves skill_ stats out of a use's stats.</summary>
    static int TravelPct(Player player, int effect, byte level) =>
        Stat.SkillTravelDistancePlusPct is var key
            ? GolemData.Skill(SkillsFor(player), effect, level).Stats.GetValueOrDefault(key) : 0;

    /// <summary>Whether an effect is a charge-rally warcry/roar (MassFrenzy, GrapplerMassFrenzy, MassPower).</summary>
    public static ChargeType? RallyChargeOf(SkillCatalog skills, int effect) =>
        SkillCatalog.ActionTypeId(effect) switch
        {
            "MassFrenzy" => ChargeType.Frenzy,
            "MassPower" => ChargeType.Power,
            _ => null,
        };

    internal static bool TemporaryExileAura(int effect) => effect is 1964 or 1965 or 1966 or 1995 or 1996;
    internal const int ProximityShieldEffect = 2830;

    /// <summary>What the skill does beyond a hit; null for a plain hit or a permanent spawn aura.</summary>
    public static MonsterSkillShape? ShapeOf(SkillCatalog skills, int effect)
    {
        if (TemporaryExileAura(effect) || effect is ProximityShieldEffect or PoporoLightningPulse or HybridWidowWeb or LyciusWolfCast)
            return MonsterSkillShape.Self;
        if (effect == PredatoryScorpionBurrow) return MonsterSkillShape.Travel;
        if (IsHostileRaiseZombie(effect)) return MonsterSkillShape.Corpse;
        if (AllyThornsRow(effect) != 0 || effect is IceElementalColdThorns or GrennTempestShield)
            return MonsterSkillShape.Self;
        if (effect == HailrakeArcticArmour || skills.EffectId(effect) == "MonsterPhaseRun") return MonsterSkillShape.Self;
        if (skills.IsAura(effect)) return null;
        if (skills.EffectId(effect) == "RestoreEnergyShield") return MonsterSkillShape.Self;
        if (effect is 6193 or 6824) return MonsterSkillShape.Self;
        if (SkillCatalog.ActionTypeId(effect) == "CastGroundEffect") return null;
        if (RallyChargeOf(skills, effect) is not null) return MonsterSkillShape.Self;
        if (ActionClasses.OfEffect(effect)?.SelfBuff is not null) return MonsterSkillShape.Self;
        // A skill on a corpse: Bodyswap travels to one, Volatile Dead, Cremation and Detonate Dead hit from them. One that
        // raises a minion from it is no hit (the server raises none).
        if (IsCorpseSkill(effect))
            return skills.HasType(effect, "Minion") ? null : skills.IsTravel(effect) ? MonsterSkillShape.Travel : MonsterSkillShape.Corpse;
        if (skills.HasType(effect, "Hex") || MonsterMark(effect) != 0) return MonsterSkillShape.Curse;
        // Classic non-channelled monster Cyclone (ActionType Cyclone, 0x00c8) spins along a walk to the target.
        if (SkillCatalog.ActionTypeId(effect) == "Cyclone" && !skills.IsChannelled(effect)) return MonsterSkillShape.Travel;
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

    /// <summary>Its use, with its stats at the monster's level and its look; null when the skill is a plain hit.</summary>
    public static MonsterSkillUse? UseOf(SkillCatalog skills, int effect, byte level)
    {
        if (TargetDebuffOf(skills.EffectId(effect)) is { } targetDebuff) return targetDebuff;
        if (ShapeOf(skills, effect) is not { } shape) return null;
        if (IsHostileRaiseZombie(effect))
        {
            int payload = effect == FleshrendMassRaiseWindup ? FleshrendRaiseZombie : effect;
            var raise = GolemData.Skill(skills, payload, level).Stats;
            int cap = raise.GetValueOrDefault(Stat.BaseNumberOfZombiesAllowed);
            return new(shape, 0, 0, raise, OnCorpse: true, Radius: effect == FleshrendMassRaiseWindup ? FleshrendMassRaiseRadius : 0,
                Corpses: effect == FleshrendMassRaiseWindup ? cap : 1);
        }
        var (stats, seconds) = StatsOf(skills, effect, level);
        if (effect == 6193 && stats.Remove(Stat.RestoreSkillLifeRegenerationRatePerMinutePct, out int regen))
            stats[Stat.LifeRegenerationRatePerMinutePct] = regen;
        if (RallyChargeOf(skills, effect) is ChargeType rally)
        {
            var raw = GolemData.Skill(skills, effect, level).Stats;
            int count = rally == ChargeType.Frenzy
                ? Math.Max(1, raw.GetValueOrDefault(Stat.NumberOfFrenzyChargesToGain))
                : rally == ChargeType.Power
                    ? Math.Max(1, raw.GetValueOrDefault(Stat.NumberOfPowerChargesToGain))
                    : 1;
            return new(MonsterSkillShape.Self, 0, Math.Max(seconds ?? 8.0, 4.0), stats, Radius: 45,
                RallyCharge: rally, RallyCount: count);
        }
        if (IsCorpseSkill(effect)) return CorpseUseOf(skills, effect, level, shape, stats, seconds);
        ushort row = shape == MonsterSkillShape.Curse && stats.ContainsKey(Stat.TemporalChainsActionSpeedPlusPctFinal)
            ? AuraCatalog.BuffRow("TemporalChains")
            : ActionClasses.OfEffect(effect)?.SelfBuff is { } buff && BuffRows.TryGetValue(buff(skills, effect), out ushort own)
                ? own : BuffRowOf(skills.EffectId(effect) ?? "", shape);
        if (TemporaryExileAura(effect))
        {
            row = BuffRows.GetValueOrDefault(effect is 1995 or 1996 ? "vaal_aura_dodge" : "vaal_aura_speed");
            stats.Remove(Stat.BaseDealNoDamage);
            if (stats.Remove(Stat.CastSpeedPlusPct, out int cast))
                stats[Stat.BaseCastSpeedPlusPct] = cast;
        }
        if (effect == ProximityShieldEffect)
            row = BuffRows.GetValueOrDefault("proximity_shield_aura");
        if (effect == 6824) row = BuffRows.GetValueOrDefault("abberath_minion_buff");
        if (shape == MonsterSkillShape.Self && row != 0 && BuffRows.GetValueOrDefault("immortal_call") == row)
        {
            stats[Stat.PhysicalImmunity] = 1;
            return new(shape, row, seconds is > 0 ? seconds.Value : SelfSeconds, stats);
        }
        if (MonsterMark(effect) is > 0 and var markRow) row = markRow;
        if (AllyThornsRow(effect) is > 0 and var thornsRow) row = thornsRow;
        if (effect == IceElementalColdThorns) row = ColdThornsBuffRow;
        if (effect == HailrakeArcticArmour) row = BuffRows.GetValueOrDefault("new_arctic_armour");
        return shape switch
        {
            MonsterSkillShape.Travel => new(shape, 0, seconds ?? 0, stats,
                SkillCatalog.ActionTypeId(effect) == "Cyclone" ? 0 : TravelMinRange),
            MonsterSkillShape.Curse => new(shape, row, seconds ?? CurseSeconds, stats),
            _ => new(shape, row, Math.Max(seconds ?? SelfSeconds, 1), stats)
            {
                SelfEnduranceCharges = skills.EffectId(effect) == "MonsterEnduringCry"
                    ? GolemData.Skill(skills, effect, level).Stats.GetValueOrDefault(Stat.EnduringCryGrantsXAdditionalEnduranceCharges) : 0,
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
    internal static ushort MonsterMark(int effect) => effect switch { 1181 => 74, 1216 => 78, _ => 0 };
    internal static ushort AllyThornsRow(int effect) => effect switch { 2442 => 192, 2443 => 898, _ => 0 };

    // ---- Corpses --------------------------------------------------------------------------------------------------------

    /// <summary>How far a corpse's orbs and projectiles reach the player from it (cells, ours), and how fast they fly.</summary>
    const double CorpseShotReach = 40, CorpseShotSpeed = 30;

    /// <summary>A skill that targets a corpse (ActiveSkills ActiveSkillTargetTypes 6: Detonate Dead, Raise Zombie,
    /// Volatile Dead, Cremation, Bodyswap). Without one it does nothing in the client.</summary>
    public static bool IsCorpseSkill(int effect) => CorpseSkills.Contains(effect);

    // ExileCorpseWarp has both corpse and living-enemy target types.
    const int ExileCorpseWarp = 8874;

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

    const string ActonsNightmare = "MapWorldsOvergrownShrineUnique";
    const string ActonTwinOne = "Metadata/Monsters/Necromancer/NecromancerTwinUniqueMapBoss1";
    const string ActonTwinTwo = "Metadata/Monsters/Necromancer/NecromancerTwinUniqueMapBoss2";

    internal static bool IsActonTwinRevive(MonsterCatalog.Variety? caster, int effect) =>
        effect == 2189 && caster?.Id is ActonTwinOne or ActonTwinTwo;

    internal static bool IsActonPartner(string area, string? caster, string? corpse) =>
        area == ActonsNightmare && (caster, corpse) is (ActonTwinOne, ActonTwinTwo) or (ActonTwinTwo, ActonTwinOne);

    static bool CanReviveActonPartner(Player player, SpawnedMonster caster, SpawnedMonster corpse) =>
        corpse.Dead && corpse.Life == 0 && corpse.Hostile && corpse.OwnerId is null
        && !corpse.CorpseConsumed && !corpse.Ailments.Shattered
        && IsActonPartner(player.Layout.Id, caster.Variety?.Id, corpse.Variety?.Id);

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
        if (!cachedAreaLists) player.Area.SyncLivingMonsters();
        if (!player.Area.HasDeadMonsters) return null;
        var dead = player.Area.SyncDeadMonsters(livingAlreadySynced: true);
        if (dead.Count == 0) return null;
        var here = m.Walk.Position(now);
        var playerAt = player.Walk.Position(now);
        double near = Dist(here, playerAt);
        bool raises = a.Effect is int effect && IsHostileRaiseZombie(effect);
        bool revivesTwin = a.Effect is int reviveEffect && IsActonTwinRevive(m.Variety, reviveEffect);
        (uint, SpawnedMonster, (int, int))? best = null;
        double bestDistance = double.MaxValue;
        for (int i = 0; i < dead.Count; i++)
        {
            var (id, corpse) = dead[i];
            if (revivesTwin)
            {
                if (!CanReviveActonPartner(player, m, corpse)) continue;
            }
            else if (raises ? !CanRaiseCorpse(corpse) : !IsCorpse(corpse)) continue;
            var at = corpse.Walk.Position(now);
            double fromMonster = Dist(here, at), fromPlayer = Dist(at, playerAt);
            bool fits = use.Shape == MonsterSkillShape.Travel
                ? fromMonster <= a.Range && fromPlayer < near - use.MinRange / 2
                : fromMonster <= a.Range && (raises || revivesTwin || fromPlayer <= use.Reach);
            if (!fits || fromPlayer >= bestDistance) continue;
            (best, bestDistance) = ((id, corpse, at), fromPlayer);
        }
        return best;
    }

    /// <summary>Whether the kit may choose this attack now (BossKits.Choose): a corpse skill only with a corpse for it, a
    /// summon only while its summoner has fewer of its monsters than the skill's limit (a totem is placed when there is
    /// none, not again over the one that stands). In the area's frame.</summary>
    public static bool Usable(Player player, uint id, SpawnedMonster m, MonsterAttack a, double now) =>
        Usable(player, id, m, a, now, cachedAreaLists: false);

    internal static bool Usable(Player player, uint id, SpawnedMonster m, MonsterAttack a, double now, bool cachedAreaLists) =>
        TowerPair.Allows(player, m, a.Effect, now)
        && !ChimeraSmokeOwnsSkill(player, m, a.Effect)
        && SiloStanceAllows(player, id, m, a.Effect)
        && (!ExperimenterEnrage.Handles(m.Variety, a.Effect) || ExperimenterEnrage.CanUse(player, m, now))
        && (!BloodChieftainThrow.Handles(m.Variety, a.Effect) || BloodChieftainThrow.CanUse(player, m, now))
        && (!a.IsDischarge || HasAnyMonsterCharge(m))
        && (a.Effect is not int volatileEffect || !SyntheteVolatiles.Handles(m.Variety, volatileEffect)
            || SyntheteVolatiles.CanUse(player, m, volatileEffect, now))
        && (KosisSwords.For(m.Variety, a.Effect) is not { } sword || KosisSwords.CanThrow(player, m, sword))
        && (a.Effect is not int deathZone || !KosisDeathZones.Handles(m.Variety, deathZone)
            || KosisDeathZones.CanUse(player, m, deathZone, now))
        && (a.Effect is not (6193 or 6824) || BuffRecipient(player, m, a.Effect.Value, now) is not null)
        && (!(a.Use?.Stats.GetValueOrDefault(Stat.RestoreSkillEsPct) > 0)
            || MonsterEnergyShieldOf(m) is var shield && shield.Current < shield.Max)
        && (a.Use is not { OnCorpse: true } || a.Effect == ExileCorpseWarp || CorpseFor(player, m, a, now, cachedAreaLists) is not null)
        && (a.Effect is not int effect || AllyThornsRow(effect) == 0 || ThornsAlly(player, id, m.Walk.Position(now), now) != 0)
        && (a.Effect is not int raise || !IsHostileRaiseZombie(raise)
            || a.Use is { } corpseUse && CanRaiseHostileZombie(player, id, corpseUse, cachedAreaLists))
        && (a.Summon is not { Limit: > 0 } summon
            || Game.ResolveMonsterSummon(player, m, summon) is var resolved
                && Game.LivingSummonsLocked(player, id, resolved, cachedAreaLists) < resolved.Limit)
        // A summon on its cooldown or at the cap of living summons waits too: chosen, the boss stood until it could.
        && Game.SummonReadyLocked(player, id, m, a, now, cachedAreaLists);

    static (uint Id, SpawnedMonster Monster)? BuffRecipient(Player player, SpawnedMonster caster, int effect, double now)
    {
        const int radius = 45;
        var from = caster.Walk.Position(now);
        (uint Id, SpawnedMonster Monster)? best = null;
        double bestDistance = radius;
        foreach (var (id, ally) in player.Area.MonstersNear(from, radius + 4))
        {
            if (ReferenceEquals(ally, caster) || !ally.Hostile || ally.Dead || ally.Life == 0 || ally.EntranceGrace) continue;
            if (effect == 6193 && (ally.Life >= ally.MaxLife
                || ally.Variety?.Id.StartsWith("Metadata/Monsters/Skeletons/", StringComparison.Ordinal) != true)) continue;
            double distance = Dist(from, ally.Walk.Position(now));
            if (distance > bestDistance || distance == bestDistance && best is { } previous && id >= previous.Id) continue;
            best = (id, ally);
            bestDistance = distance;
        }
        return best;
    }

    static bool CanRaiseCorpse(SpawnedMonster corpse) =>
        IsCorpse(corpse) && corpse.Hostile && corpse.OwnerId is null && !corpse.Ailments.Shattered;

    static bool CanRaiseHostileZombie(Player player, uint id, MonsterSkillUse use, bool cachedAreaLists = false) =>
        use.Stats.GetValueOrDefault(Stat.BaseNumberOfZombiesAllowed) > 0
        && LivingSummonsLocked(player, id, ThaumaturgyZombie, cachedAreaLists) < use.Stats.GetValueOrDefault(Stat.BaseNumberOfZombiesAllowed);

    static async Task RaiseHostileZombies(Player player, uint id, SpawnedMonster caster, int action, uint corpseId,
        MonsterSkillUse use, double range)
    {
        if (Monsters.Find(ThaumaturgyZombie.Variety.ToString()) is not { Supported: true } zombie
            || !player.Area.Monsters.TryGetValue(corpseId, out var first) || !CanRaiseCorpse(first)) return;

        double now = AreaTime(player);
        var centre = first.Walk.Position(now);
        if (Dist(caster.Walk.Position(now), centre) > range) return;
        var bodies = player.Area.Monsters.Where(entry => CanRaiseCorpse(entry.Value))
            .Select(entry => (entry.Key, Corpse: entry.Value, At: entry.Value.Walk.Position(now)))
            .Where(body => body.Key == corpseId || use.Radius > 0 && Dist(body.At, centre) <= use.Radius)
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
            if (!Current() || !CanRaiseHostileZombie(player, id, use)) break;
            uint spawned = await SpawnMonster(player, zombie, caster.Level, MonsterRarity.Normal, at.X, at.Y,
                unrisen: false, extraStats: size, extraMods: modifiers, ownedCurrent: Current,
                extraKit: BossKits.SummonKit(player, zombie, caster.Level),
                ownedAdmission: () => Current() && CanRaiseHostileZombie(player, id, use)
                    && player.Area.Monsters.TryGetValue(bodyId, out var held) && ReferenceEquals(held, corpse) && CanRaiseCorpse(corpse),
                owned: (_, raised) =>
                {
                    RegisterMonsterSummonLocked(raised, id, caster, ThaumaturgyZombie);
                    corpse.CorpseConsumed = true;
                    player.Area.Monsters.Remove(bodyId);
                });
            if (spawned != 0)
                await SendWorldRemoval(player, bodyId, $"0x02bd corpse 0x{bodyId:x} raised by 0x{id:x}");
        }
    }

    static async Task ReviveActonPartner(Player player, uint id, SpawnedMonster caster, int action, uint corpseId)
    {
        var area = player.Area;
        if (!area.Monsters.TryGetValue(corpseId, out var corpse) || corpse.Variety is not { Supported: true } variety
            || !CanReviveActonPartner(player, caster, corpse)) return;

        bool Current() => ReferenceEquals(player.Area, area) && MonsterActionCurrent(player, id, caster, action);
        uint revived = await ReviveMonster(player, variety, corpse.Level, corpse.Rarity,
            corpse.Walk.Position(AreaTime(player)), corpse.Mods, extraMods: null, current: Current,
            admission: () => area.Monsters.TryGetValue(corpseId, out var held) && ReferenceEquals(held, corpse)
                && CanReviveActonPartner(player, caster, corpse),
            onRevived: monster =>
            {
                monster.NoRewards = true;
                corpse.CorpseConsumed = true;
                area.Monsters.Remove(corpseId);
            });
        if (revived != 0)
            await SendWorldRemoval(player, corpseId, $"0x02bd corpse 0x{corpseId:x} revived by 0x{id:x}");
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
    internal static DamagePacket CorpseExplosionDamage(SkillCatalog skills, int effect, byte level,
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
    static async Task<List<((int X, int Y) At, uint MaxLife)>> Consume(Player player, uint corpseId, MonsterSkillUse use)
    {
        List<(uint Id, string Label, (int X, int Y) At, uint MaxLife)> taken = [];
        double now = AreaTime(player);
        if (!player.Area.Monsters.TryGetValue(corpseId, out var first) || !IsCorpse(first)) return [];
        var centre = first.Walk.Position(now);
        foreach (var (id, corpse) in player.Area.Monsters.ToArray()
            .Where(p => IsCorpse(p.Value) && (p.Key == corpseId || Dist(p.Value.Walk.Position(now), centre) <= use.Radius))
            .OrderBy(p => p.Key == corpseId ? 0 : 1).Take(use.Corpses))
        {
            corpse.CorpseConsumed = true;
            player.Area.Monsters.Remove(id);
            taken.Add((id, corpse.Label, corpse.Walk.Position(now), corpse.MaxLife));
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
            outcome = CommitMonsterHitLocked(player, id, m, hit, now, player.Walk.Position(now), from, checkRange: true, sequence: seq);
            return outcome?.HitPacket;
        }, $"0x01af monster 0x{id:x} hit on the player from ({from.X}, {from.Y})")) return;
        if (outcome is not null) await PresentMonsterHit(player, id, outcome);
    }

    /// <summary>The auras a monster's skills keep up: their stats together and the BuffDefinitions rows that draw them.</summary>
    public static (Dictionary<uint, int> Stats, List<ushort> Rows) Auras(SkillCatalog skills, MonsterCatalog.Variety variety, byte level)
    {
        Dictionary<uint, int> stats = [];
        List<ushort> rows = [];
        foreach (int effect in variety.GrantedEffects ?? [])
        {
            if (effect < 0 || !skills.IsAura(effect) || TemporaryExileAura(effect)) continue;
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

    internal static bool IsDaressoDodge(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 4334 && effect is >= 4396 and <= 4398;

    static async Task PlayDaressoDodge(Player player, uint id, SpawnedMonster monster, int action, MonsterAttack attack)
    {
        if (attack.Effect is not int effect) return;
        var stats = GolemData.Skill(SkillsFor(player), effect, monster.Level).Stats;
        int direction = stats.GetValueOrDefault(Stat.MonsterDodgeDirection);
        int distance = stats.GetValueOrDefault(Stat.MonsterDodgeDistance);
        await SendMonsterAction(player, id, monster, action, () =>
        {
            double now = AreaTime(player);
            if (MonsterSwingOrderLocked(player, monster, attack, action, false, attack.Seconds, now) is not { } order)
                return null;
            var from = order.From;
            var facing = monster.Walk.Facing(order.StartedAt);
            if (facing == default) facing = (0, -1);
            var destination = from;
            for (int step = 1; step <= distance; step++)
            {
                var cell = NeglectFight.DodgeCell(from, facing, direction, step);
                if (!player.Layout.WalkableFor(cell.X, cell.Y, 0) || player.Barrier.Contains(cell)) break;
                destination = cell;
            }
            if (destination == from) return null;
            monster.ClientActionWalkStop = null;
            monster.Walk.Slide(destination.X, destination.Y, order.Seconds, order.StartedAt);
            return [.. InstanceProtocol.Orientation(id, MathF.Atan2(facing.X, -facing.Y), locked: false),
                .. InstanceProtocol.ActionStarted(id, from.X, from.Y, destination.X, destination.Y,
                    attack.SkillId, order.Sequence, player.MonsterOrderFlags)];
        }, "Daresso dodges");
    }

    // ---- Playing a kit skill ------------------------------------------------------------------------------------------

    /// <summary>Plays a kit skill that is no plain hit: the action, then at its contact what it does.</summary>
    public static async Task Play(Player player, uint id,
        SpawnedMonster m, int action, MonsterAttack a, MonsterSkillUse use)
    {
        // The skill goes on its cooldown here too: its order may come from a walk-up the kit's choice did not consume.
        BossKits.Consume(m, a, AreaTime(player));
        if (m.Variety?.Row == TituciusCharge.MapVariety && TituciusCharge.IsCharge(a.Effect))
        {
            await PlayTituciusCharge(player, id, m, action, a, use);
            return;
        }
        if (IsCarnagePillarBlight(m.Variety, a.Effect))
        {
            await PlayCarnagePillarBlight(player, id, m, action, a, use.Stats);
            return;
        }
        if (ExperimenterEnrage.Handles(m.Variety, a.Effect))
        {
            await ExperimenterEnrage.Play(player, id, m, action, a);
            return;
        }
        if (IsIncineratorExplosion(m.Variety, a.Effect))
        {
            await PlayIncineratorExplosion(player, id, m, action, a);
            return;
        }
        if (BloodChieftainThrow.Handles(m.Variety, a.Effect))
        {
            await BloodChieftainThrow.Play(player, id, m, action, a);
            return;
        }
        if (SentinelCascade.Handles(m.Variety, a.Effect))
        {
            await SentinelCascade.Play(player, id, m, action, a, use.Stats);
            return;
        }
        if (GorulisSlide(m.Variety, a.Effect))
        {
            await PlayGorulisSlide(player, id, m, action, a, use.Seconds);
            return;
        }
        if (TowerProjectiles(m.Variety, a.Effect))
        {
            await PlayTowerProjectiles(player, id, m, action, a, use.Seconds);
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
        if (IsDaressoDodge(m.Variety, a.Effect))
        {
            await PlayDaressoDodge(player, id, m, action, a);
            return;
        }
        if (ClayborneCyclone.IsIceSpin(m.Variety, a.Effect))
        {
            await ClayborneCyclone.PlaySpin(player, id, m, action, a, Math.Clamp(a.Seconds, .55, 2), channelled: false);
            return;
        }
        if (a.Effect == ClayborneCyclone.Begin && ClayborneCyclone.Handles(m.Variety, a.Effect))
        {
            await ClayborneCyclone.Play(player, id, m, action, a);
            return;
        }
        if (a.Effect == KosisDeathZones.Detonate && KosisDeathZones.Handles(m.Variety, a.Effect.Value))
        {
            await KosisDeathZones.Explode(player, id, m, action, a);
            return;
        }
        bool trialmasterTether = TrialmasterTether.Handles(m.Variety, a.Effect);
        if (trialmasterTether)
        {
            await SetMonsterStateAsync(player, id, m, "npctransform", 1);
            await SetMonsterStateAsync(player, id, m, "castermode", 1);
        }
        bool corpseWarp = a.Effect == ExileCorpseWarp;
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
            && a.Effect is int cycEffect && SkillCatalog.ActionTypeId(cycEffect) == "Cyclone";
        if (isCyclone)
        {
            await MonsterCyclone(player, id, m, action, a);
            return;
        }
        string? effectId = a.Effect is int effectRow && use.Shape == MonsterSkillShape.Travel
            ? SkillsFor(player).EffectId(effectRow) : null;
        bool delayedWarp = use.Shape == MonsterSkillShape.Travel && a.Effect is int warpEffect
            && SkillCatalog.ActionTypeId(warpEffect) == "LightningWarp";
        bool oshabiSlam = use.Shape == MonsterSkillShape.Travel && m.Variety?.Row == 8658
            && a.Effect == BossMoves.OshabiTeleportSlam;
        bool kosisTeleport = m.Variety?.Row == 8446 && a.Effect == KosisTeleport.Cast;
        bool beidatLeap = use.Shape == MonsterSkillShape.Travel && BeidatLeap.Handles(m.Variety, a.Effect);
        bool eshSpiderDash = use.Shape == MonsterSkillShape.Travel && m.Variety?.Row == 10482
            && a.Effect == EshSpiderMines.Dash;
        bool scorpionBurrow = m.Variety?.Row == 6146 && a.Effect == PredatoryScorpionBurrow;
        double startedAt = 0, seconds = a.Seconds, warpDelay = 0, burrowSeconds = 0;
        ushort seq = player.NextActionSequence();
        (int X, int Y) from = default, target = default, teleportAim = default;
        (uint Id, SpawnedMonster Monster)? recipient = null;
        bool allyThorns = a.Effect is int thornsEffect && AllyThornsRow(thornsEffect) != 0;
        if (!await SendMonsterAction(player, id, m, action, () =>
        {
            double now = AreaTime(player);
            if (a.Effect is (6193 or 6824) && (recipient = BuffRecipient(player, m, a.Effect.Value, now)) is null)
                return null;
            bool isDash = use.Shape == MonsterSkillShape.Travel && a.Effect is int dashEffect && IsDash(dashEffect);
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
                    double back = kosisTeleport ? use.Stats.GetValueOrDefault(Stat.TeleportAdditionalDistanceBetweenSelfAndTarget) : LandShort;
                    if (Landing(player, m, preFrom, prePlayer, back) is not { } land) return null;
                    preTarget = land;
                }
                // Refuse travels whose straight line crosses a solid wall, closed door, or (for ground-sliding
                // movement attacks like Whirling Blades) unwalkable floor before locking BusyUntil.
                if (player.Layout.Sight is { } sight
                    && GameServer.Core.World.ClientPathfinder.LineBelow(preFrom, preTarget, sight, 1))
                    return null;
                bool groundSlide = scorpionBurrow || a.Effect is int slideEffect
                    && SkillCatalog.ActionTypeId(slideEffect) is "BladeFlurry" or "WhirlingBlades"
                        or "ShieldCharge" or "NewShieldCharge" or "NewNewShieldCharge";
                var travelBarrier = isDash ? player.SightBarrier : player.Barrier;
                foreach (var cell in GameServer.Core.World.ClientPathfinder.Line(preFrom, preTarget))
                {
                    if (travelBarrier.Contains(cell)) return null;
                    if (groundSlide && cell != preFrom && !m.Walk.Floor(cell.X, cell.Y)) return null;
                }
                if ((delayedWarp || scorpionBurrow) && (m.Walk.Speed <= 0 || preFrom == preTarget)) return null;
            }
            if (MonsterSwingOrderLocked(player, m, a, action, false, seconds, now, seq) is not { } order) return null;
            (startedAt, seconds, seq) = (order.StartedAt, order.Seconds, order.Sequence);
            from = order.From;
            if (kosisTeleport) teleportAim = order.Player;
            target = use.Shape == MonsterSkillShape.Travel ? preTarget
                : recipient is { } selected ? selected.Monster.Walk.Position(startedAt)
                : use.Shape == MonsterSkillShape.Self ? from : order.Player;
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
            else if (isDash) m.Walk.Slide(target.X, target.Y, seconds, startedAt);
            else if (eshSpiderDash) m.Walk.Slide(target.X, target.Y, seconds * EshSpiderMines.DashFraction, startedAt);
            else if (scorpionBurrow)
            {
                var stats = GolemData.Skill(SkillsFor(player), PredatoryScorpionBurrow, m.Level).Stats;
                double emergeSpeed = Math.Max(.01, 1 + stats.GetValueOrDefault(Stat.EmergeSpeedPlusPct) / 100d);
                burrowSeconds = Dist(from, target) / Math.Max(.1, m.Walk.Speed * emergeSpeed);
                m.Walk.Slide(target.X, target.Y, burrowSeconds, startedAt);
                m.BusyUntil = Math.Max(m.BusyUntil, startedAt + burrowSeconds + seconds / emergeSpeed);
            }
            else if (use.Shape == MonsterSkillShape.Travel && !oshabiSlam && !kosisTeleport && !beidatLeap) m.Walk.Teleport(target.X, target.Y, startedAt);
            uint? targetObject = recipient?.Id
                ?? (use.Shape is MonsterSkillShape.Curse or MonsterSkillShape.TargetDebuff || corpseWarp ? player.Id : (uint?)null);
            if (a.Effect is int zoneEffect && KosisDeathZones.Handles(m.Variety, zoneEffect))
            {
                if (KosisDeathZones.Target(player, m, startedAt) is { } zone)
                    (target, targetObject) = (zone.At, zone.Id);
                else
                    target = order.Player;
            }
            // FireShield reads the target's Life component at contact even when the caster shields itself.
            if (allyThorns)
            {
                uint allyId = ThornsAlly(player, id, from, startedAt);
                if (allyId == 0 || !player.Area.Monsters.TryGetValue(allyId, out var ally)) return null;
                target = ally.Walk.Position(startedAt);
                recipient = (allyId, ally);
                targetObject = allyId;
            }
            else if (use.Shape == MonsterSkillShape.Self && (a.Effect is PoporoLightningPulse or HybridWidowWeb or LyciusWolfCast || use.Stats.GetValueOrDefault(Stat.RestoreSkillEsPct) > 0
                || a.Effect is int effect && SkillCatalog.ActionTypeId(effect) is "FireShield" or "RalakeshBlessing"))
                targetObject = id;
            return InstanceProtocol.ActionStarted(id, from.X, from.Y, target.X, target.Y, a.SkillId, seq, player.MonsterOrderFlags,
                targetObjectId: targetObject);
        }, $"0x01ab monster 0x{id:x} ({m.Label}) uses {use.Shape} skill 0x{a.SkillId:x4}, {seconds:0.00} s")) return;
        if (beidatLeap)
        {
            await BeidatLeap.Land(player, id, m, action, target, startedAt, seconds, seq);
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
        if (a.Effect is int volatileEffect && SyntheteVolatiles.Handles(m.Variety, volatileEffect))
        {
            if (await WaitMonsterActionTime(player, id, m, action, startedAt + seconds))
                await SyntheteVolatiles.Execute(player, id, m, action, volatileEffect);
            return;
        }
        if (m.Variety is { } variety && DistantMemory.PhaseFor(player.Layout.Id, variety.Row) is { } phase
            && a.Effect == phase.Action)
        {
            if (await WaitMonsterActionTime(player, id, m, action, startedAt + seconds))
                await DistantMemory.BeginWave(player, id, m, phase);
            return;
        }
        if (m.Variety?.Row == 4907 && a.Effect == LyciusWolfCast)
        {
            if (await WaitMonsterActionTime(player, id, m, action, startedAt + seconds))
                await Game.BeginLyciusWolfForm(player, id, m, action);
            return;
        }
        if (m.Variety?.Row == 2606 && a.Effect == HybridWidowWeb)
        {
            if (await WaitMonsterActionTime(player, id, m, action, startedAt + seconds))
                await Game.BeginHybridWidowForm(player, id, m, action);
            return;
        }
        if (m.Variety?.Row == 1092 && a.Effect == PoporoLightningPulse)
        {
            await PlayPoporoPulses(player, id, m, action, use, startedAt, seconds);
            return;
        }
        if (m.Variety?.Row == 1402 && a.Effect == GraviciusFireTrigger)
        {
            await CastGraviciusFire(player, id, m, action, from, target, startedAt, seconds, seq);
            return;
        }
        if (m.Variety?.Row == 526 && a.Effect == BroodLarvaTrigger)
        {
            await CastBroodLarvae(player, id, m, action, from, target, startedAt, seconds, seq);
            return;
        }
        if (m.Variety?.Row == 8444 && a.Effect == OmniphobiaVomit.Cast)
        {
            await OmniphobiaVomit.Play(player, id, m, action, from, target, startedAt, seconds, seq);
            return;
        }
        if (a.Effect is int melee && OmniphobiaMelee.Handles(m.Variety, melee) && OmniphobiaMelee.IsCast(melee))
        {
            await OmniphobiaMelee.Play(player, id, m, action, melee, from, target, startedAt, seconds, seq);
            return;
        }
        if (a.Effect is int lightning && KosisLightning.Handles(m.Variety, lightning))
        {
            await KosisLightning.Fire(player, id, m, action, lightning, target, startedAt, seq);
            return;
        }
        if (a.Effect is int zoneCast && KosisDeathZones.Handles(m.Variety, zoneCast))
        {
            if (await WaitMonsterActionTime(player, id, m, action, startedAt + 0.7))
                await KosisDeathZones.Grow(player, id, m, action, zoneCast, target, seconds);
            return;
        }
        if (m.Variety?.Row == 10536 && a.Effect == SareshCleaveOrbs.Cast)
        {
            await PlaySareshCleaveOrbs(player, id, m, action, from, player.Walk.Position(startedAt), startedAt, seq);
            return;
        }
        if (m.Variety?.Row == 10536 && a.Effect == SareshPillars.Start)
        {
            if (await WaitMonsterActionTime(player, id, m, action, startedAt + seconds * .65))
                await SpawnSareshPillar(player, id, m, player.Walk.Position(startedAt));
            return;
        }
        if (m.Variety is { } saresh && a.Effect is int groundBeam && SareshGroundBeam.Handles(saresh, groundBeam))
        {
            await PlaySareshGroundBeam(player, id, m, action, groundBeam, startedAt, seconds, seq);
            return;
        }
        if (m.Variety?.Row == 10482 && a.Effect == EshEnergyEruption.Start)
        {
            await PlayEshEnergyEruption(player, id, m, action, startedAt, seconds, seq);
            return;
        }
        if (eshSpiderDash)
        {
            await PlayEshSpiderMines(player, id, m, action, startedAt, seconds, seq);
            return;
        }
        if (m.Variety?.Row == 10485 && a.Effect == TulIceShower.Start)
        {
            await TulIceShowerAt(player, id, m, action, startedAt, seconds, seq);
            return;
        }
        if (kosisTeleport)
        {
            await KosisTeleport.Land(player, id, m, action, from, target, teleportAim, startedAt, seconds, seq);
            return;
        }
        if (oshabiSlam)
        {
            await OshabiSlamAtLanding(player, id, m, action, a, target, startedAt, seconds, seq);
            return;
        }
        if (scorpionBurrow)
        {
            if (!await WaitMonsterActionTime(player, id, m, action, startedAt + burrowSeconds)) return;
            var stats = GolemData.Skill(SkillsFor(player), PredatoryScorpionBurrow, m.Level).Stats;
            double radius = SkillArea.Radius(25, key => stats.GetValueOrDefault(key), spell: false) * m.Effects.AreaScaleFactor;
            var area = player.Area;
            foreach (var peer in player.Frames.Players().Where(peer => ReferenceEquals(peer.Area, area)).ToArray())
                await MonsterAreaHit(peer, id, m, a with { Use = null }, action, target, radius, seq);
            return;
        }
        if (!await WaitMonsterActionTime(player, id, m, action,
            startedAt + seconds * (StanceContact(player, m, a, seq) ?? .6) + warpDelay)) return;
        switch (use.Shape)
        {
            case MonsterSkillShape.Travel:
                if (delayedWarp)
                {
                    await LandMonsterWarp(player, id, m, action, a, target, seq);
                    break;
                }
                if (m.Variety?.Row == 4400 && a.Effect == 5065)
                {
                    int count = use.Stats.GetValueOrDefault(Stat.ShavronneTeleportNumberOfMarkers);
                    double duration = use.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
                    const string art = "Metadata/Effects/Spells/monsters_effects/act4/Shavronne/teleport/";
                    var strike = new MonsterDelayedStrike(duration, art + "shavteleport_book.ao",
                        art + "shavteleport_explosion.ao", 1, false);
                    var payload = a with
                    {
                        Use = null,
                        AreaRadius = (a.AreaRadius > 0 ? a.AreaRadius : 8) * m.Effects.AreaScaleFactor,
                        Ailments = a.Ailments with { ShockChance = use.Stats.GetValueOrDefault(Stat.BaseChanceToShockPct) },
                    };
                    for (int index = 0; index < count && MonsterActionCurrent(player, id, m, action); index++)
                    {
                        double angle = Math.Tau * index / count;
                        double radius = index % 2 == 0 ? 20 : 40;
                        var aimed = (target.X + (int)Math.Round(radius * Math.Cos(angle)),
                            target.Y + (int)Math.Round(radius * Math.Sin(angle)));
                        var spot = CampaignBossHelpers.WalkableNear(player, aimed);
                        await PlaceMonsterMarker(player, id, m, payload, strike, spot);
                    }
                    break;
                }
                if (effectId == "FemaleCannibalBossFlameDash") await LayMonsterFlameDashGround(player, id, m, a.Effect!.Value, from, target);
                await PlaceWhirlingTrail(player, id, from, target, use.Stats, use.Seconds);
                if (!a.Damage.IsZero)
                {
                    if (corpseWarp)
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
                    else if (a.AreaRadius > 0)
                        await MonsterAreaHit(player, id, m, a with { Use = null }, action, target, a.AreaRadius * m.Effects.AreaScaleFactor, seq);
                    else
                        await MonsterContact(player, id, m, action, seq, a with { Range = LandingRadius, Use = null });
                }
                if (a.Ground is not null && (a.Damage.IsZero || a.AreaRadius <= 0)
                    && MonsterActionCurrent(player, id, m, action))
                    await LeaveSkillGround(player, id, a, target);
                break;
            case MonsterSkillShape.Self:
                if (m.Variety?.Row == 6688 && a.Effect == SiloEnrageEffect && player.Layout.Id == SiloReflectionArea)
                {
                    await SendMonsterAction(player, id, m, action, () =>
                    {
                        ApplySiloEnrage(player, id, m);
                        return null;
                    }, null);
                }
                else if (recipient is { } selected)
                {
                    if (!selected.Monster.Dead && selected.Monster.Life > 0 && MonsterPresent(player, selected.Id, selected.Monster))
                        ApplyBuff(player, selected.Id, selected.Monster, id, use, a.Effect);
                }
                else if (a.Effect == 4885)
                    await AbyssalCry(player, id, m, use);
                else if (a.Effect == ProximityShieldEffect)
                    await SendMonsterAction(player, id, m, action, () =>
                    {
                        StartMonsterCastProximityShieldLocked(player.Area, id, m, AreaTime(player), use.Seconds);
                        return null;
                    }, null);
                else if (use.RallyCharge is ChargeType rallyType)
                    RallyAllies(player, id, m, rallyType, Math.Max(1, use.RallyCount), use.Radius > 0 ? use.Radius : 45);
                else if (use.Stats.GetValueOrDefault(Stat.RestoreSkillEsPct) is > 0 and var percent)
                    await SendMonsterAction(player, id, m, action, () =>
                    {
                        if (!m.Dead && m.Life > 0) RestoreMonsterEnergyShieldLocked(player.Area, id, m, percent);
                        return null;
                    }, null);
                else
                {
                    if (use.SelfEnduranceCharges > 0 && MonsterPresent(player, id, m) && !m.Dead && m.Life > 0)
                        GrantMonsterChargeLocked(player.Area, id, m, ChargeType.Endurance, AreaTime(player), use.SelfEnduranceCharges);
                    ApplyBuff(player, id, m, id, use, a.Effect);
                    if (a.Effect is int auraEffect && TemporaryExileAura(auraEffect))
                        BuffNearbyAllies(player, id, m, use, auraEffect, radius: 45);
                }
                break;
            case MonsterSkillShape.Curse:
                await Curse(player, id, use);
                break;
            case MonsterSkillShape.Mine:
                if (await DetonateDarkSeawitchMine(player, id, m, action, a, use, target))
                    ApplyBuff(player, id, m, id, use with
                    {
                        Stats = new Dictionary<uint, int>
                        {
                            [Stat.BaseMovementVelocityPlusPct] = use.Stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct),
                        },
                    }, a.Effect);
                break;
            case MonsterSkillShape.TargetDebuff:
                double contactAt = AreaTime(player);
                if (player.PlayerLife > 0 && !InGracePeriod(player)
                    && Dist(player.Walk.Position(contactAt), m.Walk.Position(contactAt)) <= a.Range)
                {
                    if (trialmasterTether)
                    {
                        await TrialmasterTether.Start(player, id, m, action, a, use);
                        if (MonsterActionCurrent(player, id, m, action))
                            await SetMonsterStateAsync(player, id, m, "castermode", 0);
                    }
                    else if (SyntheteMark.Handles(m.Variety, a.Effect))
                        await SyntheteMark.Start(player, id, m, action, use);
                    else
                        await AddPlayerDebuff(player, use.BuffRow, id, use.Stats, use.Seconds);
                }
                break;
        }
    }

    static async Task OshabiSlamAtLanding(Player player, uint id, SpawnedMonster boss, int action,
        MonsterAttack attack, (int X, int Y) destination, double start, double seconds, ushort sequence)
    {
        double arrival = 2968d / 4000, contact = 3118d / 4000;
        var clip = SkillsFor(player).MonsterContactPool(boss.Variety!.Id, "Teleport")?.FirstOrDefault();
        if (clip is { LengthMs: > 0 })
        {
            if (clip.Events.FirstOrDefault(ev => ev.Name == "emerge") is { } emerge)
                arrival = (double)emerge.Ms / clip.LengthMs;
            contact = clip.ContactFraction ?? contact;
        }
        if (!await WaitMonsterActionTime(player, id, boss, action, start + seconds * arrival)) return;
        if (!await SendMonsterAction(player, id, boss, action, () =>
        {
            if (!player.Layout.WalkableFor(destination.X, destination.Y, 0) || player.Barrier.Contains(destination)) return null;
            boss.Walk.Teleport(destination.X, destination.Y, AreaTime(player));
            return InstanceProtocol.Teleport(id, destination.X, destination.Y);
        })) return;
        if (!await WaitMonsterActionTime(player, id, boss, action, start + seconds * contact)) return;
        var hit = attack with { Use = null, Effect = BossMoves.OshabiTeleportImpact };
        await MonsterAreaHit(player, id, boss, hit, action, destination, attack.AreaRadius * boss.Effects.AreaScaleFactor, sequence);
        if (MonsterActionCurrent(player, id, boss, action))
            MonsterKitHooks.NotifyClipEvent(player, id, boss, BossMoves.OshabiTeleportSlam, "contact", AreaTime(player));
    }

    static async Task CastGraviciusFire(Player player, uint id, SpawnedMonster monster, int action,
        (int X, int Y) from, (int X, int Y) aim, double start, double castSeconds, ushort sequence)
    {
        if (ClientTables.TableOrNull("GeometryTrigger")?.Row(59) is not { } geometry
            || geometry.Int("GrantedEffect") != GraviciusFirePayload) return;
        var catalog = SkillsFor(player);
        var payload = GolemData.Skill(catalog, GraviciusFirePayload, monster.Level).Stats;
        int fire = payload.GetValueOrDefault(Stat.BaseFireDamageToDealPerMinute);
        double duration = payload.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        if (fire <= 0 || duration <= 0 || GroundKindOf("Fire") is not { ArtCells: > 0 } ground) return;
        var groundStats = new Dictionary<uint, int> { [Stat.BaseFireDamageTakenPerMinute] = fire };
        double first = start + castSeconds * (catalog.MonsterContact(monster.Variety!.Id, "SpellAreaOfEffectFire", sequence)?.ContactFraction ?? .6);
        double angle = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
        int count = Math.Clamp(geometry.Int("__col3"), 1, 32);
        double period = geometry.Int("__col4") / 1000d;
        double spread = geometry.Int("__col8");
        monster.BusyUntil = Math.Max(monster.BusyUntil, first + (count - 1) * period + player.LockstepActionTail);
        for (int i = 0; i < count; i++)
        {
            if (!await WaitMonsterActionTime(player, id, monster, action, first + i * period)) return;
            double bearing = angle + (i + .5) * Math.Tau / count;
            var at = (X: aim.X + (int)Math.Round(Math.Cos(bearing) * spread),
                      Y: aim.Y + (int)Math.Round(Math.Sin(bearing) * spread));
            if (!player.Layout.WalkableFor(at.X, at.Y, 0)) at = aim;
            await PlaceHostileGround(player, id, ground, groundStats, at, ground.ArtCells, duration);
        }
    }

    static async Task CastBroodLarvae(Player player, uint id, SpawnedMonster monster, int action,
        (int X, int Y) from, (int X, int Y) aim, double start, double castSeconds, ushort sequence)
    {
        if (ClientTables.TableOrNull("GeometryTrigger")?.Row(22) is not { } geometry
            || geometry.Int("GrantedEffect") != BroodLarvaPayload) return;
        var catalog = SkillsFor(player);
        if (catalog.MonsterSummon(BroodLarvaPayload, catalog.MonsterEffectLevel(BroodLarvaPayload, monster.Level)) is not { } larvae)
            return;

        string animation = SkillCatalog.EffectAnimationName(BroodLarvaTrigger) ?? "SpellAreaOfEffect";
        double first = start + castSeconds * (catalog.MonsterContact(monster.Variety!.Id, animation, sequence)?.ContactFraction ?? .6);
        int count = Math.Clamp(geometry.Int("__col3"), 1, 32);
        double period = geometry.Int("__col4") / (1000d * Math.Max(1, count - 1));
        double facing = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
        double arc = geometry.Int("__col9") * Math.PI / 180;
        double spread = geometry.Int("__col8");
        monster.BusyUntil = Math.Max(monster.BusyUntil, first + (count - 1) * period + player.LockstepActionTail);
        for (int i = 0; i < count; i++)
        {
            if (!await WaitMonsterActionTime(player, id, monster, action, first + i * period)) return;
            double bearing = facing + arc * ((i + .5) / count - .5);
            var at = (X: aim.X + (int)Math.Round(Math.Cos(bearing) * spread),
                      Y: aim.Y + (int)Math.Round(Math.Sin(bearing) * spread));
            await MonsterSummon(player, id, monster, larvae, at);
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
            return InstanceProtocol.Teleport(id, destination.X, destination.Y);
        })) return;
        if (attack.Damage.IsZero) return;
        double radius = (attack.AreaRadius > 0 ? attack.AreaRadius : 16) * monster.Effects.AreaScaleFactor;
        var hit = attack with { Use = null };
        await MonsterAreaHit(player, id, monster, hit, action, departure, radius, sequence);
        await MonsterAreaHit(player, id, monster, hit, action, destination, radius, sequence);
    }

    static async Task LayMonsterFlameDashGround(Player player, uint id, SpawnedMonster monster, int effect,
        (int X, int Y) from, (int X, int Y) to)
    {
        if (from == to || GroundKindOf("Fire") is not { } kind) return;
        var own = GolemData.Skill(SkillsFor(player), effect, monster.Level).Stats;
        int baseDamage = own.GetValueOrDefault(Stat.BaseFireDamageToDealPerMinute);
        if (baseDamage <= 0) return;
        int damage = (int)Math.Clamp(Math.Round(monster.Mods.Effects.OverTime(baseDamage, DamageType.Fire)), 0, int.MaxValue);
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
            if (id == caster || !ally.Hostile || ally.Dead || ally.Life == 0) continue;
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
        GrantMonsterChargeLocked(player.Area, id, caster, type, now, count);
        foreach (var (allyId, ally) in player.Area.MonstersNear(origin, (int)Math.Ceiling(radius) + 4))
        {
            if (allyId == id || !ally.Hostile || ally.Dead || ally.Life == 0) continue;
            var at = ally.Walk.Position(now);
            double dx = at.X - origin.X, dy = at.Y - origin.Y;
            if (dx * dx + dy * dy <= r2)
                GrantMonsterChargeLocked(player.Area, allyId, ally, type, now, count);
        }
    }

    static async Task AbyssalCry(Player player, uint caster, SpawnedMonster monster, MonsterSkillUse use)
    {
        double now = AreaTime(player);
        var origin = monster.Walk.Position(now);
        double radius = SkillArea.Radius(38, use.Stats.GetValueOrDefault, spell: false);
        var targets = CampaignBossHelpers.ActivePlayers(player).Where(p => p.PlayerLife > 0 && !InGracePeriod(p)
            && Dist(origin, p.Walk.Position(AreaTime(p))) <= radius).ToArray();
        int speed = use.Stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct)
            + use.Stats.GetValueOrDefault(Stat.AbyssalCryMovementVelocityPlusPctPerOneHundredNearbyEnemies) * targets.Length / 100;
        ushort row = BuffRows.GetValueOrDefault("abyssal_cry");
        if (row == 0 || speed >= 0) return;
        var modifiers = new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = speed };
        foreach (var target in targets)
            await AddPlayerDebuff(target, row, caster, modifiers, use.Seconds);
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
        if (!await WaitMonsterActionTime(player, id, m, action, startedAt + seconds * (StanceContact(player, m, a, seq) ?? .6))) return true;
        if (a.Effect is int effect && IsHostileRaiseZombie(effect))
        {
            await RaiseHostileZombies(player, id, m, action, corpseId, use,
                effect == CierganRaiseZombie ? a.Range : double.PositiveInfinity);
            return true;
        }
        if (a.Effect is int revive && IsActonTwinRevive(m.Variety, revive))
        {
            await ReviveActonPartner(player, id, m, action, corpseId);
            return true;
        }
        var corpses = await Consume(player, corpseId, use);
        if (corpses.Count == 0) return true;
        byte casterLevel = (byte)Math.Clamp((int)m.Level, 1, 100);
        var skills = SkillsFor(player);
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
    const uint ChargeStat = Stat.BaseMovementVelocityPlusPct;

    /// <summary>A charge's farthest run and the radius its end hits within (cells; the player's: ShieldCharge.cs).</summary>
    const int ChargeDistance = 75, ChargeEndRadius = 16;

    /// <summary>How much later than its order a lockstep client's monster starts its charge (seconds, measured).</summary>
    const double ChargeStartDelay = .085;

    /// <summary>A charge (Shield Charge): the client runs it as a walk at the actor's own movement speed (0x141e827a0
    /// reads movement_velocity_+% from its Stats), so its length is the distance over that speed, not the attack time.
    /// The skill's movement bonus goes to the client as the monster's movement_velocity_+% (0xf5) while it runs, the
    /// server's walk charges at the same speed (PlayerWalk.Charge), and the hit lands where and when the walk arrives.</summary>
    static async Task Charge(Player player, uint id,
        SpawnedMonster m, int action, MonsterAttack a, int bonusPct, int throughDistance, IReadOnlyDictionary<uint, int> stats)
    {
        int ownPct = m.Mods.Effects.MovementPct;
        double walkSpeed, chargeSpeed;
        walkSpeed = m.Walk.Speed;
        chargeSpeed = walkSpeed / Math.Max(.01, 1 + ownPct / 100.0) * Math.Max(.01, 1 + (ownPct + bonusPct) / 100.0);
        double startedAt = 0, arrives = 0;
        ushort seq = player.NextActionSequence();
        (int X, int Y) from = default, target = default;
        bool sent = await SendMonsterAction(player, id, m, action, () =>
        {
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
            SetStats(player, id, [(Stat.MovementVelocityPlusPct, ownPct + bonusPct)]);
            // A lockstep client starts the run later than the order (ten charges, sync trace 2026-11-17: it left its cell
            // and arrived 85 ms after the server's walk on average, 12-169 ms), so the walk and the impact wait for it.
            double runsFrom = startedAt + (player.Connection.LockstepClient ? ChargeStartDelay : 0);
            m.Walk.SetSpeed(chargeSpeed, runsFrom);
            m.Walk.Charge(target.X, target.Y, ChargeDistance, runsFrom);
            // The client runs a monster's charge past other bodies; terrain still ends it (sync traces 2026-11-17, Jonah
            // Unchained: with walk body checks 22 of 23 charges ended 2-25 cells from the client's, run through 15 of 19
            // matched and the rest were within 4 cells but one).
            m.Walk.ChargesThrough = true;
            arrives = Math.Max(m.Walk.ArrivesAt, runsFrom);
            m.BusyUntil = Math.Max(m.BusyUntil, arrives + player.LockstepActionTail);
            return InstanceProtocol.ActionStarted(id, from.X, from.Y, target.X, target.Y, a.SkillId, seq, player.MonsterOrderFlags);
        }, $"0x01ab monster 0x{id:x} ({m.Label}) charges with skill 0x{a.SkillId:x4} at {ownPct + bonusPct:+0;-0}% movement speed");
        if (!sent) return;
        Console.WriteLine($"[gateway] monster 0x{id:x} ({m.Label}) charge from {from} to {target}: arrives in {arrives - startedAt:0.00} s");
        bool arrived = await WaitMonsterActionTime(player, id, m, action, arrives);
        // The step pass runs on frames, so the walk can be a cell or two short at its arrival time; it ends as a charge only
        // once the pass has stepped past the arrival, or a body next to the end stops its last step (sync traces
        // 2026-11-17: 2 cells short of the client's beside the player; then, waiting only for the walk's own clock, 1 to 3
        // cells short a second after 8 of 29 charges, until the next action).
        for (double until = AreaTime(player) + .25; arrived && !player.Closed;)
        {
            if (!MonsterActionCurrent(player, id, m, action) || player.WalkersSteppedTo >= m.Walk.ArrivesAt
                || AreaTime(player) >= until) break;
            await AreaWait(PlayerUpdateRole.MonsterAction, 16);
        }
        m.Walk.SetSpeed(walkSpeed, AreaTime(player)); m.Walk.ChargesThrough = false;
        if (!player.Closed && !m.Dead)
            SetStats(player, id, [(Stat.MovementVelocityPlusPct, ownPct)]);
        if (arrived && !a.Damage.IsZero)
        {
            double fraction = Math.Clamp(Dist(from, m.Walk.Position(AreaTime(player))) / ChargeDistance, 0, 1);
            double more = Math.Max(0, 1 + stats.GetValueOrDefault(Stat.ShieldChargeDamagePlusPctMaximum) * fraction / 100);
            await MonsterContact(player, id, m, action, seq, a with
            {
                Range = ChargeEndRadius,
                Use = null,
                Damage = a.Damage.Scale(more),
                StunDurationIncrease = stats.GetValueOrDefault(Stat.ShieldChargeStunDurationPlusPctMaximum) * fraction,
            });
        }
        if (arrived && stats.GetValueOrDefault(Stat.ShieldChargeEndSlideDistance) is > 0 and var slide
            && stats.GetValueOrDefault(Stat.ShieldChargeEndSlideSpeed) is > 0 and var slideSpeed)
            await SlideMonsterCharge(player, id, m, action, from, target, slide, slideSpeed, walkSpeed);
    }

    static async Task PlayTituciusCharge(Player player, uint id, SpawnedMonster monster, int action,
        MonsterAttack attack, MonsterSkillUse use)
    {
        var area = player.Area;
        TituciusCharge.Route? route = null;
        (int X, int Y) chargeFrom = default;
        double arrival = 0;
        ushort sequence = player.NextActionSequence();
        bool sent = await SendMonsterAction(player, id, monster, action, () =>
        {
            double now = AreaTime(player);
            double start = LockstepOrderStart(player, now);
            var from = monster.Walk.Position(start);
            route = TituciusCharge.Plan(player, monster, from, player.Walk.Position(start), use.Stats);
            if (route is not { } planned || MonsterSwingOrderLocked(player, monster, attack, action, false,
                    attack.Seconds, now, sequence) is not { } order)
                return null;
            sequence = order.Sequence;
            chargeFrom = from;
            arrival = order.StartedAt + planned.Seconds;
            monster.BusyUntil = Math.Max(monster.BusyUntil, arrival + player.LockstepActionTail);
            monster.Walk.Slide(planned.At.X, planned.At.Y, planned.Seconds, order.StartedAt);
            SetChargeProjectileBlock(monster, arrival);
            return InstanceProtocol.ActionStarted(id, from.X, from.Y, planned.At.X, planned.At.Y,
                attack.SkillId, sequence, player.MonsterOrderFlags);
        }, $"monster 0x{id:x} ({monster.Label}) starts a timed charge");
        if (!sent || route is not { } completed || !await WaitMonsterActionTime(player, id, monster, action, arrival))
            return;
        foreach (var peer in player.Frames.Players().Where(peer => ReferenceEquals(peer.Area, area)).ToArray())
            await MonsterAreaHit(peer, id, monster, attack with { Use = null }, action, completed.At,
                TituciusCharge.ImpactRadius * monster.Effects.AreaScaleFactor, sequence);
        if (ReferenceEquals(player.Area, area))
            await TituciusCharge.ReleaseOrbs(player, id, monster, action, chargeFrom, completed.At);
    }

    static async Task SlideMonsterCharge(Player player, uint id, SpawnedMonster monster, int action,
        (int X, int Y) from, (int X, int Y) target, int slide, double speed, double walkSpeed)
    {
        double run = Dist(from, target);
        if (run < 1) return;
        double ends = 0;
        bool moved = await SendMonsterAction(player, id, monster, action, () =>
        {
            double now = AreaTime(player);
            var at = monster.Walk.Position(now);
            var end = (at.X + (int)Math.Round((target.X - from.X) * slide / run),
                at.Y + (int)Math.Round((target.Y - from.Y) * slide / run));
            var last = at;
            int size = Math.Max(0, LivingCollision.Size(monster));
            foreach (var cell in ClientPathfinder.Line(at, end))
            {
                if (cell == at) continue;
                if (player.Barrier.Contains(cell) || !player.Layout.WalkableFor(cell.X, cell.Y, size)) break;
                last = cell;
            }
            if (last == at) return null;
            monster.Walk.SetSpeed(speed, now);
            monster.Walk.Charge(last.X, last.Y, slide + 1, now);
            monster.Walk.ChargesThrough = true;
            ends = monster.Walk.ArrivesAt;
            monster.BusyUntil = Math.Max(monster.BusyUntil, ends + player.LockstepActionTail);
            return InstanceProtocol.MoveTo(id, last.X, last.Y, (float)speed, InstanceProtocol.FollowTerrain);
        }, $"monster 0x{id:x} completes its shield charge slide");
        if (!moved) return;
        await WaitMonsterActionTime(player, id, monster, action, ends);
        monster.Walk.SetSpeed(walkSpeed, AreaTime(player));
        monster.Walk.ChargesThrough = false;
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

    const int CycloneMaxDistance = 35, CycloneMinDistance = 8, CycloneOvershoot = 6;

    /// <summary>Classic non-channelled monster Cyclone (<c>ActionType Cyclone</c>, 0x00c8): the client pathfinds and
    /// spins along a straight walk to the aim cell (3.29.3c <c>0x141d46760</c> / <c>0x1414b5b90</c>), so the server
    /// drives the monster's walk at its cyclone speed and applies melee area hits along the path.</summary>
    static async Task MonsterCyclone(Player player, uint id, SpawnedMonster m, int action, MonsterAttack a)
    {
        var own = a.Effect is int eff ? GolemData.Skill(SkillsFor(player), eff, m.Level).Stats : null;
        int speedMore = own?.GetValueOrDefault(Stat.CycloneMovementSpeedPlusPctFinal) ?? 0;
        double radius = SkillArea.Radius(16, key => own?.GetValueOrDefault(key) ?? 0, spell: false) * m.Effects.AreaScaleFactor;
        double startedAt = 0, arrives = 0, baselineSpeed = 0;
        ushort seq = player.NextActionSequence();
        (int X, int Y) from = default, target = default;
        var area = player.Area;
        bool sent = await SendMonsterAction(player, id, m, action, () =>
        {
            double now = AreaTime(player);
            double preStart = LockstepOrderStart(player, now);
            (int X, int Y) preFrom = m.Walk.Position(preStart), prePlayer = player.Walk.Position(preStart);
            if (CycloneDestination(player, m, preFrom, prePlayer) is not { } dest) return null;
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
            m.Walk.Charge(target.X, target.Y, CycloneMaxDistance, startedAt);
            m.Walk.ChargesThrough = true;
            arrives = Math.Max(m.Walk.ArrivesAt, startedAt + 0.45);
            m.BusyUntil = Math.Max(m.BusyUntil, arrives + player.LockstepActionTail);
            return InstanceProtocol.ActionStarted(id, from.X, from.Y, target.X, target.Y, a.SkillId, seq, player.MonsterOrderFlags);
        }, $"0x01ab monster 0x{id:x} ({m.Label}) cyclones with skill 0x{a.SkillId:x4}");
        if (!sent) return;
        try
        {
            double hitInterval = Math.Clamp(a.Seconds * 0.5, 0.22, 0.5);
            var hitAttack = a with { Use = null, AreaAtSelf = true, AreaHitsAllPlayers = true, AreaRadius = radius };
            for (double nextHit = startedAt + hitInterval * 0.5; nextHit <= arrives + 0.05; nextHit += hitInterval)
            {
                if (!await WaitMonsterActionTime(player, id, m, action, Math.Min(nextHit, arrives))) return;
                if (!a.Damage.IsZero)
                {
                    var currentAt = m.Walk.Position(AreaTime(player));
                    await MonsterAreaHit(player, id, m, hitAttack, action, currentAt, radius, seq);
                }
                if (nextHit >= arrives) break;
            }
            await WaitMonsterActionTime(player, id, m, action, arrives);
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

    static (int X, int Y)? CycloneDestination(Player player, SpawnedMonster m, (int X, int Y) from, (int X, int Y) playerAt)
    {
        double dx = playerAt.X - from.X, dy = playerAt.Y - from.Y;
        double d = Math.Sqrt(dx * dx + dy * dy);
        if (d < 0.5) (dx, dy, d) = (1, 0, 1);
        double desired = Math.Clamp(d + CycloneOvershoot, CycloneMinDistance, CycloneMaxDistance);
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
    static (int X, int Y)? Landing(Player player, SpawnedMonster m, (int X, int Y) from, (int X, int Y) playerAt, double shortOfTarget = LandShort)
    {
        int size = Math.Max(0, LivingCollision.Size(m));
        double dx = from.X - playerAt.X, dy = from.Y - playerAt.Y, d = Math.Sqrt(dx * dx + dy * dy);
        if (d < 1)
            return player.Layout.WalkableFor(playerAt.X, playerAt.Y, size) && !player.Barrier.Contains(playerAt)
                ? playerAt : null;
        for (double back = shortOfTarget; back >= 0; back--)
        {
            int x = playerAt.X + (int)Math.Round(dx / d * back), y = playerAt.Y + (int)Math.Round(dy / d * back);
            if (player.Layout.WalkableFor(x, y, size) && !player.Barrier.Contains((x, y))) return (x, y);
        }
        return null;
    }

    sealed class Buffs
    {
        public readonly List<(ushort Buff, IReadOnlyDictionary<uint, int> Stats, double Until, int? Effect)> Active = [];
        public (int X, int Y) TrailAt;
        public double TrailUntil;
        public double TrailSeconds;
    }
    static readonly ConditionalWeakTable<SpawnedMonster, Buffs> MonsterBuffs = new();

    const double ArcticTrailRadius = 5;
    static readonly IReadOnlyDictionary<uint, int> ArcticTrailStats = new Dictionary<uint, int>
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
            ? PlaceHostileGround(player, owner, ice, ArcticTrailStats, at, ArcticTrailRadius, seconds)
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
        monster.BuffStats = Sum(buffs.Active.Select(b => b.Stats));
        if (BuffRows.GetValueOrDefault("phase_run") is > 0 and var row)
            player.Area.Buffs.Clear(id, row, id, tag: phase.Buff);
    }

    internal static IReadOnlyDictionary<uint, int>? ActiveSkillBuff(SpawnedMonster monster, int effect, double now)
    {
        if (!MonsterBuffs.TryGetValue(monster, out var buffs)) return null;
        for (int i = buffs.Active.Count - 1; i >= 0; i--)
            if (buffs.Active[i] is var buff && buff.Effect == effect && now < buff.Until)
                return buff.Stats;
        return null;
    }

    internal static void ApplyBuff(Player player, uint id, SpawnedMonster m, uint caster, MonsterSkillUse use, int? effect)
    {
        var buffs = MonsterBuffs.GetValue(m, _ => new());
        ushort buff;
        double until;
        buff = player.NextBuff++;
        until = AreaTime(player) + use.Seconds;
        buffs.Active.Add((buff, use.Stats, until, effect));
        if (effect == HailrakeArcticArmour)
        {
            buffs.TrailAt = m.Walk.Position(AreaTime(player));
            buffs.TrailUntil = until;
            buffs.TrailSeconds = use.Seconds;
        }
        m.BuffStats = Sum(buffs.Active.Select(b => b.Stats));
        if (IsGraviciusShield(m, effect)) ArmGraviciusShield(player, m, use, buff, until);
        // Each use is a buff of its own (its tag), with its countdown and any definition-required tail/behaviour data.
        if (use.BuffRow > 0)
            player.Area.Buffs.Set(id, global::BuffRows.Spec(use.BuffRow, caster, use.Stats, use.Seconds, tag: buff));
        _ = EndBuff(player, id, m, caster, use, buffs, buff, player.Layout);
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
        buffs.Active.RemoveAll(b => b.Buff == buff);
        m.BuffStats = Sum(buffs.Active.Select(b => b.Stats));
        if (use.BuffRow > 0 && !player.Closed && !m.Dead && ReferenceEquals(area, player.Layout))
            player.Area.Buffs.Clear(id, use.BuffRow, caster, tag: buff);
    }

    static Dictionary<uint, int> Sum(IEnumerable<IReadOnlyDictionary<uint, int>> all)
    {
        Dictionary<uint, int> sum = [];
        foreach (var stats in all)
            foreach (var (name, value) in stats) sum[name] = sum.GetValueOrDefault(name) + value;
        return sum;
    }

    // ---- Curses on the player -------------------------------------------------------------------------------------------

    /// <summary>A curse on the player for its time: its look, and its stats on the player's sheet (Game.PlayerDebuffs). A
    /// curse of the same look replaces the one there.</summary>
    static Task Curse(Player player, uint caster, MonsterSkillUse use) =>
        AddPlayerDebuff(player, use.BuffRow, caster, CursePlayerStats(use.Stats), use.Seconds);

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
