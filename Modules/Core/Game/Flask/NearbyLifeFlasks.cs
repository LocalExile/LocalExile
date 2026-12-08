public static partial class Game
{
    static double NearbyLifeFlaskShare(Flasks.Flask flask, Func<uint, int> stats) => flask.LifePerUse <= 0 ? 0
        : Math.Clamp(stats(Stat.LifeRecoveryFromFlasksInsteadAppliesToNearbyAlliesPct), 0, 100) / 100d;

    static FlaskRecovery.Use ScaleFlaskLife(FlaskRecovery.Use recovery, double scale) => recovery with
    {
        Life = recovery.Life * scale,
        InstantLife = recovery.InstantLife * scale,
        ExtraLife = recovery.ExtraLife * scale,
    };

    // The item data specifies "nearby" without a separate radius. Use the same radius as nearby ally life recovery on death.
    static IEnumerable<Player> LifeFlaskAllyOwners(Player source) =>
        (source.Instance?.PlayersExcept(source.Id) ?? []).Prepend(source)
            .Where(ally => ally.Area == source.Area && !ally.Closed && !ally.LeavingArea);

    static bool NearbyLifeFlaskMonster(SpawnedMonster ally, (int X, int Y) at, double now, bool stays) =>
        !ally.Dead && !ally.Hostile && ally.Life > 0 && !ally.WorldHidden
        && (ally.Life < ally.MaxLife || stays) && Dist(at, ally.Walk.Position(now)) <= AuraCatalog.BaseRadius
        && !LifeRecovery.NonLeechBlocked(key => ally.Effects[key]);

    static bool NearbyLifeFlaskPlayer(Player source, Player ally, (int X, int Y) at, double now, bool stays)
    {
        if (ReferenceEquals(source, ally) || ally.PlayerLife == 0
            || Dist(at, ally.Walk.Position(now)) > AuraCatalog.BaseRadius) return false;
        var stats = PlayerStatValues(ally);
        return stats.GetValueOrDefault(Stat.CannotBeAffectedByFlasks) == 0
            && !LifeRecovery.NonLeechBlocked(stats.GetValueOrDefault)
            && (ally.PlayerLife < LifeCap(ally) || stays);
    }

    static bool HasNearbyLifeFlaskTarget(Player source, FlaskRecovery.Use recovery, double now)
    {
        if (InTown(source) || recovery.Life + recovery.InstantLife + recovery.ExtraLife <= 0) return false;
        var at = source.Walk.Position(now);
        bool stays = recovery.LifeStaysAtFull && recovery.Life > 0;
        return LifeFlaskAllyOwners(source).Any(ally =>
            NearbyLifeFlaskPlayer(source, ally, at, now, stays)
            || FlaskMinions(ally, raisedOnly: false).Any(minion => NearbyLifeFlaskMonster(minion.Monster, at, now, stays))
            || ally.Companion is { } companion && NearbyLifeFlaskMonster(companion.Monster, at, now, stays));
    }

    static void ApplyNearbyLifeFlaskLocked(Player source, byte slot, FlaskRecovery.Use recovery, double share,
        int recoveryAtEnd, double now)
    {
        if (InTown(source)) return;
        var at = source.Walk.Position(now);
        var life = ScaleFlaskLife(recovery, share) with { Mana = 0, InstantMana = 0, ManaAtEnd = 0 };
        bool stays = life.LifeStaysAtFull && life.Life > 0;
        foreach (var ally in LifeFlaskAllyOwners(source))
        {
            if (NearbyLifeFlaskPlayer(source, ally, at, now, stays))
            {
                var leech = LeechOf(ally);
                uint before = ally.PlayerLife;
                ally.PlayerLife = (uint)Math.Min(LifeCap(ally), Math.Floor(before + life.InstantLife));
                leech.InstantLifeChanged |= ally.PlayerLife != before;
                if (ally.PlayerLife < LifeCap(ally) || stays)
                    foreach (var effect in NearbyLifeFlaskEffects(ally, source.Id, ally.Id, slot, life, recoveryAtEnd, now))
                        ally.FlaskEffects.Start(effect);
                TrimLeechLocked(ally);
            }
            foreach (var minion in FlaskMinions(ally, raisedOnly: false))
                if (NearbyLifeFlaskMonster(minion.Monster, at, now, stays))
                    StartMinionRecoveryFlaskLocked(ally, minion, slot, life, now, recoveryAtEndPct: recoveryAtEnd, source: source.Id);
            if (ally.Companion is not { } companion || !NearbyLifeFlaskMonster(companion.Monster, at, now, stays)) continue;
            var body = companion.Monster;
            uint previous = body.Life;
            body.Life = (uint)Math.Min(body.MaxLife, body.Life + Math.Floor(life.InstantLife));
            if (body.Life != previous)
                ally.Minions.OutputQueue.Add(new([], null, companion.EntityId, body, PlayerMinions.OutputKind.Life));
            if (body.Life < body.MaxLife || stays)
                foreach (var effect in NearbyLifeFlaskEffects(ally, source.Id, companion.EntityId, slot, life, recoveryAtEnd, now))
                    (companion.ReceivedLifeFlasks ??= new()).Start(effect);
        }
    }

    static IEnumerable<Flasks.Effect> NearbyLifeFlaskEffects(Player owner, uint source, uint target, byte slot,
        FlaskRecovery.Use life, int recoveryAtEnd, double now)
    {
        foreach (var effect in Flasks.RecoveryEffects(life, slot, now, () => owner.NextBuff++, FlaskEffectLifeBuffRow, FlaskEffectManaBuffRow))
        {
            if (FlaskBuffs)
                owner.Area.Buffs.Set(target, new(effect.BuffRow, source,
                    Values: [(uint)Math.Clamp(Math.Round(effect.LifePerSecond * 60), 0, uint.MaxValue)],
                    U68: Buff.Seconds(effect.Ends - now), Tag: effect.Buff));
            yield return effect with { Source = source, RecoverLifeAtEndPct = recoveryAtEnd };
        }
        if (life.ExtraLife > 0)
            yield return new(slot, 0, 0, life.ExtraLife / FlaskRecovery.ExtraLifeSeconds, 0, now,
                now + FlaskRecovery.ExtraLifeSeconds, LifeStays: life.LifeStaysAtFull) { Source = source };
    }

    public static double AdvanceCompanionLifeFlasksLocked(Player owner, ActiveCompanion companion, double from, double to)
    {
        if (companion.ReceivedLifeFlasks is not { } effects) return 0;
        var monster = companion.Monster;
        foreach (var effect in effects.End(e => e.EndsWhenFull(monster.Life >= monster.MaxLife, manaFull: true)))
            Clear(effect);
        var result = effects.Advance(from, to);
        foreach (var effect in result.Ended)
            Clear(effect);
        if (!effects.Any) companion.ReceivedLifeFlasks = null;
        return LifeRecovery.NonLeechBlocked(key => monster.Effects[key]) ? 0
            : result.Life + result.Ended.Sum(e => monster.MaxLife * (double)e.RecoverLifeAtEndPct / 100);

        void Clear(Flasks.Effect effect)
        {
            if (effect.Buff != 0) owner.Area.Buffs.Clear(companion.EntityId, effect.BuffRow, effect.Source, tag: effect.Buff);
        }
    }
}
