public static partial class Game
{
    const string QueensHungerTrigger = "TriggerRandomOfferingSkillUnique__1";
    const string QueensHungerFlesh = "TriggerBoneOfferingSkillUnique__1__";
    const string QueensHungerSpirit = "TriggerSpiritOfferingSkillUnique__1";
    const int QueensHungerIntervalMs = 5_000;

    static readonly IReadOnlyDictionary<string, string[]> QueensHungerLinkedGrants = new Dictionary<string, string[]>
    {
        [QueensHungerTrigger] = [QueensHungerFlesh, QueensHungerSpirit],
    };

    // The current stat sets mark these effects with triggered_by_item_buff values 1, 2 and 3.
    static readonly (string Effect, string Mod, string Offering)[] QueensHungerSequence =
    [
        ("BoneOfferingTriggeredUnique", QueensHungerTrigger, "BoneOffering"),
        ("FleshOfferingTriggeredUnique", QueensHungerFlesh, "FleshOffering"),
        ("SpiritOfferingTriggeredUnique", QueensHungerSpirit, "SpiritOffering"),
    ];

    sealed class QueensHungerTimer(uint host)
    {
        public readonly uint Host = host;
        public int NextOffering;
    }

    static readonly RuleTable<PlayerUpdatesState, QueensHungerTimer> QueensHungerTimers = new();

    static bool IsQueensHungerOffering(WornGrantedSkills.Grant grant)
    {
        foreach (var (effect, mod, _) in QueensHungerSequence)
            if (grant.EffectId == effect && grant.ModId == mod) return true;
        return false;
    }

    static void ReconcileQueensHungerLocked(Player player)
    {
        if (player.PlayerUpdatesState is not PlayerUpdatesState updates || !PlayerUpdatesCurrent(player, updates)) return;
        var body = ItemsOf(player).Items(PlayerInventories.BodyArmour).FirstOrDefault();
        if (body is not null)
        {
            foreach (var mod in ItemModStats.AllMods(body.Item))
            {
                if (ItemsFor(player).Mods.ByHash(mod.Hash)?.Id != QueensHungerTrigger) continue;
                if (QueensHungerTimers.TryGetValue(updates, out var running) && running.Host == body.Id) return;
                var timer = new QueensHungerTimer(body.Id);
                QueensHungerTimers.AddOrUpdate(updates, timer);
                EveryAsPlayer(player, QueensHungerIntervalMs,
                    () => PlayerUpdatesCurrent(player, updates)
                        && QueensHungerTimers.TryGetValue(updates, out var current) && current == timer,
                    p => TriggerQueensHunger(p, updates, timer));
                return;
            }
        }
        QueensHungerTimers.Remove(updates);
    }

    static async Task TriggerQueensHunger(Player player, PlayerUpdatesState updates, QueensHungerTimer timer)
    {
        uint mana, life;
        using (ProjectileMutation(player, advance: false))
        {
            if (!PlayerUpdatesCurrent(player, updates)
                || !QueensHungerTimers.TryGetValue(updates, out var current) || current != timer
                || player.PendingTransfer is not null || player.PlayerLife == 0 || InTown(player)) return;
            var (effect, mod, offering) = QueensHungerSequence[timer.NextOffering];
            var source = PlayerSkillSourcesLocked(player).FirstOrDefault(s => s.Active
                && s.WornGrant is { } grant && grant.Host == timer.Host && grant.EffectId == effect && grant.ModId == mod);
            if (source is null) return;
            var gem = SupportedSkill(player, source.Id);
            if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null
                || gem.Supports.Any(s => s.Effect.Added.Contains(36))) return;

            timer.NextOffering = (timer.NextOffering + 1) % QueensHungerSequence.Length;
            double now = AreaTime(player);
            var aim = player.Walk.Position(now);
            var stats = CharacterPlayerStats(player);
            bool livingZombies = GolemStat(stats, Stat.RaisedZombiesAreUsableAsCorpsesWhenAlive) > 0;
            bool minionSkill = SkillsFor(player).HasType(gem.Effect, "Minion");
            bool cannotUseSpectreCorpses = GolemStat(gem.Stats, Stat.CannotUseSpectreCorpses) != 0;
            var corpse = FindOfferingCorpse(player, aim, now, OfferingRadius(player, gem), livingZombies, minionSkill, cannotUseSpectreCorpses);
            if (corpse is null && GolemStat(stats, Stat.OfferingSkillsDoNotRequireCorpses) == 0) return;
            if (!PayMana(player, source.Id, out mana, out life, 100, triggered: true)) return;
            if (!StartOfferingLocked(player, source.Id, gem, offering, aim, corpse?.ObjectId ?? 0, now)) return;
        }
        if (mana > 0 || life > 0)
            await SendSkillCost(player, life, $"The Queen's Hunger offering cost {mana} mana, {life} life");
    }
}
