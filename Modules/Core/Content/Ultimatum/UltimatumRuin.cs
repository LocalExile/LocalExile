using GameServer.Core;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    void ReceiveRuin(Player p, SpawnedMonster source, MonsterAttack attack, bool blocked)
    {
        if (blocked || Of(p) is not { Run.Current: UltimatumRun.Stage.Fighting } live || !Active(p, live)) return;
        int count = Math.Max(source.Effects[Stat.ApplyUltimatumRuinOnHit],
            attack.Ailments.SourceStats?.Invoke(Stat.ApplyUltimatumRuinOnHit) ?? 0);
        if (count <= 0) return;
        live.Party.AddRuin(CharacterName(p), count);
        int ruin = live.Party.Find(CharacterName(p))!.Ruin;
        p.Area.Buffs.Set(p.Id, new(BuffRows.Find("ultimatum_ruin"), p.Id, Stacks: (ushort)ruin, KeepInstance: true));
        Keep(p, live);
    }
}
