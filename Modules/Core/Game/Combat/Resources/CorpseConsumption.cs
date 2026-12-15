using GameServer.Core.World;

/// <summary>Killing-blow corpse consumption: the Kitava Heart Eater tattoo's "Killing Blows have X% chance to Consume
/// Corpses to recover 10% of Maximum Life" (the roll and the life share) and Devour Support's corpse (whose recovery
/// follows a successful consumption). Consuming the corpse also takes it from summoning, explosions and warcries
/// (SpawnedMonster.CorpseConsumed), and records the consumed-corpse recently event the conditional items read.</summary>
static partial class Game
{
    static readonly string[] CorpseLifeInputs = ["max_life", "pct"];

    internal const uint CorpseKillChance = Stat.KillingBlowConsumesCorpseRestore10PctLifeChancePct;
    internal const int CorpseKillLifePct = 10;

    static bool ExorcisesOnKill(Player player, SpawnedMonster corpse) => corpse.CursedAtDeath
        && CanDestroyCorpse(player, corpse) && CharacterPlayerStats(player).GetValueOrDefault(Stat.CursedEnemiesAreExorcisedOnKill) != 0;

    /// <summary>A corpse the player consumed (a warcry, Devour, a raise or offering): an ignited one counts for
    /// Cinderswallow Urn's "Recharges X Charges when you Consume an Ignited corpse", which the flask-charge loop pays
    /// (RunFlaskChargeRegen). Only ignites still present at consumption count. In the area's frame.</summary>
    internal static void NoteCorpseConsumedLocked(Player player, SpawnedMonster corpse)
    {
        if (corpse.Ignites.IgnitedAt(ProjectileWorldTime(player))) { Interlocked.Increment(ref player.IgnitedCorpsesConsumed); PresentStats(player); }
        double now = AreaTime(player);
        player.RecentEvents.RecordAmount(StatConditions.ConsumedCorpse, now);
        QueueSoulwrestPhantasmLocked(player, corpse, now);
        NoteNecromancerCorpseConsumedLocked(player, now);
        ApplyJewelRound5CorpseConsumedRecoveryLocked(player, CharacterPlayerStats(player));
    }

    /// <summary>The killing blow's corpse consumption: true when the corpse was consumed (the caller removes the corpse
    /// object). A corpse the engine cannot use (Warcries.IsCorpse: a shattered, already consumed or corpse-unusable
    /// monster) is not consumed, and the roll happens before the corpse is taken. Call in the area's frame: the
    /// corpse leaves conn.Monsters and the life change uses that lock.</summary>
    internal static bool ConsumeCorpseOnKillLocked(Player player, uint id, SpawnedMonster m, double now)
    {
        if (player.PlayerLife == 0 || m.Ailments.Shattered || !IsCorpse(m)) return false;
        var playerStats = CharacterPlayerStats(player);
        int chance = CorpseKillChance is var key ? playerStats.GetValueOrDefault(key) : 0;
        if (!RandomRolls.Chance(chance, 100, AreaRng(player))) return false;
        m.CorpseConsumed = true;
        NoteCorpseConsumedLocked(player, m);
        player.Area.Monsters.Remove(id);
        player.RecentEvents.Record(StatConditions.ConsumedCorpse, now);
        if (LifeRecovery.NonLeechBlocked(key => playerStats.GetValueOrDefault(key))) return true;
        var session = LeechOf(player);
        uint before = player.PlayerLife;
        player.PlayerLife = PetrifiedBlood.RecoverLife(player, before,
            player.PlayerMaxLife * (long)CorpseKillLifePct / 100, ref session.LifeInstantCarry);
        session.InstantLifeChanged |= before != player.PlayerLife;
        return true;
    }

    static double RecoveryMasteryConsumeNearbyCorpseLocked(Player player, double now, Func<uint, int> get)
    {
        if (!player.Area.HasDeadMonsters) return 0;
        var session = ProjectilesFor(player);
        if (!session.Active) return 0;
        const int radius = 50;
        var at = player.Walk.Position(now);
        double bestDistance = radius;
        uint bestId = uint.MaxValue;
        SpawnedMonster? best = null;
        foreach (var (id, corpse) in player.Area.SyncDeadMonsters())
        {
            if (!IsCorpse(corpse) || IsSpectreCorpse(corpse) || corpse.Ailments.Shattered
                || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), corpse))
                continue;
            double distance = Dist(corpse.Walk.Position(now), at);
            if (distance > bestDistance || distance == bestDistance && id >= bestId) continue;
            bestDistance = distance;
            bestId = id;
            best = corpse;
        }
        if (best is null) return 0;
        session.ConsumeSpellCorpse(bestId, best, now);
        if (LifeRecovery.NonLeechBlocked(get)) return 0;
        int pct = get(Stat.ConsumeNearbyCorpseEvery3SecondsToRecoverPctMaximumLife);
        double code = player.PlayerMaxLife * (double)pct / 100;
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("corpse_mastery_life_recovery", code, CorpseLifeInputs, [player.PlayerMaxLife, pct], LeagueFor(player));
    }

    static void TotemDevourOnKillLocked(SpawnedMonster corpse, IReadOnlyDictionary<uint, int> skill)
    {
        if ((skill.GetValueOrDefault(Stat.KillingBlowConsumesCorpseRestoreXLife) > 0
                || skill.GetValueOrDefault(Stat.KillingBlowConsumesCorpseRestoreXMana) > 0)
            && !corpse.Ailments.Shattered && IsCorpse(corpse))
            corpse.DevourCorpse = true;
    }

    /// <summary>The Devour-supported killing blow's corpse: true when it was consumed (the caller removes the corpse
    /// object). This takes the corpse from summoning, explosions and warcries, applies the support's life and mana
    /// recovery, and records the consumed-corpse recently event. A shattered or already
    /// consumed corpse is not consumed again. Call in the area's frame.</summary>
    internal static bool ConsumeDevouredCorpseLocked(Player player, uint id, SpawnedMonster m, double now, bool playerConsumes = true)
    {
        if (!m.DevourCorpse) return false;
        m.DevourCorpse = false;
        int soulChance = m.DevourSoulChancePerPower;
        m.DevourSoulChancePerPower = 0;
        (int life, int mana) = (m.DevourLife, m.DevourMana);
        m.DevourLife = m.DevourMana = 0;
        if (m.Ailments.Shattered || !IsCorpse(m)) return false;
        m.CorpseConsumed = true;
        player.Area.Monsters.Remove(id);
        if (playerConsumes)
        {
            if (player.PlayerLife > 0 && (life > 0 || mana > 0))
            {
                var recovery = LeechOf(player);
                uint oldLife = player.PlayerLife, oldMana = player.PlayerMana;
                if (life > 0 && !LifeRecovery.NonLeechBlocked(CharacterPlayerStats(player).GetValueOrDefault))
                    player.PlayerLife = PetrifiedBlood.RecoverLife(player, oldLife, life,
                        ref recovery.LifeInstantCarry);
                if (mana > 0 && !ManaRecoveryBlocked(player, now))
                    player.PlayerMana = (uint)Math.Min(UnreservedMana(player), (long)player.PlayerMana + mana);
                recovery.InstantLifeChanged |= oldLife != player.PlayerLife;
                recovery.InstantManaChanged |= oldMana != player.PlayerMana;
            }
            NoteCorpseConsumedLocked(player, m);
            player.RecentEvents.Record(StatConditions.ConsumedCorpse, now);
            if (player.PlayerLife > 0 && RollDevouredSoul(player, m, soulChance))
                player.SoulEater.DevourSoul(AreaTime(player));
        }
        return true;
    }

    static bool RollDevouredSoul(Player player, SpawnedMonster corpse, int chancePerPower) =>
        chancePerPower > 0 && RandomRolls.Chance(
            ActorScale.Saturate((long)chancePerPower * WarcryPower(corpse.Rarity)), 1000, AreaRng(player));
}
