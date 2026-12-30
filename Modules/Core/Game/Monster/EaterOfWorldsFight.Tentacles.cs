using GameServer.Core.Protocol.Instance;
using static Game;

internal sealed partial class EaterOfWorldsFight
{
    const string TentacleType = "Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBossTentacle";

    void RegisterEaterType(ushort row, byte level)
    {
        lock (area.MonsterTypes)
            if (!area.MonsterTypes.Add((row, level))) return;
        if (area.Owned)
            area.Delta.Add(0, InstanceEntities.MonsterTypes([(row, level)], preload: 0), null, AreaDelta.Kind.Message);
    }

    // Shared frames register the type in the area. Connections still receiving direct creates
    // also need their own 0x0020 before the first level-qualified monster hash.
    static async Task<bool> EnsureDirectType(Player peer, ushort row, byte level)
    {
        var world = peer.Area;
        bool Here() => !peer.LeavingArea && !Program.OutputEnded(peer) && ReferenceEquals(peer.Area, world);
        if (!Here()) return false;
        if (InAreaFrame(peer) || peer.Connection.SentMonsterTypes.ContainsKey((row, level))) return true;
        var bytes = InstanceEntities.MonsterTypes([(row, level)], preload: 0);
        bool sent = false;
        if (peer.HasClient)
            sent = await Program.TrySendImmediate(peer, bytes, null, still: Here);
        else
            await Program.Send(peer, [], null, still: Here, atGate: () => { sent = true; return bytes; });
        if (!sent || !Here()) return false;
        peer.Connection.SentMonsterTypes.TryAdd((row, level), 0);
        return true;
    }

    async Task<bool> SpawnTentacle(Player player, (int X, int Y) root, float angle,
        bool small, double offset, double now)
    {
        Func<Player, Task<bool>>? prepare = null;
        string path;
        byte[] blob;
        if (small)
        {
            // The small tentacle is a NoAi monster. Publish its native body without adding
            // an independent combatant to the roster. The Eater already owns the hit.
            if (Monsters.Find(TentacleType) is not { Supported: true } type
                || type.Id != TentacleType || type.AnimatedObject != TentacleArt) return false;
            byte level = boss.Level;
            ushort row = (ushort)type.Row;
            RegisterEaterType(row, level);
            prepare = peer => EnsureDirectType(peer, row, level);
            path = MonsterObject.TypePath(type.Id, level);
            blob = new MonsterObject(root.X, root.Y, 1, type.ComponentsOrBase, type.AnimatedObject,
                StateMachine: type.StateMachine,
                Stats: [(Stat.HideMiniLifeBar, 1), (Stat.BaseCannotBeDamaged, 1), (Stat.BaseDealNoDamage, 1)])
            {
                Chain = type.Chain, LifeData = type.LifeData, Blocking = false, Rotation = angle
            }.Blob();
        }
        else
        {
            // ConsumeBossTentacleObject.ot supplies the model. Positioned sets scale 225
            // and Animated starts epic_slam_01 (clip 2). BaseEvents has no wire fields.
            path = TentacleType + "Object";
            if (QuestObjectTypes.Find(path) is not { AnimatedModel: TentacleArt } type
                || type.Components is not ["Positioned", "BaseEvents", "Animated"]) return false;
            blob = new BlobWriter().U8(0).U8(0)
                .Positioned(root.X, root.Y, angle, scale: 2.25f, flags0: EffectObject.FixedRotation)
                .U8(8).U32(2).U32(0).F32(1).U8(0).ToArray();
        }

        uint fx = player.TakeObjectId();
        var create = InstanceEntities.CreateObject(fx, InstanceEntities.ObjectTypeHash(path), blob);
        double expires = now + (small ? 1.34 : 6 - offset);
        if (!await PublishEffect(fx, () => create, expires, () => Running, prepare)) return false;
        telegraphs.Add(fx);
        if (small || offset > 0)
        {
            bool Visible(Player peer) => InAreaFrame(peer) || peer.Connection.WorldOutput.HasDirect(fx)
                || peer.Connection.IsAreaObjectPublished(fx);
            await SendVisual(Present().Where(Visible), peer => SendWorldRecord(peer, fx,
                small ? InstanceProtocol.AnimationUpdate(fx, 0, 0)
                    : InstanceProtocol.AnimationUpdate(fx, 2, speed: (float)offset), null));
        }
        return true;
    }
}
