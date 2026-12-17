using GameServer.Core.Protocol.Instance;

// The Druggery: "100% of Life Recovery from Flasks is applied to nearby Allies instead of You"
// (life_recovery_from_flasks_instead_applies_to_nearby_allies_%). The amount, rate and duration are the user's; each
// ally's own recovery rate and ceilings apply as it is paid out. The use keeps its effect on the user, without its life.
public static partial class Game
{
    // poewiki, The Druggery: 7.5 metres. The client's tables hold no radius for the stat.
    const int AllyFlaskRadius = 75;

    /// <summary>The part of a flask's life that goes to the allies nearby, 0 to 1.</summary>
    static double AllyFlaskShare(Func<uint, int> character) =>
        Math.Clamp(character(Stat.LifeRecoveryFromFlasksInsteadAppliesToNearbyAlliesPct) / 100d, 0, 1);

    static void ApplyAllyInstantLifeLocked(Player ally, double amount, Func<uint, int> Get)
    {
        if (amount <= 0 || ally.PlayerLife == 0) return;
        uint before = ally.PlayerLife;
        if (!LifeRecovery.NonLeechBlocked(Get))
        {
            uint life = (uint)Math.Clamp(Math.Floor(before + amount), before,
                Math.Max(before, Math.Min(ally.PlayerMaxLife, LifeCap(ally))));
            if (PetrifiedBlood.LifeCeiling(ally, PetrifiedBlood.RecoveryCeilingPct(Get)) is uint ceiling)
                life = Math.Min(life, Math.Max(before, ceiling));
            ally.PlayerLife = life;
        }
        if (RecoveryFlasksRestoreEnergyShield(Get))
            ally.EnergyShield.Gain(amount, Math.Min(EnergyShieldRecoveryCeiling(ally, Get), EnergyShieldGainCeiling(ally)));
        if (ally.PlayerLife != before)
        {
            LeechOf(ally).InstantLifeChanged = true;
            TrimLeechLocked(ally);
        }
    }

    // The life a mana flask copies from its non-instant mana recovery is not a mana pool on the ally: it is a life
    // recovery stream with no flask buff of its own, running independently of the ally's life-flask queue as the copy
    // does on the user's mana queue.
    static IEnumerable<Flasks.Effect> CopiedManaLifeEffects(FlaskRecovery.Use recovery, double life, double seconds,
        byte slot, double now)
    {
        if (life <= 0 || seconds <= 0) yield break;
        var copyUse = new FlaskRecovery.Use(Life: life, Mana: 0, Seconds: seconds, InstantLife: 0, InstantMana: 0,
            RemovesLife: 0, RemovesMana: 0, ManaAtEnd: 0, LifeStaysAtFull: recovery.LifeStaysAtFull, ManaStaysAtFull: false,
            ExtraLife: 0, NoQueue: true, LifeSeconds: seconds, ManaSeconds: seconds);
        foreach (var effect in Flasks.RecoveryEffects(copyUse, slot, now, () => 0, 0, 0))
            yield return effect;
    }

    // Called inside the accepted charge transaction, in the area's frame, as ShareQuicksilverFlaskLocked is.
    static void ShareLifeFlaskLocked(Player player, byte slot, FlaskRecovery.Use recovery, double share, bool copyLife,
        int manaFlaskLifePct, bool ownMinionsHandled, Func<uint, int> character, double now)
    {
        var origin = player.Walk.Position(now);
        var life = recovery with
        {
            Life = recovery.Life * share, InstantLife = recovery.InstantLife * share, ExtraLife = recovery.ExtraLife * share,
            Mana = 0, InstantMana = 0, ManaAtEnd = 0, RemovesLife = 0, RemovesMana = 0,
        };
        double copySeconds = recovery.ManaSeconds ?? recovery.Seconds;
        double copiedLife = copyLife ? recovery.Mana * share : 0;
        double manaFlaskInstant = manaFlaskLifePct > 0
            ? Math.Floor(player.PlayerMaxLife * (manaFlaskLifePct / 100d) * share) : 0;
        // The user's Zombies and Spectres already have this flask in full when it applies to them.
        bool raisedHaveIt = character(Stat.FlasksApplyToYourZombiesAndSpectres) != 0;
        foreach (var ally in AreaPlayers(player))
        {
            if (ally != player)
            {
                if (!LinkPeerPresent(player, ally) || ally.PlayerLife == 0) continue;
                if (Dist(ally.Walk.Position(now), origin) <= AllyFlaskRadius)
                    ApplyAllyLifeFlaskLocked(ally, slot, life, now, manaFlaskInstant, copiedLife, copySeconds);
            }
            else if (ownMinionsHandled) continue;
            foreach (var minion in FlaskMinions(ally, raisedOnly: false))
                if (Dist(minion.Monster.Walk.Position(now), origin) <= AllyFlaskRadius
                    && minion.Monster.Effects[Stat.CannotBeAffectedByFlasks] == 0
                    && !(raisedHaveIt && ally == player && minion.Definition.Kind is "Zombie" or "Spectre"))
                    StartMinionRecoveryFlaskLocked(ally, minion, slot, life, now,
                        extraInstantLife: manaFlaskInstant, copiedLife: copiedLife, copiedLifeSeconds: copySeconds);
        }
    }

    static void ApplyAllyLifeFlaskLocked(Player ally, byte slot, FlaskRecovery.Use recovery, double now,
        double extraInstantLife = 0, double copiedLife = 0, double copiedLifeSeconds = 0)
    {
        var stats = PlayerStatValues(ally);
        int Get(uint key) => stats.GetValueOrDefault(key);
        if (Get(Stat.CannotBeAffectedByFlasks) != 0) return;
        double instantLife = recovery.InstantLife + extraInstantLife;
        if (instantLife > 0) ApplyAllyInstantLifeLocked(ally, instantLife, Get);
        if (!recovery.LifeStaysAtFull && ally.PlayerLife >= LifeCap(ally) && !CanRecoverFlaskEnergyShield(ally, Get)) return;
        bool hadRecoveryFlask = ally.FlaskEffects.Any;
        bool hadLifeFlask = ally.FlaskEffects.AnyLife;
        if (recovery.ExtraLife > 0)
            ally.FlaskEffects.Start(new(slot, 0, 0, recovery.ExtraLife / FlaskRecovery.ExtraLifeSeconds, 0, now,
                now + FlaskRecovery.ExtraLifeSeconds, LifeStays: recovery.LifeStaysAtFull));
        // No item id: ids are local to each inventory, and the flask is not the ally's.
        var effects = Flasks.RecoveryEffects(recovery, slot, now, () => ally.NextBuff++, FlaskEffectLifeBuffRow, FlaskEffectManaBuffRow);
        if (copiedLife > 0 && copiedLifeSeconds > 0)
            effects.AddRange(CopiedManaLifeEffects(recovery, copiedLife, copiedLifeSeconds, slot, now));
        StartRecoveryEffectsLocked(ally, effects, copy: false);
        if (FlaskBuffs)
            foreach (var effect in effects)
                if (effect.Buff != 0 && effect.BuffRow != 0)
                    ally.Area.Buffs.Set(ally.Id, Flasks.Buff(ally.Id, effect.Buff, effect.BuffRow, 0, effect.Ends - effect.Started,
                        [(uint)Math.Clamp(Math.Round(effect.LifePerSecond * effect.LifeShare * 60), 0, uint.MaxValue)]));
        if (!hadRecoveryFlask && ally.FlaskEffects.Any || !hadLifeFlask && ally.FlaskEffects.AnyLife)
        {
            RecomputePoolsAndSpeed(ally);
            PlayerStatBuffsChanged(ally);
            Automation(ally).StatRevision++;
        }
    }

    // A utility flask's instant life recovery (Forbidden Taste, and an endurance-charge-consuming unique flask) is
    // shared by the same stat: the user's computed amount, scaled by the share and paid to each ally with its own
    // ceilings and Energy Shield conversion. Self damage and the utility buff stay with the user.
    static void ShareInstantLifeToAlliesLocked(Player player, double amount, double share, Func<uint, int> character, double now)
    {
        if (amount <= 0 || share <= 0 || player.PlayerLife == 0) return;
        double each = Math.Floor(amount * share);
        if (each <= 0) return;
        var origin = player.Walk.Position(now);
        bool raisedHaveIt = character(Stat.FlasksApplyToYourZombiesAndSpectres) != 0;
        foreach (var ally in AreaPlayers(player))
        {
            if (ally != player)
            {
                if (!LinkPeerPresent(player, ally) || ally.PlayerLife == 0) continue;
                if (Dist(ally.Walk.Position(now), origin) > AllyFlaskRadius) continue;
                var stats = PlayerStatValues(ally);
                if (stats.GetValueOrDefault(Stat.CannotBeAffectedByFlasks) != 0) continue;
                ApplyAllyInstantLifeLocked(ally, each, key => stats.GetValueOrDefault(key));
            }
            foreach (var minion in FlaskMinions(ally, raisedOnly: false))
                if (Dist(minion.Monster.Walk.Position(now), origin) <= AllyFlaskRadius
                    && minion.Monster.Effects[Stat.CannotBeAffectedByFlasks] == 0
                    && !(raisedHaveIt && ally == player && minion.Definition.Kind is "Zombie" or "Spectre"))
                    RecoverMinionLifeLocked(ally, minion, (long)Math.Min(long.MaxValue, each));
        }
    }
}
