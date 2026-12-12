using GameServer.Core;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    void ReceiveRuin(Player p, SpawnedMonster source, MonsterAttack attack, bool blocked)
    {
        if (blocked || Of(p) is not { Run.Current: UltimatumRun.Stage.Fighting } live || !Active(p, live)) return;
        int count = Math.Max(source.Effects[Stat.ApplyUltimatumRuinOnHit], SkillRuin(attack));
        if (count <= 0) return;
        // Shades and reanimated zombies apply their own Ruin independently.
        var tier = UltimatumTables.RuinTier(live.Run.Active);
        if (tier.Multiplier > 1 && source.Variety is { } guard
            && live.RuinOrder.AsSpan(0, tier.Types).Contains(guard.MonsterType) && UltimatumTables.RuinGuards.Contains(guard))
            count *= tier.Multiplier;
        live.Party.AddRuin(CharacterName(p), count);
        int ruin = live.Party.Find(CharacterName(p))!.Ruin;
        p.Area.Buffs.Set(p.Id, new(BuffRows.Find("ultimatum_ruin"), p.Id, Stacks: (ushort)ruin, KeepInstance: true));
        Keep(p, live);
    }
}
