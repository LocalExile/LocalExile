using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    static readonly (uint CountStat, string Body, int Variants)[] VaalSkeletonGroups =
    [
        (Stat.NumberOfMeleeSkeletonsToSummon, "Melee", 2),
        (Stat.NumberOfArcherSkeletonsToSummon, "Ranged", 2),
        (Stat.NumberOfMageSkeletonsToSummon, "Spellcaster", 3),
        (Stat.NumberOfLeaderSkeletonsToSummon, "General", 4),
    ];

    static string VaalSkeletonVariety(string body, int variant) =>
        $"Metadata/Monsters/RaisedSkeletons/RaisedSkeleton{body}{variant}Army";

    static bool IsVaalMinion(string? effect) => effect is "VaalSummonSkeletons" or "VaalAbsolution" or "VaalDomination" or "VaalAnimateWeapon";

    static bool VaalMinionTotem(string? effect) => effect is "VaalSummonSkeletons" or "VaalAnimateWeapon";

    static Dictionary<uint, int> MergeSummonStats(IReadOnlyDictionary<uint,int> source, IReadOnlyDictionary<uint,int> retained)
    {
        var result = new Dictionary<uint,int>(source);
        foreach (var (key,value) in retained) result[key] = result.GetValueOrDefault(key) + value;
        return result;
    }

    static string? VaalMinionProxyDisabled(Player player, int effect, ushort? source)
    {
        if (!IsVaalMinion(SkillsFor(player).EffectId(effect)) || source is not ushort skill) return null;
        var gem = SupportedSkill(player, skill);
        if (gem.Effect != effect) return null;
        string? id = SkillsFor(player).EffectId(effect);
        bool placed = PlacedKind(gem) is not (false, false);
        bool totem = GolemStat(gem.Stats, Stat.IsTotem) != 0;
        if (placed && (id != "VaalSummonSkeletons" || totem) || totem && !VaalMinionTotem(id))
            return "This Vaal minion skill has no executor for the linked proxy";
        return null;
    }

    static bool SameSummonGem(Player player, GolemState.Golem minion, SupportedGem vaal)
    {
        var regular = SupportedSkill(player,minion.Source);
        return regular.SourceGem is not null && vaal.SourceGem is not null && regular.Host == vaal.Host
            && (minion.SourceIdentity is null || ReferenceEquals(minion.SourceIdentity, PlayerInventories.GemIdentity(regular.SourceGem)))
            && ReferenceEquals(PlayerInventories.GemIdentity(regular.SourceGem), PlayerInventories.GemIdentity(vaal.SourceGem));
    }

    static (GolemState.Golem? Body, GolemState.Golem? Refresh, string Family, int Limit) VaalAscension(Player player, SupportedGem gem, uint target = 0)
    {
        bool absolution = SkillsFor(player).EffectId(gem.Effect) == "VaalAbsolution";
        string regular = absolution ? "Absolution" : "Dominating";
        string family = absolution ? "VaalAbsolution" : "VaalDomination";
        int limit = GolemStat(gem.Stats, absolution ? Stat.DisplayMaxUpgradedSentinelsOfAbsolution : Stat.DisplayMaxUpgradedSentinelsOfDominance);
        var playerStats = CharacterPlayerStats(player);
        int PlayerStat(uint key) => GolemStat(playerStats, key);
        string cap = absolution ? "absolution_sentinels" : "dominated_monsters";
        limit = SupportedMinionLimit(ApplyDarkMonarchLimit(Math.Clamp(limit + PlayerStat(Stat.Of("base_max_number_of_vaal_" + cap))
            + PlayerStat(Stat.Of("max_number_of_vaal_" + cap)), 0, 200), PlayerStat, family), gem.Stats);
        double now = AreaTime(player);
        var living = player.Summons.Fighters.Values.Where(g => LivingSummonAt(player, g, now));
        var ascended = living.Where(g => g.Definition.Kind == family).ToArray();
        // The ascended limit belongs to the character; an unascended body still comes from this gem.
        if (ascended.Length >= limit)
        {
            var refresh = ascended.FirstOrDefault(g => g.Id == target && SameSummonGem(player, g, gem))
                ?? ascended.MinBy(g => player.Summons.Until.GetValueOrDefault(g.Id, double.PositiveInfinity));
            return (null, refresh, family, limit);
        }
        var body = living.Where(g => absolution ? g.Definition.Kind == regular
                : g.Definition.Kind.StartsWith(regular, StringComparison.Ordinal))
            .OrderByDescending(g => g.Id == target)
            .ThenByDescending(g => absolution ? MonsterRarity.Normal : g.Monster.Rarity)
            .FirstOrDefault(g => SameSummonGem(player, g, gem));
        return (body, null, family, limit);
    }

    internal static long VaalMinionRosterToken(Player player)
    {
        double now = AreaTime(player);
        long token = TokenSeed;
        int count = 0;
        foreach (var minion in player.Summons.Fighters.Values)
            if (LivingSummonAt(player, minion, now))
            {
                token = TokenMix(token, minion.Id);
                token = TokenMix(token, (uint)StringComparer.Ordinal.GetHashCode(minion.Definition.Kind));
                count++;
            }
        return TokenMix(token, count);
    }

    static bool VaalMinionAvailable(Player player, ushort source)
    {
        if (SkillDynamic.Tracker is not null)
            SkillDynamic.Record(SkillDynamicKey.VaalMinionRoster, VaalMinionRosterToken(player));
        return VaalMinionTargetAvailable(player, source, 0);
    }

    static bool VaalMinionTargetAvailable(Player player, ushort source, uint target)
    {
        var gem = SupportedSkill(player, source);
        string? effect = SkillsFor(player).EffectId(gem.Effect);
        if (effect is not ("VaalAbsolution" or "VaalDomination")) return true;
        if (!VaalMinionTargetMatches(player, gem, effect == "VaalAbsolution", target)) return false;
        var plan = VaalAscension(player, gem, target);
        return plan.Limit > 0 && (plan.Body is not null || plan.Refresh is not null);
    }

    static bool VaalMinionTargetMatches(Player player, SupportedGem gem, bool absolution, uint target)
    {
        if (target == 0 || target == player.Id) return true;
        if (!player.Summons.Fighters.TryGetValue(target, out var minion) || !LivingSummonAt(player, minion, AreaTime(player))
            || !SameSummonGem(player, minion, gem)) return false;
        return absolution ? minion.Definition.Kind is "Absolution" or "VaalAbsolution"
            : minion.Definition.Kind.StartsWith("Dominating", StringComparison.Ordinal) || minion.Definition.Kind == "VaalDomination";
    }

    internal static async Task<bool> ReleaseVaalMinions(Player player, ushort source, (int X,int Y) aim, Func<bool> current, uint target = 0)
    {
        var gem = SupportedSkill(player, source);
        bool Live() => current() && SameTriggerSource(gem, SupportedSkill(player, source));
        string? effect = SkillsFor(player).EffectId(gem.Effect);
        if (!gem.RequirementsMet || !IsVaalMinion(effect)
            || VaalMinionProxyDisabled(player, gem.Effect, source) is not null || !Live()) return false;
        if (effect == "VaalAnimateWeapon")
            return await ReleaseVaalWeapons(player, source, gem, aim, Live);
        double now = AreaTime(player);
        double duration = SkillDurationModifiers.Seconds(GolemStat(gem.Stats, Stat.BaseSkillEffectDuration),
            n => GolemStat(CharacterPlayerStats(player), n), n => GolemStat(gem.Stats, n), DurationKinds(player, gem.Effect));
        if (effect == "VaalSummonSkeletons")
        {
            var definition=SummonData.Find("VaalSummonSkeletons")!;
            duration = SummonDuration(player, definition, gem);
            int limit = SummonLimit(player, definition, gem);
            if (limit <= 0) return false;
            int spawned = 0;
            foreach (var (stat,body,variants) in VaalSkeletonGroups)
                for (int i=0;i<Math.Clamp(GolemStat(gem.Stats,stat),0,200)&&spawned<limit&&Live();i++)
                {
                    int variant = AreaRng(player).Next(1, variants + 1);
                    string path = ResolveVaalSkeletonArmyCosmeticVariety(player, source, body, variant)
                        ?? VaalSkeletonVariety(body, variant);
                    if (await SummonFighter(player,source,definition,aim,restoredVariety:path,
                        current:Live,remaining:duration,triggered:true)==0) return false;
                    spawned++;
                }
            return true;
        }
        if (!VaalMinionTargetMatches(player, gem, effect == "VaalAbsolution", target)) return false;
        var plan = VaalAscension(player, gem, target);
        if (plan.Limit<=0) return false;
        if (plan.Refresh is { } refreshed)
        {
            if (!Live() || !GolemCurrent(player, refreshed) || !LivingSummonAt(player, refreshed, now)) return false;
            player.Summons.Until[refreshed.Id]=now+duration;
            SkillDynamic.MarkChanged(player, SkillDynamicKey.VaalMinionRoster);
            foreach(var m in player.Minions.All.Where(m=>m.Id==refreshed.Id)) m.Until=now+duration;
            return true;
        }
        if (plan.Body is not { } old) return false;
        var regular=SupportedSkill(player,old.Source);
        string vaalVariety = plan.Family == "VaalAbsolution"
            ? Art.MonsterVariety("vaal_absolution_blast", SkillArtVariation(player, GemSkillEffects(player).FirstOrDefault(g => g.Id == source).Gem)) is { } vaalMtx && Monsters.Find(vaalMtx) is { Supported: true }
                ? vaalMtx : "Metadata/Monsters/TemplarJudge/AbsolutionTemplarJudgeVaal"
            : "Metadata/Monsters/Axis/AxisEliteSoldierDominatingBlowVaal";
        var definitionVaal=new SummonCatalog.Definition(SkillsFor(player).EffectId(regular.Effect)!,plan.Family,
            vaalVariety,
            plan.Family=="VaalAbsolution" ? Stat.BaseMaxNumberOfVaalAbsolutionSentinels : Stat.BaseMaxNumberOfVaalDominatedMonsters, 0);
        var upgrade=new Dictionary<uint,int>();
        foreach(uint name in new[]{Stat.VaalUpgradeMinionDamagePlusPctFinal,Stat.VaalUpgradeMinionDamageTakenPlusPctFinal})
            upgrade[name]=GolemStat(gem.Stats,name);
        return await SummonFighterCore(player,old.Source,definitionVaal,old.Monster.Walk.Position(now),
            current:()=>current()&&GolemCurrent(player,old)&&!old.Monster.Dead&&SameTriggerSource(gem,SupportedSkill(player,source)),
            remaining:duration,replacingOld:old,triggered:true,
            inheritedMods:old.InheritedMods,rarity:old.Monster.Rarity,retainedStats:upgrade)!=0;
    }
}
