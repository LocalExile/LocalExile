using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    sealed class ChargePoolRefresh { public bool Pending; }
    static readonly Store<Player, ChargePoolRefresh> ChargePoolRefreshes = new();

    // Resolve the batch once, before any output await. Only current-state presentation remains queued, so a delayed
    // hook/send cannot replay historical events through the live ticker or resurrect their expired deadlines.
    static ChargeEvent.Kill? CommitAcceptedChargeBatchLocked(Player player, IReadOnlyList<PlayerMinions.AcceptedCharges> accepted,
        IReadOnlyDictionary<uint, int> playerStats, bool afterKillRecovery = true)
    {
        if (player.PlayerLife == 0 || accepted.Count == 0) return null;
        for (int i = 0; i < accepted.Count; i++)
            TryGainElusiveLocked(player, accepted[i].Critical && !accepted[i].KillEvent, accepted[i].KillEvent, accepted[i].At);
        var session = ChargesOf(player);
        int Get(uint key) => playerStats.GetValueOrDefault(key);
        session.Observe(Get);
        int count = accepted.Count;
        var events = new ChargeEvent[count];
        Func<uint, int>? killSkill = null;
        bool checkedKillSkill = false;
        double at = double.NegativeInfinity;
        for (int i = 0; i < count; i++)
        {
            var e = accepted[i];
            if (e.At > at) at = e.At;
            Func<uint, int>? lookup = null;
            var skill = e.Skill;
            if (skill is null && e.KillEvent)
            {
                if (!checkedKillSkill)
                {
                    var taken = TakeAcceptedKillSkill(player);
                    killSkill = taken is null ? null : taken.GetValueOrDefault;
                    checkedKillSkill = true;
                }
                lookup = killSkill;
            }
            else if (skill is not null)
                lookup = skill.GetValueOrDefault;
            events[i] = e.KillEvent
                ? new ChargeEvent.Kill(e.Rarity, e.Frozen, e.Poisons, lookup)
                {
                    Monster = e.Monster,
                    Ignited = e.Ignited,
                    Chilled = e.Chilled,
                    Shocked = e.Shocked,
                    Cursed = e.Cursed,
                    WitherStacks = e.WitherStacks,
                    Taunted = e.Taunted,
                }
                : new ChargeEvent.Hit(e.Critical, true, null, e.Rarity, e.Effect, lookup, e.Killed, e.Primary, e.Frozen,
                    e.Bleeding, e.Marked, e.SelfBleeding, e.SelfPoisoned)
                {
                    Monster = e.Monster,
                    NoArmour = e.NoArmour,
                    NoEvasion = e.NoEvasion,
                    Ignited = e.Ignited,
                    Chilled = e.Chilled,
                    Shocked = e.Shocked,
                    Cursed = e.Cursed,
                    Taunted = e.Taunted,
                };
        }
        var step = session.Admit(at, events, Get, () => WeaponProfileFor(player), player.PlayerLife > 0, AreaRng(player));
        ChargeEvent.Kill? lastKill = null;
        for (int i = 0; i < events.Length; i++)
        {
            var e = events[i];
            var raised = TriggerDepth != 0 ? e with { Depth = TriggerDepth } : e;
            EffectRules.Run(player, raised);
            if (e is not ChargeEvent.Hit) GameEvents.RaiseCombat(player, raised);
            if (raised is ChargeEvent.Kill killEvent)
            {
                lastKill = killEvent;
                if (afterKillRecovery && player.PlayerLife > 0) GainAfterKillRecovery(player, killEvent);
            }
        }
        foreach (string line in step.Log) Console.WriteLine($"[gateway] {player.Connection.Remote} {line} (accepted contact)");
        ChargeSideEffectsLocked(player, session, at);
        // Charge counts change on almost every hit; the charge ticker publishes the stats once per step instead of
        // rebuilding the full skill list per hit (the 2026-11-05 log: 4 PlayerSkills builds in 80 ms, each inside the
        // send gate, and 0x0025 handlers at 50-200 ms).
        if (step.CountsChanged) { ChargePoolRefreshes.GetOrCreateValue(player).Pending = true; WakeCharges(player); }
        player.Minions.OutputQueue.Add(new([], null, Kind: PlayerMinions.OutputKind.Charges, Charges: accepted));
        return lastKill;
    }

    static byte[]? AcceptedChargePresentationLocked(Player player, string remote)
    {
        if (player.PlayerLife == 0) return null;
        // The charge ticker publishes the stats at its own cadence; a per-hit revision here rebuilt PlayerSkills for
        // every charge change, inside the send gate.
        var (packet, _) = CurrentChargePresentationLocked(player, remote);
        return packet;
    }

    // A hint only: no buff ids or shown records change until a sender owns the real cipher gate.
    static bool ChargePresentationPending(ChargeSession session, double? now = null) =>
        session.State.Brine.PresentationPending || Charges.Types.Any(type =>
    {
        if (now is double at && session.PresentationHeld(type, at)) return false;
        int count = session.Effective(type); var old = session.State.Presented[(int)type];
        if (session.NeedsForcedPresentation(type) && (count != 0 || old.Buff != 0)) return true;
        double expires = session.State.Held(type) > session.Limits(type).Minimum ? session.State.ExpiresAt(type) : double.PositiveInfinity;
        return (count != 0 || old.Buff != 0) && !(old.Count == count &&
            (count == 0 || old.ExpiresAt == expires && old.Converted == session.Converted(type)));
    });

    // All consumers build/acknowledge the entire native change in the area's frame at their actual send gate.
    // No producer may buffer a tail of this presentation for separate later sends.
    static (byte[]? Packet, bool CountsChanged) CurrentChargePresentationLocked(Player player, string remote)
    {
        var session = ChargesOf(player); double now = ProjectileWorldTime(player);
        var step = session.Refresh(now);
        if (step.CountsChanged) { ChargePoolRefreshes.GetOrCreateValue(player).Pending = true; WakeCharges(player); }
        foreach (var change in session.Presentation(now, () => 1))
            Console.WriteLine($"[gateway] {remote} => charge buff {ChargeBuffs.Apply(change, player, type => ChargeArtVisual(player, type))}");
        if (session.State.Brine.PresentationPending)
            Console.WriteLine($"[gateway] {remote} => charge buff {ChargeBuffs.ApplyBrine(player, now)}");
        return (null, step.CountsChanged);
    }

    static void CommitAcceptedCritFlasksLocked(Player player, IReadOnlyDictionary<uint, int> playerStats, double at)
    {
        if (!player.FlaskChargeCarry.CritReady(at)) return;
        IReadOnlyDictionary<uint, int>? stats = playerStats;
        var bar = CritFlaskBar(player, ref stats);
        if (bar.TrueForAll(static f => f.Full && !f.TriggerFull)) return;
        bool precision = AffectingAuras(player).Any(a => a.EffectId == "Precision");
        var gains = FlaskCharges.OnCrit(bar, PlayerFlaskCritSources(player, playerStats, precision), player.FlaskChargeCarry, at, AreaRng(player).Next);
        if (gains.Count > 0) player.Minions.FlaskRewards.Add(new(MonsterRarity.Normal, gains));
    }

    static List<(uint Id, int Chance, int Sure, bool Full, bool TriggerFull)> CritFlaskBar(Player player,
        ref IReadOnlyDictionary<uint, int>? stats)
    {
        var flasks = Flasks.OrderedBar(ItemsOf(player));
        if (flasks.Count == 0) return [];
        var catalog = ItemsFor(player);
        var result = new List<(uint Id, int Chance, int Sure, bool Full, bool TriggerFull)>(flasks.Count);
        for (int i = 0; i < flasks.Count; i++)
        {
            var flask = flasks[i];
            var local = FlaskLocalStats(player, flask.Item);
            int? maximum = catalog.ByHash(flask.Item.TypeHash) is { } type && catalog.FlaskChargesOf(type) is { } basis
                ? FlaskCharges.Of(basis, local).MaxCharges : null;
            bool atMax = maximum is not int max || flask.Item.Charges >= max;
            bool triggerFull = maximum.HasValue && atMax && ShouldTriggerFullFlask(player, flask, local, ref stats);
            bool canGain = (!atMax || triggerFull)
                && CanGainFlaskCharges(player, flask, local, stats ??= PlayerStatValues(player));
            result.Add((flask.Id, local.GetValueOrDefault(Stat.LocalRechargeOnCritPct),
                local.GetValueOrDefault(Stat.LocalRechargeOnCrit), atMax || !canGain, triggerFull && canGain));
        }
        return result;
    }
}
