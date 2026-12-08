using GameServer.Core.Protocol.Instance;
using static GameServer.Modules.Breach.BreachTables;

namespace GameServer.Modules.Breach;

public sealed partial class BreachBosses
{
    public enum PortalPhase { Main, LeavingMain, Side, LeavingSide, Returning }
    public sealed class SidelinePose
    {
        public PortalPhase Phase { get; set; }
        public double Next { get; set; }
        public int MainX { get; set; }
        public int MainY { get; set; }
        public bool PriorNonBlocking { get; set; }
        public bool PriorImmune { get; set; }
    }

    const string TulSideMarker = "Metadata/Monsters/BreachBossFallenKnight/SidelinesMarker";
    const string EshSideMarker = "Metadata/Monsters/BreachBossHandMage/SidelinesMarker";
    const double SidelineInterval = 12;

    internal static int SidelineSkill(bool tul, bool entering, bool side) => (tul, entering, side) switch
    {
        (true, true, true) => 8368,
        (true, true, false) => 12795,
        (true, false, true) => 8369,
        (true, false, false) => 8366,
        (false, true, true) => 8370,
        (false, true, false) => 8363,
        (false, false, true) => 8371,
        _ => 8364,
    };

    static async Task<bool> StepSidelines(Player runner, PinnacleState state,
        SpawnedMonster? tul, SpawnedMonster? esh, double now)
    {
        bool paired = tul is not null && esh is not null && state.Phase < 3;
        bool changed = false;
        if (tul is not null)
            changed |= await AdvancePortal(runner, state.TulId, tul, state.TulPortal, true, paired, now);
        if (esh is not null)
            changed |= await AdvancePortal(runner, state.EshId, esh, state.EshPortal, false, paired, now);
        if (!paired || now < state.NextSidelineAt) return changed;

        if (state.TulPortal.Phase == PortalPhase.Side && tul is not null)
        {
            await BeginReturn(runner, state.TulId, tul, state.TulPortal, true, now);
            state.NextSidelineAt = now + 4;
            return true;
        }
        if (state.EshPortal.Phase == PortalPhase.Side && esh is not null)
        {
            await BeginReturn(runner, state.EshId, esh, state.EshPortal, false, now);
            state.NextSidelineAt = now + 4;
            return true;
        }

        if (state.TulPortal.Phase != PortalPhase.Main || state.EshPortal.Phase != PortalPhase.Main)
            return changed;
        bool withdrawTul = state.EshPortal.Next > state.TulPortal.Next;
        var boss = withdrawTul ? tul! : esh!;
        var pose = withdrawTul ? state.TulPortal : state.EshPortal;
        uint id = withdrawTul ? state.TulId : state.EshId;
        if (SideCell(runner, withdrawTul) is null || now < boss.BusyUntil) return changed;

        (pose.MainX, pose.MainY) = boss.Walk.Position(now);
        pose.PriorNonBlocking = boss.NonBlocking;
        pose.PriorImmune = boss.DamageImmune;
        pose.Phase = PortalPhase.LeavingMain;
        pose.Next = now + (withdrawTul ? 1.011 : .624);
        await FreezeForPortal(runner, id, boss, withdrawTul, side: false, now);
        state.NextSidelineAt = now + SidelineInterval;
        return true;
    }

    static (int X, int Y)? SideCell(Player runner, bool tul) =>
        runner.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == (tul ? TulSideMarker : EshSideMarker)) is { } marker
            ? (marker.X, marker.Y) : null;

    static async Task<bool> AdvancePortal(Player runner, uint id, SpawnedMonster boss, SidelinePose pose,
        bool tul, bool paired, double now)
    {
        if (pose.Phase == PortalPhase.Main || now < pose.Next && pose.Phase != PortalPhase.Side) return false;
        switch (pose.Phase)
        {
            case PortalPhase.LeavingMain:
                if (paired && SideCell(runner, tul) is { } side)
                {
                    await MoveThroughPortal(runner, id, boss, side, onSide: true, now);
                    await PlayPortal(runner, id, boss, tul, entering: true, side: true, now);
                    pose.Phase = PortalPhase.Side;
                    pose.Next = now;
                }
                else await ArriveMain(runner, id, boss, pose, tul, now);
                return true;
            case PortalPhase.Side:
                if (paired) return false;
                await BeginReturn(runner, id, boss, pose, tul, now);
                return true;
            case PortalPhase.LeavingSide:
                await ArriveMain(runner, id, boss, pose, tul, now);
                return true;
            case PortalPhase.Returning:
                pose.Phase = PortalPhase.Main;
                pose.Next = now;
                boss.NonBlocking = pose.PriorNonBlocking;
                boss.DamageImmune = pose.PriorImmune;
                boss.ScriptHeld = false;
                boss.BusyUntil = now;
                boss.Aggro = true;
                return true;
            default:
                return false;
        }
    }

    static async Task BeginReturn(Player runner, uint id, SpawnedMonster boss, SidelinePose pose, bool tul, double now)
    {
        pose.Phase = PortalPhase.LeavingSide;
        pose.Next = now + (tul ? 1.011 : .624);
        await FreezeForPortal(runner, id, boss, tul, side: true, now);
    }

    static async Task ArriveMain(Player runner, uint id, SpawnedMonster boss, SidelinePose pose, bool tul, double now)
    {
        var at = runner.Layout.Near((pose.MainX, pose.MainY));
        boss.NonBlocking = pose.PriorNonBlocking;
        await MoveThroughPortal(runner, id, boss, at, onSide: false, now);
        await PlayPortal(runner, id, boss, tul, entering: true, side: false, now);
        pose.Phase = PortalPhase.Returning;
        pose.Next = now + (tul ? 1.333 : 2.266);
    }

    static async Task FreezeForPortal(Player runner, uint id, SpawnedMonster boss, bool tul, bool side, double now)
    {
        boss.ActionGeneration++;
        boss.ClientSwingAt = null;
        boss.ScriptHeld = boss.DamageImmune = boss.NonBlocking = true;
        boss.BusyUntil = double.PositiveInfinity;
        boss.Aggro = false;
        var at = boss.Walk.Position(now);
        boss.Walk.Teleport(at.X, at.Y, now);
        await PlayPortal(runner, id, boss, tul, entering: false, side, now);
    }

    static async Task MoveThroughPortal(Player runner, uint id, SpawnedMonster boss, (int X, int Y) destination,
        bool onSide, double now)
    {
        boss.Walk.Teleport(destination.X, destination.Y, now);
        await SendWorldRecord(runner, id, InstanceProtocol.Teleport(id, destination.X, destination.Y), null);
        await SetMonsterStates(runner, id, ("render", onSide ? 1 : 0), ("handheight", onSide ? 1 : 0));
    }

    static Task PlayPortal(Player runner, uint id, SpawnedMonster boss, bool tul, bool entering, bool side, double now)
    {
        int effect = SidelineSkill(tul, entering, side);
        if (boss.Kit.FirstOrDefault(entry => entry.Effect == effect) is not { } action) return Task.CompletedTask;
        var at = boss.Walk.Position(now);
        return SendToAreaMembers(Members(runner), member => SendWorldRecord(member, id,
            InstanceProtocol.ActionStartedNow(id, at.X, at.Y, at.X, at.Y, action.Attack.SkillId,
                member.NextActionSequence(), member.MonsterOrderFlags, id), null));
    }
}
