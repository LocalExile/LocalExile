using GameServer.Modding;

// A payment receipt is host data. It grants no permission without the current rule/action/skill checks.
public sealed record ChannelPaymentReceipt(ushort Skill, int Effect, int Action, int Generation, IModuleLifetime Rules)
{
    public double StartedAt { get; init; } = double.NaN;
    public (int Key, int Version, SingleUseCooldownState State)? DeferredCooldown { get; init; }
}

public sealed partial class Player
{
    public ChannelPaymentReceipt? PaidChannel;
    public (int Generation, CombatSourceContext Source) ChannelCombatSource;
    public double NonChaosDotBypassCarry;
    public double LightningGroundDotCarry;
    public double NonChaosDotTakenCarry;
    public double NonChaosDotManaCarry;
    public double ChaosDotBypassCarry;
    public double ChaosDotManaCarry;
}
