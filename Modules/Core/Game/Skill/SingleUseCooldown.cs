

/// <summary>One accepted use, reserved before ordinary action side effects. Async continuations keep this original
/// witness; a later action may cancel it, but cancellation never refunds an accepted use.</summary>
public sealed record CooldownUseTicket(int Effect, int ActionToken, int ProjectileEpoch, bool Instant, bool Reserved = true,
    SingleUseCooldownState? State = null, int UseVersion = 0, Game.StanceUseReceipt? Stance = null)
{
    bool consumed;
    public IReadOnlyList<(SingleUseCooldownState State, int Version, ushort Skill)> SharedUses { get; init; } = [];
    // True when an instant cooldown reset/prevention roll (0x50cd/0x52e2) kept the use unspent and needs a
    // PlayerSingleUseCooldowns sync after action acknowledgement to clear client cooldown prediction.
    public bool CooldownReset { get; init; }
    public int ResetBaseMilliseconds { get; init; }
    // The cost paid when the use was accepted (mana, life), as the client pays it at the start of the use; null when the
    // admission paid nothing and the cast pays when its effect starts.
    public (uint Mana, uint Life)? Paid { get; init; }
    internal int? TotemPlacements { get; init; }
    internal int FrozenLegionUses { get; init; }
    internal bool RetaliationCritical { get; init; }
    /// <summary>The attack window reserved with this use, before movement or the native action echo.</summary>
    public (ushort Skill, double At, double Seconds)? Attack { get; init; }
    /// <summary>Main/off-hand attack times sampled before a Frenzy Charge cooldown bypass is spent, matching the client.</summary>
    internal (double Main, double Off)? PreBypassAttackSeconds { get; init; }
    internal int? EnduranceChargesAfterCost { get; set; }
    /// <param name="ignoreAction">A totem placement outlives the player's next action (the client's own Move taken
    /// inside its hold): the use stays current without the action token, every other check still applies.</param>
    public bool Current(Player player, bool ignoreAction = false)
    {
        return player.ProjectileActive(ProjectileEpoch) && player.PlayerLife > 0
            && (Instant || (ignoreAction || player.ActionCount == ActionToken) && player.ElementalAilments.ActionFactor(Game.AreaTime(player)) > 0 && !player.HitRecovery.Active(Game.AreaTime(player)))
            && (State is null || !Reserved || State.Uses > 1 || State.UseVersion == UseVersion)
            && (Stance is null || Stance.CurrentLocked(player));
    }
    public bool CommitNativeUse(Player player, ushort skillId) => CommitNativeUse(player, skillId, synchronizeProgress: false);

    internal bool CommitNativeUse(Player player, ushort skillId, bool synchronizeProgress)
    {
        if (!Current(player)) return false;
        if (Reserved)
        {
            if (CooldownReset)
                State?.SynchronizeNativeReset(skillId, ResetBaseMilliseconds);
            else
                State?.ConfirmNativeUse(UseVersion, skillId, synchronizeProgress || Instant && !player.Connection.LockstepClient);
            foreach (var (state, version, skill) in SharedUses)
                state.ConfirmNativeUse(version, skill, synchronizeProgress: true);
        }
        return true;
    }

    internal bool NeedsNativeRefresh => State?.NeedsNativeRefresh == true
        || SharedUses.Any(u => u.State.NeedsNativeRefresh);

    internal void DeferNativeRefreshUntil(long frame)
    {
        State?.DeferNativeRefreshUntil(frame);
        foreach (var (state, _, _) in SharedUses) state.DeferNativeRefreshUntil(frame);
    }

    public bool TryExecute(Player player, int effect)
    {
        if (!Reserved || consumed || Effect != effect || !Current(player)) return false;
        consumed = true;
        return true;
    }
}
