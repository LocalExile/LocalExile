using GameServer.Core.Protocol.Instance;
using static Program;

namespace GameServer.Modules.Delirium;

/// <summary>
/// Vengeful Blast (Mods <c>MonsterAfflictionFlameblastOnDeath</c>): a monster of the fog that carries it leaves a daemon
/// at its death, which charges a Flameblast (GrantedEffects <c>AfflictionOnDeathFlameblast</c>) on the spot and bursts once.
/// <para>Measured in the official recordings (18 blasts in two areas, all alike, frames of 33 ms): the use 6 frames
/// after the death, the ten stages 4.5 frames apart from the frame after it, the burst 49 frames after the use, the
/// daemon's end 12 frames later. The burst also hits the player's minions and totems.</para>
/// </summary>
static class DeliriumDeathBlast
{
    const string DaemonId = "Metadata/Monsters/Daemon/AfflictionFlameblastOnDeathDaemon", SkillEffect = "AfflictionOnDeathFlameblast";
    const ushort SkillId = 0xa000;
    const int Stages = 10;
    const double UseAfter = 6 * .033, FirstStageAfter = .033, StageSeconds = 4.5 * .033, BurstAfter = 49 * .033, EndAfter = 12 * .033;

    /// <summary>The daemon is born where the monster died, and lasts no longer than the encounter.</summary>
    public static async Task Leave(Player player, DeliriumMirrorEncounter.MirrorState state, byte level, (int X, int Y) at)
    {
        var skills = SkillsFor(player);
        int effect = skills.EffectRow(SkillEffect);
        if (effect < 0 || player.Instance is not { } instance || Monsters.Find(DaemonId) is not { Supported: true } variety
            || skills.FindByRow(SkillId, effect, level, [(Stat.SkillBehaviourVariation, skills.BehaviourVariation(effect))]) is not { } skill) return;
        var area = player.Area;
        bool Burning() => state.Stage == DeliriumMirrorEncounter.MirrorStage.Active;

        SpawnedMonster? daemon = null;
        StagedAttack? body = null;
        uint id = await SpawnMonster(player, variety, level, MonsterRarity.Normal, at.X, at.Y,
            unrisen: false, scripted: true, nonBlocking: true, instanceOwned: true, log: false,
            extraStats: DeliriumVolatiles.InvulnerableClientStats(), ownedSkills: [skill], placement: MonsterPlacement.Established,
            shape: o => o with { Blocking = false }, ownedCurrent: Burning,
            owned: (born, monster) =>
            {
                monster.NoRewards = true;
                monster.Attack = null;
                monster.Aggro = false;
                monster.DamageImmune = true;
                monster.EncounterStats = DeliriumVolatiles.InvulnerableStats;
                daemon = monster;
                body = StagedAttack.Body(player, born, monster);
            });
        if (id == 0 || daemon is null || body is null)
        {
            body?.Dispose();
            return;
        }
        StagedAttack.After(player, UseAfter, () => Charge(player, instance, area, id, daemon, body, effect, at, Burning));
    }

    static async Task Charge(Player player, InstanceState instance, GameArea area, uint id, SpawnedMonster daemon, StagedAttack body,
        int effect, (int X, int Y) at, Func<bool> burning)
    {
        using var lifetime = body;
        Player? Viewer() => burning() && ReferenceEquals(area.Monsters.GetValueOrDefault(id), daemon)
            ? StagedAttack.Viewer(player, instance, area) : null;
        if (Viewer() is not { } first) return;
        double start = AreaTime(first);
        await SendWorldRecord(first, id, InstanceProtocol.ActionStartedNow(id, at.X, at.Y, at.X, at.Y, SkillId, daemon.NextSequence(),
            first.MonsterOrderFlags, targetObjectId: 0), $"0x01ab Vengeful Blast 0x{id:x}");
        // The client draws the growing circle from the count on the daemon.
        ushort counter = BuffRows.Find("charged_blast_counter");
        for (int stage = 1; stage <= Stages; stage++)
        {
            if (!await Until(start + FirstStageAfter + (stage - 1) * StageSeconds)) return;
            if (counter != 0) area.Buffs.Set(id, new(counter, id, Stacks: stage > 1 ? (ushort)stage : null));
        }
        if (!await Until(start + BurstAfter) || Viewer() is not { } viewer || daemon.Variety is not { } variety) return;
        if (counter != 0) area.Buffs.ClearRow(id, counter);
        var skills = SkillsFor(viewer);
        var attack = BossKits.TriggeredHit(viewer, daemon, variety, effect, SkillId);
        var stats = GolemData.Skill(skills, effect, daemon.Level).Stats;
        double radius = BossKits.AreaRadius(skills, effect, daemon.Level) ?? SkillArea.Radius(20, key => stats.GetValueOrDefault(key), spell: true);
        await StagedAttack.HitPlayers(instance, id, daemon, attack, cell => Dist(at, cell) <= radius, () => Viewer() is not null);
        if (Viewer() is { } last) await AreaDelay(last, EndAfter);

        async Task<bool> Until(double time)
        {
            while (Viewer() is { } present)
            {
                double left = time - AreaTime(present);
                if (left <= .001) return true;
                await AreaDelay(present, left);
            }
            return false;
        }
    }
}
