using GameServer.Core.Protocol.Instance;
using static Game;

internal sealed partial class EaterOfWorldsFight
{
    double? pausedAt, lastActive;
    bool resuming;
    readonly HashSet<Player> fallen = [];

    protected override bool PauseOnWipe => uberArena;

    // ConsumeBoss.ot queues the ultimate line on ChangeToStance3. Sending the text
    // separately would play it twice. ChangeToStance1 detaches the held beam orb.
    Task DoomStance(Player player, bool channel)
    {
        string action = channel ? "ChangeToStance3" : "ChangeToStance1";
        if (SkillsFor(player).ActionSkillId(action) is not ushort skill) return Task.CompletedTask;
        var at = boss.Walk.Position(AreaTime(player));
        ushort sequence = player.Connection.LockstepClient ? boss.NextSequence() : player.NextActionSequence();
        var order = InstanceProtocol.ActionStartedNow(id, at.X, at.Y, at.X, at.Y, skill, sequence, 0x0800, id);
        return SendVisual(Present().Where(Awake), peer =>
            SendWorldRecord(peer, id, [.. order], $"{Name} {action}"));
    }

    // Keep the area clock for movement and hit tests. Shift pending deadlines once,
    // before the first Expire pass of the returning party, even after a portal trip.
    protected override bool SuspendActions(double now)
    {
        if (!uberArena) return false;
        double start;
        lock (players)
        {
            if (pausedAt is not double paused) return false;
            if (Watchers().Length == 0) return true;
            start = paused;
            pausedAt = null;
        }
        resuming = true;
        double delay = Math.Max(0, now - start);
        if (boss.EntranceGrace) emergeAt += delay;
        if (mavenIntro is MavenIntro.Replying or MavenIntro.Leaving) mavenExitAt += delay;
        firstCheckAt += delay;
        nextDoomAt += delay;
        ResumeStalkers(delay);
        busyUntil = now;
        nextMajorAttack = Math.Max(now, nextMajorAttack + delay);
        nextMelee += delay;
        nextBeam += delay;
        nextTentacles += delay;
        nextDashSlam += delay;
        nextVoice += delay;
        if (!doomPhase) return false;

        doomDetonateAt += delay;
        orbAt += delay;
        channelAt += delay;
        mavenCueAt += delay;
        consumeCueAt += delay;
        nextDoomPulse = Math.Max(now + PulseInterval, nextDoomPulse + delay);
        nextBeamFlash += delay;
        beamLoopAt += delay;
        foreach (var sphere in spheres) sphere.NextGlint += delay;
        for (int i = 0; i < effects.Count; i++)
        {
            var effect = effects[i];
            if (effect.Ends >= start) effects[i] = (effect.Id, effect.Ends + delay);
        }
        return false;
    }

    async Task<bool> TickUber(Player player, double now)
    {
        if (!placedMarkers) await PlaceMarkers(player);
        if (now >= markersOffAt) await RetireMarkers();
        bool death = false, wipe;
        lock (players)
        {
            lastActive = now;
            foreach (var peer in Present())
            {
                if (peer.PlayerLife > 0) fallen.Remove(peer);
                else if (fallen.Add(peer)) death = true;
            }
            wipe = Watchers().Length == 0;
            if (wipe) pausedAt = now;
        }
        if (death && !boss.EntranceGrace)
            await EaterVoice(13083, includeDead: true);

        if (wipe || resuming)
        {
            // Discard contacts aimed at the old life. The spheres, boss and stalkers
            // stay in the area and retain their identities.
            resuming = false;
            await StopAttacks();
            await drowning.Clear(id);
            foreach (var peer in doomExpires.Keys.ToArray()) await ClearDoom(peer);
            doomTarget = null;
            // A charge needs continuous occupancy. Reset its clip as well as the timer,
            // including the replay snapshot for a player returning through a portal.
            foreach (var sphere in spheres)
            {
                if (!sphere.Since.HasValue) continue;
                sphere.Since = null;
                await UpdateSphere(sphere);
            }
            if (wipe) return true;
            if (doomPhase && doomCircleFx != 0)
                foreach (var peer in Present()) await GrowDoomCircle(peer, DoomElapsed(now));
        }
        return false;
    }
}
