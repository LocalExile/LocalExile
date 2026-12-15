public static partial class Game
{
    // Placement and expiry update the area list. Contacts only inspect owners with a live source.
    static readonly RuleTable<GameArea, Player[]> RejuvenationCasters = new();
    static readonly RuleTable<GameArea, Player[]> RejuvenationRedirectCasters = new();
    static readonly RuleTable<Player, AuraPotency> RejuvenationPotencies = new();

    sealed record AuraPotency(int Percent);

    static (Player Owner, TotemState.Totem Totem)? RejuvenationTotemAt(Player recipient, (int X, int Y) at,
        bool preferRegeneration = false)
    {
        var sources = preferRegeneration ? RejuvenationCasters : RejuvenationRedirectCasters;
        if (recipient.Frames.Area is not { } area || !sources.TryGetValue(area, out var casters)) return null;
        (Player Owner, TotemState.Totem Totem)? source = null;
        double strongest = double.NegativeInfinity;
        double distance = double.PositiveInfinity;
        void Consider(Player owner)
        {
            if (owner.Closed || owner.LeavingArea || owner.PlayerLife == 0
                || owner.Frames.Area != area || owner.Totems.All.Count == 0) return;
            double now = AreaTime(owner);
            foreach (var totem in owner.Totems.All)
            {
                if (totem.Aura is not { } aura || !totem.Alive(now)
                    || !preferRegeneration && aura.HitRedirectPercent <= 0) continue;
                double reach = Dist(totem.At, at);
                if (reach > aura.Radius) continue;
                double strength = preferRegeneration ? LifeRegenerationRate(owner, aura) : RejuvenationRedirectPct(owner, aura);
                if (strength < strongest || strength == strongest && reach >= distance) continue;
                source = (owner, totem);
                strongest = strength;
                distance = reach;
            }
        }
        foreach (var owner in casters) Consider(owner);
        return source;
    }

    static int RejuvenationRedirectPct(Player owner, TotemState.Aura aura) =>
        Math.Clamp((int)TotemAuraStat(owner, aura, aura.HitRedirectPercent), 0, 100);

    static void SyncRejuvenationAllyZones(Player owner, double now, bool leaving = false)
    {
        if (owner.Frames.Area is not { } area) return;
        List<TotemState.Totem>? live = null;
        bool redirectsHits = false;
        if (!leaving)
        {
            foreach (var t in owner.Totems.All)
                if (t.Aura is { } aura && t.Alive(now))
                {
                    (live ??= []).Add(t);
                    redirectsHits |= aura.HitRedirectPercent > 0;
                }
        }
        // Ordinary totems share regeneration. Keep them out of the per-hit redirect lookup.
        bool registrationChanged = SetRejuvenationCaster(RejuvenationCasters, area, owner, live is not null);
        SetRejuvenationCaster(RejuvenationRedirectCasters, area, owner, redirectsHits);
        if (live is null)
        {
            if (!registrationChanged) return;
            RejuvenationPotencies.Remove(owner);
        }
        else
        {
            int potency = owner.Pools.AuraEffectPct;
            if (!RejuvenationPotencies.TryGetValue(owner, out var previous) || potency != previous.Percent)
            {
                RejuvenationPotencies.AddOrUpdate(owner, new(potency));
                MarkPlayerStats(owner, PlayerStatStep.TotemAura);
                foreach (var totem in live)
                    foreach (var id in ZoneMembers(owner, owner.Id, ZoneKind.RejuvenationTotemAllies, totem.Id))
                        MarkAlly(id);
            }
        }

        SyncZones(owner, owner.Id, ZoneKind.RejuvenationTotemAllies,
            live is null ? [] : live.Select(t => (t.Id, t.Aura!.Radius, t.At)),
            new(ReachesPlayersBut(owner.Id), Changed: MarkAlly));

        void MarkAlly(EntityId id)
        {
            if (AreaPlayer(owner, id.Value) is not { } ally) return;
            MarkPlayerStats(ally, PlayerStatStep.TotemAura);
            PresentNearby(ally);
        }
    }

    static bool SetRejuvenationCaster(RuleTable<GameArea, Player[]> sources, GameArea area, Player owner, bool active)
    {
        var casters = sources.TryGetValue(area, out var known) ? known : [];
        if ((Array.IndexOf(casters, owner) >= 0) == active) return false;
        if (active) sources.AddOrUpdate(area, [.. casters, owner]);
        else if (casters.Length == 1) sources.Remove(area);
        else sources.AddOrUpdate(area, casters.Where(p => !ReferenceEquals(p, owner)).ToArray());
        return true;
    }

    static Task SendReceivedTotemAura(Player player)
    {
        if (player.Totems.All.Count > 0) return Task.CompletedTask;
        if (player.Totems.SentAuraTotem == 0
            && (player.Frames.Area is not { } area || !RejuvenationCasters.TryGetValue(area, out _)))
            return Task.CompletedTask;
        return SendWorldBatch(player, [], admission =>
        {
            if (!CurrentGameWork || player.Paused || player.Closed || player.LeavingArea) return null;
            var bytes = new WorldRecordBuilder(player, admission);
            SyncReceivedTotemAuraLocked(player, AreaTime(player), bytes);
            return bytes.Count == 0 ? null : bytes.Build();
        });
    }

    internal static void EndRejuvenationTotemAura(Player owner)
    {
        using var frame = ProjectileMutation(owner, advance: false);
        SyncRejuvenationAllyZones(owner, AreaTime(owner), leaving: true);
    }

    static (uint Stat, int Value)[] RejuvenationAuraStats(uint[] keys, IReadOnlyDictionary<uint, int> own, int manaPct)
    {
        var result = new List<(uint Stat, int Value)>();
        foreach (uint key in keys)
        {
            int value = own.GetValueOrDefault(key);
            if (value == 0) continue;
            result.Add((key, value));
            // Both rates are per minute. Recipients apply the owner's aura effect once to each.
            if (key == Stat.BaseLifeRegenerationRatePerMinute && manaPct > 0)
            {
                int mana = ActorScale.Saturate((long)value * manaPct / 100);
                if (mana > 0) result.Add((Stat.BaseManaRegenerationRatePerMinute, mana));
            }
        }
        return [.. result];
    }

    static double TotemAuraStat(Player source, TotemState.Aura aura, int value) =>
        Math.Round(value * Math.Max(0d, 100d + source.Pools.AuraEffectPct + aura.SkillAuraEffectPct) / 100d,
            MidpointRounding.AwayFromZero);

    static double LifeRegenerationRate(Player owner, TotemState.Aura aura)
    {
        var stats = aura.Stats;
        for (int i = 0; i < stats.Count; i++)
            if (stats[i].Stat == Stat.BaseLifeRegenerationRatePerMinute)
                return TotemAuraStat(owner, aura, stats[i].Value);
        return 0;
    }

    static (Player Owner, TotemState.Totem Totem)? ReceivedTotemAura(Player player, double now)
    {
        var own = TotemAuraCovering(player, now);
        var nearby = RejuvenationTotemAt(player, player.Walk.Position(now), preferRegeneration: true);
        if (nearby is not { } external)
            return own is null ? null : (player, own);
        return own?.Aura is { } local && LifeRegenerationRate(player, local)
            >= LifeRegenerationRate(external.Owner, external.Totem.Aura!)
            ? (player, own) : external;
    }

    public static double CompanionLifeRegeneration(Player owner, SpawnedMonster companion, double now)
    {
        var at = companion.Walk.Position(now);
        int strongest = 0;
        foreach (var ally in AreaPlayers(owner))
        {
            if (ally.Closed || ally.LeavingArea || !ally.FlaskGrounds.Any) continue;
            double time = AreaTime(ally);
            foreach (var ground in ally.FlaskGrounds.Grounds)
                if (ground.Kind == FlaskGrounds.Kind.ConsecratedGround && time < ground.Ends
                    && (ground.SourceAlive?.Invoke(time) ?? true) && ground.Covers(at))
                    strongest = Math.Max(strongest, ground.LifeRegenerationPerMinutePct);
        }
        return RejuvenationMinionRegeneration(owner, companion, now) + companion.MaxLife * (double)strongest / 6000;
    }

    static double RejuvenationMinionRegeneration(Player owner, SpawnedMonster minion, double now)
    {
        return RejuvenationTotemAt(owner, minion.Walk.Position(now), preferRegeneration: true) is { } source
            ? LifeRegenerationRate(source.Owner, source.Totem.Aura!) / 60d : 0;
    }
}
