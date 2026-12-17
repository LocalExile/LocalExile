using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static Program;

namespace GameServer.Modules.Delirium;

/// <summary>
/// Vengeful Pack and Vengeful Gang (Mods <c>MonsterAfflictionSpawnDemonPackOnDeath*</c>): a monster of the fog that carries
/// one leaves a daemon at its death that brings a pack of the fog's own demons, Normal ones for Pack and Magic ones for Gang.
/// <para>In the official recordings (10 of them, frames of 33 ms) the daemon uses its nova and one of its three summoning
/// skills one frame after the death, five demons are there in that frame, and the daemon is gone.</para>
/// </summary>
static class DeliriumDeathPack
{
    const double UseAfter = .033;

    /// <param name="summon">Brings the demons of a summoning skill to a place (the same one that the fog's pods use).</param>
    public static Task Leave(Player player, DeliriumMirrorEncounter.MirrorState state, byte level, uint owner, (int X, int Y) at, bool gang,
        Func<Player, DeliriumMirrorEncounter.MirrorState, (int X, int Y), DeliriumVolatiles.PodSummonSpec, Task> summon)
    {
        string id = "Metadata/Monsters/Daemon/AfflictionSummonDemonPackOnDeathDaemon" + (gang ? "Magic" : "_");
        var skills = SkillsFor(player);
        var rows = Monsters.Find(id)?.GrantedEffects ?? [];
        var summons = DeliriumVolatiles.PodSummonSpecs(skills, id, level);
        if (summons.Count == 0) return Task.CompletedTask;
        return DeliriumDeathDaemon.Leave(player, state, level, owner, at, id, [.. rows.Select(row => skills.EffectId(row) ?? "")], UseAfter, async daemon =>
        {
            if (daemon.Viewer(player) is not { } viewer) return;
            var chosen = summons[AreaRng(viewer).Next(summons.Count)];
            foreach (int row in new[] { skills.EffectRow(DeliriumVolatiles.SpawnNovaEffectId), chosen.EffectRow })
                if (rows.ToList().IndexOf(row) is >= 0 and var place)
                    await SendWorldRecord(viewer, daemon.Id, InstanceProtocol.InstantAction(daemon.Id, (ushort)(DeliriumDeathDaemon.FirstSkill + place),
                        at.X, at.Y, sequence: daemon.Monster.NextSequence(), triggered: true), $"0x01ce Vengeful Pack 0x{daemon.Id:x}");
            await summon(viewer, state, at, chosen);
        });
    }
}
