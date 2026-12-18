public static partial class Game
{
    internal const int MercenaryStaticStrikeEffect = 4723;

    sealed record MercenaryStaticEnergy(SpawnedMonster Source, MonsterAttack Attack, ushort Sequence,
        double Until, double Interval, double Radius, double ChainRadius, int Starts, int Chains)
    {
        public double Next;
    }

    static readonly RuleTable<GameArea, Dictionary<uint, MercenaryStaticEnergy>> MercenaryStaticByArea = new();

    static void ApplyMercenaryStrikeContact(Player player, uint id, SpawnedMonster source, MonsterAttack attack,
        uint target, (int X, int Y) at, double now, ushort sequence = MonsterActionSequence)
    {
        if (attack.AreaRadius > 0) return;
        switch (attack.Effect)
        {
            case MercenaryImmolationEffect:
                ChargeMercenaryImmolation(player, id, source, attack, now, sequence);
                break;
            case MercenaryFrostBladesEffect when attack.Projectile is null:
                ReleaseMercenaryFrostBlades(player, id, source, attack, target, at, now, sequence);
                break;
            case int effect when attack.Projectile is null
                && (IsMercenaryMoltenStrike(effect) || effect == MercenaryVaalMoltenStrikeEffect && target != player.Id):
                ReleaseMercenaryMoltenStrike(player, id, source, attack, ProjectileSession.Vector(at), at, now, sequence);
                break;
            case MercenaryWildStrikeEffect when attack.Projectile is null:
                ReleaseMercenaryWildStrike(player, id, source, attack, target, at, now, sequence);
                break;
            case MercenaryStaticStrikeEffect:
                StartMercenaryStaticStrike(player, id, source, attack, now, sequence);
                break;
            case MercenaryHolyStrike:
                QueueMercenaryHolyArmament(player, id, source, attack.SkillId, target, at, now);
                break;
        }
    }

    static void StartMercenaryStaticStrike(Player player, uint id, SpawnedMonster source, MonsterAttack attack,
        double now, ushort sequence)
    {
        if (!source.Hostile || !source.CanFight(player) || !MonsterPresent(player, id, source)
            || MonsterDamageSuppressed(source, now)) return;
        var catalog = SkillsFor(player);
        var stats = GolemData.Skill(catalog, MercenaryStaticStrikeEffect, source.Level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        double duration = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), key => source.Effects[key], Get);
        if (duration <= 0) return;
        double interval = StaticStrikeIntervalMs(Get) / 1000d;
        double radius = SkillArea.Radius(25, Get, spell: false) * source.Effects.AreaScaleFactor;
        double chainRadius = Math.Max(1, Math.Round(radius * DamageFactor(Get(Stat.ChainingRangePlusPct))));
        int starts = Math.Max(1, Get(Stat.StaticStrikeNumberOfBeamTargets) + Get(Stat.StaticStrikeAdditionalNumberOfBeamTargets));
        int chains = FinalChainCount(Get(Stat.NumberOfChains), Get(Stat.SupportChainCountPlusPctFinal));
        var beam = attack with { AreaRadius = radius, Ranged = true,
            Damage = attack.Damage.Scale(DamageFactor(Get(Stat.StaticStrikeBeamDamagePlusPctFinal))) };
        var states = MercenaryStaticByArea.GetOrCreateValue(player.Area);
        double next = now + interval;
        if (states.TryGetValue(id, out var old))
        {
            if (ReferenceEquals(old.Source, source) && old.Until > now && old.Interval == interval) next = old.Next;
            if (old.Sequence != sequence) player.Area.Buffs.Clear(id, StaticStrikeBuffRow, id, tag: old.Sequence);
        }
        states[id] = new(source, beam, sequence, now + duration, interval, radius, chainRadius, starts, chains) { Next = next };
        player.Area.Buffs.Set(id, new(StaticStrikeBuffRow, id, sequence, U68: Buff.Seconds(duration),
            ActiveSkill: (attack.SkillId, catalog.ActionHash(MercenaryStaticStrikeEffect) ?? StaticStrikeActionHash), Tag: sequence));
    }

    static async Task TickMercenaryStaticStrike(Player player)
    {
        var area = player.Area;
        if (!MercenaryStaticByArea.TryGetValue(area, out var states) || states.Count == 0) return;
        List<(uint Id, MercenaryStaticEnergy Beam, (int X, int Y) From, HashSet<uint> Targets)> pulses = [];
        var peers = AreaPlayers(player).ToArray();
        await SendWorldBatch(player, [], _ =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused
                || !ReferenceEquals(player.Area, area)) return null;
            double now = AreaTime(player);
            foreach (var (id, beam) in states.ToArray())
            {
                if (beam.Until <= now || !MonsterPresent(player, id, beam.Source))
                {
                    states.Remove(id);
                    area.Buffs.Clear(id, StaticStrikeBuffRow, id, tag: beam.Sequence);
                    continue;
                }
                if (beam.Next > now) continue;
                beam.Next += (1 + Math.Floor((now - beam.Next) / beam.Interval)) * beam.Interval;
                var from = beam.Source.Walk.Position(now);
                var nearby = MercenaryCombatTargets(peers, area, beam.Source, now).ToArray();
                var chosen = SelectStaticStrikeBeamTargets(from, beam.Radius, beam.ChainRadius, beam.Starts, beam.Chains,
                    nearby, (_, _) => nearby).Select(c => c.Id).ToHashSet();
                if (chosen.Count > 0) pulses.Add((id, beam, from, chosen));
            }
            return null;
        });
        foreach (var (id, beam, from, chosen) in pulses)
        {
            double reach = beam.Radius + beam.Chains * beam.ChainRadius;
            await Task.WhenAll(peers.Select(peer => MonsterPeerAreaHit(peer, area, id, beam.Source, beam.Attack,
                from, reach, beam.Sequence, targets: chosen, current: () => MonsterPresent(peer, id, beam.Source))));
        }
    }

    // Targets that the shared AreaHitLocked contact path can actually hit, with the same eligibility filters as
    // MonsterPeerAreaHit: paused/immune/transferring peers must not consume a nearest-target or chain slot, and observed
    // friendly NPCs are yielded because AreaHitLocked hits them for their owner. Totems are only touched by projectiles
    // (HostileHit/TotemTakeHitLocked), so beam/area callers exclude them by default; Frost Blades projectile aim keeps them.
    static IEnumerable<(uint Id, (int X, int Y) Position)> MercenaryCombatTargets(IEnumerable<Player> peers,
        GameArea area, SpawnedMonster source, double now, bool includeTotems = false) =>
        MercenaryCombatTargetsCore(peers, area, source, now, includeTotems).DistinctBy(target => target.Id);

    static IEnumerable<(uint Id, (int X, int Y) Position)> MercenaryCombatTargetsCore(IEnumerable<Player> peers,
        GameArea area, SpawnedMonster source, double now, bool includeTotems)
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
            if (includeTotems)
                foreach (var totem in peer.Totems.All)
                    if (totem.Alive(now)) yield return (totem.Id, totem.At);
        }
    }

    static void RemoveMercenaryStaticStrikeOnUnload()
    {
        foreach (var (area, states) in MercenaryStaticByArea)
        {
            void Remove(GameArea world)
            {
                foreach (var (id, beam) in states) world.Buffs.Clear(id, StaticStrikeBuffRow, id, tag: beam.Sequence);
                states.Clear();
            }
            if (area.Driven && !area.Owned) area.Defer(Remove);
            else Remove(area);
        }
    }
}
