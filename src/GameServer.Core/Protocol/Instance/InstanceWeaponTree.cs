using System.Numerics;
using System.Runtime.CompilerServices;

namespace GameServer.Core.Protocol.Instance;

/// <summary>
/// The Mods component's flag bit 7 record (<c>0x1424bdb90</c>, the 0x1c8 bytes at <c>+0x140</c>): a Crucible weapon
/// tree. The client has no item component for it, so the whole tree travels inside the Mods component, right after
/// <see cref="MagicProperties"/> and before the trailing <see cref="Item.MemoryStrands"/>/<see cref="Item.Intangibility"/>
/// bytes.
/// <para>
/// The reader takes a <c>u32</c> row of WeaponPassiveTreeBalancePerItemLevel (the five Bar1..Bar5 unlock thresholds at
/// <c>+0x150</c>), a <c>u32</c> progress value compared against those bars (tier <c>i</c> unlocks when
/// <c>Progress &gt;= Bar(i+1)</c>, and a locked tier deallocates whatever it held), a <c>u8</c> flag that says whether
/// a tree follows, then four <c>u16</c> bitsets, five <c>u8</c> tier picks and finally one mod per node.
/// </para>
/// <para>
/// The node count is <b>not</b> sent: the client counts the set bits of <see cref="NodeMask"/> (a popcount table at
/// <c>0x1431f5d10</c>) and reads exactly that many mods, in slot order. Nodes are at most 16, spread over five tiers, so
/// <see cref="Nodes"/> must have as many entries as <see cref="NodeMask"/> has bits set; <see cref="Write"/> refuses a
/// record that does not, because a short or long list desynchronises the rest of the item stream.
/// </para>
/// <para>
/// The client writes this record only for an identified, non-foreseeing item (<c>0x1421e5fc8</c>..<c>0x1421e5fec</c>
/// tests <c>Identified</c> and <c>!Foreseeing</c>); otherwise it writes the flag as 0 and no bitsets or nodes follow.
/// <see cref="Write"/> takes that choice as an argument, and the item sends the nodes' stats only with the same one.
/// </para>
/// </summary>
public sealed record WeaponTree
{
    /// <summary>The WeaponPassiveTreeBalancePerItemLevel row, i.e. the item level clamped to 1..100.</summary>
    public uint BalanceRow { get; init; } = 1;

    /// <summary>Tree progress measured in the row's Bar units. Send a value at or above Bar5 to unlock every tier.</summary>
    public uint Progress { get; init; }

    /// <summary>Which of the 16 slots carry a node mod. Its popcount is how many mods the client reads, and slot 15
    /// (<c>0x8000</c>) is also the client's "tree not revealed yet" flag (<c>0x1424bcc9b</c>): the slot still carries a
    /// node and still counts, so <see cref="Nodes"/> holds an entry for it.</summary>
    public ushort NodeMask { get; init; }

    /// <summary>Which slots the player has allocated (<c>0x1424bcea0</c>).</summary>
    public ushort AllocatedMask { get; init; }

    /// <summary>Left-parent links, drawn as the tree's connections (<c>0x1424bd5a0</c>).</summary>
    public ushort LeftMask { get; init; }

    /// <summary>Right-parent links, drawn as the tree's connections (<c>0x1424bd5a0</c>).</summary>
    public ushort RightMask { get; init; }

    /// <summary>One node pick per tier, in tier order; <c>0xff</c> leaves the tier unallocated.</summary>
    public IReadOnlyList<byte> TierPicks { get; init => field = Owned.List(value); } = [0xff, 0xff, 0xff, 0xff, 0xff];

    /// <summary>The node mods, one per set bit of <see cref="NodeMask"/>, in slot order. Each is a Mods.dat row of
    /// generation type 31 (32 for the two-handed variant) holding the stats the node grants. A node that grants a
    /// passive instead carries <c>local_weapon_passive_tree_granted_passive_hash</c> among its stats, naming the
    /// WeaponPassiveSkills.dat row that gives it its tier, slot and icon; that row is game data, not part of the item,
    /// so a sent tree names its nodes by mod alone.</summary>
    public IReadOnlyList<ItemMod> Nodes { get; init => field = Owned.List(value); } = [];

    /// <summary>The allocated nodes as ordinary hidden mods, one per set bit of <see cref="AllocatedMask"/> that also
    /// carries a node. The tree record only draws the tree; the effects come from the item's mod lists, so a tree that
    /// should do something puts these in the hidden list.</summary>
    /// <remarks>
    /// Kept per instance and outside the record: a field here would join the compiler's <c>Equals</c>/<c>GetHashCode</c>
    /// (two identical trees would compare unequal once one of them had read the list), and a <c>with</c> copy would
    /// carry the old list into a tree whose masks changed. A weak table keys by reference, so a copy starts empty and
    /// builds its own, and a concurrent read either sees the finished list or builds one.
    /// </remarks>
    public IReadOnlyList<ItemMod> AllocatedMods => Allocations.GetValue(this, static tree => tree.BuildAllocated());

    static readonly ConditionalWeakTable<WeaponTree, IReadOnlyList<ItemMod>> Allocations = new();

    IReadOnlyList<ItemMod> BuildAllocated()
    {
        if (Nodes.Count == 0) return [];
        List<ItemMod> mods = [];
        int index = 0;
        for (int slot = 0; slot < 16; slot++)
        {
            if ((NodeMask & (1 << slot)) == 0) continue;
            if ((AllocatedMask & (1 << slot)) != 0 && index < Nodes.Count)
                mods.Add(new ItemMod(ModSection.Hidden, Nodes[index].Hash, Nodes[index].Values));
            index++;
        }
        return mods;
    }

    /// <summary>Write the record. <paramref name="revealed"/> false is the client's form for an unidentified or
    /// foreseeing item: the balance row and progress, the flag as 0, and nothing after it.</summary>
    /// <exception cref="InvalidOperationException"><see cref="Nodes"/> does not have one entry per set bit of
    /// <see cref="NodeMask"/>, which would make the client read the wrong number of mods.</exception>
    public void Write(BlobWriter w, bool revealed = true)
    {
        if (!revealed)
        {
            w.U32(BalanceRow).U32(Progress).U8(0);
            return;
        }
        int slots = BitOperations.PopCount((uint)NodeMask);
        if (slots != Nodes.Count)
            throw new InvalidOperationException(
                $"A weapon tree sends one mod per set bit of NodeMask: {slots} bit(s) set, {Nodes.Count} node(s).");
        w.U32(BalanceRow).U32(Progress).U8(1);
        w.U16(NodeMask).U16(AllocatedMask).U16(LeftMask).U16(RightMask);
        for (int i = 0; i < 5; i++) w.U8(i < TierPicks.Count ? TierPicks[i] : (byte)0xff);
        foreach (ItemMod node in Nodes)
        {
            w.U16(node.Hash);
            foreach (int value in node.Values) w.CompactI(value);
        }
    }
}
