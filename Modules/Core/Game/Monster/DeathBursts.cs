/// <summary>The Bloodsoaked Fallen (Act 9 Blood Aqueduct, the Eternal Laboratory and Synthesis memories; the Hellscape
/// variety leads a Scourge pack). Their only death clip is the rig's "explode"
/// (SkeletonSoldier2Blood.act), which ends with the skeleton upright and carries no burst of its own; their object script
/// preloads gore_explosion_no_gibs and marks the corpse unusable. ESTIMATED (no retail capture of the death yet):
/// the body bursts at the clip's "contact" and leaves.</summary>
public static class DeathBursts
{
    static readonly HashSet<string> Varieties =
    [
        "Metadata/Monsters/SkeletonSoldier/SkeletonSoldierSwordShieldBloodChampion",
        "Metadata/Monsters/SkeletonSoldier/SkeletonSoldierSwordShieldBloodChampionHellscape",
    ];

    /// <summary>The "contact" of their "explode" death clip (client.db monster_contact_clips: contact 1166 of 1500 ms).</summary>
    public const double Seconds = 1.166;

    public static bool Bursts(string varietyId) => Varieties.Contains(varietyId);

    /// <summary>Whether the corpse is still there to burst: not taken by another path and still the area's entry for that
    /// id. A shattered one bursts too if the shatter left the body in the area: the client still ends the death clip
    /// upright (robot run 20261211-082920, a Fallen shattered by a Hexblast crit). A shatter that removed it fails
    /// stillInArea.</summary>
    public static bool Removable(bool consumed, bool stillInArea) => !consumed && stillInArea;

    /// <summary>Who performs the burst: the killer while in the area, else the first other player still in it.</summary>
    public static T? Actor<T>(T killer, IEnumerable<T> others, Func<T, bool> inArea) where T : class
        => inArea(killer) ? killer : others.FirstOrDefault(inArea);
}

public static partial class Game
{
    /// <summary>Queued on every kill, before the reward checks: a kill that gives nothing still plays the death.</summary>
    static void QueueDeathBurst(Player player, uint id, SpawnedMonster m, (int X, int Y) at)
    {
        if (QueueReviveBurst(player, id, m, at)) return;
        if (m.Variety is not { } variety || !DeathBursts.Bursts(variety.Id)) return;
        var area = player.Area;
        var instance = player.Instance;
        // Not under the killer's output guard: those still here take the burst after the killer leaves.
        StagedAttack.After(player, DeathBursts.Seconds, async () =>
        {
            // shortcut: if everyone leaves the area within the 1.166 s, the corpse stays upright there on re-entry;
            // upgrade by bursting without a player when retained areas need it.
            bool Here(Player p) => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Area, area);
            if (DeathBursts.Actor(player, instance?.PlayersExcept(player.Id) ?? [], Here) is not { } actor) return;
            await RemoveBurstCorpse(actor, area, instance, id, m, at);
        });
    }

    /// <summary>The body that burst leaves the area and every player in it.</summary>
    static async Task RemoveBurstCorpse(Player actor, GameArea area, InstanceState? instance, uint id, SpawnedMonster m,
        (int X, int Y) at)
    {
        bool Here(Player p) => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Area, area);
        bool removed = false;
        using (ProjectileMutation(actor, advance: false))
        {
            // re-checked under the area's mutation scope: an actor that left in between would scope the wrong area
            if (Here(actor)
                && DeathBursts.Removable(m.CorpseConsumed, ReferenceEquals(area.Monsters.GetValueOrDefault(id), m)))
            {
                m.CorpseConsumed = true;
                area.Monsters.Remove(id);
                actor.ReleaseCorpseBody(id, m);
                foreach (var peer in actor.Frames.Players()) peer.ReleaseCorpseBody(id, m);
                removed = true;
            }
        }
        if (!removed) return;
        instance?.World.MonsterOrigins.TryRemove(id, out _);
        // re-select the corpse-burst actor before every send: the one holding the queue may have left
        // the area in between, or mid art/removal send, and the art plus 0x02bd removal must reach a player still here.
        if (DeathBursts.Actor(actor, instance?.PlayersExcept(actor.Id) ?? [], Here) is { } artActor)
            await SendDestroyedCorpseArt(artActor, at);
        if (DeathBursts.Actor(actor, instance?.PlayersExcept(actor.Id) ?? [], Here) is { } removeActor)
            await SendWorldRemoval(removeActor, id, $"0x02bd corpse 0x{id:x} ({m.Label}) bursts");
        else RemoveFromArea(area, id, actor);
    }
}
