using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

/// <summary>The Revenants' Revive Undead (GrantedEffects 5147): an undead corpse stands up again, and bursts after it
/// dies for a part of its maximum life (revenant_revive_explode_damage_%) once the skill's effect duration has passed.
/// Using the body before then cancels the burst. The client tables give the percentage and the duration; reading
/// them as
/// a share of maximum life and a delay from death is this server's choice, as are the physical secondary damage, the
/// radius below
/// and one corpse a cast.</summary>
public static partial class MonsterSkills
{
    internal const int RevenantReviveUndead = 5147;

    /// <summary>A hostile ordinary undead body. Not one a player's Desecrate or Unearth placed, not a spectre corpse an
    /// item placed, not one a map effect stands up or has raised, and not one left out of the monsters remaining
    /// (what a
    /// Revenant or a reviving pack raised).</summary>
    static bool RevivableCorpse(GameArea area, SpawnedMonster corpse) =>
        FreshOrdinaryCorpse(area, corpse) && MonsterModRolls.HasVarietyTag(corpse.Variety!.Row, "undead");

    /// <summary>What every revival asks of a body.</summary>
    static bool FreshOrdinaryCorpse(GameArea area, SpawnedMonster corpse) =>
        UsableHostileCorpse(corpse) && !corpse.CreatedAsCorpse && corpse.Rarity != MonsterRarity.Unique
        && !corpse.ExcludedFromRemaining
        && !Game.IsSpectreCorpse(corpse) && !Game.MapRevives(area, corpse.ObjectId)
        && corpse.Variety is { Supported: true };

    static async Task RevenantRevive(Player player, uint id, SpawnedMonster caster, int action, uint corpseId,
        MonsterAttack a)
    {
        var area = player.Area;
        if (a.Use is not { } use || !MonsterActionCurrent(player, id, caster, action)
            || !area.Monsters.TryGetValue(corpseId, out var corpse) || !RevivableCorpse(area, corpse)) return;
        // The skill's effect duration is the use's Seconds (UseOf takes it out of the stats).
        var burst = new Game.ReviveBurst(a,
            use.Stats.GetValueOrDefault(Stat.Of("revenant_revive_explode_damage_%")), use.Seconds);
        await RaiseCorpse(player, id, caster, action, corpseId, corpse,
            raised => Game.ReviveBursts.AddOrUpdate(raised, burst),
            revivedId =>
            {
                if (BuffRows.GetValueOrDefault("revenant_revive_explode") is > 0 and var row)
                    area.Buffs.Set(revivedId, global::BuffRows.Spec(row, id, null));
            });
    }

    /// <summary>Stands the body up again at full life and takes the corpse from the area: once for a body, and the
    /// risen
    /// one gives no rewards. 0 when it was not raised.</summary>
    static async Task<uint> RaiseCorpse(Player player, uint id, SpawnedMonster caster, int action, uint corpseId,
        SpawnedMonster corpse, Action<SpawnedMonster>? onRaised = null, Action<uint>? onRevivedId = null)
    {
        var area = player.Area;
        var instance = player.Instance;
        // The kill of a body can still be in progress here: whichever revival takes the body first keeps it.
        bool Current() => MonsterActionCurrent(player, id, caster, action) && !Game.MapRevives(area, corpseId);
        uint revived = await ReviveMonster(player, corpse.Variety!, (byte)corpse.Level, corpse.Rarity,
            corpse.Walk.Position(AreaTime(player)), corpse.Mods, MonsterModSet.None, onRevived: (raisedId, raised) =>
            {
                onRaised?.Invoke(raised);
                corpse.CorpseConsumed = true;
                area.Monsters.Remove(corpseId);
                instance?.World.MonsterOrigins.TryRemove(corpseId, out _);
                player.ReleaseCorpseBody(corpseId, corpse);
                foreach (var peer in player.Frames.Players()) peer.ReleaseCorpseBody(corpseId, corpse);
            }, corpse: corpse, current: Current, unrisen: false);
        if (revived == 0) return 0;
        onRevivedId?.Invoke(revived);
        // The target player may have left while the risen one was sent: whoever is still here takes the removal.
        bool Here(Player p) => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Area, area);
        if (DeathBursts.Actor(player, instance?.PlayersExcept(player.Id) ?? [], Here) is { } viewer)
            await SendWorldRemoval(viewer, corpseId, $"0x02bd corpse 0x{corpseId:x} revived by 0x{id:x}",
                still: () => Here(viewer) && !area.Monsters.ContainsKey(corpseId));
        return revived;
    }
}

public static partial class Game
{
    internal sealed record ReviveBurst(MonsterAttack Attack, int LifePct, double Delay);

    internal static readonly RuleTable<SpawnedMonster, ReviveBurst> ReviveBursts = new();

    const double ReviveBurstRadius = 15;

    /// <summary>A revived monster's death: after the delay its body bursts and leaves. The burst is an area hit
    /// (ArenaHazards.Hit): the players near it, their minions, and their landed traps, which it removes.</summary>
    static bool QueueReviveBurst(Player player, uint id, SpawnedMonster m, (int X, int Y) at)
    {
        // Asked on every kill: the closure lives in the method below, so a kill of anything else does not allocate one.
        if (!ReviveBursts.TryGetValue(m, out var burst)) return false;
        ReviveBursts.Remove(m);
        BurstAfter(player, id, m, at, burst);
        return true;
    }

    static void BurstAfter(Player player, uint id, SpawnedMonster m, (int X, int Y) at, ReviveBurst burst)
    {
        var area = player.Area;
        var instance = player.Instance;
        // shortcut: the burst and the "do not stand up again" record are not saved, and the burst is queued once. After
        // a
        // module reload or a saved area's restore the risen one leaves its body unburst, and restless dead can stand it
        // up
        // again. Its no-reward mark stays. Upgrade by saving the record with the monster.
        // On the area's clock, not the killer's output guard: the others still take it after the killer leaves. With
        // nobody
        // left the delay waits with the area's frames.
        StagedAttack.After(player, burst.Delay, async () =>
        {
            bool Here(Player p) => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Area, area);
            if (DeathBursts.Actor(player, instance?.PlayersExcept(player.Id) ?? [], Here) is not { } actor) return;
            bool Current() => !m.CorpseConsumed && ReferenceEquals(area.Monsters.GetValueOrDefault(id), m);
            if (!Current()) return;
            double damage = (m.MaxLifeWithoutParty ?? m.MaxLife) * (burst.LifePct / 100d);
            var hit = burst.Attack with
            {
                Damage = DamagePacket.Of(DamageType.Physical, damage, damage), Spell = true, Secondary = true,
            };
            bool Inside((int X, int Y) point) => Dist(point, at) <= ReviveBurstRadius;
            foreach (var peer in (IEnumerable<Player>)[actor, .. instance?.PlayersExcept(actor.Id) ?? []])
            {
                if (!Here(peer)) continue;
                // One connection going away must not spare the others or leave the body.
                // The send gate asks Here again: a peer may finish moving to another area while its hit waits.
                try
                {
                    await ArenaHazards.Hit(peer, id, m, hit, Inside, () => Here(peer) && Current());
                }
                catch (Exception ex) when (ErebixDarkness.IsOutputFailure(peer, ex))
                {
                    Console.WriteLine(
                        $"[gateway] {peer.Connection.Remote} revive burst of 0x{id:x} not delivered: {ex.Message}");
                }
            }
            // chosen again: the actor may have left while the hits were sent
            if (DeathBursts.Actor(actor, instance?.PlayersExcept(actor.Id) ?? [], Here) is { } remover)
                await RemoveBurstCorpse(remover, area, instance, id, m, at);
        });
    }
}
