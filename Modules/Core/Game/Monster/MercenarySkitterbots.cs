using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    internal const int MercenarySummonSkitterbots = 10824;
    const int MercenarySkitterbotDetonate = 10826;
    const int MercenaryChillingSkitterbot = 8167, MercenaryShockingSkitterbot = 8168;
    const double SkitterbotEnemyRange = 60, SkitterbotTriggerRange = 8;

    sealed record MercenarySkitterbot(uint Id, SpawnedMonster Body, uint Owner, SpawnedMonster Caster,
        bool Chilling, double Magnitude, double Radius, int DamageMore, double Cooldown)
    {
        public double ReadyAt;
        public double NextMove;
    }

    static readonly RuleTable<GameArea, Dictionary<uint, MercenarySkitterbot>> MercenarySkitterbots = new();

    static SkillCatalog.MonsterSummonInfo? MercenarySkitterbotSummon(SkillCatalog catalog, int effect, byte level)
    {
        if (Monsters.Find(MercenaryChillingSkitterbot) is not { Supported: true }
            || Monsters.Find(MercenaryShockingSkitterbot) is not { Supported: true }) return null;
        return new(MercenaryChillingSkitterbot, 2, 0, NoRewards: true,
            catalog.CastTimeMs(effect) / 1000d, catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d)
        {
            Groups = [new(1, [MercenaryChillingSkitterbot]), new(1, [MercenaryShockingSkitterbot])],
            Limit = 2,
            DiesWithParent = true,
            DiesWhenParentDeleted = true,
        };
    }

    static void RegisterMercenarySkitterbot(Player player, uint owner, SpawnedMonster caster, uint id, SpawnedMonster bot)
    {
        var catalog = SkillsFor(player);
        var stats = NativeMonsterSkillStats(catalog, MercenarySummonSkitterbots, caster.Level);
        int Get(uint key) => NativeMonsterStat(stats, key);
        bool chilling = bot.Variety?.Row == MercenaryChillingSkitterbot;
        double magnitude = chilling ? 10 * (1 + Get(Stat.ChillEffectPlusPct) / 100d)
            : 15 * (1 + Get(Stat.ShockEffectPlusPct) / 100d);
        int radius = SkillArea.Radius(30, Get, spell: true);
        bot.DamageImmune = true;
        MercenarySkitterbots.GetOrCreateValue(player.Area)[id] = new(id, bot, owner, caster, chilling,
            magnitude, radius, Get(Stat.SkitterbotsTrapMineDamagePlusPctFinal),
            catalog.CooldownMs(MercenarySkitterbotDetonate, 1) / 1000d);
    }

    static bool SkitterbotPresent(GameArea area, MercenarySkitterbot bot) =>
        !bot.Body.Dead && bot.Body.Life > 0 && ReferenceEquals(area.Monsters.GetValueOrDefault(bot.Id), bot.Body)
        && bot.Caster.Hostile && !bot.Caster.Dead && bot.Caster.Life > 0
        && ReferenceEquals(area.Monsters.GetValueOrDefault(bot.Owner), bot.Caster);

    static bool MercenarySkitterbotEnemyNearby(Player player, SpawnedMonster caster, (int X, int Y) at, double now) =>
        AreaPlayers(player).Any(peer => ReferenceEquals(peer.Area, player.Area) && !peer.Closed && !peer.LeavingArea
            && !peer.Paused && peer.PendingTransfer is null && peer.Connection.PlayerSent && peer.PlayerLife > 0
            && caster.CanFight(peer) && !InGracePeriod(peer) && Dist(peer.Walk.Position(now), at) <= SkitterbotEnemyRange);

    static bool TriggerMercenarySkitterbot(Player runner, WorldRecordBuilder bytes, uint owner,
        SpawnedMonster caster, (int X, int Y) at, double now)
    {
        var area = runner.Area;
        if (!MercenarySkitterbots.TryGetValue(area, out var bots)) return false;
        foreach (var bot in bots.Values)
        {
            if (bot.Owner != owner || !ReferenceEquals(bot.Caster, caster) || !SkitterbotPresent(area, bot) || now < bot.ReadyAt)
                continue;
            var from = bot.Body.Walk.Position(now);
            if (Dist(from, at) > SkitterbotTriggerRange) continue;
            bot.ReadyAt = now + bot.Cooldown;
            PlacedActionRecords(bytes, bot.Id, from, at, 0x4000, 0xffff, runner.MonsterOrderFlags);
            return true;
        }
        return false;
    }

    static double MercenarySkitterbotDamageFactor(GameArea area, uint owner, SpawnedMonster caster) =>
        MercenarySkitterbots.TryGetValue(area, out var bots)
            && bots.Values.FirstOrDefault(bot => bot.Owner == owner && ReferenceEquals(bot.Caster, caster)
                && SkitterbotPresent(area, bot)) is { } active ? 1 + active.DamageMore / 100d : 1;

    static async Task TickMercenarySkitterbots(Player runner)
    {
        var area = runner.Area;
        if (!CurrentGameWork || runner.Closed || runner.LeavingArea || runner.Paused
            || !MercenarySkitterbots.TryGetValue(area, out var bots) || bots.Count == 0) return;

        double now = AreaTime(runner);
        var peers = AreaPlayers(runner).Where(peer => ReferenceEquals(peer.Area, area) && !peer.Closed
            && !peer.LeavingArea && !peer.Paused && peer.PendingTransfer is null
            && peer.Connection.PlayerSent && peer.PlayerLife > 0 && peer.PlayerUpdatesState is PlayerUpdatesState).ToArray();
        foreach (var (id, bot) in bots.ToArray())
        {
            if (!SkitterbotPresent(area, bot))
            {
                bots.Remove(id);
                continue;
            }
            if (now < bot.NextMove || bot.Body.Asleep) continue;
            var centre = bot.Body.Walk.Position(now);
            var ownerAt = bot.Caster.Walk.Position(now);
            var target = peers.Where(peer => bot.Caster.CanFight(peer) && !InGracePeriod(peer)
                    && Dist(peer.Walk.Position(now), ownerAt) <= 100)
                .MinBy(peer => Dist(peer.Walk.Position(now), centre));
            (int X, int Y)? placed = null;
            if (target is not null && now >= bot.ReadyAt)
            {
                var hostileTraps = (SharedMonsterTraps.TryGetValue(area, out var shared) ? shared : runner.MonsterPlaced).Traps.Values
                    .Where(trap => trap.Owner == bot.Owner && ReferenceEquals(trap.Monster, bot.Caster)
                        && trap.Landed && !trap.Spent && now >= trap.Armed && now < trap.Until)
                    .Select(trap => trap.At);
                var mines = MercenarySmokeMines.TryGetValue(area, out var activeMines)
                    ? activeMines.Values.Where(mine => mine.Owner == bot.Owner && ReferenceEquals(mine.Caster, bot.Caster)
                        && mine.Landed && now < mine.Until).Select(mine => mine.At)
                    : Enumerable.Empty<(int X, int Y)>();
                placed = hostileTraps.Concat(mines).Where(point => Dist(point, ownerAt) <= 100
                        && MercenarySkitterbotEnemyNearby(runner, bot.Caster, point, now))
                    .Select(point => ((int X, int Y)?)point)
                    .MinBy(point => point is { } at ? Dist(centre, at) : double.PositiveInfinity);
            }
            var goal = placed ?? target?.Walk.Position(now) ?? ownerAt;
            double stop = placed.HasValue ? SkitterbotTriggerRange : target is not null ? bot.Radius * .5 : 12;
            if (Dist(centre, goal) <= stop) continue;
            bot.NextMove = now + .25;
            await Act6To8Driver.MoveToward(runner, id, bot.Body, goal, now, stop);
        }
        foreach (var peer in peers)
            if (peer.PlayerUpdatesState is PlayerUpdatesState updates)
                await AsPlayer(peer, updates, () =>
                {
                    using var mutation = ProjectileMutation(peer);
                    if (!ReferenceEquals(peer.Area, area)) return Task.CompletedTask;
                    double at = AreaTime(peer);
                    var pos = peer.Walk.Position(at);
                    bool exposed = !InGracePeriod(peer);
                    var active = bots.Values.Where(bot => SkitterbotPresent(area, bot) && bot.Caster.CanFight(peer)).ToArray();
                    if (active.Length == 0) return Task.CompletedTask;
                    var stats = PlayerStatValues(peer);
                    var get = PlayerElementalDefencesAt(peer, at, stats.GetValueOrDefault);
                    ApplyPlayerAilmentsLocked(peer, at, ailments =>
                    {
                        foreach (var bot in active)
                        {
                            double until = exposed && !MonsterDamageSuppressed(bot.Caster, at)
                                && Dist(bot.Body.Walk.Position(at), pos) <= bot.Radius ? at + .5 : at;
                            if (bot.Chilling) ailments.HoldChill(bot.Id, bot.Magnitude, until, at, get);
                            else ailments.HoldShock(bot.Id, bot.Magnitude, until, at, get);
                        }
                    }, stats);
                    return Task.CompletedTask;
                });
    }
}
