using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Program;

namespace GameServer.Modules.Delirium;

/// <summary>
/// The daemon that a monster of the fog leaves where it died: nobody sees or hurts it, it uses the skills of its Vengeful
/// modifier, and it lasts no longer than the encounter.
/// </summary>
sealed class DeliriumDeathDaemon
{
    /// <summary>The id of the daemon's first skill, the others count up from it.</summary>
    public const ushort FirstSkill = 0x4000;

    readonly DeliriumMirrorEncounter.MirrorState state;
    readonly GameArea area;
    readonly Func<bool>? active;

    DeliriumDeathDaemon(DeliriumMirrorEncounter.MirrorState state, GameArea area, InstanceState instance, (int X, int Y) at,
        Func<bool>? active = null)
    {
        (this.state, this.area, this.active) = (state, area, active);
        (Instance, At) = (instance, at);
    }

    public InstanceState Instance { get; }
    public (int X, int Y) At { get; private set; }
    public uint Id { get; private set; }
    public SpawnedMonster Monster { get; private set; } = null!;

    bool Burning => state.Stage == DeliriumMirrorEncounter.MirrorStage.Active;
    bool Live => Burning && active?.Invoke() != false;

    /// <summary>A player who is in the area with the daemon, or null once it is gone or the encounter is over.</summary>
    public Player? Viewer(Player player) => Live && ReferenceEquals(area.Monsters.GetValueOrDefault(Id), Monster)
        ? StagedAttack.Viewer(player, Instance, area) : null;

    /// <summary>Puts the daemon there and starts its work after a time. The daemon goes when the work ends. False: it could
    /// not be put there.</summary>
    public static async Task<bool> Leave(Player player, DeliriumMirrorEncounter.MirrorState state, byte level, uint owner, (int X, int Y) at,
        string varietyId, string[] effects, double after, Func<DeliriumDeathDaemon, Task> work, Func<bool>? active = null)
    {
        var skills = SkillsFor(player);
        if (player.Instance is not { } instance || Monsters.Find(varietyId) is not { Supported: true } variety) return false;
        var owned = new List<GrantedSkill>();
        foreach (var name in effects)
        {
            int effect = skills.EffectRow(name);
            if (effect < 0) return false;
            ushort skillId = (ushort)(FirstSkill + owned.Count);
            int rank = skills.MaxLevelAt(effect, level);
            var attack = BossKits.AttackFor(player, variety, level, effect, skillId);
            var stats = MonsterActionSkillStats(player, effect, rank, attack);
            if (skills.FindByRow(skillId, effect, rank, stats) is not { } skill) return false;
            owned.Add(skill);
        }

        var daemon = new DeliriumDeathDaemon(state, player.Area, instance, at, active);
        StagedAttack? body = null;
        uint id = await SpawnMonster(player, variety, level, MonsterRarity.Normal, at.X, at.Y,
            unrisen: false, scripted: true, nonBlocking: true, instanceOwned: true, log: false,
            extraStats: DeliriumVolatiles.InvulnerableClientStats(), ownedSkills: owned, placement: MonsterPlacement.Established,
            shape: o => o with { Blocking = false }, ownedCurrent: () => daemon.Live,
            owned: (born, monster) =>
            {
                monster.NoRewards = true;
                monster.ExcludedFromRemaining = true;
                // Not kept with the instance: a death daemon lasts only for its encounter's effect.
                monster.SummonerId = owner;
                monster.Attack = null;
                monster.Aggro = false;
                monster.DamageImmune = true;
                monster.EncounterStats = DeliriumVolatiles.InvulnerableStats;
                (daemon.Id, daemon.Monster) = (born, monster);
                body = StagedAttack.Body(player, born, monster);
            });
        if (id == 0 || body is null)
        {
            body?.Dispose();
            return false;
        }
        StagedAttack.After(player, after, async () =>
        {
            using var lifetime = body;
            await work(daemon);
        });
        return true;
    }

    /// <summary>Takes the daemon to a cell.</summary>
    public async Task Move(Player viewer, (int X, int Y) at)
    {
        if (at == At) return;
        At = at;
        Monster.Walk.Teleport(at.X, at.Y, AreaTime(viewer));
        await SendWorldRecord(viewer, Id, InstanceProtocol.Teleport(Id, at.X, at.Y, worldZ: InstanceProtocol.FollowTerrainZ), null);
    }

    /// <summary>Waits for a time of the area, rechecking the daemon and encounter every few frames. False: the daemon is
    /// gone or the encounter is over.</summary>
    public async Task<bool> Until(Player player, double time, CancellationToken stopping = default)
    {
        const double Recheck = 4 * .033;
        while (Viewer(player) is { } present)
        {
            double left = time - AreaTime(present);
            if (left <= .001) return true;
            await AreaDelay(present, Math.Min(left, Recheck), stopping);
        }
        return false;
    }
}
