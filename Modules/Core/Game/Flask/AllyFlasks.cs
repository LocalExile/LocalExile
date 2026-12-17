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

    // Called inside the accepted charge transaction, in the area's frame, as ShareQuicksilverFlaskLocked is.
    static void ShareLifeFlaskLocked(Player player, byte slot, FlaskRecovery.Use recovery, double share,
        Func<uint, int> character, double now)
    {
        var origin = player.Walk.Position(now);
        var life = recovery with
        {
            Life = recovery.Life * share, InstantLife = recovery.InstantLife * share, ExtraLife = recovery.ExtraLife * share,
            Mana = 0, InstantMana = 0, ManaAtEnd = 0, RemovesLife = 0, RemovesMana = 0,
        };
        // The user's Zombies and Spectres already have this flask in full when it applies to them.
        bool raisedHaveIt = character(Stat.FlasksApplyToYourZombiesAndSpectres) != 0;
        foreach (var ally in AreaPlayers(player))
        {
            if (ally != player)
            {
                if (!LinkPeerPresent(player, ally) || ally.PlayerLife == 0) continue;
                if (Dist(ally.Walk.Position(now), origin) <= AllyFlaskRadius) ApplyAllyLifeFlaskLocked(ally, slot, life, now);
            }
            foreach (var minion in FlaskMinions(ally, raisedOnly: false))
                if (Dist(minion.Monster.Walk.Position(now), origin) <= AllyFlaskRadius
                    && minion.Monster.Effects[Stat.CannotBeAffectedByFlasks] == 0
                    && !(raisedHaveIt && ally == player && minion.Definition.Kind is "Zombie" or "Spectre"))
                    StartMinionRecoveryFlaskLocked(ally, minion, slot, life, now);
        }
    }

    static void ApplyAllyLifeFlaskLocked(Player ally, byte slot, FlaskRecovery.Use recovery, double now)
    {
        var stats = PlayerStatValues(ally);
        int Get(uint key) => stats.GetValueOrDefault(key);
        if (Get(Stat.CannotBeAffectedByFlasks) != 0) return;
        uint before = ally.PlayerLife;
        if (recovery.InstantLife > 0)
        {
            if (!LifeRecovery.NonLeechBlocked(Get))
            {
                uint life = (uint)Math.Clamp(Math.Floor(before + recovery.InstantLife), before,
                    Math.Max(before, Math.Min(ally.PlayerMaxLife, LifeCap(ally))));
                if (PetrifiedBlood.LifeCeiling(ally, PetrifiedBlood.RecoveryCeilingPct(Get)) is uint ceiling)
                    life = Math.Min(life, Math.Max(before, ceiling));
                ally.PlayerLife = life;
            }
            if (RecoveryFlasksRestoreEnergyShield(Get))
                ally.EnergyShield.Gain(recovery.InstantLife, Math.Min(EnergyShieldRecoveryCeiling(ally, Get), EnergyShieldGainCeiling(ally)));
            if (ally.PlayerLife != before)
            {
                LeechOf(ally).InstantLifeChanged = true;
                TrimLeechLocked(ally);
            }
        }
        if (!recovery.LifeStaysAtFull && ally.PlayerLife >= LifeCap(ally) && !CanRecoverFlaskEnergyShield(ally, Get)) return;
        bool hadLifeFlask = ally.FlaskEffects.AnyLife;
        if (recovery.ExtraLife > 0)
            ally.FlaskEffects.Start(new(slot, 0, 0, recovery.ExtraLife / FlaskRecovery.ExtraLifeSeconds, 0, now,
                now + FlaskRecovery.ExtraLifeSeconds, LifeStays: recovery.LifeStaysAtFull));
        // No item id: ids are local to each inventory, and the flask is not the ally's.
        var effects = Flasks.RecoveryEffects(recovery, slot, now, () => ally.NextBuff++, FlaskEffectLifeBuffRow, FlaskEffectManaBuffRow);
        StartRecoveryEffectsLocked(ally, effects, copy: false);
        if (FlaskBuffs)
            foreach (var effect in effects)
                ally.Area.Buffs.Set(ally.Id, Flasks.Buff(ally.Id, effect.Buff, effect.BuffRow, 0, effect.Ends - effect.Started,
                    [(uint)Math.Clamp(Math.Round(effect.LifePerSecond * 60), 0, uint.MaxValue)]));
        if (!hadLifeFlask && ally.FlaskEffects.AnyLife) PlayerStatBuffsChanged(ally);
    }
}
