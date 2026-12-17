using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryRallyingCry = 4827, MercenaryIntimidatingCry = 9377;
    sealed record MercenaryCryTaunt(SpawnedMonster Source, double Until);
    static readonly RuleTable<SpawnedMonster, MercenaryCryTaunt> MercenaryCryTaunts = new();
    static readonly IReadOnlyDictionary<uint, int> MercenaryIntimidated = new Dictionary<uint, int>
    {
        [Stat.IsIntimidated] = 1,
    };

    static int MercenaryWarcryRadius(SpawnedMonster source, Func<uint, int> own) =>
        (int)Math.Ceiling(SkillArea.Radius(WarcryRadius, own, spell: false) * source.Effects.AreaScaleFactor);

    internal static async Task ApplyMercenaryIntimidatingCry(Player player, uint id, SpawnedMonster source, int action)
    {
        var area = player.Area;
        var peers = AreaPlayers(player).ToArray();
        var peersById = peers.ToDictionary(peer => peer.Id);
        List<Player> taunted = [];
        double tauntUntil = 0;
        bool intimidates = false;
        await SendMonsterAction(player, id, source, action, () =>
        {
            double now = AreaTime(player);
            if (MonsterDamageSuppressed(source, now)) return null;
            var own = GolemData.Skill(SkillsFor(player), MercenaryIntimidatingCry, source.Level).Stats;
            int Get(uint key) => own.GetValueOrDefault(key);
            var origin = source.Walk.Position(now);
            int radius = MercenaryWarcryRadius(source, Get);
            double tauntSeconds = TauntSeconds(key => source.Effects[key]);
            tauntUntil = now + tauntSeconds;
            intimidates = Get(Stat.EnemiesTauntedByYourWarciesAreIntimidated) != 0;
            int power = 0;
            foreach (var target in MercenaryCombatTargets(peers, area, source, now).DistinctBy(target => target.Id))
            {
                if (Dist(origin, target.Position) > radius) continue;
                if (peersById.TryGetValue(target.Id, out var peer))
                {
                    power += 5;
                    taunted.Add(peer);
                }
                else if (area.Monsters.TryGetValue(target.Id, out var monster))
                {
                    power += WarcryPower(monster.Rarity);
                    if (tauntSeconds <= 0 || monster.Effects[Stat.CannotBeTaunted] != 0) continue;
                    double until = now + tauntSeconds / monster.RecipientDebuffRate;
                    MercenaryCryTaunts.AddOrUpdate(monster, new(source, until));
                    area.Buffs.Set(target.Id, new(FlaskGrounds.TauntedBuffRow, id,
                        Values: TauntedBuffValues(id), U68: Buff.Seconds(tauntSeconds)));
                    if (intimidates) ApplyIntimidateLocked(monster, now, until, 0, Get);
                }
                else power++;
            }

            double duration = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), key => source.Effects[key], Get);
            int movement = Math.Clamp(power, 0, 30) / 5 * Get(Stat.IntimidatingCryMovementSpeedPlusPctPer5PowerUpToCap);
            if (movement <= 0 || duration <= 0) return null;
            var gift = new CryGift(player.Instance.Presence, now + duration, movement);
            foreach (var (allyId, ally) in area.MonstersNear(origin, radius))
            {
                if (!ally.Hostile || ally.Dead || ally.Life == 0 || ally.Asleep || ally.EntranceGrace || ally.WorldHidden
                    || !ally.CanFight(player) || Dist(origin, ally.Walk.Position(now)) > radius) continue;
                MinionCryGifts.GetOrCreateValue(ally).Add(gift);
                area.Buffs.Set(allyId, new(IntimidatingCryBuffRow, id, U68: Buff.Seconds(duration)));
            }
            return null;
        });

        var tauntStats = new Dictionary<uint, int> { [Stat.TauntTargetId] = unchecked((int)id), [Stat.IsTaunted] = 1 };
        foreach (var peer in taunted)
            if (peer.PlayerUpdatesState is PlayerUpdatesState updates)
                await AsPlayer(peer, updates, async () =>
                {
                    double remaining = tauntUntil - AreaTime(peer);
                    if (!ReferenceEquals(peer.Area, area) || remaining <= 0
                        || PlayerStatValues(peer).GetValueOrDefault(Stat.CannotBeTaunted) != 0) return;
                    await AddPlayerDebuff(peer, FlaskGrounds.TauntedBuffRow, id, tauntStats, remaining, endsOnDeath: true);
                    if (intimidates)
                        await AddPlayerDebuff(peer, IntimidatedBuffRow, id, MercenaryIntimidated, remaining, endsOnDeath: true);
                });
    }

    static SpawnedMonster? MercenaryCryTaunter(SpawnedMonster target, double now) =>
        MercenaryCryTaunts.TryGetValue(target, out var taunt) && taunt.Until > now
        && taunt.Source is { Hostile: true, Dead: false, Life: > 0 } ? taunt.Source : null;

    static int HostileCryMovement(SpawnedMonster monster, double now)
    {
        if (!monster.Hostile || !MinionCryGifts.TryGetValue(monster, out var gifts)) return 0;
        gifts.RemoveAll(gift => gift.Until <= now);
        if (gifts.Count > 0) return gifts.Max(gift => gift.Movement);
        MinionCryGifts.Remove(monster);
        return 0;
    }

    sealed record RallyingWeapon(DamagePacket Damage);
    static readonly RuleTable<SpawnedMonster, RallyingWeapon> RallyingWeapons = new();

    public static void CaptureRallyingWeapon(SpawnedMonster source, DamagePacket damage) =>
        RallyingWeapons.GetValue(source, _ => new(damage));

    internal static void ApplyMercenaryRallyingCry(Player player, uint id, SpawnedMonster source)
    {
        double now = AreaTime(player);
        if (MonsterDamageSuppressed(source, now) || !RallyingWeapons.TryGetValue(source, out var snapshot)) return;
        var weapon = snapshot.Damage;
        var catalog = SkillsFor(player);
        var own = GolemData.Skill(catalog, MercenaryRallyingCry, source.Level).Stats;
        int Get(uint key) => own.GetValueOrDefault(key);
        double seconds = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), key => source.Effects[key], Get);
        if (seconds <= 0) return;

        var area = player.Area;
        var origin = source.Walk.Position(now);
        int radius = MercenaryWarcryRadius(source, Get);
        var allies = area.MonstersNear(origin, radius).Where(entry =>
            entry.Key != id && entry.Value is { Hostile: true, Dead: false, Life: > 0, EntranceGrace: false, Asleep: false }
            && entry.Value.TemporaryAllyUntil <= now && entry.Value.CanFight(player)
            && (entry.Value.SummonerId == id && !entry.Value.WorldHidden || RallyingCryAlly(entry.Value))
            && Dist(origin, entry.Value.Walk.Position(now)) <= radius).ToArray();
        if (allies.Length == 0) return;

        var peers = AreaPlayers(player).ToArray();
        var playerIds = peers.Select(peer => peer.Id).ToHashSet();
        int enemyPower = MercenaryCombatTargets(peers, area, source, now).DistinctBy(target => target.Id)
            .Where(target => Dist(origin, target.Position) <= radius)
            .Sum(target => playerIds.Contains(target.Id) ? 5
                : area.Monsters.TryGetValue(target.Id, out var monster) ? WarcryPower(monster.Rarity) : 1);
        int power = enemyPower + allies.Sum(entry => WarcryPower(entry.Value.Rarity));
        double fraction = Math.Clamp(power, 0, 30) / 5 * Get(Stat.RallyingCryWeaponDamagePctForAlliesPer5MonsterPower) / 100d;
        if (fraction <= 0) return;
        double ownMinionEffect = Math.Max(0, 1 + Get(Stat.RallyingCryBuffEffectOnMinionsPlusPctFinal) / 100d);
        foreach (var (allyId, ally) in allies)
        {
            var values = RallyingCryDamage(weapon, fraction * (ally.SummonerId == id ? ownMinionEffect : 1));
            var gift = new WarcryGrant(area, RallyingCryBuffRow, id, now + seconds, values, values.Sum(value => (long)value.Value));
            if (gift.Strength > 0)
                ReceiveWarcry(area, allyId, MinionWarcryGrants.GetOrCreateValue(ally), gift, now);
        }
    }

    static DamagePacket WithMercenaryRallyingDamage(GameArea area, SpawnedMonster source, DamagePacket damage, double now)
    {
        if (!source.Hostile || !MinionWarcryGrants.TryGetValue(source, out var grants)) return damage;
        WarcryGrant? strongest = null;
        foreach (var grant in grants)
            if (grant.Row == RallyingCryBuffRow && ReferenceEquals(grant.Area, area) && grant.Until > now
                && (strongest is null || grant.Strength > strongest.Strength))
                strongest = grant;
        if (strongest is null) return damage;
        for (int i = 0; i < RallyingDamageStats.Length; i++)
            damage = damage.Add(RallyingDamageStats[i].Type,
                new(strongest.Values[i].Value, strongest.Values[i + RallyingDamageStats.Length].Value));
        return damage;
    }
}
