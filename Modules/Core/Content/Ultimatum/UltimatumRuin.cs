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
        ShowRuin(p, live);
        Keep(p, live, defer: true);
    }

    static void ShowRuin(Player p, Live live)
    {
        if (live.Party.Find(CharacterName(p)) is { Ruin: > 0 } member)
            p.Area.Buffs.Keep(p.Id, new(BuffRows.Find("ultimatum_ruin"), p.Id, Stacks: (ushort)member.Ruin, KeepInstance: true));
    }

    async Task<bool> FailRuined(Player p, Live live)
    {
        bool changed = false;
        foreach (var member in live.Party.Active.Where(member => member.Ruin >= 7).ToArray())
        {
            bool failed;
            lock (live.Checkpoint)
            {
                failed = live.Party.Fail(member.Name);
                if (failed) live.Outside.Remove(member.Name);
            }
            if (!failed) continue;
            if (Clients(p).FirstOrDefault(peer => CharacterName(peer) == member.Name) is { } ruined)
                await ClearRingTimer(ruined);
            changed = true;
            await TrialResult(p, member.Name, won: false);
        }
        return changed;
    }
}
