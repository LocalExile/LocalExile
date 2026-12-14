using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

/// <summary>
/// The Shaper (MonsterVarieties <c>Metadata/Monsters/AtlasBosses/TheShaperBoss</c>, The Shaper's Realm, level 84; and
/// <c>TheShaperBossUberElder</c> in the Uber Elder arena). His own GrantedEffectsKeys are the kit played here: the melee
/// (481), the Celestial Beam (6093, a three-second degen), the accelerating projectiles (6106), the flicker slam (6091),
/// the retreat (6089) and the bullet hell (6111) that every life threshold opens behind his immunity shield.
/// <para>Damage comes from each effect's own stat set at the area's level (<see cref="AtlasBosses.Attack"/> and
/// <see cref="AtlasBosses.DamageOverTime"/>), so the numbers move with the fight's level instead of being written here.
/// The melee keeps the variety's own attack time and reach (1755 ms, 6-12 units); everything else uses the clip's cast
/// time, which is what keeps the fight paced like the original's.</para>
/// </summary>
sealed class ShaperFight(uint id, SpawnedMonster boss, Player player) : AtlasBossFight(id, boss, player)
{
    protected override string Name => "[Shaper]";
    // Solo Shaper (5276) uses BuffDefinitions 764 (shaper_immune); Uber Elder Shaper (5281) uses 1028
    // (uber_shaper_immune_buff), whose own .ot plays immune_shield_off.ao on buff loss so the server does not repeat it.
    protected override ushort ImmunityRow => AtlasBosses.IsShaperUberElder(Variety)
        ? AtlasBosses.ShaperImmunityRow
        : AtlasBosses.ShaperSoloImmunityRow;
    protected override string ShieldArt => AtlasBosses.ShaperShieldArt;
    protected override string ShieldOffArt => AtlasBosses.IsShaperUberElder(Variety) ? "" : AtlasBosses.ShaperShieldOffArt;
    protected override bool HoldsIntermissionWithoutWatchers => banished;
    // The arena's entry point is the middle of the platform the fight happens on: where the Shaper blinks back to for an
    // intermission, away from the player's corner.
    // The blink of an intermission goes to the arena's middle marker, not to the layout's spawn (the map entry, 1050
    // cells away from where he actually stands).
    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??= ArenaCentre(player, boss);

    double nextMelee, nextBeam, nextVolley, nextFlicker, nextBlink, nextPortal, nextBulletHell, nextChase;
    // A beam's body action, its contact, and its three-second degeneration are distinct clocks.
    double beamContactAt, beamUntil, beamNextTick, beamHalfWidth;
    (int X, int Y) beamStart, beamEnd;
    DamagePacket beamDamage = DamagePacket.Empty;
    readonly Dictionary<Player, ArenaHazards.Exposure> beamExposure = [];
    // A threshold's intermission: 50% and 25% banish the player to a passageway (falling back to the centre bullet-hell
    // waves when banishment cannot run or in the Uber Elder arena), then play the three bullet-hell rings on return.
    bool intermission, banished;
    int intermissionPhase;
    double banishStartedAt, banishHealNextAt;
    readonly List<Player> banishedPlayers = [];
    int waves;
    double waveAt;
    // Portal Warp (6090): 25 s duration, spawning candidate Shaped* minions (5295-5309, inferred-from-caller).
    double portalUntil, portalNextSpawnAt, bubbleOffAt;
    (int X, int Y) portalAt;
    int activePortals;
    // TheShaper.ot 13-state Transitionable progression and half-health NoHood stance.
    byte transitionState;
    byte transitionTarget;
    double transitionReadyAt;
    double transitionSentAt = double.NegativeInfinity;
    bool banishReturnPending;
    string stance = "Hooded";
    string? lastSkill;
    // Zana arena presence (MapWorldsShapersRealm / MapAtlasShapersRealm / MapWorldsElderArenaUber): protective bubble
    // during Bullet Hell and Shaper fight dialogue.
    uint zanaId, zanaBubbleFx;
    bool zanaSpawned;
    string? consumedTuneTestId;
    (int X, int Y) zanaBubbleAt;
    bool zanaBubbleActive;
    readonly ShaperAnomaly anomalies = new(id, boss);
    bool anomaliesStopped;

    bool AnomalyCurrent() => !anomaliesStopped && CurrentGameWork && !boss.Dead && boss.Life > 0;

    static bool HasZanaArena(Player player) => player.Layout.Id is "MapWorldsShapersRealm" or "MapAtlasShapersRealm" or "MapWorldsElderArenaUber";

    async Task AdvanceTransitionTo(Player player, byte targetState, double now)
    {
        if (AtlasBosses.IsShaperUberElder(Variety)) return;
        targetState = Math.Clamp(targetState, (byte)1, (byte)13);
        transitionTarget = Math.Max(transitionTarget, targetState);
        if (transitionState >= transitionTarget || now <= transitionSentAt || now < transitionReadyAt) return;
        int trIdx = Variety.ComponentsOrBase.ToList().IndexOf("Transitionable");
        byte next = ++transitionState;
        transitionSentAt = now;
        transitionReadyAt = now + (next switch
        {
            2 => 7.0,  // ShaperIntro's client-only timer plays phase2_dialogue_hood after seven seconds.
            5 => 5.0,  // ShaperHalfHealthA/removehood.
            7 => 5.0,  // ShaperHalfHealthB/phase2_dialogue.
            10 => 4.0, // ShaperQuarterHealthA/phase3_dialogue1.
            12 => 3.0, // ShaperQuarterHealthB/phase3_dialogue2.
            _ => 0.0,
        });
        if (trIdx >= 0)
            await SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, (byte)trIdx, next),
                $"0x02bc [Shaper] 0x{id:x} Transitionable -> {next}");
        // State 5 plays ShaperHalfHealthA + removehood (5000 ms) and switches the body to the NoHood stance (ordinal 1).
        if (next == 5 && stance != "NoHood")
        {
            stance = "NoHood";
            if (player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
                player.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { ActorStance = 1 } };
        }
    }

    async Task EnsureZana(Player player)
    {
        if (zanaSpawned || !HasZanaArena(player)) return;
        zanaSpawned = true;
        bool uberElder = player.Layout.Id == "MapWorldsElderArenaUber";
        string varietyId = uberElder ? AtlasBosses.ZanaUberElderVariety : AtlasBosses.ZanaShaperVariety;
        foreach (var (existingId, existing) in player.Area.Monsters)
            if (existing.Variety?.Id is AtlasBosses.ZanaShaperVariety or AtlasBosses.ZanaElderVariety or AtlasBosses.ZanaUberElderVariety && !existing.Dead)
            { zanaId = existingId; return; }
        if (Monsters.Find(varietyId) is not { Supported: true } zanaV || zanaV.Id != varietyId) return;
        var centre = Stage(player);
        var at = player.Layout.Near((centre.X - 12, centre.Y + 8));
        zanaId = await SpawnMonster(player, zanaV, boss.Level, MonsterRarity.Normal, at.X, at.Y,
            friendly: true, scripted: true, owned: (_, m) => { m.NoRewards = true; m.EntranceGrace = true; });
    }

    async Task SetZanaBubble(Player player, bool active, double now)
    {
        if (active == zanaBubbleActive) return;
        zanaBubbleActive = active;
        if (active)
        {
            var centre = Stage(player);
            zanaBubbleAt = player.Layout.Near((centre.X, centre.Y + 12));
            if (zanaId != 0 && player.Area.Monsters.TryGetValue(zanaId, out var zana))
            {
                zana.Walk.Teleport(zanaBubbleAt.X, zanaBubbleAt.Y, now);
                await All(InstanceProtocol.Teleport(zanaId, zanaBubbleAt.X, zanaBubbleAt.Y));
            }
            zanaBubbleFx = await Effect(player, zanaBubbleAt, AtlasBosses.ZanaBubbleArt, 12.0, 1.5f);
            await Voice(1899, 323); // "To me, exile! Quickly!"
            await Announce("Zana raises her protective bubble — stand inside to survive the Bullet Hell!");
        }
        else
        {
            await RemoveEffect(zanaBubbleFx);
            zanaBubbleFx = 0;
            foreach (var peer in Present())
            {
                var st = AtlasBosses.EffectsOf(peer);
                if (st.ZanaBubble)
                {
                    st.ZanaBubble = false;
                    peer.Area.Buffs.Clear(peer.Id, AtlasBosses.ZanaBubbleBuffRow);
                    await RefreshPlayerStats(peer);
                }
            }
        }
    }

    protected override async Task Ticks(Player player, double now)
    {
        await EnsureZana(player);
        var debug = BossSkillTuning.ShaperDebug;
        await anomalies.Step(player, now, Watchers(), AnomalyCurrent,
            active: !intermission && !banished,
            allowSpawns: player.AiEnabled && !debug.PauseRotation && debug.PinnedSkill is null);
        // TheShaper.ot starts in state 1 (Pre-battle), steps through 2 (ShaperIntro + 7 s timer) into 3 (Fighting / Banishing).
        // Advance the monotonic target by at most one state per server tick; the next phase may raise that target later.
        await AdvanceTransitionTo(player, 3, now);
        if (bubbleOffAt > 0 && now >= bubbleOffAt && !intermission)
        {
            bubbleOffAt = 0;
            if (zanaBubbleActive) await SetZanaBubble(player, false, now);
        }
        if (zanaBubbleActive)
        {
            foreach (var peer in Watchers())
            {
                bool inside = Distance(peer.Walk.Position(now), zanaBubbleAt) <= 12;
                var st = AtlasBosses.EffectsOf(peer);
                if (inside != st.ZanaBubble)
                {
                    st.ZanaBubble = inside;
                    if (inside) peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.ZanaBubbleBuffRow, zanaId, U68: Buff.Seconds(12)));
                    else peer.Area.Buffs.Clear(peer.Id, AtlasBosses.ZanaBubbleBuffRow);
                    await RefreshPlayerStats(peer);
                }
            }
        }
        // Portal Warp (6090): while the 25 s portal stands, spawn one candidate Shaped* minion every 5 s.
        if (activePortals > 0)
        {
            if (now >= portalUntil)
            {
                activePortals = 0;
            }
            else if (now >= portalNextSpawnAt)
            {
                portalNextSpawnAt = now + 5.0;
                string[] pool = AtlasBosses.ShaperPortalMinions;
                if (pool.Length > 0)
                {
                    string chosen = pool[Random.Shared.Next(pool.Length)];
                    if (Monsters.Find(chosen) is { Supported: true } minionV)
                    {
                        var spot = player.Layout.Near(portalAt);
                        await SpawnMonster(player, minionV, boss.Level, MonsterRarity.Normal, spot.X, spot.Y,
                            owned: (_, m) => { m.NoRewards = true; m.ExcludedFromRemaining = true; });
                    }
                }
            }
        }
        if (!beamDamage.IsZero && beamUntil > 0)
        {
            if (now >= beamUntil)
            {
                beamDamage = DamagePacket.Empty;
                beamContactAt = beamUntil = beamNextTick = 0;
                beamExposure.Clear();
            }
            else if (now >= beamContactAt && now >= beamNextTick)
            {
                beamNextTick = now + 0.5;
                if (!BossSkillTuning.ShaperDebug.PlayerGod)
                    foreach (var peer in Watchers())
                    {
                        if (!beamExposure.TryGetValue(peer, out var exposure)) beamExposure[peer] = exposure = new();
                        await DamageOverTime(peer, exposure, beamDamage, now, InsideBeam);
                    }
            }
        }
        string stageName = banished ? $"banish-{intermissionPhase + 1}"
            : intermission ? $"intermission-{intermissionPhase + 1}"
            : $"phase-{(Phases?.Completed ?? 0) + 1}";
        BossSkillTuning.PublishShaperState(
            stageName,
            Phases?.Completed ?? 0,
            Phases?.NextPercent ?? 0,
            transitionState,
            stance,
            boss.Life,
            boss.MaxLife,
            IsShielding,
            ImmunityRow,
            zanaBubbleActive,
            banished,
            activePortals,
            lastSkill,
            intermission ? $"waves={waves}/3" : "combat");
    }

    // The client's beam pins its aim cell once (ShaperBeam::FUN_141a25890). The lane width remains a tunable server
    // approximation because neither Projectiles.dat nor the skill stats expose a native width.
    bool InsideBeam((int X, int Y) at) => LineDistance(at, beamStart, beamEnd) <= beamHalfWidth;

    protected override async Task Act(Player player, double now)
    {
        var watchers = Watchers();
        if (watchers.Length == 0 || transitionState < 3) return;
        var pos = boss.Walk.Position(now);
        var target = watchers.MinBy(p => Distance(pos, p.Walk.Position(now)))!;
        var playerAt = target.Walk.Position(now);
        double distance = Distance(pos, playerAt);
        var test = BossSkillTuning.PendingTest;
        if (test is not null && test.Id != consumedTuneTestId)
        {
            consumedTuneTestId = test.Id;
            if (test.ForceLifePercent is int pct)
            {
                uint targetLife = Math.Max(1u, (uint)((ulong)boss.MaxLife * (uint)pct / 100));
                boss.Life = targetLife;
                await All(InstanceProtocol.LifeUpdate(id, boss.Life, 0));
            }
            if (test.StepTransitionState is int stepState)
                await AdvanceTransitionTo(player, (byte)stepState, now);
            if (test.ForceIntermission is int forcedPhase && Phases is { } gate)
            {
                while (gate.Completed < forcedPhase - 1 && gate.NextPercent > 0)
                {
                    uint thresholdLife = Math.Max(1u, (uint)((ulong)boss.MaxLife * (uint)gate.NextPercent / 100));
                    if (boss.Life > thresholdLife) boss.Life = thresholdLife;
                    if (gate.Begin(boss.Life, boss.MaxLife)) gate.Finish();
                    else break;
                }
                if (gate.NextPercent > 0)
                {
                    uint thresholdLife = Math.Max(1u, (uint)((ulong)boss.MaxLife * (uint)gate.NextPercent / 100));
                    if (boss.Life > thresholdLife) boss.Life = thresholdLife;
                    await All(InstanceProtocol.LifeUpdate(id, boss.Life, 0));
                    if (gate.Begin(boss.Life, boss.MaxLife))
                    {
                        await Intermission(player, now);
                        return;
                    }
                }
            }
            if (test.Skill is { Length: > 0 } requestedSkill)
            {
                Console.WriteLine($"[boss-tuning] Shaper 0x{id:x} consuming one-shot skill {requestedSkill}");
                await ExecuteNamedSkill(player, target, playerAt, now, requestedSkill, calibrationTest: true);
                return;
            }
        }

        var debug = BossSkillTuning.ShaperDebug;
        if (debug.PinnedSkill is { Length: > 0 } pinned)
        {
            await ExecuteNamedSkill(player, target, playerAt, now, pinned, calibrationTest: false);
            return;
        }
        if (debug.PauseRotation) return;

        if (distance <= Variety.AttackRange + 1 && now >= nextMelee)
        {
            nextMelee = now + Variety.AttackMs / 1000.0 + 0.4;
            Melee(player);
            return;
        }
        if ((Phases?.Completed ?? 0) >= 1 && now >= nextBulletHell)
        {
            nextBulletHell = now + 45;
            await BulletHellBurst(player, AtlasBosses.BulletHellEffect, now, calibrationTest: false);
            return;
        }
        if (now >= nextPortal)
        {
            nextPortal = now + 75;
            await PortalWarp(player, playerAt, now, calibrationTest: false);
            return;
        }
        if (now >= nextBeam && distance <= Attack(player, AtlasBosses.CelestialBeamEffect).Range)
        {
            nextBeam = now + 15;
            await Beam(target, playerAt, now);
            return;
        }
        // Lower bound meets the melee reach + 1 so there is no 13-14 cell dead zone.
        if (now >= nextFlicker && distance > Variety.AttackRange + 1 && distance < 70)
        {
            nextFlicker = now + 19;
            await FlickerSlam(player, playerAt, now);
            return;
        }
        if (now >= nextVolley)
        {
            nextVolley = now + 8;
            Volley(target, playerAt, now);
            return;
        }
        if (distance <= 10 && now >= nextBlink)
        {
            nextBlink = now + 12;
            if (AtlasBosses.IsShaperUberElder(Variety))
                await UberTeleport(player, playerAt, now, calibrationTest: false);
            else
                await Retreat(player, playerAt, now, calibrationTest: false);
            return;
        }
        if (distance > Variety.AttackRange && now >= nextChase)
        {
            nextChase = now + 0.75;
            double fraction = Math.Clamp((distance - Variety.AttackRange + 1) / distance, 0, 1);
            var chase = ((int)Math.Round(pos.X + (playerAt.X - pos.X) * fraction),
                (int)Math.Round(pos.Y + (playerAt.Y - pos.Y) * fraction));
            await Move(player, player.Layout.Near(chase), now);
        }
    }

    async Task ExecuteNamedSkill(Player player, Player target, (int X, int Y) playerAt, double now, string skill, bool calibrationTest)
    {
        switch (skill)
        {
            case "melee":
                Melee(player, calibrationTest);
                break;
            case "beam":
                await Beam(target, playerAt, now, calibrationTest);
                break;
            case "volley":
                Volley(target, playerAt, now, calibrationTest);
                break;
            case "flickerSlam":
                await FlickerSlam(player, playerAt, now, calibrationTest);
                break;
            case "retreat":
                await Retreat(player, playerAt, now, calibrationTest);
                break;
            case "uberTeleport":
                await UberTeleport(player, playerAt, now, calibrationTest);
                break;
            case "bulletHell":
                await BulletHellBurst(player, AtlasBosses.BulletHellEffect, now, calibrationTest);
                break;
            case "uberBulletHell":
                int uberEffect = AtlasBosses.IsShaperUberElder(Variety)
                    ? AtlasBosses.BulletHellUberElderEffect
                    : (Phases?.Completed ?? 0) switch
                    {
                        0 => AtlasBosses.BulletHellUberPhase1Effect,
                        1 => AtlasBosses.BulletHellUberPhase2Effect,
                        _ => AtlasBosses.BulletHellUberPhase3Effect,
                    };
                await BulletHellBurst(player, uberEffect, now, calibrationTest);
                break;
            case "anomaly":
                lastSkill = "anomaly";
                await anomalies.Spawn(player, now, watchers: Watchers(), current: AnomalyCurrent);
                busyUntil = now + 2.0;
                break;
            case "portal":
                await PortalWarp(player, playerAt, now, calibrationTest);
                break;
            case "banish":
                await CastBanish(player, now, calibrationTest);
                break;
        }
    }

    void Melee(Player player, bool calibrationTest = false)
    {
        lastSkill = "melee";
        var swing = Attack(player, AtlasBosses.ShaperMeleeEffect);
        if (BossSkillTuning.ShaperDebug.PlayerGod) swing = swing with { Damage = DamagePacket.Empty, NoContact = true };
        SwingWith(player, swing, AtlasBosses.ShaperMeleeEffect, traceTuning: calibrationTest);
        BossSkillTuning.LogShaperAudit(id, "melee", AtlasBosses.ShaperMeleeEffect, swing.SkillId, swing.Seconds, 0,
            AtlasBosses.ContactFraction(player, Variety, AtlasBosses.ShaperMeleeEffect), "default-melee", calibrationTest);
    }

    /// <summary>Celestial Beam 6093: the body aims once and the rig's beam_start contact is its last frame (2500 ms);
    /// the granted stat set independently gives the ensuing typed degeneration a 3000 ms lifetime. The skill itself
    /// supplies the beam effect pack, so the server must not spawn a second rig. Only the damage lane is server-owned.</summary>
    async Task Beam(Player player, (int X, int Y) at, double now, bool calibrationTest = false)
    {
        lastSkill = "beam";
        var tune = BossSkillTuning.Beam;
        const double rigSeconds = 2.5;
        double actionSeconds = tune.ActionSeconds ?? AtlasBosses.ClipSeconds(player, Variety, AtlasBosses.CelestialBeamEffect) ?? rigSeconds;
        double contactFraction = AtlasBosses.ContactFraction(player, Variety, AtlasBosses.CelestialBeamEffect) ?? 1.0;
        var origin = boss.Walk.Position(now);
        beamStart = ((int)Math.Round(origin.X + tune.StartOffsetX), (int)Math.Round(origin.Y + tune.StartOffsetY));
        double dx = at.X + tune.EndOffsetX - beamStart.X;
        double dy = at.Y + tune.EndOffsetY - beamStart.Y;
        double angle = Math.Atan2(dy, dx) + tune.AimAngleOffsetDegrees * Math.PI / 180;
        double distance = Math.Max(1, Math.Sqrt(dx * dx + dy * dy) + tune.AimDistanceOffsetCells);
        beamEnd = ((int)Math.Round(beamStart.X + Math.Cos(angle) * distance),
            (int)Math.Round(beamStart.Y + Math.Sin(angle) * distance));
        beamHalfWidth = tune.HitWidthCells;
        beamDamage = AtlasBosses.DamageOverTime(player, AtlasBosses.CelestialBeamEffect, boss.Level);
        beamExposure.Clear();
        int durationMs = Game.SkillsFor(player).EffectStats(AtlasBosses.CelestialBeamEffect, boss.Level)
            .FirstOrDefault(s => s.Item1 == Stat.BaseSkillEffectDuration).Item2;
        if (durationMs <= 0) durationMs = 3000;
        double effectSeconds = tune.EffectSeconds ?? durationMs / 1000d;
        beamContactAt = now + actionSeconds * contactFraction;
        beamUntil = beamContactAt + effectSeconds;
        beamNextTick = beamContactAt;

        int animationEffect = BossSkillTuning.AnimationEffect(boss, AtlasBosses.CelestialBeamEffect, tune.AnimationEffect);
        var attack = Attack(player, AtlasBosses.CelestialBeamEffect);
        var visual = animationEffect != AtlasBosses.CelestialBeamEffect ? Attack(player, animationEffect) : attack;
        attack = visual with
        {
            Damage = attack.Damage,
            NoContact = true,
            Seconds = actionSeconds,
            AimCell = beamEnd,
        };
        // Update the action clock in the existing skill record before 0x1ab so beam_start is not stretched to the old
        // 1000 ms table CastTime. The 3000 ms base_skill_effect_duration remains in the referenced stat set.
        SwingWith(player, attack, AtlasBosses.CelestialBeamEffect, updateSkillRecord: true, traceTuning: calibrationTest);
        BossSkillTuning.LogShaperAudit(id, "beam", AtlasBosses.CelestialBeamEffect, attack.SkillId,
            actionSeconds, durationMs, contactFraction,
            $"fixedAim=({beamEnd.X},{beamEnd.Y}) laneHalfWidth={beamHalfWidth:0.##} cells; no duplicate server AO", calibrationTest);
    }

    /// <summary>The body action owns the visible spellcast2/orbs. The Gateway creates only hidden authoritative collision
    /// flights, keyed to the accepted action start and each contact's actual model-space launch point. Contact-frame data
    /// comes from monster_contact_clips when available; the three values below are the extracted rig fallback.</summary>
    void Volley(Player player, (int X, int Y) playerAt, double now, bool calibrationTest = false)
    {
        lastSkill = "volley";
        const double clipSeconds = 2.133;
        const string clipKey = "SpellProjectileCold";
        var baseAttack = Attack(player, AtlasBosses.AcceleratingProjectilesEffect);
        var tuning = BossSkillTuning.ShaperDebug;
        var shot = baseAttack with
        {
            Seconds = clipSeconds,
            Projectile = AtlasBosses.ShaperAcceleratingShot with
            {
                AccelerationCellsPerSecondSquared = tuning.OrbAccelerationCellsPerSecondSquared,
            },
            Effect = AtlasBosses.AcceleratingProjectilesEffect,
            ReleaseEffect = AtlasBosses.AcceleratingProjectilesEffect,
            NoContact = false,
            Damage = tuning.PlayerGod ? DamagePacket.Empty : baseAttack.Damage,
            AimCell = playerAt,
        };
        // ShaperProjectile is an ActionType that creates the visible projectile on the client. Keep the 0x1ab body
        // action's native Effect and duration; server flights are hidden so they own damage, not duplicate visuals.
        var cast = shot with { Projectile = null, ReleaseEffect = null, NoContact = true };
        SwingWith(player, cast, AtlasBosses.AcceleratingProjectilesEffect,
            updateSkillRecord: true,
            traceTuning: calibrationTest,
            actionStarted: (startedAt, acceptedSeconds, sequence, action) =>
            {
                var catalog = SkillsFor(player);
                var clip = catalog.MonsterContact(Variety.Id, clipKey, sequence);
                var contacts = clip?.Contacts;
                IEnumerable<(int Ms, ContactPoint? Point)> points = contacts is { Count: >= 3 }
                    ? contacts
                    : FallbackSpellcast2Contacts.Select(contact => (contact.Ms, (ContactPoint?)contact.Point));
                int lengthMs = clip is { LengthMs: > 0 } ? clip.LengthMs : 2133;
                int effectLevel = catalog.MonsterEffectLevel(AtlasBosses.AcceleratingProjectilesEffect, boss.Level);
                int extraProjectiles = catalog.EffectStats(AtlasBosses.AcceleratingProjectilesEffect, effectLevel)
                    .FirstOrDefault(s => s.Item1 == Stat.NumberOfAdditionalProjectiles).Item2;
                int perContactCount = Math.Max(1, 1 + extraProjectiles);
                int index = 0;
                foreach (var (atMs, contactPoint) in points.Take(3))
                {
                    ContactPoint point = contactPoint ?? FallbackSpellcast2Contacts[index].Point;
                    index++;
                    double fraction = Math.Clamp(atMs / (double)lengthMs, 0, 1);
                    double delay = acceptedSeconds * fraction;
                    var release = new MonsterRelease(clip?.Animation ?? "spellcast2", fraction, point, FacesAway: false);
                    var releaseAttack = shot with
                    {
                        Release = release,
                        Seconds = acceptedSeconds,
                        Projectile = shot.Projectile! with { Count = perContactCount },
                    };
                    foreach (var peer in Watchers())
                    {
                        double peerReleaseAt = peer.Connection.LockstepClient
                            ? LockstepShotAt(startedAt, delay)
                            : startedAt + delay;
                        LaunchMonsterProjectile(peer, id, boss, releaseAttack, releaseAttack.Projectile!, action,
                            orderedAim: playerAt, releaseAt: peerReleaseAt, sequence: sequence, turn: false, hideVisual: true);
                    }
                    double auditReleaseAt = player.Connection.LockstepClient
                        ? LockstepShotAt(startedAt, delay)
                        : startedAt + delay;
                    BossSkillTuning.LogShaperAudit(id, "volley-release", AtlasBosses.AcceleratingProjectilesEffect,
                        shot.SkillId, acceptedSeconds, 0, release.Fraction,
                        $"contactMs={atMs} point=({point.X:0.###},{point.Y:0.###},{point.Z:0.###})" +
                        $" releaseAt={auditReleaseAt:0.000} aim=({playerAt.X},{playerAt.Y})" +
                        $" v0=0.46cells/s accel={tuning.OrbAccelerationCellsPerSecondSquared:0.#}cells/s2 hiddenCollisionFlight=true",
                        calibrationTest);
                }
            });
        BossSkillTuning.LogShaperAudit(id, "volley-action", AtlasBosses.AcceleratingProjectilesEffect,
            cast.SkillId, clipSeconds, 0, 1,
            $"clip={clipKey}; native action owns visuals; server schedules three hidden flights on accepted 0x1ab", calibrationTest);
    }

    static readonly (int Ms, ContactPoint Point)[] FallbackSpellcast2Contacts =
    [
        (433, new(-11.9009f, -89.007f, -153.239f)),
        (966, new(16.165f, -77.2798f, -153.239f)),
        (1533, new(9.89803f, -101.128f, -153.239f)),
    ];

    /// <summary>The flicker slam (6091): the Shaper vanishes (<c>teleportslam_disappear</c> 1000 ms, contact@566),
    /// reappears beside the player (<c>teleportslam_appear</c> 1500 ms, contact@800) and slams the ground. Damage is
    /// scaled by stat set 6099's <c>active_skill_damage_+%_final</c> in <see cref="AtlasBosses.Attack"/>; the 9-cell
    /// radius is a development value (native extent uses a runtime stat-pair matrix and is not-established statically).</summary>
    async Task FlickerSlam(Player player, (int X, int Y) playerAt, double now, bool calibrationTest = false)
    {
        lastSkill = "flickerSlam";
        var tune = BossSkillTuning.FlickerSlam;
        var pos = boss.Walk.Position(now);
        await Effect(player, pos, AtlasBosses.FlickerSlamDisappearArt, tune.DisappearSeconds);
        var to = tune.LandingDistanceCells is not null || tune.LandingAngleOffsetDegrees is not null
            ? Landing(player, playerAt, tune.LandingDistanceCells ?? 6, tune.LandingAngleOffsetDegrees ?? 0)
            : Landing(player, playerAt);
        await Teleport(player, to, now);
        await Effect(player, to, AtlasBosses.FlickerSlamAppearArt, tune.AppearSeconds);
        var slam = Attack(player, AtlasBosses.FlickerSlamEffect);
        int animationEffect = BossSkillTuning.AnimationEffect(boss, AtlasBosses.FlickerSlamEffect, tune.AnimationEffect);
        var slamVisual = animationEffect != AtlasBosses.FlickerSlamEffect ? Attack(player, animationEffect) : slam;
        double contactFraction = tune.ContactFraction ?? (800.0 / 1500.0);
        slam = slamVisual with
        {
            Damage = BossSkillTuning.ShaperDebug.PlayerGod ? DamagePacket.Empty : slam.Damage,
            NoContact = BossSkillTuning.ShaperDebug.PlayerGod,
            Seconds = tune.ActionSeconds ?? 1.5,
            Release = new MonsterRelease("ShaperFlickerSlam", contactFraction, null, false),
            AimCell = player.Layout.Near(((int)Math.Round(to.X + tune.ImpactOffsetX), (int)Math.Round(to.Y + tune.ImpactOffsetY))),
        };
        var impact = slam.AimCell!.Value;
        await Effect(player, impact, AtlasBosses.FlickerSlamArt, tune.ImpactEffectSeconds);
        SwingWith(player, slam, AtlasBosses.FlickerSlamEffect,
            area: true, radius: tune.ImpactRadius, updateSkillRecord: true,
            traceTuning: calibrationTest);
        BossSkillTuning.LogShaperAudit(id, "flickerSlam", AtlasBosses.FlickerSlamEffect, slam.SkillId, slam.Seconds, 0,
            contactFraction, $"radius={tune.ImpactRadius:0.#} cell=({impact.X},{impact.Y})", calibrationTest);
    }

    /// <summary>The retreat (6089): a short blink away from a player who got too close, the clip played at both ends.</summary>
    async Task Retreat(Player player, (int X, int Y) playerAt, double now, bool calibrationTest = false)
    {
        lastSkill = "retreat";
        var pos = boss.Walk.Position(now);
        double angle = Math.Atan2(pos.Y - playerAt.Y, pos.X - playerAt.X);
        var to = player.Layout.Near((pos.X + (int)(Math.Cos(angle) * 18), pos.Y + (int)(Math.Sin(angle) * 18)));
        await Effect(player, pos, AtlasBosses.ShaperTeleportArt, 1.2);
        var retreat = Attack(player, AtlasBosses.RetreatEffect) with { NoContact = true };
        SwingWith(player, retreat, AtlasBosses.RetreatEffect, traceTuning: calibrationTest);
        await Teleport(player, to, now);
        await Effect(player, to, AtlasBosses.ShaperTeleportArt, 1.2);
        BossSkillTuning.LogShaperAudit(id, "retreat", AtlasBosses.RetreatEffect, retreat.SkillId, retreat.Seconds, 0,
            566.0 / 1166.0, $"to=({to.X},{to.Y})", calibrationTest);
    }

    /// <summary>Uber Elder Shaper's teleport (6802 <c>TeleportShaperUber</c>, 1170 ms): replaces 6089 Retreat on variety 5281.</summary>
    async Task UberTeleport(Player player, (int X, int Y) playerAt, double now, bool calibrationTest = false)
    {
        lastSkill = "uberTeleport";
        var pos = boss.Walk.Position(now);
        double angle = Math.Atan2(pos.Y - playerAt.Y, pos.X - playerAt.X);
        var to = player.Layout.Near((pos.X + (int)(Math.Cos(angle) * 18), pos.Y + (int)(Math.Sin(angle) * 18)));
        await Effect(player, pos, AtlasBosses.ShaperTeleportArt, 1.2);
        int effect = AtlasBosses.IsShaperUberElder(Variety) ? AtlasBosses.TeleportShaperUberEffect : AtlasBosses.RetreatEffect;
        var tp = Attack(player, effect) with { NoContact = true };
        SwingWith(player, tp, effect, traceTuning: calibrationTest);
        await Teleport(player, to, now);
        await Effect(player, to, AtlasBosses.ShaperTeleportArt, 1.2);
        BossSkillTuning.LogShaperAudit(id, "uberTeleport", effect, tp.SkillId, tp.Seconds, 0,
            566.0 / 1166.0, $"to=({to.X},{to.Y})", calibrationTest);
    }

    /// <summary>Monster Portal (6090 <c>AtlasBossPortalWarp</c>): <c>CastTime</c> 2000 ms, <c>base_skill_effect_duration</c>
    /// 25,000 ms, <c>portal_open</c> (1500 ms, contact@833) into <c>portal_hold</c> (533 ms loop). Spawns a server-side
    /// portal visual and feeds the 25 s add timer in <see cref="Ticks"/>.</summary>
    async Task PortalWarp(Player player, (int X, int Y) playerAt, double now, bool calibrationTest = false)
    {
        lastSkill = "portal";
        var from = boss.Walk.Position(now);
        var landing = PortalLanding(player, from, playerAt);
        await Effect(player, from, AtlasBosses.ShaperTeleportArt, 1.2);
        await Teleport(player, landing, now);
        await Effect(player, landing, AtlasBosses.ShaperTeleportArt, 1.2);
        portalAt = PortalCell(player, landing, playerAt);
        var portalCast = Attack(player, AtlasBosses.PortalWarpEffect) with { NoContact = true, Seconds = 2.0 };
        SwingWith(player, portalCast, AtlasBosses.PortalWarpEffect, traceTuning: calibrationTest);
        await Effect(player, portalAt, AtlasBosses.ShaperPortalArt, 25.0, 1.4f);
        portalUntil = now + 25.0;
        portalNextSpawnAt = now + 2.0;
        activePortals = 1;
        BossSkillTuning.LogShaperAudit(id, "portal", AtlasBosses.PortalWarpEffect, portalCast.SkillId, portalCast.Seconds,
            25000, 833.0 / 1500.0, $"portalAt=({portalAt.X},{portalAt.Y}) shaperAt=({landing.X},{landing.Y})", calibrationTest);
    }

    /// <summary>Moves the Shaper to the far side of the player before the portal cast, then turns his front toward the player.</summary>
    (int X, int Y) PortalLanding(Player player, (int X, int Y) bossAt, (int X, int Y) playerAt)
    {
        double dx = playerAt.X - bossAt.X, dy = playerAt.Y - bossAt.Y;
        double distance = Math.Sqrt(dx * dx + dy * dy);
        if (distance < 1) return player.Layout.Near(bossAt);
        double towardPlayerX = dx / distance, towardPlayerY = dy / distance;
        for (int offset = 24; offset >= 12; offset--)
        {
            int x = playerAt.X + (int)Math.Round(towardPlayerX * offset);
            int y = playerAt.Y + (int)Math.Round(towardPlayerY * offset);
            var at = player.Layout.Near((x, y));
            if (Distance(at, playerAt) < 10) continue;
            if (player.Layout.WalkableFor(at.X, at.Y, 0)) return at;
        }
        return player.Layout.Near(bossAt);
    }

    /// <summary>Places the summoning gate between the Shaper and his nearest player, on the arena's walkable floor.</summary>
    (int X, int Y) PortalCell(Player player, (int X, int Y) bossAt, (int X, int Y) playerAt)
    {
        double dx = playerAt.X - bossAt.X, dy = playerAt.Y - bossAt.Y;
        double distance = Math.Sqrt(dx * dx + dy * dy);
        if (distance < 1) return player.Layout.Near(bossAt);
        double angle = Math.Atan2(dy, dx);
        int maxOffset = Math.Min(12, Math.Max(8, (int)Math.Floor(distance) - 2));
        for (int radius = maxOffset; radius >= 8; radius--)
            for (int turn = 0; turn < 5; turn++)
            {
                double candidateAngle = angle + (turn - 2) * Math.PI / 18;
                int x = bossAt.X + (int)Math.Round(Math.Cos(candidateAngle) * radius);
                int y = bossAt.Y + (int)Math.Round(Math.Sin(candidateAngle) * radius);
                var at = player.Layout.Near((x, y));
                double fromBossX = at.X - bossAt.X, fromBossY = at.Y - bossAt.Y;
                double projection = fromBossX * dx + fromBossY * dy;
                if (projection <= 0 || projection >= distance * distance) continue;
                if (Distance(at, bossAt) < 10) continue;
                if (player.Layout.WalkableFor(at.X, at.Y, 0)) return at;
            }
        return player.Layout.Near(bossAt);
    }

    const double BulletHellContactFraction = 2866.0 / 3000.0;

    async Task StartBulletHellAction(Player player, int effect, bool calibrationTest, string skillName = "bulletHell")
    {
        lastSkill = skillName;
        // AtlasBulletHell has projectiles_nova and a final virtual projectile count of 12, but no spiral/barrage
        // stats. The native action therefore creates one simultaneous visible nova at the stretched start-clip contact;
        // it does not run a 366 ms CastFast loop or an invented 83 ms server timer.
        //
        // The retail Shaper is not in one fixed place when he fires: he blinks to a new cell and the ring leaves from
        // there. The client only moves an actor between actions — a teleport packet sent while the 5 s BarrageStart
        // action is running is ignored and the visible nova stops (measured live), and the action's aim cell does not
        // move him at all (a 19-cell aim moved nothing on screen) — so the blink has to happen before the action. The
        // blink distance is a development value (<see cref="BossSkillTuning.ShaperDebugControls.BulletHellMoveCells"/>):
        // no client table and no native field carries it.
        var from = boss.Walk.Position(AreaTime(player));
        var to = BarrageMoveCell(player, from);
        if (to != from)
        {
            double blinkAt = AreaTime(player);
            await Effect(player, from, AtlasBosses.ShaperTeleportArt, 1.2);
            await Teleport(player, to, blinkAt);
            await Effect(player, to, AtlasBosses.ShaperTeleportArt, 1.2);
        }
        var ring = Attack(player, effect);
        if (BossSkillTuning.ShaperDebug.PlayerGod) ring = ring with { Damage = DamagePacket.Empty };
        var cast = ring with { Projectile = null, ReleaseEffect = null, NoContact = true };
        SwingWith(player, cast, effect, updateSkillRecord: true, traceTuning: calibrationTest,
            actionStarted: (startedAt, acceptedSeconds, sequence, action) =>
            {
                double delay = acceptedSeconds * BulletHellContactFraction;
                var release = ring with
                {
                    Seconds = acceptedSeconds,
                    Release = new MonsterRelease("bullethell_start", BulletHellContactFraction, null, FacesAway: false),
                };
                foreach (var peer in Watchers())
                {
                    double releaseAt = peer.Connection.LockstepClient
                        ? LockstepShotAt(startedAt, delay)
                        : startedAt + delay;
                    LaunchMonsterProjectile(peer, id, boss, release, release.Projectile!, action,
                        orderedAim: null, releaseAt: releaseAt, sequence: sequence, turn: false, hideVisual: true);
                }
                BossSkillTuning.LogShaperAudit(id, $"{skillName}-release", effect, ring.SkillId,
                    acceptedSeconds, 0, BulletHellContactFraction,
                    $"count={release.Projectile?.Count ?? 0} releaseAt={startedAt + delay:0.000} shaperAt=({to.X},{to.Y}) nativeVisual=true hiddenCollisionFlight=true",
                    calibrationTest);
            });
        BossSkillTuning.LogShaperAudit(id, skillName, effect, cast.SkillId, ring.Seconds, 0,
            BulletHellContactFraction,
            $"native 5s BarrageStart; one simultaneous nova; no duplicate cast AO; blink from ({from.X},{from.Y}) to ({to.X},{to.Y})",
            calibrationTest);
    }

    /// <summary>Where the Shaper blinks before a barrage: a random direction at the configured distance from the
    /// player, so each barrage leaves from a different cell around the fight. The distance is a development value.</summary>
    (int X, int Y) BarrageMoveCell(Player player, (int X, int Y) from)
    {
        int reach = Math.Max(0, BossSkillTuning.ShaperDebug.BulletHellMoveCells);
        if (reach == 0) return from;
        var playerAt = player.Walk.Position(AreaTime(player));
        for (int attempt = 0; attempt < 24; attempt++)
        {
            double angle = Random.Shared.NextDouble() * Math.Tau;
            int cells = reach / 2 + Random.Shared.Next(Math.Max(1, reach - reach / 2));
            var at = player.Layout.Near((playerAt.X + (int)Math.Round(Math.Cos(angle) * cells),
                playerAt.Y + (int)Math.Round(Math.Sin(angle) * cells)));
            if (at == from) continue;
            if (!player.Layout.WalkableFor(at.X, at.Y, 0)) continue;
            return at;
        }
        return from;
    }

    /// <summary>Runs the native ShaperBulletHell action. Its BarrageStart clip is stretched to the skill's 5 s duration;
    /// contact is 2866/3000 of that duration, and the client owns the visible nova. Server flights are hidden and exist
    /// only for authoritative damage.</summary>
    async Task BulletHellBurst(Player player, int effect, double now, bool calibrationTest = false)
    {
        if (HasZanaArena(player))
        {
            await SetZanaBubble(player, true, now);
            bubbleOffAt = now + 6.0;
        }
        await StartBulletHellAction(player, effect, calibrationTest,
            effect == AtlasBosses.BulletHellEffect ? "bulletHell" : "uberBulletHell");
    }

    async Task CastBanish(Player player, double now, bool calibrationTest = false)
    {
        lastSkill = "banish";
        await anomalies.Clear(player);
        var banishCast = Attack(player, AtlasBosses.BanishPlayerEffect) with { NoContact = true, Seconds = 1.333 };
        SwingWith(player, banishCast, AtlasBosses.BanishPlayerEffect, traceTuning: calibrationTest);
        BossSkillTuning.LogShaperAudit(id, "banish", AtlasBosses.BanishPlayerEffect, banishCast.SkillId, banishCast.Seconds,
            0, 533.0 / 1333.0, "one-shot-banish", calibrationTest);
        foreach (var peer in Watchers())
            await ShaperBanish.Send(peer, now, boss.Level);
    }

    // Keep the existing landing recipe when no tuning override is set.
    (int X, int Y) Landing(Player player, (int X, int Y) playerAt)
    {
        for (int radius = 4; radius <= 10; radius += 2)
            for (int step = 0; step < 8; step++)
            {
                double angle = Math.Tau * step / 8;
                int x = playerAt.X + (int)Math.Round(Math.Cos(angle) * radius);
                int y = playerAt.Y + (int)Math.Round(Math.Sin(angle) * radius);
                if (player.Layout.WalkableFor(x, y, 0)) return (x, y);
            }
        return player.Layout.Near((playerAt.X, playerAt.Y));
    }

    (int X, int Y) Landing(Player player, (int X, int Y) playerAt, double distanceCells, double angleOffsetDegrees)
    {
        double now = AreaTime(player);
        var origin = boss.Walk.Position(now);
        double angle = Math.Atan2(origin.Y - playerAt.Y, origin.X - playerAt.X) + angleOffsetDegrees * Math.PI / 180;
        int preferredX = playerAt.X + (int)Math.Round(Math.Cos(angle) * distanceCells);
        int preferredY = playerAt.Y + (int)Math.Round(Math.Sin(angle) * distanceCells);
        var nearPreferred = player.Layout.Near((preferredX, preferredY));
        if (player.Layout.WalkableFor(nearPreferred.X, nearPreferred.Y, 0)) return nearPreferred;
        for (int radius = Math.Max(2, (int)Math.Round(distanceCells) - 2); radius <= distanceCells + 4; radius += 2)
            for (int step = 0; step < 8; step++)
            {
                double candidate = angle + Math.Tau * step / 8;
                int x = playerAt.X + (int)Math.Round(Math.Cos(candidate) * radius);
                int y = playerAt.Y + (int)Math.Round(Math.Sin(candidate) * radius);
                if (player.Layout.WalkableFor(x, y, 0)) return (x, y);
            }
        return player.Layout.Near((playerAt.X, playerAt.Y));
    }

    async Task StartBulletHellWaves(Player player, double now)
    {
        waves = 0;
        await Effect(player, Stage(player), AtlasBosses.BulletHellCastArt, 2.4, 1.8f);
        if (HasZanaArena(player)) await SetZanaBubble(player, true, now);
        waveAt = now + 1;
        busyUntil = now + 1;
    }

    protected override async Task Intermission(Player player, double now)
    {
        if (!intermission)
        {
            await anomalies.Clear(player);
            intermission = true;
            intermissionPhase = Phases?.Completed ?? 0;
            waves = 0;
            await Shield(player, true);
            await Teleport(player, Stage(player), now);
            // Solo Shaper (5276) dispatches by Phases.Completed (0 -> 50% banish, 1 -> 25% banish).
            // When ShaperBanish cannot resolve a passageway area (or in the Uber Elder arena 5281),
            // the centre bullet-hell barrage runs directly as the fallback intermission.
            if (AtlasBosses.IsShaperSolo(Variety))
            {
                await AdvanceTransitionTo(player, intermissionPhase == 0 ? (byte)4 : (byte)9, now);
                var banishCast = Attack(player, AtlasBosses.BanishPlayerEffect) with { NoContact = true, Seconds = 1.333 };
                SwingWith(player, banishCast, AtlasBosses.BanishPlayerEffect);
                lastSkill = "banish";
                BossSkillTuning.LogShaperAudit(id, "banish", AtlasBosses.BanishPlayerEffect, banishCast.SkillId,
                    banishCast.Seconds, 0, 533.0 / 1333.0, $"phase={intermissionPhase + 1}");
                banishedPlayers.Clear();
                foreach (var peer in Watchers())
                    if (await ShaperBanish.Send(peer, now, boss.Level))
                        banishedPlayers.Add(peer);
                if (banishedPlayers.Count > 0)
                {
                    banished = true;
                    banishStartedAt = now;
                    banishHealNextAt = now + 1.0;
                    busyUntil = now + 1.4;
                    return;
                }
            }
            await StartBulletHellWaves(player, now);
            return;
        }
        if (banished)
        {
            // While the player walks the passageway, the Shaper regenerates life (Wiki: returns to 60-100% / 50-100%).
            if (now >= banishHealNextAt && boss.Life < boss.MaxLife)
            {
                banishHealNextAt = now + 1.0;
                uint heal = Math.Max(1u, boss.MaxLife / 200);
                boss.Life = (uint)Math.Min((ulong)boss.MaxLife, (ulong)boss.Life + heal);
                await All(InstanceProtocol.LifeUpdate(id, boss.Life, 0));
            }
            bool returned = false;
            foreach (var peer in banishedPlayers.ToArray())
                if (ShaperBanish.Returned(peer))
                    returned = true;
            if (!returned && now < banishStartedAt + AtlasBosses.BanishTimeoutSeconds)
                return;
            banished = false;
            banishedPlayers.Clear();
            banishReturnPending = true;
        }
        if (banishReturnPending)
        {
            byte returnState = intermissionPhase == 0 ? (byte)8 : (byte)13;
            await AdvanceTransitionTo(player, returnState, now);
            if (transitionState < returnState) return;
            banishReturnPending = false;
            await StartBulletHellWaves(player, now);
            return;
        }
        if (now < waveAt) return;
        if (waves == 3)
        {
            intermission = false;
            if (zanaBubbleActive) await SetZanaBubble(player, false, now);
            await Shield(player, false);
            if (AtlasBosses.IsShaperSolo(Variety))
                await AdvanceTransitionTo(player, intermissionPhase == 0 ? (byte)8 : (byte)13, now);
            EndIntermission();
            nextVolley = now + 2;
            nextBulletHell = now + 25;
            busyUntil = now + 1;
            return;
        }
        waves++;
        await StartBulletHellAction(player, AtlasBosses.BulletHellEffect, calibrationTest: false);
        double duration = Attack(player, AtlasBosses.BulletHellEffect).Seconds;
        waveAt = Math.Max(now + duration + 0.2, busyUntil);
        busyUntil = waveAt;
    }

    protected override async Task OnIntermissionAborted(Player player)
    {
        intermission = false;
        banished = false;
        banishedPlayers.Clear();
        banishReturnPending = false;
        waves = 0;
        if (AtlasBosses.IsShaperSolo(Variety))
            transitionTarget = Math.Max(transitionTarget, intermissionPhase == 0 ? (byte)8 : (byte)13);
        if (zanaBubbleActive) await SetZanaBubble(player, false, AreaTime(player));
    }

    protected override void OnStop()
    {
        anomaliesStopped = true;
        anomalies.Stop();
    }

    protected override async Task OnCleanup(Player player)
    {
        anomaliesStopped = true;
        await anomalies.Clear(player);
        double now = AreaTime(player);
        if (zanaBubbleActive) await SetZanaBubble(player, false, now);
        if (boss.Dead || boss.Life == 0)
        {
            var corpseAt = boss.Walk.Position(now);
            string deathType = AtlasBosses.IsShaperUberElder(Variety)
                ? AtlasBosses.ShaperDeathEscapeEffectType
                : AtlasBosses.ShaperDeathEffectType;
            await Effect(player, corpseAt, AtlasBosses.ShaperTeleportArt, 5.5);
            Console.WriteLine($"[gateway] {player.Connection.Remote} [Shaper] 0x{id:x} spawned death performance ({deathType}) at ({corpseAt.X}, {corpseAt.Y})");
        }
        if (zanaId != 0 && HasZanaArena(player)) await Voice(671, 323); // "I'm so sorry father..."
    }
}
