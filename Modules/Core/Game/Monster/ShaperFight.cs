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
    protected override ushort ImmunityRow => AtlasBosses.ShaperImmunityRow;
    protected override string ShieldArt => AtlasBosses.ShaperShieldArt;
    protected override string ShieldOffArt => AtlasBosses.ShaperShieldOffArt;
    // The arena's entry point is the middle of the platform the fight happens on: where the Shaper blinks back to for an
    // intermission, away from the player's corner.
    // The blink of an intermission goes to the arena's middle marker, not to the layout's spawn (the map entry, 1050
    // cells away from where he actually stands).
    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??= ArenaCentre(player, boss);

    double nextMelee, nextBeam, nextVolley, nextFlicker, nextBlink, nextChase;
    // The beam keeps the line from the Shaper to the aim point for its three-second clip.
    double beamUntil, beamNextTick;
    (int X, int Y) beamStart, beamEnd;
    DamagePacket beamDamage = DamagePacket.Empty;
    readonly Dictionary<Player, ArenaHazards.Exposure> beamExposure = [];
    // A threshold's intermission: the shield, the blink to the middle, then three bullet-hell rings.
    bool intermission;
    int waves;
    double waveAt;
    // Zana arena presence (MapWorldsShapersRealm / MapAtlasShapersRealm / MapWorldsElderArenaUber): protective bubble
    // during Bullet Hell and Shaper fight dialogue.
    uint zanaId, zanaBubbleFx;
    bool zanaSpawned, halfSpoken, quarterSpoken;
    string? consumedTuneTestId;
    (int X, int Y) zanaBubbleAt;
    bool zanaBubbleActive;

    static bool HasZanaArena(Player player) => player.Layout.Id is "MapWorldsShapersRealm" or "MapAtlasShapersRealm" or "MapWorldsElderArenaUber";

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
        if (zanaId != 0)
        {
            if (!halfSpoken && boss.Life * 2 <= boss.MaxLife) { halfSpoken = true; await Voice(669, 323); }
            if (!quarterSpoken && boss.Life * 4 <= boss.MaxLife) { quarterSpoken = true; await Voice(670, 323); }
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
        if (beamDamage.IsZero || now >= beamUntil || now < beamNextTick) return;
        beamNextTick = now + 0.5;
        foreach (var peer in Watchers())
        {
            if (!beamExposure.TryGetValue(peer, out var exposure)) beamExposure[peer] = exposure = new();
            await DamageOverTime(peer, exposure, beamDamage, now, InsideBeam);
        }
    }

    bool InsideBeam((int X, int Y) at)
    {
        double dx = beamEnd.X - beamStart.X, dy = beamEnd.Y - beamStart.Y;
        double x = at.X - beamStart.X, y = at.Y - beamStart.Y;
        double length = dx * dx + dy * dy;
        double t = length > 0 ? Math.Clamp((x * dx + y * dy) / length, 0, 1) : 0;
        x -= t * dx;
        y -= t * dy;
        return x * x + y * y <= 7 * 7;
    }

    protected override async Task Act(Player player, double now)
    {
        var watchers = Watchers();
        if (watchers.Length == 0) return;
        var pos = boss.Walk.Position(now);
        var target = watchers.MinBy(p => Distance(pos, p.Walk.Position(now)))!;
        var playerAt = target.Walk.Position(now);
        double distance = Distance(pos, playerAt);
        var test = BossSkillTuning.PendingTest;
        if (test is not null && test.Id != consumedTuneTestId)
        {
            consumedTuneTestId = test.Id;
            Console.WriteLine($"[boss-tuning] Shaper 0x{id:x} consuming one-shot skill {test.Skill}");
            if (test.Skill == "beam") await Beam(target, playerAt, now, calibrationTest: true);
            else await FlickerSlam(player, playerAt, now, calibrationTest: true);
            return;
        }

        if (distance <= Variety.AttackRange + 1 && now >= nextMelee)
        {
            nextMelee = now + Variety.AttackMs / 1000.0 + 0.4;
            Swing(player, AtlasBosses.ShaperMeleeEffect);
            return;
        }
        if (now >= nextBeam)
        {
            nextBeam = now + 15;
            await Beam(target, playerAt, now);
            return;
        }
        if (now >= nextFlicker && distance is > 14 and < 70)
        {
            nextFlicker = now + 19;
            await FlickerSlam(player, playerAt, now);
            return;
        }
        if (now >= nextVolley)
        {
            nextVolley = now + 8;
            Swing(player, AtlasBosses.AcceleratingProjectilesEffect);
            return;
        }
        if (distance <= 10 && now >= nextBlink)
        {
            nextBlink = now + 12;
            await Retreat(player, playerAt, now);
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

    /// <summary>Fixes the Celestial Beam's source and aim at cast time, then deals its typed degeneration along that line.</summary>
    async Task Beam(Player player, (int X, int Y) at, double now, bool calibrationTest = false)
    {
        var tune = BossSkillTuning.Beam;
        double seconds = tune.ActionSeconds ?? 3;
        var origin = boss.Walk.Position(now);
        beamStart = ((int)Math.Round(origin.X + tune.StartOffsetX), (int)Math.Round(origin.Y + tune.StartOffsetY));
        double dx = at.X + tune.EndOffsetX - beamStart.X;
        double dy = at.Y + tune.EndOffsetY - beamStart.Y;
        double angle = Math.Atan2(dy, dx) + tune.AimAngleOffsetDegrees * Math.PI / 180;
        double distance = Math.Max(1, Math.Sqrt(dx * dx + dy * dy) + tune.AimDistanceOffsetCells);
        beamEnd = ((int)Math.Round(beamStart.X + Math.Cos(angle) * distance),
            (int)Math.Round(beamStart.Y + Math.Sin(angle) * distance));
        beamDamage = AtlasBosses.DamageOverTime(player, AtlasBosses.CelestialBeamEffect, boss.Level);
        beamExposure.Clear();
        beamUntil = now + seconds;
        beamNextTick = now + Math.Min(0.6, seconds / 2);
        int animationEffect = BossSkillTuning.AnimationEffect(boss, AtlasBosses.CelestialBeamEffect, tune.AnimationEffect);
        var attack = Attack(player, AtlasBosses.CelestialBeamEffect);
        var visual = animationEffect != AtlasBosses.CelestialBeamEffect ? Attack(player, animationEffect) : attack;
        attack = visual with
        {
            Damage = attack.Damage,
            NoContact = true,
            Seconds = seconds,
            AimCell = beamEnd,
        };
        SwingWith(player, attack, AtlasBosses.CelestialBeamEffect,
            updateSkillRecord: tune.ActionSeconds is not null, traceTuning: calibrationTest);
        await Effect(player, beamEnd, AtlasBosses.CelestialBeamArt, tune.EffectSeconds ?? seconds + 0.6, 1.6f,
            rotation: (float)angle);
    }

    /// <summary>The flicker slam: the Shaper vanishes, reappears beside the player and slams the ground (a 9 unit area,
    /// its physical damage 1.4x the melee's).</summary>
    async Task FlickerSlam(Player player, (int X, int Y) playerAt, double now, bool calibrationTest = false)
    {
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
        slam = slamVisual with
        {
            Damage = slam.Damage,
            Seconds = tune.ActionSeconds ?? slam.Seconds,
            Release = tune.ContactFraction is double contact
                ? new MonsterRelease("ShaperFlickerSlamCalibration", contact, null, false)
                : slam.Release,
            AimCell = player.Layout.Near(((int)Math.Round(to.X + tune.ImpactOffsetX), (int)Math.Round(to.Y + tune.ImpactOffsetY))),
        };
        var impact = slam.AimCell!.Value;
        await Effect(player, impact, AtlasBosses.FlickerSlamArt, tune.ImpactEffectSeconds);
        SwingWith(player, slam with { Damage = slam.Damage.Scale(1.4) }, AtlasBosses.FlickerSlamEffect,
            area: true, radius: tune.ImpactRadius, updateSkillRecord: tune.ActionSeconds is not null,
            traceTuning: calibrationTest);
    }

    /// <summary>The retreat (6089): a short blink away from a player who got too close, the clip played at both ends.</summary>
    async Task Retreat(Player player, (int X, int Y) playerAt, double now)
    {
        var pos = boss.Walk.Position(now);
        double angle = Math.Atan2(pos.Y - playerAt.Y, pos.X - playerAt.X);
        var to = player.Layout.Near((pos.X + (int)(Math.Cos(angle) * 18), pos.Y + (int)(Math.Sin(angle) * 18)));
        await Effect(player, pos, AtlasBosses.ShaperTeleportArt, 1.2);
        Swing(player, AtlasBosses.RetreatEffect);
        await Teleport(player, to, now);
        await Effect(player, to, AtlasBosses.ShaperTeleportArt, 1.2);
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

    protected override async Task Intermission(Player player, double now)
    {
        if (!intermission)
        {
            intermission = true;
            waves = 0;
            await Shield(player, true);
            await Teleport(player, Stage(player), now);
            await Effect(player, Stage(player), AtlasBosses.BulletHellCastArt, 2.4, 1.8f);
            if (HasZanaArena(player)) await SetZanaBubble(player, true, now);
            waveAt = now + 1;
            busyUntil = now + 1;
            return;
        }
        if (now < waveAt) return;
        if (waves == 3)
        {
            intermission = false;
            if (zanaBubbleActive) await SetZanaBubble(player, false, now);
            await Shield(player, false);
            EndIntermission();
            nextVolley = now + 2;
            busyUntil = now + 1;
            return;
        }
        waves++;
        // A ring of twelve, from the Projectiles.dat row (ShaperBulletHellProjectile): no skill record makes a circle. The
        // clip's own five seconds would stretch the intermission into three of them, so a wave lasts the 1.6 s it takes
        // the next one to come (the ring leaves at the clip's contact, half of it).
        var ring = Attack(player, AtlasBosses.BulletHellEffect) with { Seconds = 1.6 };
        SwingWith(player, ring, AtlasBosses.BulletHellEffect);
        waveAt = now + 1.4;
        busyUntil = now + 1.2;
    }

    protected override async Task OnIntermissionAborted(Player player)
    {
        intermission = false;
        waves = 0;
        if (zanaBubbleActive) await SetZanaBubble(player, false, AreaTime(player));
    }

    protected override async Task OnCleanup(Player player)
    {
        if (zanaBubbleActive) await SetZanaBubble(player, false, AreaTime(player));
        if (zanaId != 0 && HasZanaArena(player)) await Voice(671, 323); // "I'm so sorry father..."
    }
}
