using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const int MercenaryHeraldOfAsh = 4027, MercenaryHeraldOfIce = 4029, MercenaryHeraldOfPurity = 4033;
    const int PuritySentinelVariety = 1381;
    const ushort MercenaryHeraldAshBurn = 877;

    sealed record MercenaryHeraldKill(Player Player, uint Target, (int X, int Y) At,
        long Overkill, bool Shattered, bool Purity);
    static readonly RuleTable<SpawnedMonster, Queue<MercenaryHeraldKill>> MercenaryHeraldKills = new();

    internal static ushort MercenaryHeraldRow(int effect) => effect switch
    {
        MercenaryHeraldOfAsh => 344,
        MercenaryHeraldOfIce => 345,
        MercenaryHeraldOfPurity => 1173,
        _ => 0,
    };

    static void QueueMercenaryHeraldKill(Player player, uint id, SpawnedMonster source, uint target,
        (int X, int Y) at, double now, long overkill, bool frozen)
    {
        if (!source.Hostile || !source.CanFight(player) || MonsterDamageSuppressed(source, now)) return;
        long ash = overkill > 0 && MonsterSkills.ActiveSkillBuff(source, MercenaryHeraldOfAsh, now) is not null ? overkill : 0;
        bool ice = frozen && MonsterSkills.ActiveSkillBuff(source, MercenaryHeraldOfIce, now) is not null;
        bool purity = MonsterSkills.ActiveSkillBuff(source, MercenaryHeraldOfPurity, now) is not null;
        if (ash <= 0 && !ice && !purity) return;
        bool running = MercenaryHeraldKills.TryGetValue(source, out var kills);
        kills ??= MercenaryHeraldKills.GetValue(source, _ => new());
        kills.Enqueue(new(player, target, at, ash, ice, purity));
        var area = player.Area;
        if (!running) SendAfter(player, 0, () => RunMercenaryHeraldKills(area, id, source, kills));
    }

    static async Task RunMercenaryHeraldKills(GameArea area, uint id, SpawnedMonster source, Queue<MercenaryHeraldKill> kills)
    {
        try
        {
            while (kills.TryDequeue(out var kill))
            {
                if (kill.Overkill > 0) await RunEffect(MercenaryHeraldAsh);
                if (kill.Shattered) await RunEffect(MercenaryHeraldIce);
                if (kill.Purity) await RunEffect(MercenaryHeraldPurity);

                async Task RunEffect(Func<GameArea, uint, SpawnedMonster, MercenaryHeraldKill, Task> effect)
                {
                    try
                    {
                        if (HeraldViewer(kill.Player, area, id, source) is { } viewer)
                            await effect(area, id, source, kill with { Player = viewer });
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine($"[mercenary] Herald effect on {kill.Target} failed: {ex}");
                    }
                }
            }
        }
        finally { MercenaryHeraldKills.Remove(source); }
    }

    static Player? HeraldViewer(Player player, GameArea area, uint id, SpawnedMonster source)
    {
        bool Current(Player peer) => ReferenceEquals(peer.Area, area) && MonsterSummonerCurrentLocked(peer, id, source);
        return Current(player) ? player : Program.InGame.Keys.FirstOrDefault(Current);
    }

    static async Task MercenaryHeraldAsh(GameArea area, uint id, SpawnedMonster source, MercenaryHeraldKill kill)
    {
        var player = kill.Player;
        var stats = GolemData.Skill(SkillsFor(player), MercenaryHeraldOfAsh, source.Level).Stats;
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        int Source(uint stat) => source.Effects[stat];
        double seconds = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), Source, Get);
        double radius = SkillArea.Radius(10, Get, spell: false) * source.Effects.AreaScaleFactor;
        int perMinute = (int)Math.Clamp(Math.Round(kill.Overkill * (Get(Stat.HeraldOfAshBurningPctOverkillDamagePerMinute) / 100d)
            * DamageFactor(Get(Stat.HeraldOfAshBurningDamagePlusPctFinal))), 0, int.MaxValue);
        if (perMinute <= 0 || seconds <= 0) return;
        if (Art.Animated("herald_of_ash_impact", 0) is { } art)
            await SpawnMonsterAreaEffect(player, area, id, source, kill.At, art, radius, 2);
        if (HeraldViewer(player, area, id, source) is not { } viewer) return;
        var burn = new Dictionary<uint, int> { [Stat.BaseFireDamageTakenPerMinute] = perMinute };
        foreach (var peer in AreaPlayers(viewer).Where(peer => ReferenceEquals(peer.Area, area) && source.CanFight(peer)).ToArray())
            if (peer.PlayerUpdatesState is PlayerUpdatesState updates)
                await AsPlayer(peer, updates, () => ReferenceEquals(peer.Area, area) && MonsterSummonerCurrentLocked(peer, id, source)
                    && Dist(kill.At, peer.Walk.Position(AreaTime(peer))) <= radius
                    ? AddPlayerDebuff(peer, MercenaryHeraldAshBurn, id, burn, seconds, endsOnDeath: true)
                    : Task.CompletedTask);
    }

    static async Task MercenaryHeraldIce(GameArea area, uint id, SpawnedMonster source, MercenaryHeraldKill kill)
    {
        var player = kill.Player;
        var stats = GolemData.Skill(SkillsFor(player), MercenaryHeraldOfIce, source.Level).Stats;
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        double radius = SkillArea.Radius(Get(Stat.ActiveSkillBaseAreaOfEffectRadius), Get, spell: false)
            * source.Effects.AreaScaleFactor;
        var damage = DamagePacket.Of(DamageType.Cold, Get(Stat.SecondaryMinimumBaseColdDamage), Get(Stat.SecondaryMaximumBaseColdDamage));
        if (radius <= 0 || damage.IsZero) return;
        if (Art.Animated("herald_of_ice_impact", 0) is { } art)
            await SpawnMonsterAreaEffect(player, area, id, source, kill.At, art, radius, 2);
        if (HeraldViewer(player, area, id, source) is not { } viewer) return;
        var burst = new MonsterAttack(0, 0, radius, damage)
        {
            Effect = MercenaryHeraldOfIce, AreaRadius = radius, Secondary = true,
        };
        var struck = new HashSet<uint> { kill.Target };
        foreach (var peer in AreaPlayers(viewer).Where(peer => ReferenceEquals(peer.Area, area) && source.CanFight(peer)).ToArray())
            await MonsterPeerAreaHit(peer, area, id, source, burst, kill.At, radius, peer.NextActionSequence(), hitOnce: struck);
    }

    static async Task MercenaryHeraldPurity(GameArea area, uint id, SpawnedMonster source, MercenaryHeraldKill kill)
    {
        var player = kill.Player;
        var stats = GolemData.Skill(SkillsFor(player), MercenaryHeraldOfPurity, source.Level).Stats;
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        int limit = Get(Stat.BaseNumberOfChampionsOfLightAllowed);
        double lifetime = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), stat => source.Effects[stat], Get);
        if (limit <= 0 || lifetime <= 0) return;
        double now = AreaTime(player);
        var sentinels = area.Monsters.Concat(area.DormantMonsters)
            .Where(pair => pair.Value.SummonerId == id && pair.Value.Variety?.Row == PuritySentinelVariety
                && !pair.Value.Dead && pair.Value.Life > 0 && pair.Value.ExpiresAt > now)
            .OrderBy(pair => pair.Value.ExpiresAt).ThenBy(pair => pair.Key).ToArray();
        if (sentinels.Length >= limit)
        {
            var (target, sentinel) = sentinels[0];
            sentinel.ExpiresAt = now + lifetime;
            sentinel.Life = sentinel.MaxLife;
            await SendWorldRecord(player, target, InstanceProtocol.LifeUpdate(target, sentinel.Life), "Purity sentinel refreshed",
                still: () => ReferenceEquals(player.Area, area) && MonsterSummonerCurrentLocked(player, id, source));
            return;
        }

        var summon = new SkillCatalog.MonsterSummonInfo(PuritySentinelVariety, 1, 0, true, 0, 0)
        {
            Limit = limit, Lifetime = lifetime, DamageMorePct = Get(Stat.ActiveSkillMinionPhysicalDamagePlusPctFinal),
            DiesWithParent = true, DiesWhenParentDeleted = true,
        };
        await MonsterSummon(player, id, source, summon, kill.At);
    }
}
