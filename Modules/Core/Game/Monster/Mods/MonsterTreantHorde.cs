using GameServer.Core.Protocol.Instance;

// The rare monster modifier Treant Horde (MonsterModTreantHorde, "Treant-Protected"; Mods.dat row 33182):
//   - rare_pack_minions_are_replaced_with_saplings: the rare's pack minions (the Normal members of its pack, MonsterPacks
//     AddPack) are TwigMonsterArchnemesis (MonsterVarieties row 9601). The rare's mods are rolled when the area's
//     population is planned (TreantHordeMods), so its minions are placed as saplings and never swapped after they appear.
//   - damage_removed_from_pack_minions_before_life_or_es_% (50): that share of each hit on the rare is taken from the life
//     of its living pack minions first, in equal parts, each at most its life; what they cannot take stays with the rare.
public static partial class Game
{
    const int TreantSaplingRow = 9601;

    /// <summary>Rolls the mods of every rare that leads a planned pack (those <paramref name="given"/> has none for) and
    /// turns the Normal members of each pack whose rare has Treant Horde into saplings, in <paramref name="population"/>.
    /// Returns the rolled mods, for the spawn and the held-back record to keep.</summary>
    static Dictionary<AreaPopulation.Spawn, MonsterModSet>? TreantHordeMods(Player player, List<AreaPopulation.Spawn> population,
        byte level, Func<AreaPopulation.Spawn, MonsterModSet?> given)
    {
        if (MonsterModRolls.Mods.ById("MonsterModTreantHorde") is not { } horde
            || Monsters.Find(TreantSaplingRow) is null) return null;
        Dictionary<AreaPopulation.Spawn, MonsterModSet>? rolled = null;
        HashSet<int>? packs = null;
        foreach (var spawn in population)
        {
            if (spawn.Rarity != MonsterRarity.Rare || spawn.PackId == 0 || spawn.AdditionalSource == MapStatMonsters.TricksterSource) continue;
            var mods = given(spawn);
            byte ownLevel = UniqueMapFloors.LevelAt(player, level, spawn.X);
            // Below the mod's minimum level, leave this rare unrolled until its first spawn. ownLevel is never below
            // level, so an area that reaches the mod's level rolls every rare. Given mods are what the rare spawns with
            // (a mirrored group's were rolled in its first spawn's room), so the saplings follow them.
            if (mods is null && ownLevel >= horde.Level)
            {
                mods = MonsterModsFor(player, Monsters.Find(spawn.Variety)!,
                    ownLevel, MonsterRarity.Rare, null, alone: false);
                (rolled ??= [])[spawn] = mods;
            }
            if (mods is null) continue;
            if (mods.Effects[Stat.RarePackMinionsAreReplacedWithSaplings] > 0) (packs ??= []).Add(spawn.PackId);
        }
        if (packs is not null)
            for (int i = 0; i < population.Count; i++)
                if (population[i] is { Rarity: MonsterRarity.Normal } member && packs.Contains(member.PackId) && given(member) is null)
                    population[i] = member with { Variety = TreantSaplingRow };
        return rolled;
    }

    /// <summary>The share of a hit on <paramref name="rare"/> that its living pack minions take on their life first
    /// (damage_removed_from_pack_minions_before_life_or_es_%). Returns the damage the rare keeps; its chaos part shrinks in
    /// the same measure.</summary>
    static int ShareHitWithPackMinionsLocked(Player player, SpawnedMonster rare, int damage, ref int chaos, double now,
        in Cull cull = default, bool byMinion = false, bool byTotem = false)
    {
        if (damage <= 0 || rare.Rarity != MonsterRarity.Rare || rare.PackId == 0 || !rare.Hostile) return damage;
        int percent = rare.Effects[Stat.DamageRemovedFromPackMinionsBeforeLifeOrEsPct];
        if (percent <= 0 || rare.Invulnerable || rare.Effects.BaseCannotBeDamaged) return damage;
        int share = (int)((long)damage * Math.Min(100, percent) / 100);
        if (share <= 0) return damage;
        List<(uint Id, SpawnedMonster Monster)>? minions = null;
        foreach (var (id, m) in player.Area.Monsters)
            if (!ReferenceEquals(m, rare) && m.PackId == rare.PackId && m.Hostile && m.Rarity == MonsterRarity.Normal
                && !m.Dead && m.Life > 0 && !m.Invulnerable && !m.Effects.BaseCannotBeDamaged)
                (minions ??= []).Add((id, m));
        if (minions is null) return damage;
        int each = share / minions.Count, rest = share % minions.Count, taken = 0;
        for (int i = 0; i < minions.Count; i++)
        {
            var (id, minion) = minions[i];
            uint before = minion.Life;
            long available = cull.PreventsKill(minion, now) ? before - 1L : before;
            int part = (int)Math.Min(each + (i < rest ? 1 : 0), available);
            if (part <= 0) continue;
            TakePackMinionShareLocked(player, id, minion, part, now, byMinion, byTotem);
            taken += (int)(before - minion.Life);
        }
        if (taken == 0) return damage;
        int kept = damage - taken;
        chaos = (int)((long)Math.Clamp(chaos, 0, damage) * kept / damage);
        return kept;
    }

    static void TakePackMinionShareLocked(Player player, uint id, SpawnedMonster minion, int lifeDamage, double now, bool byMinion, bool byTotem)
    {
        uint before = minion.Life;
        bool stageStarts;
        using (new FloorDamageScope(
            byMinion || byTotem ? FloorDamageSource.Proxy(player) : FloorDamageSource.Direct(player)))
            (minion.Life, stageStarts) = TakeOwnerDamageLocked(player, minion, lifeDamage);
        if (minion.Kit.Count > 0) BossKits.TakeDamage(minion, (long)before - minion.Life);
        if (stageStarts) CommitBossStage(player, id, minion, now);
        if (minion.Life != 0) return;
        if (byTotem) TotemKillLocked(minion, 0);
        else if (byMinion) OwnedKillLocked(minion, 0);
        minion.Overkill = 0;
        minion.Aggro = false;
        minion.Dead = true;
        CleanupDeadMonsterLocked(player.Area, id, minion);
        CollectVaalSoulAtDeathLocked(player, minion);
        SetStats(player, id, [(Stat.HideMiniLifeBar, 1), (Stat.IsDead, 1)]);
        EndDot(player, id, ref minion.Poisons.Buff, minion.Poisons.BuffSource);
        player.KillShares.Enqueue(_ => MonsterKilled(player, id, minion, byMinion: byMinion || byTotem, byHit: false));
    }
}
