using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryRallyingCry = 4827, MercenaryIntimidatingCry = 9377;
    sealed record MercenaryCryTaunt(SpawnedMonster Source, double Until);
    sealed record MercenaryWarcryBuff(uint Entity, ushort Row, uint Source, double Until);
    static readonly RuleTable<SpawnedMonster, MercenaryCryTaunt> MercenaryCryTaunts = new();
    static readonly RuleTable<GameArea, List<MercenaryWarcryBuff>> MercenaryWarcryBuffs = new();

    static void RecordMercenaryWarcryBuff(GameArea area, uint entity, ushort row, uint source, double until, double now)
    {
        var list = MercenaryWarcryBuffs.GetOrCreateValue(area);
        list.RemoveAll(buff => buff.Until <= now);
        list.Add(new(entity, row, source, until));
    }

    internal static void RemoveMercenaryWarcriesOnUnload()
    {
        foreach (var (area, buffs) in MercenaryWarcryBuffs)
        {
            void Remove(GameArea world)
            {
                foreach (var buff in buffs)
                    world.Buffs.Clear(buff.Entity, buff.Row, buff.Source);
                buffs.Clear();
            }
            if (area.Driven && !area.Owned) area.Defer(Remove);
            else Remove(area);
        }
        MercenaryWarcryBuffs.Clear();
        MercenaryCryTaunts.Clear();
        RallyingWeapons.Clear();
    }
    static readonly IReadOnlyDictionary<uint, int> MercenaryIntimidated = new Dictionary<uint, int>
    {
        [Stat.IsIntimidated] = 1,
    };

    static int MercenaryWarcryRadius(Player player, SpawnedMonster source, IReadOnlyDictionary<uint, int> own, int effect) =>
        NonPlayerSkillRadius(player, WarcryRadius, own, spell: false, effect, source.Effects.Stats);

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
            int radius = MercenaryWarcryRadius(player, source, own, MercenaryIntimidatingCry);
            double tauntSeconds = TauntSeconds(key => ActorScale.Saturate((long)source.Effects[key] + Get(key)));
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
                    RecordMercenaryWarcryBuff(area, target.Id, FlaskGrounds.TauntedBuffRow, id, now + tauntSeconds, now);
                    if (intimidates) ApplyIntimidateLocked(monster, now, until, 0, Get);
                }
                else power++;
            }

            double duration = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration),
                key => source.Effects[key], Get, SkillDurationModifiers.Kinds.Warcry)
                * SkillDurationModifiers.CallToArmsMore(key => source.Effects[key]);
            double effect = Math.Max(0, 1 + ((long)source.Effects[Stat.WarcryBuffEffectPlusPct]
                + Get(Stat.SkillBuffEffectPlusPct)) / 100d);
            int movement = (int)Math.Clamp(Math.Floor(Math.Clamp(power, 0, 30) / 5d)
                * Get(Stat.IntimidatingCryMovementSpeedPlusPctPer5PowerUpToCap) * effect, 0, int.MaxValue);
            if (movement <= 0 || duration <= 0) return null;
            var gift = new CryGift(player.Instance.Presence, now + duration, movement);
            foreach (var (allyId, ally) in area.MonstersNear(origin, radius))
            {
                if (!ally.Hostile || ally.Dead || ally.Life == 0 || ally.Asleep || ally.EntranceGrace || ally.WorldHidden
                    || !ally.CanFight(player) || !MercenaryAllyInParty(source, id, ally, allyId)
                    || Dist(origin, ally.Walk.Position(now)) > radius) continue;
                MinionCryGifts.GetOrCreateValue(ally).Add(gift);
                area.Buffs.Set(allyId, new(IntimidatingCryBuffRow, id, U68: Buff.Seconds(duration)));
                RecordMercenaryWarcryBuff(area, allyId, IntimidatingCryBuffRow, id, now + duration, now);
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
                    RecordMercenaryWarcryBuff(area, peer.Id, FlaskGrounds.TauntedBuffRow, id, tauntUntil, AreaTime(peer));
                    if (intimidates)
                    {
                        await AddPlayerDebuff(peer, IntimidatedBuffRow, id, MercenaryIntimidated, remaining, endsOnDeath: true);
                        RecordMercenaryWarcryBuff(area, peer.Id, IntimidatedBuffRow, id, tauntUntil, AreaTime(peer));
                    }
                });
    }

    public static SpawnedMonster? MercenaryCryTaunter(SpawnedMonster target, double now) =>
        MercenaryCryTaunts.TryGetValue(target, out var taunt) && taunt.Until > now
        && taunt.Source is { Hostile: true, Dead: false, Life: > 0 } && taunt.Source.ExpiresAt > now ? taunt.Source : null;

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
        RallyingWeapons.AddOrUpdate(source, new(damage));

    internal static void ApplyMercenaryRallyingCry(Player player, uint id, SpawnedMonster source)
    {
        double now = AreaTime(player);
        if (MonsterDamageSuppressed(source, now) || !RallyingWeapons.TryGetValue(source, out var snapshot)) return;
        var weapon = snapshot.Damage;
        var catalog = SkillsFor(player);
        var own = GolemData.Skill(catalog, MercenaryRallyingCry, source.Level).Stats;
        int Get(uint key) => own.GetValueOrDefault(key);
        double seconds = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration),
            key => source.Effects[key], Get, SkillDurationModifiers.Kinds.Warcry)
            * SkillDurationModifiers.CallToArmsMore(key => source.Effects[key]);
        if (seconds <= 0) return;

        var area = player.Area;
        var origin = source.Walk.Position(now);
        int radius = MercenaryWarcryRadius(player, source, own, MercenaryRallyingCry);
        var allies = area.MonstersNear(origin, radius).Where(entry =>
            entry.Value is { Hostile: true, Dead: false, Life: > 0, EntranceGrace: false, Asleep: false, WorldHidden: false }
            && entry.Value.TemporaryAllyUntil <= now && entry.Value.CanFight(player)
            && MercenaryAllyInParty(source, id, entry.Value, entry.Key)
            && (entry.Key == id || RallyingCryAlly(entry.Value))
            && Dist(origin, entry.Value.Walk.Position(now)) <= radius).ToArray();
        if (allies.Length == 0) return;

        var peers = AreaPlayers(player).ToArray();
        var playerIds = peers.Select(peer => peer.Id).ToHashSet();
        int enemyPower = MercenaryCombatTargets(peers, area, source, now).DistinctBy(target => target.Id)
            .Where(target => Dist(origin, target.Position) <= radius)
            .Sum(target => playerIds.Contains(target.Id) ? 5
                : area.Monsters.TryGetValue(target.Id, out var monster) ? WarcryPower(monster.Rarity) : 1);
        int power = enemyPower + allies.Sum(entry => WarcryPower(entry.Value.Rarity));
        double buffEffect = Math.Max(0, 1 + ((long)source.Effects[Stat.WarcryBuffEffectPlusPct]
            + Get(Stat.SkillBuffEffectPlusPct)) / 100d);
        double increased = (double)source.Effects[Stat.RallyingCryBuffEffectPlusPct]
            + Get(Stat.RallyingCryBuffEffectPlusPct);
        double fraction = Math.Clamp(power, 0, 30) / 5 * Get(Stat.RallyingCryWeaponDamagePctForAlliesPer5MonsterPower)
            * Math.Max(0, buffEffect + increased / 100d) / 100d;
        if (fraction <= 0) return;
        double ownMinionEffect = Math.Max(0, 1 + Get(Stat.RallyingCryBuffEffectOnMinionsPlusPctFinal) / 100d);
        foreach (var (allyId, ally) in allies)
        {
            var values = RallyingCryDamage(weapon, fraction * (ally.SummonerId == id ? ownMinionEffect : 1));
            var gift = new WarcryGrant(area, RallyingCryBuffRow, id, now + seconds, values, values.Sum(value => (long)value.Value));
            if (gift.Strength > 0)
            {
                ReceiveWarcry(area, allyId, MinionWarcryGrants.GetOrCreateValue(ally), gift, now);
                RecordMercenaryWarcryBuff(area, allyId, RallyingCryBuffRow, id, now + seconds, now);
            }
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
