using GameServer.Core;

public static partial class Game
{
    const int BoneFeederThreshold = 10;
    const int BoneFeederCorpseReach = 3;
    const ushort BoneFeederAuraBuff = 2803;

    sealed record BoneFeederHex(string Effect, IReadOnlyDictionary<uint, int> Stats);

    static readonly (string Effect, string Variant)[] BoneFeederHexes =
    [
        ("Enfeeble", "AbyssalFiendEnfeebleAura"),
        ("TemporalChains", "AbyssalFiendTemporalChainsAura"),
        ("Punishment", "AbyssalFiendPunishmentAura"),
    ];
    static readonly IReadOnlyDictionary<uint, int> BoneFeederCasterStats = new Dictionary<uint, int>();
    static readonly RuleTable<SpawnedMonster, Dictionary<uint, double>> BoneFeederUnluckySources = new();

    static void TickBoneFeederFeeding(Player player, BoneFeedersState state, BoneFeeder feeder, int slot,
        (int X, int Y) ownerAt, double now)
    {
        if (feeder.AuraUntil != 0 && now >= feeder.AuraUntil) EndBoneFeederAura(player, feeder);
        if (now < feeder.NextScan || state.AuraRadius <= 0 || state.AuraSeconds <= 0) return;
        feeder.NextScan = now + .1;
        var at = feeder.Body.Walk.Position(now);
        var from = feeder.LastFeedingPosition ?? at;
        feeder.LastFeedingPosition = at;
        if (Dist(at, ownerAt) <= 110)
            EatBoneFeederCorpses(player, state, feeder, slot, from, at, now);
        if (feeder.AuraUntil > now) RefreshBoneFeederAura(player, state, feeder, at, now);
    }

    static void EatBoneFeederCorpses(Player player, BoneFeedersState state, BoneFeeder feeder, int slot,
        (int X, int Y) from, (int X, int Y) at, double now)
    {
        if (!player.Area.HasDeadMonsters) return;
        var session = ProjectilesFor(player);
        foreach (var (id, corpse) in player.Area.SyncDeadMonsters())
        {
            if (!corpse.Hostile || !IsCorpse(corpse) || corpse.Ailments.Shattered || IsSpectreCorpse(corpse)
                || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), corpse)
                || !BoneFeederTouchesCorpse(from, at, corpse.Walk.Position(now))) continue;
            session.ConsumeSpellCorpse(id, corpse, now, playerConsumes: false);
            if (++feeder.Eaten != BoneFeederThreshold) continue;
            feeder.Eaten = 0;
            EndBoneFeederAura(player, feeder);
            if (slot == 0)
            {
                var (effect, variant) = BoneFeederHexes[AreaRng(player).Next(BoneFeederHexes.Length)];
                var skills = SkillsFor(player);
                var stats = skills.EffectStats(skills.EffectRow(variant), 1);
                if (stats.Count == 0) continue;
                feeder.Hex = new(effect, stats.ToDictionary(stat => stat.Item1, stat => stat.Item2));
            }
            feeder.AuraUntil = now + state.AuraSeconds;
            player.Area.Buffs.Set(feeder.Id, new(BoneFeederAuraBuff, feeder.Id, U68: Buff.Seconds(state.AuraSeconds)));
        }
    }

    static bool BoneFeederTouchesCorpse((int X, int Y) from, (int X, int Y) to, (int X, int Y) corpse)
    {
        double dx = to.X - from.X, dy = to.Y - from.Y;
        double x = corpse.X - from.X, y = corpse.Y - from.Y;
        double lengthSquared = dx * dx + dy * dy;
        double t = lengthSquared == 0 ? 0 : Math.Clamp((x * dx + y * dy) / lengthSquared, 0, 1);
        x -= t * dx;
        y -= t * dy;
        return x * x + y * y <= BoneFeederCorpseReach * BoneFeederCorpseReach;
    }

    static void RefreshBoneFeederAura(Player player, BoneFeedersState state, BoneFeeder feeder, (int X, int Y) at, double now)
    {
        foreach (var (_, enemy) in player.Area.MonstersNear(at, state.AuraRadius))
        {
            if (enemy is not { Hostile: true, Dead: false, Life: > 0, WorldHidden: false }
                || Dist(enemy.Walk.Position(now), at) > state.AuraRadius) continue;
            if (feeder.Hex is { } hex)
            {
                if (!ApplyCurseDataLocked(player, enemy, 0, hex.Effect, hex.Stats, now, aura: true,
                    BoneFeederCasterStats, casterId: feeder.Id, ignoresLimit: true)) continue;
            }
            else if (!feeder.Covered.Contains(enemy))
                BoneFeederUnluckySources.GetOrCreateValue(enemy)[feeder.Id] = feeder.AuraUntil;
            feeder.Seen.Add(enemy);
        }
        foreach (var enemy in feeder.Covered)
            if (!feeder.Seen.Contains(enemy)) RemoveBoneFeederEffect(feeder, enemy, now);
        (feeder.Covered, feeder.Seen) = (feeder.Seen, feeder.Covered);
        feeder.Seen.Clear();
    }

    static void EndBoneFeederAura(Player player, BoneFeeder feeder)
    {
        if (feeder.AuraUntil == 0) return;
        foreach (var enemy in feeder.Covered) RemoveBoneFeederEffect(feeder, enemy, AreaTime(player));
        feeder.Covered.Clear();
        feeder.AuraUntil = 0;
        feeder.Hex = null;
        player.Area?.Buffs.Clear(feeder.Id, BoneFeederAuraBuff, feeder.Id);
    }

    static void RemoveBoneFeederEffect(BoneFeeder feeder, SpawnedMonster enemy, double now)
    {
        if (feeder.Hex is { } hex)
            RemoveEmittedHex(enemy, feeder.Id, hex.Effect, now);
        else if (BoneFeederUnluckySources.TryGetValue(enemy, out var sources))
        {
            sources.Remove(feeder.Id);
            if (sources.Count == 0) BoneFeederUnluckySources.Remove(enemy);
        }
    }

    internal static bool BoneFeederHitUnlucky(SpawnedMonster source, double now)
    {
        if (!BoneFeederUnluckySources.TryGetValue(source, out var deadlines)) return false;
        foreach (double deadline in deadlines.Values)
            if (deadline > now) return true;
        return false;
    }

    static int UnluckyDamageRolls(int rolls) => rolls > 0 ? 0 : Math.Min(-1, rolls);
}
