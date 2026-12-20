using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const ushort PestilentStrikeMarkRow = 1407;
    const ushort PestilentStrikeDamageRow = 1408;
    const int PestilentStrikeRadius = 27;
    const string PestilentStrikeNova = "Metadata/Effects/Spells/mamba_strike/mamba_nova.ao";

    sealed record PestilentMark(Player Caster, uint Source, double Until, double Seconds, int Radius, int PoisonPercentPerMinute,
        KillLootSupport Loot, double FatalPoisonDamage = 0, double FatalPoisonAt = 0);
    static readonly RuleTable<SpawnedMonster, PestilentMark> PestilentMarks = new();
    static readonly RuleTable<GameArea, Dictionary<uint, AreaChaosDot>> PestilentDots = new();

    const int MercenaryPestilentStrike = 10845;
    sealed record MercenaryPestilentMark(GameArea Area, uint VictimId, uint Caster, SpawnedMonster Source, double Until,
        double Seconds, int Radius, int PoisonPercentPerMinute);
    static readonly RuleTable<SpawnedMonster, MonsterContagion> MinionPestilentDots = new();
    static readonly RuleTable<object, MercenaryPestilentMark> MercenaryPestilentMarks = new();

    static void MarkMercenaryPestilentVictim(Player player, object victim, uint victimId, double expiryRate,
        uint caster, SpawnedMonster source, double now)
    {
        if (!source.Hostile || !source.CanFight(player) || MonsterDamageSuppressed(source, now)) return;
        var stats = GolemData.Skill(SkillsFor(player), MercenaryPestilentStrike, source.Level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        int Source(uint key) => source.Effects[key];
        int percent = Get(Stat.MambaStrikeDealPctOfAllPoisonTotalDamagePerMinute);
        double markTime = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), Source, Get);
        double damageTime = SkillDurationModifiers.Seconds(Get(Stat.BaseSecondarySkillEffectDuration), Source, Get,
            SkillDurationModifiers.Kinds.Secondary);
        if (percent <= 0 || markTime <= 0 || damageTime <= 0) return;
        int radius = (int)Math.Ceiling(SkillArea.Radius(PestilentStrikeRadius, Get, spell: false) * source.Effects.AreaScaleFactor);
        var area = player.Area;
        if (MercenaryPestilentMarks.TryGetValue(victim, out var prior) && (prior.Caster != caster || prior.Area != area || prior.VictimId != victimId))
            prior.Area.Buffs.Clear(prior.VictimId, PestilentStrikeMarkRow, prior.Caster);
        MercenaryPestilentMarks.AddOrUpdate(victim, new(area, victimId, caster, source, now + markTime / expiryRate, damageTime, radius, percent));
        area.Buffs.Set(victimId, new(PestilentStrikeMarkRow, caster, U68: Buff.Seconds(markTime), F6c: (float)expiryRate));
    }

    internal static void ClearMercenaryPestilentMark(Player player, double? now = null)
    {
        if (MercenaryPestilentMarks.TryGetValue(player, out var mark)
            && (now is null || now >= mark.Until || !ReferenceEquals(player.Area, mark.Area))
            && MercenaryPestilentMarks.Remove(player))
            mark.Area.Buffs.Clear(mark.VictimId, PestilentStrikeMarkRow, mark.Caster);
    }

    static void ResolveMercenaryPestilentPlayerDeath(Player player, double now)
    {
        if (!MercenaryPestilentMarks.TryGetValue(player, out _)) return;
        ResolveMercenaryPestilentDeath(player, player, player.Id, player.Walk.Position(now), now,
            player.IncomingAilments.RemainingPoisonDamage(now));
    }

    static void ResolveMercenaryPestilentMinionDeath(Player player, GolemState.Golem minion, double now, bool killed)
    {
        var m = minion.Monster;
        if (!MercenaryPestilentMarks.TryGetValue(m, out _)) return;
        var death = killed ? m.Poisons.RemainingAtDeath(now) : null;
        double at = death?.At ?? now;
        ResolveMercenaryPestilentDeath(player, m, minion.Id, m.Walk.Position(at), at, death?.Remaining ?? 0);
    }

    static void ResolveMercenaryPestilentDeath(Player player, object victim, uint victimId, (int X, int Y) at,
        double now, double remaining)
    {
        if (!MercenaryPestilentMarks.TryGetValue(victim, out var mark) || !MercenaryPestilentMarks.Remove(victim)) return;
        mark.Area.Buffs.Clear(mark.VictimId, PestilentStrikeMarkRow, mark.Caster);
        if (!(remaining > 0) || now >= mark.Until || !ReferenceEquals(player.Area, mark.Area)) return;
        int perMinute = (int)Math.Clamp(Math.Round(remaining * mark.PoisonPercentPerMinute / 100), 0, int.MaxValue);
        if (perMinute <= 0) return;
        var damage = new Dictionary<uint, int> { [Stat.BaseChaosDamageTakenPerMinute] = perMinute };
        var owners = AreaPlayers(player).Where(peer => !peer.Closed && !peer.LeavingArea
            && ReferenceEquals(peer.Area, mark.Area) && mark.Source.CanFight(peer)).ToArray();
        var peers = owners.Where(peer => peer.PlayerLife > 0 && Dist(peer.Walk.Position(now), at) <= mark.Radius).ToArray();
        Player? viewer = peers.FirstOrDefault();
        foreach (var owner in owners)
            foreach (var minion in owner.Golems.All.Values.Concat(owner.Reservations.Fighters.Values).Concat(owner.Summons.Fighters.Values))
            {
                var body = minion.Monster;
                if (minion.Id == victimId || body.Dead || body.Life == 0 || GolemIgnoresDots(minion)
                    || body.DamageImmune || MinionRecentlySummonedImmune(minion, now)
                    || Dist(body.Walk.Position(now), at) > mark.Radius) continue;
                var dot = MinionPestilentDots.GetOrCreateValue(body);
                double rate = body.RecipientDebuffRate;
                dot.Apply(now, new(perMinute / 60d, mark.Seconds / rate, mark.Radius), trackContagion: false);
                if (dot.ApplicationAt(now) is { } active && active.Cast.DamagePerSecond == perMinute / 60d)
                    ShowDot(owner, minion.Id, ref dot.Buff, ref dot.BuffSource, new(PestilentStrikeDamageRow, mark.Caster,
                        Values: [(uint)perMinute], U68: Buff.Seconds(mark.Seconds), F6c: (float)rate));
                viewer ??= owner;
            }
        if (viewer is null) return;
        SendAfter(player, 0, async () =>
        {
            await SpawnMonsterAreaEffect(viewer, mark.Area, mark.Caster, mark.Source, at, PestilentStrikeNova,
                mark.Radius, ArtMs(PestilentStrikeNova) / 1000d);
            foreach (var peer in peers)
                if (peer.PlayerUpdatesState is PlayerUpdatesState updates)
                    await AsPlayer(peer, updates, () => ReferenceEquals(peer.Area, mark.Area)
                        ? AddPlayerDebuff(peer, PestilentStrikeDamageRow, mark.Caster, damage, mark.Seconds, endsOnDeath: true)
                        : Task.CompletedTask);
        });
    }

    static bool IsPestilentStrike(string? effect) =>
        effect is "PestilentStrike" or "PestilentStrikeAltX" or "PestilentStrikeAltY";

    static bool HasPestilentDamage(GameArea area) => PestilentDots.TryGetValue(area, out var dots) && dots.Count > 0;

    static void MarkPestilentStrike(Player player, uint id, SpawnedMonster monster, int effect,
        IReadOnlyDictionary<uint, int> skill, IReadOnlyDictionary<uint, int> playerStats, double now, uint? sourceId = null)
    {
        int SkillStat(uint stat) => skill.GetValueOrDefault(stat);
        int PlayerStat(uint stat) => playerStats.GetValueOrDefault(stat);
        int percent = SkillStat(Stat.MambaStrikeDealPctOfAllPoisonTotalDamagePerMinute);
        double markTime = SkillDurationModifiers.Seconds(SkillStat(Stat.BaseSkillEffectDuration), PlayerStat, SkillStat);
        double damageTime = SkillDurationModifiers.Seconds(SkillStat(Stat.BaseSecondarySkillEffectDuration), PlayerStat,
            SkillStat, SkillDurationModifiers.Kinds.Secondary);
        if (percent <= 0 || markTime <= 0 || damageTime <= 0) return;
        uint source = sourceId ?? player.Id;
        if (PestilentMarks.TryGetValue(monster, out var previous) && previous.Source != source)
            player.Area.Buffs.Clear(id, PestilentStrikeMarkRow, previous.Source);
        int radius = sourceId is null ? SkillRadius(player, PestilentStrikeRadius, skill, spell: false, effect, playerStats)
            : SkillArea.Radius(PestilentStrikeRadius, key => ActorScale.Add(key, PlayerStat(key), SkillStat(key)), spell: false);
        double rate = monster.RecipientDebuffRate;
        PestilentMarks.AddOrUpdate(monster, new(player, source, now + markTime / rate, damageTime, radius, percent, KillLootSupport.Read(skill)));
        player.Area.Buffs.Set(id, new(PestilentStrikeMarkRow, source, U68: Buff.Seconds(markTime), F6c: (float)rate));
    }

    static void RecordPestilentFatalPoison(SpawnedMonster monster, double now, double remaining)
    {
        if (remaining > 0 && PestilentMarks.TryGetValue(monster, out var mark))
            PestilentMarks.AddOrUpdate(monster, mark with { FatalPoisonDamage = remaining, FatalPoisonAt = now });
    }

    static void RetimePestilentStrike(Player player, uint id, SpawnedMonster monster, double now, double oldRate, double rate)
    {
        if (PestilentMarks.TryGetValue(monster, out var mark) && mark.Until > now)
        {
            double until = RecipientEffectTime.RetimedDeadline(mark.Until, now, oldRate, rate);
            PestilentMarks.AddOrUpdate(monster, mark with { Until = until });
            player.Area.Buffs.Set(id, new(PestilentStrikeMarkRow, mark.Source,
                U68: Buff.Seconds((until - now) * rate), F6c: (float)rate));
        }
        if (PestilentDots.TryGetValue(player.Area, out var dots) && dots.TryGetValue(id, out var dot)
            && ReferenceEquals(monster, dot.Monster))
        {
            dot.Damage.RetimeExpiry(now, oldRate, rate);
            PresentPestilentDamage(player, id, monster, dot.Damage, now);
        }
    }

    static void SpreadPestilentStrike(Player player, uint id, SpawnedMonster monster, double now)
    {
        if (!PestilentMarks.TryGetValue(monster, out _) || monster.Life != 0) return;
        using var mutation = ProjectileMutation(player, advance: false);
        if (!PestilentMarks.TryGetValue(monster, out var mark) || !PestilentMarks.Remove(monster)) return;
        var area = player.Area;
        area.Buffs.Clear(id, PestilentStrikeMarkRow, mark.Source);
        var poisonAtDeath = monster.Poisons.RemainingAtDeath(now);
        double deathAt = mark.FatalPoisonDamage > 0 ? mark.FatalPoisonAt : poisonAtDeath?.At ?? now;
        if (deathAt >= mark.Until) return;
        var session = ProjectilesFor(player);
        if (!monster.CorpseConsumed && area.Monsters.GetValueOrDefault(id) == monster)
        {
            monster.CorpseConsumed = true;
            area.Monsters.Remove(id);
            session.WorldRecords(id, () => [InstanceProtocol.RemoveObject(id)], "Pestilent Strike consumes corpse", remove: true);
        }
        double remaining = (poisonAtDeath?.Remaining ?? 0) + mark.FatalPoisonDamage;
        if (remaining <= 0) return;
        double dps = remaining * mark.PoisonPercentPerMinute / 6000d;
        var at = monster.Walk.Position(deathAt);
        var cast = new MonsterContagion.Cast(dps, mark.Seconds, mark.Radius, Caster: mark.Caster) { Loot = mark.Loot };
        var dots = PestilentDots.GetOrCreateValue(area);
        foreach (var (targetId, target) in area.MonstersNear(at, mark.Radius, deathAt))
        {
            if (target.Dead || target.Life == 0 || !target.Hostile || target.OwnerId is not null
                || target.Invulnerable || target.Effects[Stat.BaseCannotBeDamaged] != 0
                || Dist(target.Walk.Position(deathAt), at) > mark.Radius) continue;
            if (!dots.TryGetValue(targetId, out var dot) || !ReferenceEquals(dot.Monster, target))
                dots[targetId] = dot = new(target, new());
            dot.Damage.Apply(deathAt, cast with { Seconds = mark.Seconds / target.RecipientDebuffRate }, trackContagion: false);
            PresentPestilentDamage(player, targetId, target, dot.Damage, now);
        }
        session.EnqueueLater(() => ShowContagionSpread(player, at, mark.Radius, PestilentStrikeNova, "Pestilent Strike"));
    }

    static void PresentPestilentDamage(Player player, uint id, SpawnedMonster monster, MonsterContagion dot, double now)
    {
        if (monster.Dead || monster.Life == 0 || dot.ApplicationAt(now) is not { } active)
        {
            EndDot(player, id, ref dot.Buff, dot.BuffSource);
            return;
        }
        double rate = monster.RecipientDebuffRate;
        ushort row = PestilentStrikeDamageRow;
        uint source = active.Cast.Caster?.Id ?? 0;
        uint perMinute = (uint)Math.Clamp(Math.Round(active.Cast.DamagePerSecond * 60), 0, int.MaxValue);
        ShowDot(player, id, ref dot.Buff, ref dot.BuffSource, new(row, source, Values: [perMinute],
            U68: Buff.Seconds((active.Until - now) * rate), F6c: (float)rate));
    }
}
