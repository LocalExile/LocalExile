using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string IceNovaTriggeredEffect = "IceNovaTriggered";
    const string MirrorArrowTriggeredEffect = "MirrorArrowTriggered";
    const string BlinkArrowTriggeredEffect = "BlinkArrowTriggered";
    const string BodyswapTriggeredEffect = "BodyswapTriggered";
    const string GravitySphereTriggeredEffect = "GravitySphereTriggered";
    const string BloodSandTriggeredEffect = "BloodSandTriggered";
    const string BoneCorpsesTriggeredEffect = "BoneCorpsesTriggered";

    const string CrucibleBoneCorpseVariety = "Metadata/Monsters/Skeletons/SkeletonBowBoneLance";

    sealed class CrucibleBoneCorpseState(GameArea area)
    {
        public readonly GameArea Area = area;
        public readonly Queue<uint> Corpses = new();
    }

    static readonly RuleTable<Player, CrucibleBoneCorpseState> CrucibleBoneCorpses = new();

    internal static void ClearCrucibleBoneCorpses(Player player) => CrucibleBoneCorpses.Remove(player);

    static bool IsCrucibleWeaponTriggerEffect(string? effect) => effect is
        IceNovaTriggeredEffect or MirrorArrowTriggeredEffect or BlinkArrowTriggeredEffect
        or BodyswapTriggeredEffect or GravitySphereTriggeredEffect
        or BloodSandTriggeredEffect or BoneCorpsesTriggeredEffect;

    static void TriggerCrucibleWeaponSkillsLocked(Player player, int effect, (int X, int Y) aim, double now)
    {
        if (!CurrentGameRules || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player)) return;
        string? castId = SkillsFor(player).EffectId(effect);
        if (castId is null) return;

        string? triggeredId = null;
        uint chanceStat = 0;
        string label = "";

        if (castId is "GlacialCascade" or "GlacialCascadeAltX" or "GlacialCascadeAltY" or "GlacialCascadeRoyale")
        {
            triggeredId = IceNovaTriggeredEffect;
            chanceStat = Stat.Of("chance_to_trigger_level_20_ice_nova_on_final_burst_of_glacial_cascade_%");
            label = "Crucible Ice Nova";
        }
        else if (castId is "BlinkArrow" or "BlinkArrowAltX" or "BlinkArrowAltY" or "BlinkArrowHardMode" or "BlinkArrowRoyale")
        {
            triggeredId = MirrorArrowTriggeredEffect;
            chanceStat = Stat.Of("chance_to_trigger_level_20_mirror_arrow_on_attack_from_blink_arrow_%");
            label = "Crucible Mirror Arrow";
        }
        else if (castId is "MirrorArrow" or "MirrorArrowAltX" or "MirrorArrowAltY")
        {
            triggeredId = BlinkArrowTriggeredEffect;
            chanceStat = Stat.Of("chance_to_trigger_level_20_blink_arrow_on_attack_from_mirror_arrow_%");
            label = "Crucible Blink Arrow";
        }
        else if (castId is "DetonateDead" or "DetonateDeadAltX" or "DetonateDeadAltY" or "DetonateDeadRoyale" or "VaalDetonateDead")
        {
            triggeredId = BodyswapTriggeredEffect;
            chanceStat = Stat.Of("chance_to_trigger_level_20_body_swap_on_detonate_dead_cast_%");
            label = "Crucible Bodyswap";
        }
        else if (castId is "StormBurst" or "StormBurstAltX" or "StormBurstAltY" or "StormBurstOld"
            or "DivineIre" or "DivineIreAltX" or "DivineIreAltY" or "DivineIreRoyale")
        {
            triggeredId = GravitySphereTriggeredEffect;
            chanceStat = Stat.Of("chance_to_trigger_level_20_gravity_sphere_on_cast_with_storm_burst_or_divine_ire_%");
            label = "Crucible Gravity Sphere";
        }
        else if (castId is "Perforate" or "PerforateAltX" or "PerforateAltY"
            or "Lacerate" or "LacerateAltX" or "LacerateAltY" or "LacerateRoyale")
        {
            triggeredId = BloodSandTriggeredEffect;
            chanceStat = Stat.Of("chance_to_cast_a_stance_change_on_perforate_or_lacerate_%");
            label = "Crucible Stance Swap";
        }

        if (triggeredId is null) return;
        TryTriggerCrucibleSkillLocked(player, triggeredId, chanceStat, aim, now, label);
    }

    static void TriggerCrucibleBoneCorpsesOnStunLocked(Player player, int effect, (int X, int Y) stunnedAt, double now)
    {
        if (!CurrentGameRules || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player)) return;
        string? castId = SkillsFor(player).EffectId(effect);
        if (castId is not ("HeavyStrike" or "HeavyStrikeAltX" or "HeavyStrikeAltY" or "HeavyStrikeRoyale"
            or "Boneshatter" or "BoneshatterAltX" or "BoneshatterAltY")) return;
        TryTriggerCrucibleSkillLocked(player, BoneCorpsesTriggeredEffect,
            Stat.Of("chance_to_trigger_level_20_bone_corpses_on_stun_with_heavy_strike_or_boneshatter_%"),
            stunnedAt, now, "Crucible Bone Corpses");
    }

    static void TryTriggerCrucibleSkillLocked(Player player, string triggeredEffectId, uint chanceStat,
        (int X, int Y) aim, double now, string label)
    {
        if (!AllWornGrantedSkillsOf(player).Any(grant => grant.EffectId == triggeredEffectId)) return;
        using var mutation = ProjectileMutation(player, advance: false);
        var state = LinkedTriggersOf(player);
        var skill = GemSkillEffects(player).FirstOrDefault(s => SkillsFor(player).EffectId(s.Effect) == triggeredEffectId);
        if (skill.Id == 0 || now < state.ReadyAt.GetValueOrDefault(skill.Effect)) return;
        var source = SupportedSkill(player, skill.Id);
        if (source.WornGrant is not { } grant || grant.EffectId != triggeredEffectId || !source.RequirementsMet) return;
        int chance = chanceStat != 0 ? source.Stats.GetValueOrDefault(chanceStat) : 100;
        if (chance <= 0 || !RandomRolls.Chance(chance, 100, AreaRng(player))) return;
        var session = ProjectilesFor(player);
        bool Current() => session.Active && player.ProjectileActive(state.Epoch) && !player.Paused && player.PlayerLife > 0
            && SupportedSkill(player, skill.Id) is { RequirementsMet: true } live && live.WornGrant == grant
            && SameTriggerSource(source, live);
        TryReleaseAutomaticPayload(player, session, skill.Id, source, null, aim, Current, now, label, out _,
            family: TriggerSourceFamily.ItemGrant);
    }

    static bool IsCloneArrowEffectId(string? effect) =>
        effect?.StartsWith("BlinkArrow", StringComparison.Ordinal) == true
        || effect?.StartsWith("MirrorArrow", StringComparison.Ordinal) == true;

    static SummonCatalog.Definition? CloneArrowDefinition(string? effect)
    {
        if (!IsCloneArrowEffectId(effect)) return null;
        bool blink = effect!.StartsWith("BlinkArrow", StringComparison.Ordinal);
        return SummonData.Find(effect) ?? SummonData.Find(blink ? "BlinkArrow" : "MirrorArrow");
    }

    internal static void ReleaseProxyCloneArrow(Player player, ProjectileSession session, ushort skillId,
        SupportedGem gem, string? effect, (int X, int Y) origin, (int X, int Y) aim, Func<bool> current,
        IReadOnlyDictionary<uint, int> caster, Action<(int X, int Y)>? teleport = null)
    {
        bool blink = effect?.StartsWith("BlinkArrow", StringComparison.Ordinal) == true;
        var definition = CloneArrowDefinition(effect);
        if (definition is null) return;
        session.Enqueue(async () =>
        {
            if (!current() || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
            bool Allowed() => MinionFamilyAllowed(StatSourceValues(player).GetValueOrDefault, definition.Family);
            uint clone = 0;
            var spawnAt = blink ? origin : aim;
            if (Allowed())
            {
                clone = await SummonFighterCore(player, skillId, definition, spawnAt, 0, current: current, triggered: true);
                if (clone == 0 && Allowed()) return;
            }
            if (blink)
            {
                var landing = MovementLanding(player, gem.Effect, origin, aim, gem.Stats, caster);
                if (landing != origin) teleport?.Invoke(landing);
            }
            if (clone != 0) SaveSummons(player);
        });
    }

    static Action? PrepareCrucibleCloneArrow(Player player, TriggerPayloadContext ctx, ushort skillId,
        SupportedGem gem, (int X, int Y) aim, Func<bool> current, bool blink)
    {
        var definition = SummonData.Find(blink ? "BlinkArrow" : "MirrorArrow");
        if (definition is null) return null;
        return () => ctx.Enqueue(async () =>
        {
            if (!current()) return false;
            if (blink)
            {
                var origin = player.Walk.Position(AreaTime(player));
                var landing = MovementLanding(player, gem.Effect, origin, aim);
                var stats = StatSourceValues(player);
                uint clone = 0;
                if (MinionFamilyAllowed(stats.GetValueOrDefault, definition.Family))
                    clone = await SummonFighterCore(player, skillId, definition, origin, 0, current: current, triggered: true);
                if (await CommitTravelLanding(player, landing,
                        () => current() && (clone == 0 || player.Summons.Fighters.ContainsKey(clone))) is null)
                    return false;
                if (clone != 0) SaveSummons(player);
                return true;
            }
            uint summoned = await SummonFighterCore(player, skillId, definition, aim, 0, current: current, triggered: true);
            if (summoned != 0) SaveSummons(player);
            return summoned != 0;
        });
    }

    static Action PrepareCrucibleStanceSwap(Player player, ProjectileSession session, Func<bool> current) => () =>
    {
        if (!current()) return;
        double now = AreaTime(player);
        var active = player.Auras.Values.FirstOrDefault(a => StanceCatalog.IsStance(a.EffectId));
        if (active is not null
            && TryPlanStanceLocked(player, active.SkillId, active.Effect, now, out var plan) && plan is not null)
        {
            var receipt = ApplyStancePlanLocked(player, active.SkillId, plan, player.ActionCount, player.ProjectileEpoch);
            session.Enqueue(() => PublishStanceUse(player, receipt, active.Name));
            return;
        }
        player.Stance = StanceCatalog.Toggle(player.Stance);
        player.RecentEvents.Record(StatConditions.ChangedStance, now);
        SchedulePerforateCountExpiryLocked(player);
        player.AuraStatsDirty = true;
        CharacterSaves.SetActiveStance(CharacterName(player), player.Stance);
    };

    static Action? PrepareCrucibleBoneCorpses(Player player, TriggerPayloadContext ctx, SupportedGem gem,
        (int X, int Y) centre, Func<bool> current)
    {
        if (Monsters.Find(CrucibleBoneCorpseVariety) is not { Supported: true } variety) return null;
        int count = Math.Clamp(gem.Stats.GetValueOrDefault(Stat.Of("desecrate_number_of_corpses_to_create"), 5), 1, 10);
        int maximum = Math.Clamp(gem.Stats.GetValueOrDefault(Stat.DesecrateMaximumNumberOfCorpses, 10), 1, 20);
        byte level = (byte)Math.Clamp(gem.Stats.GetValueOrDefault(Stat.UnearthBaseCorpseLevel, 80), 1, 100);
        int corpseLifePlusPct = ActorScale.Saturate((long)gem.Stats.GetValueOrDefault(Stat.MaximumLifePlusPctForCorpsesYouCreate)
            + CharacterPlayerStats(player).GetValueOrDefault(Stat.MaximumLifePlusPctForCorpsesYouCreate));
        return () => ctx.Enqueue(async () =>
        {
            if (!current()) return;
            if (!CrucibleBoneCorpses.TryGetValue(player, out var corpseState) || !ReferenceEquals(corpseState.Area, player.Area))
            {
                corpseState = new CrucibleBoneCorpseState(player.Area);
                CrucibleBoneCorpses.AddOrUpdate(player, corpseState);
            }
            var queue = corpseState.Corpses;
            var rng = AreaRng(player);
            for (int i = 0; i < count && current(); i++)
            {
                (int X, int Y) pos = i == 0 ? centre : (centre.X + rng.Next(-5, 6), centre.Y + rng.Next(-5, 6));
                if (!player.Layout.WalkableFor(pos.X, pos.Y, 0)) pos = centre;
                if (!player.Layout.WalkableFor(pos.X, pos.Y, 0)) continue;
                await SpawnSkillCorpse(player, variety, level, pos, queue, maximum,
                    () => ctx.Session.Active && player.PlayerLife > 0, MonsterPlacement.Established,
                    lifePlusPct: corpseLifePlusPct);
            }
        });
    }
}
