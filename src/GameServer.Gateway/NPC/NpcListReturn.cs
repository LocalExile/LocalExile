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
    /// <summary>When <see cref="ListShown"/> follows a claimed reward, true until the single expected C→S 0x0085
    /// from closing inventory 0x600 is swallowed or the continuation settles.</summary>
    public bool ExpectRewardClose;
    /// <summary>The player walked or clicked an object meanwhile: the dialogue ends instead.</summary>
    public volatile bool WalkedOff;
}
