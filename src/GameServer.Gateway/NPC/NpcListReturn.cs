/// <summary>What an open NPC dialogue does next, in a moment: its option list comes back after a window over it closed, or,
/// when <paramref name="listShown"/>, the NPC's next talk follows a claimed reward. <paramref name="at"/>: AreaTime it was
/// asked for.</summary>
public sealed class NpcListReturn(uint npc, double at, bool listShown)
{
    public uint Npc => npc;
    public double At => at;
    public bool ListShown => listShown;
    /// <summary>A window close was received. Movement confirms it even if the close arrived first.</summary>
    public bool CloseRequested;
    /// <summary>The player walked or clicked an object meanwhile: the dialogue ends instead.</summary>
    public volatile bool WalkedOff;
}
