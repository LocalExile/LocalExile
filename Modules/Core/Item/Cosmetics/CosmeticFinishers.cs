using GameServer.Core;
using GameServer.Modding;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.CosmeticsAndPets;

// Rare and unique finishers (and other worn cosmetics with an on-kill corpse effect): when the wearer kills a monster
// whose rarity the cosmetic's kill condition names, emit S→C 0x0230 (MicrotransactionOnKillEffect, 0x1421cc8e0 →
// 0x1415e18c0) carrying the MicrotransactionOnKillEffects HASH32 and the dead monster's object id so the client plays
// the native ObjectEffect1/ObjectEffect2, OnKillBeam, EffectPacks and corpse scripts directly. The packs drag, eat or
// burn the body down on the client, which otherwise drew the corpse lying there again once they ended. A finisher is
// cosmetic, so the corpse stays a corpse for every skill and party member: when the effect is done with it
// (CosmeticEffects.CorpseSecondsOf) the body only gets the ritual_corpse_sink buff (BuffVisuals corpse_fadeout.epk, a
// fade-out material pass, and hide_buff_visuals), which keeps it faded on the client while the object stays.
public static class CosmeticFinishers
{
    internal static void Killed(global::Game.KillPresentation kill, IModuleLifetime lifetime)
    {
        var player = kill.Player;
        if (!CurrentGameWork || !lifetime.IsActive || MtxEffects is null || player.Closed || player.LeavingArea
            || kill.CreditedActor != player.Id || kill.Victim == 0) return;
        Dictionary<uint, int>? stats = null;
        double corpseSeconds = 0;
        foreach (var worn in WornCosmetics(player))
        {
            if (worn.Slot == 49 || MtxEffects.Of(worn.MtxTypeHash)?.Finishers is not { } finishers) continue;
            foreach (var finisher in finishers)
            {
                if (finisher.Hash32 == 0 || !finisher.Fires(kill.Monster.Rarity, Random.Shared.Next(100))) continue;
                if (finisher.Stat != 0)
                {
                    stats ??= CosmeticStats(player).GroupBy(s => s.Stat).ToDictionary(g => g.Key, g => g.Sum(s => s.Value));
                    if (stats.GetValueOrDefault(finisher.Stat) == 0) continue;
                }
                kill.AddEffect(InstanceProtocol.MicrotransactionOnKillEffect(kill.CreditedActor, finisher.Hash32,
                    kill.Victim, kill.Order.Key, kill.Order.Checkpoint));
                corpseSeconds = Math.Max(corpseSeconds, finisher.CorpseSeconds);
            }
        }
        // Retail fires 0x0230 finishers on Legion flag-1 frozen breakouts (without claiming real death),
        // but only a true corpse gets the ritual_corpse_sink fadeout buff.
        if (!kill.Breakout && corpseSeconds > 0 && CorpseFadeRow() is ushort row)
            ScheduleFade(player.Area, kill.Victim, row, corpseSeconds, lifetime, kill.Monster);
    }

    // The area owns the visual, including replay for new viewers. Leaving the party does not cancel it.
    internal static void ScheduleFade(GameArea area, uint id, ushort row, double seconds, IModuleLifetime lifetime, SpawnedMonster? expected = null)
    {
        void Arm(GameArea world)
        {
            if (!lifetime.IsActive || world.Monsters.GetValueOrDefault(id) is not { Dead: true, CorpseConsumed: false } corpse
                || expected != null && !ReferenceEquals(corpse, expected)) return;
            long frames = Math.Max(1, (long)Math.Ceiling(seconds * 1000 / Program.FrameMs));
            world.Timers.After(world.Frame, frames, _ =>
            {
                if (lifetime.IsActive && corpse.Dead && !corpse.CorpseConsumed
                    && ReferenceEquals(world.Monsters.GetValueOrDefault(id), corpse))
                    world.Buffs.Set(id, new(row));
            }, source: lifetime);
        }
        if (area.Owned || !area.Driven) Arm(area);
        else area.Defer(Arm);
    }

    const string CorpseFadeBuff = "ritual_corpse_sink";
    static ushort? _corpseFadeRow;

    static ushort? CorpseFadeRow()
    {
        if (_corpseFadeRow is { } known) return known;
        if (!ClientTables.Has("BuffDefinitions")) return null;
        foreach (var row in ClientTables.Table("BuffDefinitions"))
            if (row.Text("Id") == CorpseFadeBuff) return _corpseFadeRow = (ushort)row.Index;
        return null;
    }
}
