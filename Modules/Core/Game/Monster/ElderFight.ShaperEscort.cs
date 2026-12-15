using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

sealed partial class ElderFight
{
    const int ShaperEscortRow = 5282, FirstPortalRow = 6474, PropagatorRow = 6482;
    const double RestraintSeconds = 35;
    // shortcut: positions and reinforcement cadence are estimated until measured in the ordinary arena.
    static readonly (int X, int Y)[] PortalOffsets = [(40, 0), (0, 40), (-40, 0), (0, -40)];
    static readonly RuleTable<SpawnedMonster, object> SuccessfulEscorts = new();

    readonly EscortPortal[] escortPortals = [new(), new(), new(), new()];
    uint escortShaper;
    (int X, int Y) escortAt;
    double escortStarted, escortNext;
    int restraints;

    sealed class EscortPortal
    {
        internal uint Portal, Propagator;
        internal double Ready, Contact;
        internal int Generation;
        internal ushort Sequence;
    }

    internal static bool UsesShaperEscort(string? areaId, MonsterCatalog.Variety variety) =>
        areaId == "MapWorldsElderArena" && variety.Id == AtlasBosses.Elder;

    internal static bool ShaperSurvived(SpawnedMonster elder) => SuccessfulEscorts.TryGetValue(elder, out _);

    async Task ShaperEscort(Player player, double now)
    {
        if (escortShaper == 0)
        {
            if (now < escortNext) return;
            escortNext = now + 1;
            await Shield(player, true);
            var centre = Stage(player);
            await Teleport(player, centre, now);
            escortAt = player.Layout.Near((centre.X + 8, centre.Y + 8));
            escortShaper = await SpawnEscortActor(player, ShaperEscortRow, escortAt, friendly: true);
            if (escortShaper == 0) return;
            escortStarted = now;
            for (int i = 0; i < escortPortals.Length; i++)
            {
                var offset = PortalOffsets[i];
                var at = player.Layout.Near((centre.X + offset.X, centre.Y + offset.Y));
                escortPortals[i].Portal = await SpawnEscortActor(player, FirstPortalRow + i, at);
                escortPortals[i].Ready = now + 3;
            }
            return;
        }

        if (!player.Area.Monsters.TryGetValue(escortShaper, out var shaper) || !MonsterPresent(player, escortShaper, shaper))
        {
            await FinishEscort(player, now, survived: false);
            return;
        }

        while (restraints < escortPortals.Length && now >= escortStarted + (restraints + 1) * RestraintSeconds)
        {
            var closed = escortPortals[restraints++];
            if (closed.Portal != 0)
            {
                await CampaignBossHelpers.RetireMonsters(player, [closed.Portal]);
                closed.Portal = 0;
            }
        }
        if (restraints == escortPortals.Length)
        {
            await FinishEscort(player, now, survived: true);
            return;
        }

        foreach (var portal in escortPortals)
        {
            if (shaper.Dead) break;
            if (player.Area.Monsters.TryGetValue(portal.Propagator, out var attacker) && !attacker.Dead)
            {
                await AdvancePropagator(player, portal, attacker, shaper, now);
                continue;
            }
            if (now < portal.Ready || !player.Area.Monsters.TryGetValue(portal.Portal, out var source) || source.Dead) continue;
            portal.Propagator = await SpawnEscortActor(player, PropagatorRow, source.Walk.Position(now));
            portal.Contact = 0;
            portal.Ready = now + 6;
        }
    }

    Task<uint> SpawnEscortActor(Player player, int row, (int X, int Y) at, bool friendly = false) =>
        Monsters.Find(row) is { Supported: true } variety
            ? SpawnMonster(player, variety, this.boss.Level, MonsterRarity.Normal, at.X, at.Y, log: false, friendly: friendly,
                scripted: true, owned: (_, actor) => actor.NoRewards = true, ownedCurrent: () => !this.boss.Dead,
                instanceOwned: true, shape: friendly ? actor => actor with { StateMachine = actor.StateMachine?.Set("beam", 1) } : null)
            : Task.FromResult(0u);

    async Task AdvancePropagator(Player player, EscortPortal portal, SpawnedMonster attacker, SpawnedMonster shaper, double now)
    {
        if (attacker.Attack is not { } attack) return;
        uint attackerId = portal.Propagator;
        uint shaperId = escortShaper;
        double reach = attack.Range + (shaper.Variety?.ObjectSize ?? 0);
        if (portal.Contact > 0)
        {
            if (now < portal.Contact) return;
            portal.Contact = 0;
            var output = player.Connection.WorldOutput;
            await SendWorldBatch(player, [output.PublishedObject(attackerId), output.PublishedObject(shaperId)], admission =>
            {
                using var mutation = ProjectileMutation(player, phase: "send");
                if (!MonsterActionCurrent(player, attackerId, attacker, portal.Generation)
                    || !MonsterPresent(player, shaperId, shaper)) return null;
                var from = attacker.Walk.Position(AreaTime(player));
                if (Distance(from, escortAt) > reach) return null;
                int hit = attack.Damage.RollTotal(AreaRng(player));
                if (hit <= 0) return null;
                shaper.Life -= Math.Min(shaper.Life, (uint)hit);
                shaper.Dead = shaper.Life == 0;
                var records = new WorldRecordBuilder(player, admission);
                records.World(attackerId, InstanceProtocol.ActionHit(attackerId, portal.Sequence, shaperId,
                    flags: MonsterHitFlags(blocked: false, critical: false), code: HitCode(attack.Damage),
                    angle: HitAngle(escortAt.X - from.X, escortAt.Y - from.Y)));
                records.World(shaperId, InstanceProtocol.LifeUpdate(shaperId, shaper.Life));
                return records.Build();
            });
            return;
        }
        if (now < portal.Ready) return;
        int generation = ++attacker.ActionGeneration;
        await SendMonsterAction(player, attackerId, attacker, generation, () =>
        {
            if (!MonsterPresent(player, shaperId, shaper)) return null;
            double at = AreaTime(player);
            var from = attacker.Walk.Position(at);
            ushort sequence = player.Connection.LockstepClient ? attacker.NextSequence() : player.NextActionSequence();
            double distance = Distance(from, escortAt);
            if (distance > reach)
            {
                double fraction = (distance - reach + 2) / distance;
                var goal = player.Layout.Near((from.X + (int)Math.Round((escortAt.X - from.X) * fraction),
                    from.Y + (int)Math.Round((escortAt.Y - from.Y) * fraction)));
                if (player.Connection.LockstepClient && !LockstepTakesMove(from, goal)) return null;
                attacker.Walk.Order(goal.X, goal.Y, at);
                portal.Ready = at + 1;
                return InstanceProtocol.ActionStarted(attackerId, from.X, from.Y, goal.X, goal.Y, AtlasBosses.MoveSkill,
                    sequence, player.MonsterOrderFlags);
            }

            attacker.Walk.Order(from.X, from.Y, at);
            portal.Generation = generation;
            portal.Sequence = sequence;
            portal.Contact = at + MonsterLaunchDelay(attack, attack.Release?.Fraction ?? 0.5, attack.Seconds);
            portal.Ready = at + attack.Seconds;
            return InstanceProtocol.ActionStartedNow(attackerId, from.X, from.Y, escortAt.X, escortAt.Y, attack.SkillId,
                sequence, player.MonsterOrderFlags, shaperId);
        });
    }

    async Task FinishEscort(Player player, double now, bool survived)
    {
        if (survived) SuccessfulEscorts.GetValue(this.boss, static _ => new object());
        await ClearEscort(player);
        await Shield(player, false);
        EndIntermission();
        nextTentacles = now + 2;
        busyUntil = now + 1;
    }

    async Task ClearEscort(Player player)
    {
        if (escortShaper == 0) return;
        await CampaignBossHelpers.RetireMonsters(player,
            escortPortals.SelectMany(portal => new[] { portal.Portal, portal.Propagator }).Append(escortShaper));
        foreach (var portal in escortPortals) portal.Propagator = portal.Portal = 0;
        escortShaper = 0;
    }
}
