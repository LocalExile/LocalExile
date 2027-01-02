using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const ushort PhantasmalMightBuff = 1472;

    static bool PhantasmGrantsMight(Player player, GolemState.Golem fighter, double now, out double until)
    {
        until = 0;
        return fighter.Definition.Kind == "Phantasm" && fighter.Monster.Life > 0 && !fighter.Monster.Dead
            && player.Summons.Until.TryGetValue(fighter.Id, out until) && now < until;
    }

    static void PresentPhantasmalMightLocked(Player player, GolemState.Golem fighter,
        IReadOnlyDictionary<uint, int> owner, double now)
    {
        if (fighter.Definition.Kind != "Phantasm") return;
        if (GolemStat(owner, Stat.SummonedPhantasmsGrantBuff) <= 0 || !PhantasmGrantsMight(player, fighter, now, out _))
        {
            player.Area.Buffs.Clear(player.Id, PhantasmalMightBuff, fighter.Id);
            return;
        }
        player.Area.Buffs.Keep(player.Id, new(PhantasmalMightBuff, fighter.Id, Values:
        [
            (uint)Math.Max(0, GolemStat(fighter.Own, Stat.PhantasmMinimumAddedPhysicalDamageToGrant)),
            (uint)Math.Max(0, GolemStat(fighter.Own, Stat.PhantasmMaximumAddedPhysicalDamageToGrant))
        ]));
    }

    static string SummonSupportStamp(SupportedGem gem, bool livingLightning = false)
    {
        var supports = livingLightning ? gem.Supports.Concat(gem.LivingLightningSupports) : gem.Supports;
        return string.Join(";", supports.Select(s => $"{s.Gem.Effect}:{s.Gem.Level}:{s.Gem.Quality}:{s.Gem.Socket}"));
    }

    static SummonCatalog.Definition PhantasmDefinition(string effect) => new(effect, "Phantasm",
        "Metadata/Monsters/SummonedPhantasm/SummonedPhantasm", Stat.BaseNumberOfSupportGhostsAllowed, 0);

    static bool IsPhantasmSupport(string effect) =>
        effect is "SupportSummonPhantasm" or "SupportSummonPhantasmRoyale";

    static SupportedGem PhantasmGem(Player player, SupportedGem source)
    {
        if (source.WornGrant is { } item && TriggeredItemMinion(item) == ItemSoulwrestPhantasm)
            return source with { Stats = new Dictionary<uint, int>(source.Stats)
            {
                [Stat.BaseDisplayMinionActorLevel] = SkillsFor(player).PlayerLevelReq(source.Effect, source.Level),
            } };
        var support = source.Supports.FirstOrDefault(s => IsPhantasmSupport(s.Effect.Id));
        var stats = new Dictionary<uint, int>(source.Stats);
        void Set(uint name, int value) { if (name is var key) stats[key] = value; }
        const uint minionDamage = Stat.ActiveSkillMinionDamagePlusPctFinal;
        if (SkillsFor(player).EffectStats(source.Effect, source.Level, source.Quality)
            .Any(stat => stat.Item1 == minionDamage && stat.Item2 != 0))
        {
            stats.Remove(minionDamage);
            double multiplier = 1;
            foreach (var link in source.Supports)
                multiplier *= 1 + link.Stats.Where(stat => stat.Key == minionDamage).Sum(stat => stat.Value) / 100d;
            if (multiplier != 1) Set(minionDamage, (int)Math.Round(100 * (multiplier - 1)));
        }
        Set(Stat.BaseSkillEffectDuration, GolemStat(stats, Stat.SupportGhostBaseDuration));
        Set(Stat.BaseDisplayMinionActorLevel, support is null ? 0 : SkillsFor(player).PlayerLevelReq(support.Gem.Effect, support.Gem.Level));
        return source with { Stats = stats };
    }

    internal static void PhantasmsOnHitLocked(Player player, SpawnedMonster victim, ushort source, double now,
        Random random, GolemState.Golem? minion = null, IReadOnlyDictionary<uint, int>? skill = null,
        bool killingBlow = true)
    {
        if (source == 0 || player.PlayerLife == 0 || !victim.Hostile || minion?.Definition.Kind == "Phantasm"
            || minion?.Monster.Effects[Stat.CannotSpawnSupportGhosts] > 0) return;
        bool rareOrUnique = victim.Rarity is MonsterRarity.Rare or MonsterRarity.Unique;
        bool killed = killingBlow && (victim.Dead || victim.Life == 0);
        if (!rareOrUnique && !killed) return;
        var knownStats = minion?.Own ?? skill;
        if (knownStats is not null
            && (!rareOrUnique || GolemStat(knownStats, Stat.ChanceToSummonSupportGhostOnHittingRareOrUniquePct) <= 0)
            && (!killed || GolemStat(knownStats, Stat.ChanceToSummonSupportGhostOnKillingBlowPct) <= 0)) return;
        var gem = SupportedSkill(player, source);
        if (!gem.RequirementsMet || !gem.Supports.Any(s => IsPhantasmSupport(s.Effect.Id))) return;
        uint targetId = 0;
        bool found = false;
        foreach (var entry in player.Area.Monsters)
            if (ReferenceEquals(entry.Value, victim)) { targetId = entry.Key; found = true; break; }
        if (!found) return;
        void Roll(uint stat)
        {
            int chance = GolemStat(gem.Stats, stat);
            if (chance > 0 && random.Next(100) < chance)
                player.Summons.HitSummons.Add(new(targetId, victim, source, gem.Effect, gem.SourceGem, false,
                    "Phantasm", SummonSupportStamp(gem)) { WornGrant = gem.WornGrant });
        }
        if (rareOrUnique)
            Roll(Stat.ChanceToSummonSupportGhostOnHittingRareOrUniquePct);
        if (killed) Roll(Stat.ChanceToSummonSupportGhostOnKillingBlowPct);
    }
}
