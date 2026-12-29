using System.Net.Sockets;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using static Game;

/// <summary>
/// One instance of a Shaper or Elder fight: the plumbing both bosses share (the players looking at it, the effect
/// objects they have to see, the immunity shield of an intermission and the serialized step the instance runner calls).
/// The rotation itself lives in <see cref="ShaperFight"/> and <see cref="ElderFight"/>.
/// <para>Actions go out through <see cref="Monsters.MonsterSwing"/>, which owns the timing of a clip (the 0x1ab, the
/// contact at the clip's keyframe, the projectile it launches) and drops the hit when the boss's action generation
/// moved on. The step therefore only decides what the boss does next and how long it stays busy; it never waits for a
/// clip, or one boss would stall every other player's tick.</para>
/// </summary>
abstract class AtlasBossFight
{
    // The area host is the only caller of Step, so one step at a time is the pass guard's job, not a per-fight gate.
    protected readonly uint id;
    protected readonly SpawnedMonster boss;
    protected readonly GameArea area;
    protected readonly List<Player> players = [];
    readonly HashSet<Player> bound = [];
    // Stop can drain this list off the area tick. Keep all accesses under the players
    // lock and release it before sending, retiring area objects or calling other modules.
    readonly List<(uint Id, double Ends)> effects = [];
    protected double busyUntil;
    volatile bool stopped;
    bool cleaned, shielding;
    // Viewers bound while the boss slept: Bind's bar went nowhere for them, so it waits for the wake.
    readonly HashSet<Player> barOwed = [];
    protected bool Running => !stopped && !cleaned && CurrentGameWork;
    ushort shieldBuff;
    uint shieldEffect;

    protected AtlasBossFight(uint id, SpawnedMonster boss, Player player)
    {
        this.id = id;
        this.boss = boss;
        area = player.Area;
        players.Add(player);
        // The creator is bound (and given the bar) by the host's first Bind pass, like any other viewer. Do not
        // pre-add it to `bound`: that made Bind return early and the creator never received the bar.
    }

    protected LifePhaseGate? Phases => boss.LifePhases;
    protected MonsterCatalog.Variety Variety => boss.Variety!;
    // Log prefix: one line per action, the way the King and the Brine King log theirs.
    protected abstract string Name { get; }
    protected abstract ushort ImmunityRow { get; }
    protected virtual string? ShieldArt => null;
    protected virtual string? ShieldOffArt => null;
    protected bool IsShielding => shielding;
    /// <summary>Where a phase change puts him back: the arena's own middle marker when the area places one, else the
    /// cell he stood on when the fight began. Never the layout's spawn: that is the map entry, and the Shaper stands
    /// 1050 cells from it, so a "blink to the middle" landed him at the door. The Brine King reads the same marker.</summary>
    protected static (int X, int Y) ArenaCentre(Player player, SpawnedMonster boss)
    {
        var placed = CampaignBossHelpers.AreaPlacements(player);
        if (placed.Of("Metadata/MiscellaneousObjects/ArenaMiddle").FirstOrDefault() is { } middle) return (middle.X, middle.Y);
        double now = AreaTime(player);
        return boss.Walk.Position(now);
    }

    // Where the boss stands when it enters an intermission: the middle of the arena, away from the player.
    protected abstract (int X, int Y) Stage(Player player);

    /// <summary>Adds a player that just entered (or a second one joining the arena) and gives it the boss bar.</summary>
    internal async Task Bind(Player player)
    {
        lock (players)
        {
            if (stopped || cleaned || !bound.Add(player)) return;
            // The constructor added the creator, so the first Bind must not append it again: every subclass loops
            // players/Watchers to land damage and send effects.
            if (!players.Contains(player)) players.Add(player);
        }
        if (boss.Variety is not null && ShowBarOnBind)
        {
            // ShowBossLifeBar sends only a bar that is meant to show. Sirus's throne/arena fight shows and hides his own (Sirus.cs).
            if (!AtlasBosses.IsSirus(boss.Variety) || player.Layout.Id != Sirus.Area) boss.BossBarShown = true;
            // A boss asleep to this viewer builds no record (BossLifeBarRecord): the bar waits for the wake.
            if (boss.BossBarShown && !BarWaitsForReveal && MonsterAsleep(player, id))
                DeferBar(player);
            await SendBar(player);
        }
        await OnBound(player);
    }

    /// <summary>A viewer left the area: its next entry is a new stay and must get the bar (and its effects) again.</summary>
    internal void Unbind(Player player)
    {
        lock (players)
        {
            bound.Remove(player);
            barOwed.Remove(player);
            players.Remove(player);
            OnUnbound(player);
        }
    }

    /// <summary>The runner's step: the phase the boss is in decides what happens, everything else is the rotation of
    /// <see cref="Act"/>.</summary>
    internal async Task Step(Player player, double now)
    {
        if (stopped || cleaned) return;
        if (boss.Dead || boss.Life == 0) { await Cleanup(player); return; }
        if (SuspendActions(now)) return;
        await Expire(now);
        if (stopped) return;
        // Timed effects of a skill already cast (a degen's ticks, a slam's delayed contact) run whatever the boss is doing:
        // they belong to the clip that started them, not to the rotation.
        await Ticks(player, now);
        // /ai off is the dev command's monster pause, and a scripted fight is monsters too. Timed effects above still
        // finish: they belong to the clip that started them, not to the rotation.
        if (stopped || !player.AiEnabled) return;
        bool watched;
        lock (players) watched = players.Any(p => !p.Closed && !p.LeavingArea && p.PlayerLife > 0);
        if (!watched)
        {
            // Nobody is left to fight: the arena idles. An intermission that was running ends and resets subclass phase
            // state so a player who returns finds a clean boss instead of stale deadlines or leaked phase effects.
            if (PauseOnWipe)
            {
                await OnWipePaused(Present().FirstOrDefault() ?? player, now);
            }
            else if (shielding || Phases is { Active: true })
            {
                var actor = Present().FirstOrDefault() ?? player;
                if (shielding) await Shield(actor, false);
                if (Phases is { Active: true }) EndIntermission();
                await OnIntermissionAborted(actor);
            }
            return;
        }
        // A boss created asleep (far from every player: the Shaper at the middle of his realm) waits like any far boss
        // until KeepWakeZone wakes it as a player comes near. Awake already held back its own packets, but the rotation
        // still ran: its beams and hits reached a player who could not see it.
        lock (players)
            if (!players.Any(p => !p.Closed && !p.LeavingArea && p.PlayerLife > 0 && Awake(p))) return;
        if (await HoldIntro(player, now)) return;
        await ShowBarAfterWake();
        if (IntermissionDue(now)) { await Intermission(player, now); return; }
        if (now < busyUntil) return;
        await Act(player, now);
    }

    /// <summary>Whatever a skill already cast still owes the fight: a degen's ticks, a slam landing after its telegraph.
    /// Called on every step, before the rotation.</summary>
    protected virtual Task Ticks(Player player, double now) => Task.CompletedTask;

    /// <summary>A boss that speaks before it fights: true while its opening line holds the rotation (from the first step
    /// a player is awake for).</summary>
    protected virtual Task<bool> HoldIntro(Player player, double now) => Task.FromResult(false);

    /// <summary>A viewer's first bind of this stay, i.e. its entry into the area.</summary>
    protected virtual Task OnBound(Player player) => Task.CompletedTask;
    protected virtual void OnUnbound(Player player) { }
    protected virtual bool PauseOnWipe => false;
    protected virtual bool ShowBarOnBind => true;
    /// <summary>The bar comes with the fight's own reveal (a memory boss shows it as its fight starts), not with the
    /// boss's wake.</summary>
    protected virtual bool BarWaitsForReveal => false;
    protected virtual bool SuspendActions(double now) => false;

    /// <summary>The rotation outside an intermission (the boss is free to act: <see cref="busyUntil"/> has passed).</summary>
    protected abstract Task Act(Player player, double now);
    // A timed intermission can run without putting a floor on incoming damage.
    protected virtual bool IntermissionDue(double now) =>
        Phases is { } gate && (gate.Active || gate.Begin(boss.Life, boss.MaxLife));
    protected abstract Task Intermission(Player player, double now);
    // Kept for the classes below: an intermission that has played all of its waves closes its own gate.
    protected void EndIntermission() => Phases?.Finish();

    /// <summary>Plays one of the boss's skills. The clip's own cast time keeps the boss busy; the method returns at once
    /// (MonsterSwing awaits the clip and lands the hit, which must not hold the instance's tick).</summary>
    protected void Swing(Player player, int effect, bool area = false, double radius = 0) =>
        SwingWith(player, Attack(player, effect), effect, area, radius);

    /// <summary>The same, for a skill whose numbers the controller adjusts (a slam that hits harder than the melee it is
    /// built from); <paramref name="effect"/> still names the clip.</summary>
    protected void SwingWith(Player player, MonsterAttack attack, int effect, bool area = false, double radius = 0)
    {
        double now = AreaTime(player);
        var at = boss.Walk.Position(now);
        boss.Walk.Order(at.X, at.Y, now);
        int action = boss.ActionGeneration + 1;
        var executor = ExecutorFor(player.Area);
        // Supersede the previous clip the way the generation bump did: its contact is dropped once the new start
        // succeeds, and the newest swing owns the body. A plain Start would reject every blast of a multi-cast
        // step (SirusFight.Ticks). A rejected start leaves the old clip able to contact, so it is logged as a bug.
        executor.CancelOwned(boss);
        if (executor.Start(boss, action, () =>
            {
                boss.ActionGeneration = action;
                busyUntil = Math.Max(busyUntil, now) + attack.Seconds + 0.2;
                return Run(player, action, attack, area, radius, effect);
            }) is null)
        {
            Console.WriteLine($"[gateway] {Name} 0x{id:x} skill {effect} rejected: another action owns the body");
        }
    }

    async Task Run(Player player,
        int action, MonsterAttack attack, bool area, double radius, int effect)
    {
        try
        {
            bool sent = await MonsterSwingCore(player, id, boss, action, attack, area, radius);
            // A clip-only action reports whether its order went out: a dropped one leaves the caller's timed parts
            // (a marker, a blast) playing without the boss's clip.
            if (attack.NoContact && !sent)
                Console.WriteLine($"[gateway] {player.Connection.Remote} {Name} 0x{id:x} skill {effect} clip not sent"
                    + $" (action {action}/{boss.ActionGeneration}, flinch until {boss.FlinchUntil:0.###}, now {AreaTime(player):0.###})");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
        catch (Exception ex)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} {Name} 0x{id:x} skill {effect} failed: {ServerLog.Describe(ex)}");
        }
    }

    protected MonsterAttack Attack(Player player, int effect) =>
        AtlasBosses.Attack(player, Variety, boss.Level, effect, boss.Attack);

    /// <summary>When the last walk order went out (area time).</summary>
    protected double LastMoveAt { get; private set; } = double.MinValue;

    /// <summary>Walks the boss towards the player, one order per call (the step decides when).</summary>
    protected async Task Move(Player player, (int X, int Y) to, double now)
    {
        // As the AI's own Move (Monsters.PlanMoveAtGate): at the send gate, numbered from the actor's own order counter on a
        // lockstep client (one from the player's counter made the client drop every later skill order as stale), and only
        // when a lockstep walker takes it (3 cells or more, LockstepTakesMove); a Move sent past the gate, or one it
        // would not take, left the boss running on the spot while the server's walk went on (live 2026-12-02).
        int generation = ++boss.ActionGeneration;
        await SendMonsterAction(player, id, boss, generation, () =>
        {
            double at = AreaTime(player);
            var here = boss.Walk.Position(at);
            if (player.Connection.LockstepClient && !LockstepTakesMove(here, to)) return null;
            boss.Walk.Order(to.X, to.Y, at);
            LastMoveAt = at;
            ushort sequence = player.Connection.LockstepClient ? boss.NextSequence() : player.NextActionSequence();
            return InstanceProtocol.ActionStarted(id, here.X, here.Y, to.X, to.Y, AtlasBosses.MoveSkill, sequence,
                player.MonsterOrderFlags);
        }, $"{Name} 0x{id:x} moves to {to}");
    }

    /// <summary>Blinks the boss (0x1d4): the walk estimate and the client's actor both move, no action is played.</summary>
    protected async Task Teleport(Player player, (int X, int Y) to, double now)
    {
        boss.Walk.Teleport(to.X, to.Y, now);
        await Blink(id, to, boss);
    }

    protected Task Blink(uint actor, (int X, int Y) to) => Blink(actor, to, area.Monsters.GetValueOrDefault(actor));

    protected Task Blink(uint actor, (int X, int Y) to, SpawnedMonster? monster) =>
        SendToAreaMembers(Present(), peer => SendWorldRecord(peer, actor,
            monster is not null ? MonsterPositionCorrection(actor, monster, to)
                : InstanceProtocol.Teleport(actor, to.X, to.Y, worldZ: InstanceProtocol.FollowTerrainZ), null));

    /// <summary>The intermission shield: an invisible cannot-be-damaged buff (the boss's own row, so the client shows the
    /// right icon) plus the shield .ao around it. Damage never lands while it is up, the phase gate stops it anyway.</summary>
    protected async Task Shield(Player player, bool on)
    {
        if (on == shielding) return;
        shielding = on;
        if (on) shieldBuff = 1;
        CampaignBossHelpers.SetInvulnerable(player, id, boss, on);
        if (on)
        {
            player.Area.Buffs.Set(id, new(ImmunityRow, id));
            if (ShieldArt is { } art)
                shieldEffect = await Effect(player, boss.Walk.Position(AreaTime(player)), art, 600, 1);
        }
        else
        {
            if (shieldBuff != 0) player.Area.Buffs.Clear(id, ImmunityRow, id);
            shieldBuff = 0;
            if (shieldEffect != 0)
            {
                var gone = shieldEffect;
                shieldEffect = 0;
                if (ShieldOffArt is { } off)
                    await Effect(player, boss.Walk.Position(AreaTime(player)), off, 1.5, 1);
                await RemoveEffect(gone);
            }
        }
    }

    /// <summary>Redraws the intermission shield .ao at the boss's new spot after a blink (no shield-off art).</summary>
    protected async Task MoveShield(Player player, (int X, int Y) to)
    {
        if (!shielding || shieldEffect == 0 || ShieldArt is not { } art) return;
        var old = shieldEffect;
        shieldEffect = await Effect(player, to, art, 600, 1);
        await RemoveEffect(old);
    }

    protected Task<uint> Effect(Player player, (int X, int Y) at, string ao, double life,
        float scale = 1, float rotation = 0, uint? animation = null)
    {
        var obj = new EffectObject(at.X, at.Y, ao) { Scale = scale, Rotation = rotation };
        if (animation is uint clip) obj = obj with { AnimatedFlags = 9, AnimationId = clip };
        return Effect(player, obj, life);
    }

    protected async Task<uint> Effect(Player player, EffectObject obj, double life)
    {
        uint effect = player.TakeObjectId();
        var create = InstanceEntities.CreateObject(effect, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), obj.Blob());
        return await PublishEffect(effect, () => create, AreaTime(player) + life) ? effect : 0;
    }

    bool InFightArea(Player peer) =>
        !peer.LeavingArea && !Program.OutputEnded(peer) && ReferenceEquals(peer.Area, area);

    bool CanSend(Player peer) => !stopped && InFightArea(peer);

    // A shared frame needs one successful admission. A rejection or a broken connection
    // leaves the next framed viewer eligible. Direct connections each need their own send.
    // Return whether the shared frame was written, independently of any direct sends.
    async Task<bool> SendToViews(IEnumerable<Player> viewers, Func<Player, Task<bool>> send)
    {
        bool shared = false;
        foreach (var peer in viewers)
        {
            if (!CanSend(peer)) continue;
            bool framed = Program.ViewOf.Value is null && InAreaFrame(peer);
            if (framed && shared) continue;
            try
            {
                if (await send(peer) && framed) shared = true;
            }
            catch (Exception ex) when (ErebixDarkness.IsOutputFailure(peer, ex)) { }
        }
        return shared;
    }

    protected Task SendVisual(IEnumerable<Player> viewers, Func<Player, Task> send) =>
        SendToViews(viewers, async peer =>
        {
            await send(peer);
            return true;
        });

    protected async Task<bool> PublishEffect(uint effect, Func<byte[]> create, double ends,
        Func<bool>? current = null, Func<Player, Task<bool>>? prepare = null)
    {
        bool admitted = false;
        List<Player>? direct = null;
        await SendToViews(Present(), async peer =>
        {
            if (prepare is not null && !await prepare(peer)) return false;
            bool StillHere() => CanSend(peer) && (current is null || current());
            bool framed = InAreaFrame(peer);
            if (!await SendWorldCreate(peer, effect, create, still: StillHere, wake: true, awaitBirth: false))
                return false;
            if (!framed) (direct ??= []).Add(peer);
            if (!stopped && (admitted || TrackEffect(effect, ends)))
            {
                admitted = true;
                return true;
            }
            // A create may have committed its replay after Stop drained the fight.
            ArenaHazards.RetireObjects(area, [effect]);
            return false;
        });
        if (!stopped) return admitted;
        // A shared removal cannot reach direct viewers, including earlier successful sends.
        if (direct is not null)
            foreach (var peer in direct)
            {
                try { await TrySendWorldRemoval(peer, effect, still: () => InFightArea(peer)); }
                catch (Exception ex) when (ErebixDarkness.IsOutputFailure(peer, ex)) { }
            }
        return false;
    }

    protected bool TrackEffect(uint effect, double ends)
    {
        lock (players)
        {
            if (stopped) return false;
            effects.Add((effect, ends));
            return true;
        }
    }

    protected bool HasEffect(uint effect)
    {
        lock (players) return effects.Exists(e => e.Id == effect);
    }

    protected void EndEffectAt(uint effect, double until)
    {
        if (effect == 0) return;
        lock (players)
        {
            int i = effects.FindIndex(e => e.Id == effect);
            if (i >= 0) effects[i] = (effect, until);
        }
    }

    protected void ShiftEffectDeadlines(double delay, double from = double.NegativeInfinity)
    {
        lock (players)
        {
            for (int i = 0; i < effects.Count; i++)
            {
                var effect = effects[i];
                if (effect.Ends >= from) effects[i] = (effect.Id, effect.Ends + delay);
            }
        }
    }

    protected async Task RemoveEffect(uint effect)
    {
        if (effect == 0 || !HasEffect(effect)) return;
        bool shared = await SendToViews(Present(), peer =>
            TrySendWorldRemoval(peer, effect, still: () => CanSend(peer)));
        // The last viewer may leave mid-send. Retire the area's replay too, including a
        // create still pending in this frame, before releasing the fight's tracking entry.
        if (!shared && (area.Driven || area.Objects.Has(effect)))
            ArenaHazards.RetireObjects(area, [effect]);
        lock (players) effects.RemoveAll(e => e.Id == effect);
    }

    protected async Task Expire(double now)
    {
        uint[] due;
        lock (players)
        {
            if (effects.Count == 0) return;
            due = [.. effects.Where(e => e.Ends <= now).Select(e => e.Id)];
        }
        foreach (uint effect in due) await RemoveEffect(effect);
    }

    protected async Task Voice(ushort line, ushort speaker, bool fromBoss = false, bool includeDead = false,
        byte mode = 1)
    {
        // The Eater's callouts show subtitles but play silently without a source object.
        foreach (var peer in includeDead ? Present() : Watchers())
        {
            // Direct connections encrypt their own buffer in place.
            var packet = fromBoss
                ? InstanceNpcs.TextAudio(id, speaker, line, delayMs: 0, mode: mode)
                : InstanceNpcs.TextAudio(0, speaker, line);
            await SendCue(peer, packet, $"{Name} NPCTextAudio {line}");
        }
    }

    protected async Task VoicePresent(ushort line, ushort speaker)
    {
        foreach (var peer in Present())
            await Send(peer, InstanceNpcs.TextAudio(0, speaker, line), $"{Name} NPCTextAudio {line}");
    }

    protected async Task Announce(string message)
    {
        foreach (var peer in Watchers())
            await SendCue(peer, InstanceChat.ChatLine(message), $"{Name} notice");
    }

    async Task SendCue(Player peer, byte[] packet, string log)
    {
        if (!CanSend(peer)) return;
        try { await Send(peer, packet, log, still: () => CanSend(peer)); }
        catch (Exception ex) when (ErebixDarkness.IsOutputFailure(peer, ex)) { }
    }

    protected static async Task RefreshPlayerStats(Player player)
    {
        if (player.Closed || player.LeavingArea) return;
        // The boss effects reach stats through PlayerStatSources: without the mark a frame-built graph keeps the old values.
        MarkPlayerStats(player, PlayerStatStep.Sources);
        player.Pools = PoolsFor(player, player.Pools.Level);
        player.ApplyMovementSpeed();
        if (Program.OutputEnded(player)) return;
        try { await SendPlayerStatSnapshot(player, () => PlayerStatsOffFrames(player), null); }
        catch (Exception ex) when (ErebixDarkness.IsOutputFailure(player, ex)) { }
    }

    /// <summary>A single hit from one of the boss's skills, such as a delayed slam. The contact of a swing goes
    /// through MonsterSwing.</summary>
    protected async Task Hit(Player player, MonsterAttack attack, (int X, int Y) from)
    {
        if (!CanSend(player)) return;
        Game.MonsterHitOutcome? outcome = null;
        int hitEpoch = 0;
        try
        {
            await Send(player, [], null, atGate: () =>
            {
                if (!CurrentGameWork || !CanSend(player) || player.Paused || player.PlayerLife == 0 ||
                    InGracePeriod(player) || boss.Dead) return null;
                double now = Math.Max(ProjectileWorldTime(player), AreaTime(player));
                outcome = CommitMonsterHitLocked(player, id, boss, attack, now, player.Walk.Position(now), from, false,
                    player.NextActionSequence(), areaHit: true);
                hitEpoch = player.IncomingHitEpoch;
                return outcome?.HitPacket;
            });
            if (outcome is not null) await PresentMonsterHit(player, id, outcome);
        }
        catch (Exception ex) when (ErebixDarkness.IsOutputFailure(player, ex))
        {
            if (outcome is not { Life: 0 } || !CurrentGameWork || !ReferenceEquals(player.Area, area)) return;
            await CampaignBossHelpers.FinishCommittedDeath(player, area, hitEpoch,
                $"death from {Name}", DeathCause.Unspecified);
        }
    }

    protected Task DamageOverTime(Player player, ArenaHazards.Exposure exposure, DamagePacket damagePerSecond,
        double now, Func<(int X, int Y), bool> covers)
    {
        exposure.Last = now - 0.5;
        return ArenaHazards.Ground(player, exposure, now,
            (at, _) => covers(at) ? damagePerSecond : DamagePacket.Empty, () => !boss.Dead, affectsMinions: false);
    }

    /// <summary>Called when an active intermission is aborted because no live watchers remain in the arena.
    /// Subclasses reset their intermission phase flags and remove any temporary phase effects.</summary>
    protected virtual Task OnIntermissionAborted(Player player) => Task.CompletedTask;

    /// <summary>Called on each idle tick while <see cref="PauseOnWipe"/> is true and no live watchers remain.</summary>
    protected virtual Task OnWipePaused(Player player, double now) => Task.CompletedTask;

    /// <summary>The players currently in this instance (alive or dead, still connected and not leaving).</summary>
    protected Player[] Present()
    {
        lock (players) return [.. players.Where(p => !p.Closed && !p.LeavingArea)];
    }

    /// <summary>The players the boss can see now (in the instance, awake, alive).</summary>
    protected Player[] Watchers()
    {
        lock (players) return [.. players.Where(p => p.PlayerLife > 0 && CanSend(p))];
    }

    protected async Task All(byte[] bytes, bool monster = false)
    {
        if (stopped) return;
        // A framed entity record is already shared. A second send duplicates it for every viewer.
        await SendToAreaMembers(Present().Where(p => !monster || Awake(p)), player =>
            Send(player, [.. bytes], null,
                still: () => !stopped && !player.Closed && !player.LeavingArea && (!monster || Awake(player))));
    }

    // The bar is one record about this boss, so in an area frame it would normally be published to every viewer. Bind is
    // called once per viewer, and a late joiner must get the bar without replaying it to the others: send it as this
    // viewer's view record (AreaDelta.Only) instead of a shared one.
    async Task SendBar(Player viewer)
    {
        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = viewer;
        try { await ShowBossLifeBar(id, boss, viewer); }
        finally { Program.ViewOf.Value = previousView; }
    }

    // A boss created asleep (far from every player: the Incarnation of Neglect at the far end of the Moment of
    // Loneliness, the Shaper in the middle of his realm), or asleep again when a viewer comes back after a death, is
    // bound while it sleeps: Bind's bar goes nowhere, and nothing sent it again, so the fight ran without one (live
    // 2026-12-16). Each viewer it is owed to gets it once the boss is awake to them and past its intro.
    protected void DeferBar(Player player)
    {
        lock (players) if (bound.Contains(player)) barOwed.Add(player);
    }

    async Task ShowBarAfterWake()
    {
        if (boss.Asleep || !boss.BossBarShown || !ShowBarOnBind) return;
        Player[] due;
        lock (players)
        {
            if (barOwed.Count == 0) return;
            due = [.. barOwed.Where(p => Awake(p) && MonsterPresent(p, id, boss))];
            foreach (var p in due) barOwed.Remove(p);
        }
        foreach (var viewer in due) await SendBar(viewer);
    }

    protected bool Awake(Player player)
    {
        return MonsterShown(player, id) && !MonsterAsleep(player, id);
    }

    protected virtual Task OnCleanup(Player player) => Task.CompletedTask;
    protected virtual void OnStop() { }

    /// <summary>The boss left the fight (killed, or the instance emptied): the shield comes off so nothing stays locked
    /// behind a phase gate, and the walk estimate keeps the boss's own speed.</summary>
    protected async Task Cleanup(Player player)
    {
        if (cleaned) return;
        cleaned = true;
        try
        {
            if (shielding) await Shield(player, false);
            if (Phases is { Active: true }) EndIntermission();
            await OnCleanup(player);
            await Expire(double.PositiveInfinity);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
        Stop();
    }

    internal void Stop()
    {
        uint[] ids;
        lock (players)
        {
            if (stopped) return;
            stopped = true;
            ids = [.. effects.Select(e => e.Id)];
            effects.Clear();
        }
        ArenaHazards.RetireObjects(area, ids);
        boss.ActionGeneration++;
        if (shielding || Phases is { DamageTakenPercent: 0 })
            CampaignBossHelpers.ClearInvulnerableOnUnload(area, id, boss, shielding ? ImmunityRow : null);
        if (Phases is { } gate)
        {
            gate.DamageTakenPercent = 100;
            if (shielding) gate.Cancel();
        }
        OnStop();
        Player? actor;
        lock (players)
        {
            actor = players.FirstOrDefault();
            players.Clear();
            bound.Clear();
            barOwed.Clear();
        }
        // The creation area owns the executor slot, even if the player has changed area since the fight began.
        ExecutorFor(area).CancelOwned(boss);
        if (actor is { } player)
            boss.Walk.SetSpeed(boss.Variety?.MovementSpeed ?? 30, AreaTime(player));
    }

    protected static double Distance((int X, int Y) a, (int X, int Y) b) =>
        Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

    internal static double LineDistance((int X, int Y) p, (int X, int Y) a, (int X, int Y) b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double lenSq = dx * dx + dy * dy;
        if (lenSq <= 0.001) return Distance(p, a);
        double t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0, 1);
        double projX = a.X + t * dx, projY = a.Y + t * dy;
        return Math.Sqrt(Math.Pow(p.X - projX, 2) + Math.Pow(p.Y - projY, 2));
    }
}
