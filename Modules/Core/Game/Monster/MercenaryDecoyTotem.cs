using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    internal const int MercenaryBattlemagesCry = 11985;
    sealed record MercenaryCryTaunt(SpawnedMonster Source, double Until);
    static readonly RuleTable<SpawnedMonster, MercenaryCryTaunt> MercenaryCryTaunts = new();
    internal static int MercenaryWarcryRadius(SpawnedMonster source, Func<uint, int> own) =>
        (int)Math.Ceiling(SkillArea.Radius(WarcryRadius, own, spell: false) * source.Effects.AreaScaleFactor);

    static double ApplyHostileMercenaryTauntLocked(GameArea area, uint sourceId, SpawnedMonster source, uint targetId,
        SpawnedMonster target, double seconds, double now)
    {
        double until = now + seconds / target.RecipientDebuffRate;
        MercenaryCryTaunts.AddOrUpdate(target, new(source, until));
        area.Buffs.Set(targetId, new(FlaskGrounds.TauntedBuffRow, sourceId,
            Values: TauntedBuffValues(sourceId), U68: Buff.Seconds(seconds)));
        return until;
    }

    public static SpawnedMonster? MercenaryCryTaunter(SpawnedMonster target, double now) =>
        MercenaryCryTaunts.TryGetValue(target, out var taunt) && taunt.Until > now
        && taunt.Source is { Hostile: true, Dead: false, Life: > 0 } && taunt.Source.ExpiresAt > now ? taunt.Source : null;

    internal static int MercenaryEnemyWarcryPower(Player player, SpawnedMonster source, double now, (int X, int Y) origin, int radius)
    {
        var area = player.Area;
        var peers = AreaPlayers(player).ToArray();
        var playerIds = peers.Select(peer => peer.Id).ToHashSet();
        return MercenaryCombatTargets(peers, area, source, now).DistinctBy(target => target.Id)
            .Where(target => Dist(origin, target.Position) <= radius)
            .Sum(target => playerIds.Contains(target.Id) ? 5
                : area.Monsters.TryGetValue(target.Id, out var monster) ? WarcryPower(monster.Rarity) : 1);
    }

    static IEnumerable<(uint Id, (int X, int Y) Position)> MercenaryCombatTargets(IEnumerable<Player> peers,
        GameArea area, SpawnedMonster source, double now)
    {
        foreach (var peer in peers)
        {
            if (peer.Closed || peer.LeavingArea || peer.Paused || peer.Immune || peer.PendingTransfer is not null
                || !ReferenceEquals(peer.Area, area) || !peer.Connection.PlayerSent || !source.CanFight(peer)
                || peer.PlayerLife == 0 || InGracePeriod(peer)) continue;
            yield return (peer.Id, peer.Walk.Position(now));
            foreach (var golem in peer.Golems.All.Values.Concat(peer.Reservations.Fighters.Values).Concat(peer.Summons.Fighters.Values))
                if (!golem.Monster.Dead && golem.Monster.Life > 0) yield return (golem.Id, golem.Monster.Walk.Position(now));
            if (DarkEffigies.TryGetValue(peer, out var effigy) && DarkEffigyCurrent(effigy, now))
                yield return (effigy.Id, effigy.Body.Walk.Position(now));
            if (peer.Companion is { } comp && CompanionAliveInArea(peer, comp))
                yield return (comp.EntityId, comp.Monster.Walk.Position(now));
            foreach (var entry in ObservedAllies(peer).ToArray())
                if (entry.TryGetTarget(out var ally) && ReferenceEquals(ally.Owner, peer) && ally.Current(peer))
                    yield return (ally.Id, ally.Body.Walk.Position(now));
        }
    }

    internal const int MercenaryDecoyTotemEffect = 2176;

    sealed record MercenaryDecoyTotem(SpawnedMonster Body, double Radius, double CastSeconds)
    {
        public double? ContactAt;
        public ushort Sequence;
    }

    static readonly RuleTable<GameArea, Dictionary<uint, MercenaryDecoyTotem>> MercenaryDecoyTotems = new();

    static void RegisterMercenaryDecoyLocked(GameArea area, uint id, SpawnedMonster body, MonsterAttack attack) =>
        MercenaryDecoyTotems.GetOrCreateValue(area)[id] = new(body, attack.Range, Math.Max(.25, attack.Seconds));

    static void StepMercenaryDecoyTotemsLocked(GameArea area, Player[] players, double now)
    {
        if (!MercenaryDecoyTotems.TryGetValue(area, out var decoys)) return;
        foreach (var (id, decoy) in decoys)
        {
            var body = decoy.Body;
            if (body.Dead || body.Life == 0 || body.ExpiresAt <= now
                || !ReferenceEquals(area.Monsters.GetValueOrDefault(id), body))
            {
                decoys.Remove(id);
                continue;
            }
            if (body.Asleep || now < body.FlinchUntil)
            {
                decoy.ContactAt = null;
                continue;
            }
            if (decoy.ContactAt is double contact && now < contact) continue;
            var at = body.Walk.Position(now);
            var targets = MercenaryCombatTargets(players, area, body, now).DistinctBy(target => target.Id)
                .Where(target => Dist(at, target.Position) <= decoy.Radius
                    && area.Monsters.TryGetValue(target.Id, out var victim)
                    && !victim.Hostile && victim.Effects[Stat.CannotBeTaunted] == 0).ToArray();
            if (decoy.ContactAt is not null)
            {
                double seconds = TauntSeconds(key => body.Effects[key]);
                if (seconds > 0)
                    foreach (var target in targets)
                        if (area.Monsters.TryGetValue(target.Id, out var victim))
                            ApplyHostileMercenaryTauntLocked(area, id, body, target.Id, victim, seconds, now);
                decoy.ContactAt = null;
            }
            if (targets.Length == 0) continue;
            decoy.ContactAt = now + decoy.CastSeconds;
            area.Delta.Add(id, InstanceProtocol.ActionStarted(id, at.X, at.Y, at.X, at.Y, 0x4000, ++decoy.Sequence, 0x0408));
        }
    }
}
