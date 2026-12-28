namespace GameServer.Core.Protocol.Instance;

/// <summary>The non-monster actor component order used by the client's trap and mine misc objects.</summary>
/// <param name="Team">Its Positioned team, as a monster object's: 0 the player's side, 1 the monsters'.</param>
public sealed record TrapMineObject(int X, int Y, bool Mine, IReadOnlyList<GrantedSkill> Skills,
    IReadOnlyList<(uint Key, int Value)> Stats, ushort Team = 0)
{
    public IReadOnlyList<GrantedSkill> Skills { get; init => field = Owned.List(value); } = Owned.List(Skills);
    public IReadOnlyList<(uint Key, int Value)> Stats { get; init => field = Owned.List(value); } = Owned.List(Stats);
    public byte[] Blob()
    {
        var w = new BlobWriter();
        w.U8(0).U8(0);
        w.Positioned(X, Y, team: Team);
        w.U8(0);
        w.Stats(Stats).U32(0).U32(0).U8(0);
        w.U16(0);
        Pool(w, 1); Pool(w, 0); Pool(w, 0); w.U8(0);
        w.WStr32("").U16(0).U8(0).U32(0).U32(0).U8(0x40).U8(0);
        // Proxy skills already carry their effective stats. A mine/trap can be replayed before its owner is known,
        // or outlive that owner; the native reader throws if its optional parent reference cannot be resolved.
        // Keep server ownership on the records, but serialize this independent Actor without that wire dependency.
        PlayerObject.WriteSkillList(w, Skills, includeParent: false);
        // No StateMachine: every trap and mine type reads 8 components on create, Positioned through
        // DiesAfterTime (client.db object_types), and StateMachine comes after that read prefix.
        w.U8(0);
        return w.ToArray();
    }
    static void Pool(BlobWriter w, uint current) => w.U32(current).U32(0).U16(0).U32(0).U32(0);
}
