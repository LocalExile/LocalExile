using GameServer.Core;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

// Monster pack, leech/ignite promotion, and elemental beacon mods backed by client.db Stats & ArchnemesisMinionMod:
//   - MonsterModDamageLeechedAsLife (LifeLeechSpeedPlusPct), MonsterModApplyIgnite (IgniteDamagePlusPct)
//   - MonsterModUnionOfSouls (on-death pack scale & max life stacks)
//   - MonsterModStrongerMinions (pack leader minion +40% damage / +150% max life)
//   - MonsterModFlameBeacon / MonsterModFrostBeacon / MonsterModLightningBeacon (pack minion buff + delayed ArenaHazards blast)
public static partial class Game
{
    const string UnionOfSoulsStatsKey = "monster_union_of_souls";
    const string StrongerMinionsStatsKey = "monster_stronger_minions";
    const string BeaconMinionStatsKey = "monster_beacon_minion";

    const int UnionOfSoulsMaxStacks = 20;
    const double BeaconBlastDelaySeconds = 2.5;
    const int BeaconBlastRadius = 15;

    enum MonsterBeaconElement { None = 0, Fire = 1, Cold = 2, Lightning = 3 }

    static readonly IReadOnlyDictionary<uint, int> StrongerMinionsBuffStats = new Dictionary<uint, int>
    {
        [Stat.DamagePlusPct] = 40,
        [Stat.MaximumLifePlusPct] = 150,
    };

    static readonly IReadOnlyDictionary<uint, int> FlameBeaconMinionBuffStats = new Dictionary<uint, int>
    {
        [Stat.BasePhysicalDamagePctToConvertToFire] = 25,
        [Stat.FireDamagePlusPct] = 50,
        [Stat.BaseFireDamageResistancePct] = 40,
    };

    static readonly IReadOnlyDictionary<uint, int> FrostBeaconMinionBuffStats = new Dictionary<uint, int>
    {
        [Stat.BasePhysicalDamagePctToConvertToCold] = 25,
        [Stat.ColdDamagePlusPct] = 50,
        [Stat.BaseColdDamageResistancePct] = 40,
    };

    static readonly IReadOnlyDictionary<uint, int> LightningBeaconMinionBuffStats = new Dictionary<uint, int>
    {
        [Stat.BasePhysicalDamagePctToConvertToLightning] = 25,
        [Stat.LightningDamagePlusPct] = 50,
        [Stat.BaseLightningDamageResistancePct] = 40,
    };

    static volatile bool _packBeaconHashesLoaded;
    static ushort _strongerMinionsHash, _flameBeaconHash, _frostBeaconHash, _lightningBeaconHash;

    public static void LoadMonsterPackBeaconModData()
    {
        var catalog = MonsterModRolls?.Mods ?? Items?.Mods;
        if (catalog is null) return;
        ushort HashOf(string id) => catalog.ById(id)?.Hash ?? 0;
        _strongerMinionsHash = HashOf("MonsterModStrongerMinions");
        _flameBeaconHash = HashOf("MonsterModFlameBeacon");
        _frostBeaconHash = HashOf("MonsterModFrostBeacon");
        _lightningBeaconHash = HashOf("MonsterModLightningBeacon");
        _packBeaconHashesLoaded = true;
    }

    static void EnsurePackBeaconHashes()
    {
        if (!_packBeaconHashesLoaded) LoadMonsterPackBeaconModData();
    }

    static bool HasPackBeaconModHash(SpawnedMonster monster, ushort hash)
    {
        if (hash == 0) return false;
        var list = monster.Mods.Mods;
        for (int i = 0; i < list.Count; i++)
            if (list[i].Hash == hash) return true;
        return false;
    }

    static void ScaleMonsterLifeForMaxLifePctChange(SpawnedMonster monster, int oldLifePct, uint oldMax)
    {
        if (oldMax == 0) return;
        int newLifePct = monster.Effects[Stat.MaximumLifePlusPct];
        double oldFactor = Math.Max(0.01, 1.0 + oldLifePct / 100.0);
        double newFactor = Math.Max(0.01, 1.0 + newLifePct / 100.0);
        uint newMax = (uint)Math.Clamp(Math.Floor(oldMax * (newFactor / oldFactor)), 1, int.MaxValue);
        monster.MaxLife = newMax;
        monster.Life = (uint)Math.Clamp(Math.Round((double)monster.Life * newMax / oldMax), 1, newMax);
    }

    // -------------------------------------------------------------------------
    // 1. Union of Souls (MonsterModUnionOfSouls)
    // -------------------------------------------------------------------------

    sealed class UnionOfSoulsState { public int Stacks; }
    static readonly RuleTable<SpawnedMonster, UnionOfSoulsState> UnionOfSoulsStates = new();

    public static int ApplyUnionOfSoulsOnDeathLocked(GameArea area, uint deadId, SpawnedMonster dead)
    {
        if (!dead.Hostile || dead.PackId == 0) return 0;
        int scalePct = dead.Effects[Stat.ActorScalePlusPctGrantedToPackMembersOnDeath];
        int lifePct = dead.Effects[Stat.MaximumLifePlusPctGrantedToPackMembersOnDeath];
        if (scalePct <= 0 && lifePct <= 0) return 0;

        int updated = 0;
        foreach (var (allyId, ally) in area.Monsters)
        {
            if (allyId == deadId || !ally.Hostile || ally.Dead || ally.Life == 0 || ally.PackId != dead.PackId) continue;
            var state = UnionOfSoulsStates.GetOrCreateValue(ally);
            if (state.Stacks >= UnionOfSoulsMaxStacks) continue;
            state.Stacks++;

            int oldLifePct = ally.Effects[Stat.MaximumLifePlusPct];
            uint oldMax = ally.MaxLife;
            var stats = new Dictionary<uint, int>(2);
            if (scalePct > 0) stats[Stat.BaseActorScalePlusPct] = state.Stacks * scalePct;
            if (lifePct > 0) stats[Stat.MaximumLifePlusPct] = state.Stacks * lifePct;
            ally.SetTemporaryStats(UnionOfSoulsStatsKey, stats);
            ally.RebuildStats();
            if (lifePct > 0) ScaleMonsterLifeForMaxLifePctChange(ally, oldLifePct, oldMax);
            ally.PresentationChanged?.Invoke();
            updated++;
        }
        return updated;
    }

    // -------------------------------------------------------------------------
    // Soul Conduit queues revival from the kill commit so it works for player and minion kills alike.
    static readonly RuleTable<GameArea, Queue<(int X, int Y)>> SoulConduitDeaths = new();
    const int SoulConduitLimit = 30;
    // shortcut: radius is calibrated from nearby effects; use the measured radius when a retail trace is available.
    const int SoulConduitRadius = 60;

    public static void QueueSoulConduit(KillContext kill)
    {
        if (!kill.Monster.Hostile || kill.Monster.NoRewards
            || kill.Monster.Effects[Stat.MonsterRaisesAfterDeath] <= 0) return;
        var pending = SoulConduitDeaths.GetOrCreateValue(kill.Player.Area);
        lock (pending) pending.Enqueue(kill.At);
    }

    static bool SoulConduitCanRaise(SpawnedMonster corpse) =>
        corpse is { Hostile: true, Dead: true, Life: 0, CorpseConsumed: false, NoRewards: false,
            CreatedAsCorpse: false, TemporarilyAllied: false, Variety: { Supported: true } }
        && corpse.Rarity != MonsterRarity.Unique && !corpse.Ailments.Shattered && !IsSpectreCorpse(corpse)
        && (CorpseTypeAllowsUse(corpse) || corpse.Effects[Stat.MonsterRaisesAfterDeath] > 0);

    public static async Task TickSoulConduit(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused
            || !SoulConduitDeaths.TryGetValue(player.Area, out var pending) || !IsMonsterRunner(player)) return;
        (int X, int Y)[] deaths;
        lock (pending)
        {
            if (pending.Count == 0) return;
            deaths = [.. pending];
            pending.Clear();
        }
        var catalog = MonsterModRolls.Mods;
        if (catalog.ById("MonsterModSoulConduit") is not { } conduit
            || catalog.ById("MonsterNemesisApparition") is not { } apparition) return;
        var area = player.Area;
        foreach (var centre in deaths)
        {
            var now = AreaTime(player);
            (uint Id, SpawnedMonster Monster, (int X, int Y) At)[] corpses;
            using (ProjectileMutation(player))
                corpses = area.SyncDeadMonsters()
                    .Where(candidate => SoulConduitCanRaise(candidate.Monster) && !MapRevives(area, candidate.Id))
                    .Select(candidate => (candidate.Id, candidate.Monster, At: candidate.Monster.Walk.Position(now)))
                    .Select(candidate => (candidate.Id, candidate.Monster, candidate.At, Distance: Dist(candidate.At, centre)))
                    .Where(candidate => candidate.Distance <= SoulConduitRadius)
                    .OrderBy(candidate => candidate.Distance).ThenBy(candidate => candidate.Id)
                    .Take(SoulConduitLimit).Select(candidate => (candidate.Id, candidate.Monster, candidate.At)).ToArray();
            foreach (var (id, corpse, at) in corpses)
            {
                byte level = corpse.Level;
                var original = corpse.Mods;
                var appearance = new ItemMod(apparition.DefaultSection, apparition.Hash, [1]);
                var rolls = MonsterModRolls.Create([.. MapWisps.AffixesForRevival(original).Where(mod => mod.Hash != conduit.Hash),
                    appearance], original.NameWords, corpse.Rarity, level);
                bool ConsumeCorpse()
                {
                    if (!ReferenceEquals(player.Area, area) || !ReferenceEquals(area.Monsters.GetValueOrDefault(id), corpse)
                        || !SoulConduitCanRaise(corpse) || MapRevives(area, id)) return false;
                    corpse.CorpseConsumed = true;
                    return true;
                }
                uint revived = await SpawnPackMonster(0, player, corpse.Variety!, level, corpse.Rarity, at.X, at.Y,
                    log: false, alone: false, unrisen: false, mods: rolls, revivedFrom: original, ownedAdmission: ConsumeCorpse,
                    owned: (_, monster) => MonsterBrains.SetAggro(monster, true),
                    onAdmission: (raisedId, monster) =>
                    {
                        MarkRaised(area, id, raisedId); monster.NoRewards = true; monster.SpawnedBy = id;
                        KeepRevivalMarks(monster);
                    });
                if (revived != 0) await SendWorldRemoval(player, id, "Soul Conduit revives a corpse");
            }
        }
    }

    // 2. Stronger Minions (Baroness's) & Elemental Pack Beacons
    // -------------------------------------------------------------------------

    sealed class BeaconMinionTag { public MonsterBeaconElement Element; }
    sealed class PackLeaderIndex
    {
        public readonly Dictionary<int, SpawnedMonster> ByPack = [];
        public readonly Dictionary<uint, SpawnedMonster> BySummoner = [];
    }

    static readonly RuleTable<SpawnedMonster, BeaconMinionTag> BeaconMinionTags = new();
    static readonly RuleTable<GameArea, PackLeaderIndex> PackLeaderIndexes = new();

    static bool HasStrongerMinionsMod(SpawnedMonster monster)
    {
        EnsurePackBeaconHashes();
        return HasPackBeaconModHash(monster, _strongerMinionsHash);
    }

    static MonsterBeaconElement BeaconElementOf(SpawnedMonster monster)
    {
        EnsurePackBeaconHashes();
        if (HasPackBeaconModHash(monster, _flameBeaconHash)) return MonsterBeaconElement.Fire;
        if (HasPackBeaconModHash(monster, _frostBeaconHash)) return MonsterBeaconElement.Cold;
        if (HasPackBeaconModHash(monster, _lightningBeaconHash)) return MonsterBeaconElement.Lightning;
        return BeaconMinionTags.TryGetValue(monster, out var tag) ? tag.Element : MonsterBeaconElement.None;
    }

    static bool ApplyStrongerMinionsToMinionLocked(SpawnedMonster minion)
    {
        if (minion.TemporaryStats.ContainsKey(StrongerMinionsStatsKey)) return false;
        int oldLifePct = minion.Effects[Stat.MaximumLifePlusPct];
        uint oldMax = minion.MaxLife;
        minion.SetTemporaryStats(StrongerMinionsStatsKey, StrongerMinionsBuffStats);
        minion.RebuildStats();
        ScaleMonsterLifeForMaxLifePctChange(minion, oldLifePct, oldMax);
        minion.PresentationChanged?.Invoke();
        return true;
    }

    static bool ApplyBeaconToMinionLocked(SpawnedMonster minion, MonsterBeaconElement element)
    {
        if (element == MonsterBeaconElement.None || minion.TemporaryStats.ContainsKey(BeaconMinionStatsKey)) return false;
        var stats = element switch
        {
            MonsterBeaconElement.Fire => FlameBeaconMinionBuffStats,
            MonsterBeaconElement.Cold => FrostBeaconMinionBuffStats,
            MonsterBeaconElement.Lightning => LightningBeaconMinionBuffStats,
            _ => null,
        };
        if (stats is null) return false;
        minion.SetTemporaryStats(BeaconMinionStatsKey, stats);
        minion.RebuildStats();
        BeaconMinionTags.GetOrCreateValue(minion).Element = element;
        minion.PresentationChanged?.Invoke();
        return true;
    }

    public static int ApplyPackLeaderMinionModsLocked(GameArea area, SpawnedMonster spawned)
    {
        if (!spawned.Hostile || spawned.Dead) return 0;
        EnsurePackBeaconHashes();
        int applied = 0;

        bool leaderStronger = HasStrongerMinionsMod(spawned);
        var leaderBeacon = spawned.Rarity is MonsterRarity.Magic or MonsterRarity.Rare
            ? BeaconElementOf(spawned) : MonsterBeaconElement.None;

        if (leaderStronger || leaderBeacon != MonsterBeaconElement.None)
        {
            var index = PackLeaderIndexes.GetOrCreateValue(area);
            if (spawned.PackId != 0) index.ByPack[spawned.PackId] = spawned;
            if (spawned.ObjectId != 0) index.BySummoner[spawned.ObjectId] = spawned;
            if (spawned.PackId != 0)
            {
                foreach (var (_, ally) in area.Monsters)
                {
                    if (ReferenceEquals(ally, spawned) || !ally.Hostile || ally.Dead || ally.Life == 0) continue;
                    if (ally.Rarity != MonsterRarity.Normal || ally.PackId != spawned.PackId) continue;
                    if (leaderStronger && ApplyStrongerMinionsToMinionLocked(ally)) applied++;
                    if (leaderBeacon != MonsterBeaconElement.None && ApplyBeaconToMinionLocked(ally, leaderBeacon)) applied++;
                }
            }
            return applied;
        }

        if (spawned.Rarity == MonsterRarity.Normal && (spawned.PackId != 0 || spawned.SummonerId is not null))
        {
            if (!PackLeaderIndexes.TryGetValue(area, out var index)) return 0;

            void TryApplyFromLeader(SpawnedMonster leader)
            {
                if (ReferenceEquals(leader, spawned) || !leader.Hostile || leader.Dead || leader.Life == 0) return;
                if (HasStrongerMinionsMod(leader) && ApplyStrongerMinionsToMinionLocked(spawned)) applied++;
                var beacon = BeaconElementOf(leader);
                if (beacon != MonsterBeaconElement.None && ApplyBeaconToMinionLocked(spawned, beacon)) applied++;
            }

            if (spawned.PackId != 0 && index.ByPack.TryGetValue(spawned.PackId, out var packLeader))
                TryApplyFromLeader(packLeader);
            if (spawned.SummonerId is uint sid && index.BySummoner.TryGetValue(sid, out var summoner))
                TryApplyFromLeader(summoner);
        }
        return applied;
    }

    // -------------------------------------------------------------------------
    // 3. Elemental Beacon Delayed Death Blasts (ArenaHazards.Hit)
    // -------------------------------------------------------------------------

    sealed record PendingBeaconBlast(InstanceState Instance, uint SourceId, SpawnedMonster Source,
        (int X, int Y) At, int Radius, MonsterAttack Attack, double DetonateAt);

    sealed class PendingBeaconQueue { public readonly List<PendingBeaconBlast> Pending = []; }
    static readonly RuleTable<InstanceState, PendingBeaconQueue> PendingBeaconBlasts = new();
    static readonly RuleTable<SpawnedMonster, object> BeaconBlastReceipts = new();

    public static bool QueueMonsterBeaconBlastOnDeathLocked(Player player, uint id, SpawnedMonster dead,
        (int X, int Y) at, double now)
    {
        if (!CurrentGameWork || !dead.Hostile || (!dead.Dead && dead.Life > 0)
            || player.Instance is not { } instance || BeaconBlastReceipts.TryGetValue(dead, out _))
            return false;
        var element = BeaconElementOf(dead);
        if (element == MonsterBeaconElement.None) return false;

        BeaconBlastReceipts.Add(dead, new object());
        var dmgType = element switch
        {
            MonsterBeaconElement.Fire => DamageType.Fire,
            MonsterBeaconElement.Cold => DamageType.Cold,
            _ => DamageType.Lightning,
        };
        int baseDmg = Math.Max(1, (int)Math.Round((Monsters.BaseDamage(dead.Level) ?? 10) * 2.5));
        var damage = dead.Mods.Effects.Hit(DamagePacket.Of(dmgType, baseDmg, baseDmg));
        int radius = SkillArea.Radius(BeaconBlastRadius, k => dead.Effects[k], spell: true);
        var attack = new MonsterAttack(SkillCatalog.FirstSkillId, 1.0, radius, damage) { Spell = true, Secondary = true };

        var blastQueue = PendingBeaconBlasts.GetOrCreateValue(instance);
        lock (blastQueue)
            blastQueue.Pending.Add(new(instance, id, dead, at, radius, attack, now + BeaconBlastDelaySeconds));
        return true;
    }

    public static async Task TickMonsterModBeaconBlasts(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || !IsMonsterRunner(player)) return;
        if (player.Instance is not { } instance || !PendingBeaconBlasts.TryGetValue(instance, out var blastQueue))
            return;

        double now = AreaTime(player);
        List<PendingBeaconBlast>? due = null;
        lock (blastQueue)
        {
            for (int i = blastQueue.Pending.Count - 1; i >= 0; i--)
            {
                if (blastQueue.Pending[i].DetonateAt > now) continue;
                (due ??= []).Add(blastQueue.Pending[i]);
                blastQueue.Pending.RemoveAt(i);
            }
        }
        if (due is null) return;

        var peers = instance.PlayersExcept(player.Id);
        foreach (var blast in due)
        {
            if (!CurrentGameWork) break;
            // The runner first, then every other player; a failure for one is logged and the rest are still hit.
            for (int pi = -1; pi < peers.Length; pi++)
            {
                if (!CurrentGameWork) break;
                var peer = pi < 0 ? player : peers[pi];
                if (peer.Closed || peer.LeavingArea || !ReferenceEquals(peer.Instance, blast.Instance)) continue;
                try
                {
                    await ArenaHazards.Hit(peer, blast.SourceId, blast.Source, blast.Attack,
                        at => Dist(at, blast.At) <= blast.Radius,
                        () => CurrentGameWork && !peer.Closed && !peer.LeavingArea
                            && ReferenceEquals(peer.Instance, blast.Instance));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Console.WriteLine(
                        $"[monsters] beacon death blast 0x{blast.SourceId:x} on {Program.CharacterName(peer)}" +
                        $" failed: {ServerLog.Describe(ex)}");
                }
            }
        }
    }
}
