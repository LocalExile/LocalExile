using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

/// <summary>
/// The Elder (MonsterVarieties <c>Metadata/Monsters/AtlasBosses/TheElder/TheElder</c> in Absence of Value and Meaning at
/// level 83, <c>TheElderUber</c> in the Uber Elder arena). His GrantedEffectsKeys are the kit played here: the melee
/// (406), the ice spears (9330, 9332, 9333), the siphon and super siphon (9058, 9061), the slamming tentacles (9062), the
/// ring of death (9066) and the rising slam (9351). Madness Propagators join from the arena's own spawn points.
/// <para>Damage comes from the effects' own stat sets at the boss's level. Every contact, blink and drain is at the time
/// of that event in his model's clip (TheElder.ao).</para>
/// <para>Absence of Value and Meaning has three phases: alone to 25% life; bound while the Shaper closes four restraints
/// (<see cref="ShaperEscort"/>); then unstable in the middle of the arena, with a last shockwave that only Zana's shield
/// stops. A Shaper who falls frees the Elder, who then fights on as in the first phase.</para>
/// </summary>
sealed partial class ElderFight(uint id, SpawnedMonster boss, Player player) : AtlasBossFight(id, boss, player)
{
    readonly bool arena = UsesShaperEscort(player.Layout.Id, boss.Variety!);
    readonly InstanceWorld world = player.Instance.World;
    protected override bool PauseOnWipe => arena;
    protected override string Name => "[Elder]";
    protected override ushort ImmunityRow => AtlasBosses.ElderImmunityRow;
    protected override string ShieldArt => AtlasBosses.ElderShieldArt;
    protected override string ShieldOffArt => AtlasBosses.ElderShieldOffArt;
    // The rune circle is the arena's middle; he is placed 32 cells off it.
    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??=
        CampaignBossHelpers.AreaPlacements(player).Of(ArenaObjects + "ElderRuneCircle").FirstOrDefault() is { } rune
            ? (rune.X, rune.Y) : ArenaCentre(player, boss);

    const string ArenaObjects = "Metadata/Monsters/AtlasBosses/TheElder/ArenaObjects/ElderArena/";
    const string RingArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Elder/doom_circle/doomcircle.ao";
    const string RingBlastArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Elder/doom_circle/doomnova.ao";
    const string SlamShardArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Elder/doom/projectile/impact.ao";
    const string FreezeBreakArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Elder/player_debuff/immobilised/shatter.ao";
    const string PropagatorVariety = "Metadata/Monsters/ElderTentacle/ElderTentacleMinionLargeGroundEffect";
    const ushort CrystallisedFearRow = 988, SproutingMadnessRow = 987, EldritchDecayRow = 1021;

    // The siphon's cone mesh is a half disc of 42 cells. The ring's clip lasts 9.57 s with its blast at 9.0 s; its wall
    // measures 34 cells in a live video (38.6 in the mesh).
    const double SiphonReach = 42, RingSafeRadius = 35, ArenaReach = 130, RingSeconds = 9;
    // Not in the client's data, chosen: the cadences, the slams' areas, and the life the second half of the kit joins at
    // (or the time, for a player who holds back).
    const double LowLifePercent = 60, LowLifeAfter = 45, TentacleRadius = 7, SlamRadius = 20, ShardRadius = 5;
    const double PropagatorEvery = 20, DecayAfter = 10, DecayRadius = 8, DecaySeconds = 600;
    const int MaxPropagators = 3, MaxDecays = 6;

    double nextMelee, nextSiphon, nextTentacles, nextRing, nextVolley, nextSlam, nextChase, nextPropagator;
    int volley;
    bool started, lowLife;
    double startedAt;
    // What a clip still owes the fight at a later time: a blink, a contact, a blast.
    // It runs with an actor who is in the arena at that time: whoever it was cast at may have died or left since.
    readonly List<(double At, Func<Player, double, Task> Do)> later = [];
    void At(double at, Func<Player, double, Task> action) => later.Add((at, action));

    double ringUntil;
    double siphonUntil, siphonNext;
    (int X, int Y) siphonFrom;
    (double X, double Y) siphonFacing;
    DamagePacket siphonDamage = DamagePacket.Empty;
    readonly Dictionary<Player, ArenaHazards.Exposure> siphonExposure = [];
    readonly Dictionary<uint, double> propagators = [];
    int decays;

    // Zana: beside the pair in the Uber Elder arena, at the last shockwave here.
    uint zanaId, zanaBubbleFx;
    bool zanaSpawned, zanaBubbleActive;
    double zanaBubbleUntil, nextZanaTry;
    (int X, int Y) zanaAt;
    const double ZanaBubbleRadius = 19; // ZanaSuperShield's mesh: 216 units

    void Log(string text) => Console.WriteLine($"[gateway] {Name} 0x{id:x} {text}");

    /// <summary>A hit with its result in the log: nothing taken is a block, an evasion or an immunity.</summary>
    async Task Strike(Player peer, MonsterAttack attack, (int X, int Y) from, string what)
    {
        uint life = peer.PlayerLife, shield = peer.EnergyShield.Current;
        await Shown(() => Hit(peer, attack, from));
        if (ServerTrace.Combat) Log($"{what} hit: life {life} -> {peer.PlayerLife}/{peer.PlayerMaxLife}, energy shield {shield} -> {peer.EnergyShield.Current}");
    }

    /// <summary>Someone in the arena who can carry an action: alive, not paused and not on the way out. Anyone still there
    /// when nobody can, and null when the arena is empty.</summary>
    Player? Actor()
    {
        foreach (var peer in Present())
            if (ReferenceEquals(peer.Area, area))
                return CampaignBossHelpers.ActionActor(peer) is var actor && ReferenceEquals(actor.Area, area) ? actor : peer;
        return null;
    }

    Player[] Fighters() => [.. Watchers().Where(p => ReferenceEquals(p.Area, area))];
    bool Here(Player player) => Fighters().Contains(player);

    /// <summary>Creates an actor: 0 when the server refused it. One that stands in the area although a viewer's output
    /// failed counts as created.</summary>
    async Task<uint> Create(Func<Action<uint>, Task<uint>> spawn)
    {
        uint admitted = 0, made = 0;
        await Shown(async () => made = await spawn(actor => admitted = actor));
        return made != 0 ? made : admitted != 0 && area.Monsters.ContainsKey(admitted) ? admitted : 0;
    }

    /// <summary>True once she stands there. A refused create is tried again; only a missing variety is final
    /// (<see cref="zanaSpawned"/> without an id).</summary>
    async Task<bool> EnsureZana(Player player, (int X, int Y) at)
    {
        if (zanaSpawned) return zanaId != 0;
        double now = AreaTime(player);
        if (now < nextZanaTry) return false;
        nextZanaTry = now + 0.5;
        string varietyId = arena ? AtlasBosses.ZanaElderVariety : AtlasBosses.ZanaUberElderVariety;
        foreach (var (existingId, existing) in player.Area.Monsters)
            if (existing.Variety?.Id is AtlasBosses.ZanaShaperVariety or AtlasBosses.ZanaElderVariety or AtlasBosses.ZanaUberElderVariety && !existing.Dead)
            {
                zanaId = existingId;
                zanaAt = existing.Walk.Position(now);
                return zanaSpawned = true;
            }
        if (Monsters.Find(varietyId) is not { Supported: true } zanaV || zanaV.Id != varietyId)
        {
            zanaSpawned = true;
            return false;
        }
        zanaAt = player.Layout.Near(at);
        zanaId = await Create(admitted => SpawnMonster(player, zanaV, boss.Level, MonsterRarity.Normal, zanaAt.X, zanaAt.Y,
            friendly: true, scripted: true, instanceOwned: arena, owned: (made, m) => { admitted(made); m.NoRewards = true; m.EntranceGrace = true; }));
        return zanaSpawned = zanaId != 0;
    }

    async Task ZanaBubble(Player player, double until)
    {
        zanaBubbleUntil = until;
        if (zanaBubbleActive) return;
        zanaBubbleActive = true;
        zanaBubbleFx = await Effect(player, zanaAt, AtlasBosses.ZanaBubbleArt, until - AreaTime(player) + 0.5);
    }

    async Task ClearZanaBubble()
    {
        if (!zanaBubbleActive) return;
        zanaBubbleActive = false;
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

    bool InBubble((int X, int Y) at) => zanaBubbleActive && Distance(at, zanaAt) <= ZanaBubbleRadius;

    double lastTick = double.NaN;
    bool away;

    /// <summary>Absence of Value and Meaning waits out a wipe: while nobody fights, every deadline of the encounter moves
    /// on with the clock, so a returning player finds them all where they were. What was already in the air is dropped,
    /// and a last shockwave gives its whole warning again.</summary>
    async Task HoldClock(Player player, double now)
    {
        double gap = double.IsNaN(lastTick) ? 0 : Math.Max(0, now - lastTick);
        lastTick = now;
        bool engaged = Fighters().Any(Awake);
        // An emptied arena takes no steps at all: its whole absence is one gap.
        bool held = !engaged || away || gap > 1;
        if ((held || !player.AiEnabled) && gap > 0) HoldDeadlines(gap);
        if (held && !away) await StandDown(player);
        away = !engaged;
    }

    void HoldDeadlines(double by)
    {
        busyUntil += by;
        startedAt += by;
        nextMelee += by;
        nextSiphon += by;
        nextTentacles += by;
        nextRing += by;
        nextVolley += by;
        nextSlam += by;
        nextChase += by;
        nextPropagator += by;
        zanaBubbleUntil += by;
        foreach (var (add, born) in propagators.ToArray())
            if (born >= 0) propagators[add] = born + by;
        HoldEscortDeadlines(by);
    }

    protected override async Task Ticks(Player player, double now)
    {
        player = Actor() ?? player;
        if (arena) await HoldClock(player, now);
        if (!arena && player.Layout.Id == "MapWorldsElderArenaUber")
        {
            var centre = Stage(player);
            await EnsureZana(player, (centre.X + 14, centre.Y + 8));
        }
        if (zanaBubbleActive)
        {
            if (now >= zanaBubbleUntil) await ClearZanaBubble();
            else
                foreach (var peer in Fighters())
                {
                    bool inside = InBubble(peer.Walk.Position(now));
                    var st = AtlasBosses.EffectsOf(peer);
                    if (inside == st.ZanaBubble) continue;
                    st.ZanaBubble = inside;
                    if (inside) peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.ZanaBubbleBuffRow, zanaId, U68: Buff.Seconds(16)));
                    else peer.Area.Buffs.Clear(peer.Id, AtlasBosses.ZanaBubbleBuffRow);
                    await RefreshPlayerStats(peer);
                }
        }
        foreach (var due in later.Where(l => l.At <= now).OrderBy(l => l.At).ToArray())
            if (later.Remove(due) && Actor() is { } actor) await due.Do(actor, now);
        await SiphonTick(now);
        if (arena) await EscortTicks(player, now);
        await PropagatorTick(player, now);
    }

    // ---- the first phase's rotation (also the freed Elder's, and the Uber Elder's between intermissions)

    protected override async Task Act(Player player, double now)
    {
        var watchers = Fighters();
        if (watchers.Length == 0) return;
        if (unstable) { await ActUnstable(watchers, now); return; }
        var pos = boss.Walk.Position(now);
        var target = watchers.MinBy(p => Distance(pos, p.Walk.Position(now)))!;
        var playerAt = target.Walk.Position(now);
        double distance = Distance(pos, playerAt);
        if (!started)
        {
            started = true;
            startedAt = now;
            nextVolley = now + 1;
            nextRing = now + 9;
            nextSiphon = now + 15;
            nextPropagator = now + 8;
            Log($"fight starts: life {boss.Life}/{boss.MaxLife}, energy shield {MonsterEnergyShieldOf(boss).Max}, middle {Stage(player)}, arena script {arena}");
        }
        if (!lowLife && (boss.Life <= boss.MaxLife * LowLifePercent / 100.0 || now >= startedAt + LowLifeAfter))
        {
            lowLife = true;
            nextTentacles = now + 2;
            nextSlam = now + 7;
            Log($"at {100.0 * boss.Life / boss.MaxLife:0}% life: tentacles, rising slam and super siphon join");
        }

        // While a ring is out he siphons, strikes and throws spears; the slams wait for its blast.
        bool free = now >= ringUntil;
        if (now >= nextSiphon && distance < 70)
        {
            if (await Siphon(target, playerAt, lowLife && SuperSiphonIsHis)) nextSiphon = now + 18;
            return;
        }
        if (free && now >= nextRing && distance < 70)
        {
            if (!await Ring(target, [pos])) return;
            nextRing = now + 26;
            nextSiphon = now + 3.4; // live: he siphons the player who has to stay inside the ring
            return;
        }
        if (free && lowLife && now >= nextSlam)
        {
            if (await RisingSlam(target)) nextSlam = now + 15;
            return;
        }
        if (distance <= Variety.AttackRange + 1 && now >= nextMelee)
        {
            nextMelee = now + Variety.AttackMs / 1000.0 + 0.4;
            Swing(target, AtlasBosses.ElderMeleeEffect);
            return;
        }
        if (free && lowLife && now >= nextTentacles)
        {
            if (await Tentacles(target, now, 5, clip: true)) nextTentacles = now + 12;
            return;
        }
        if (now >= nextVolley)
        {
            nextVolley = now + 5;
            IceSpears(target, now);
            return;
        }
        if (distance > Variety.AttackRange && now >= nextChase)
        {
            nextChase = now + 0.75;
            double fraction = Math.Clamp((distance - Variety.AttackRange + 1) / distance, 0, 1);
            var chase = ((int)Math.Round(pos.X + (playerAt.X - pos.X) * fraction),
                (int)Math.Round(pos.Y + (playerAt.Y - pos.Y) * fraction));
            await Move(Actor() ?? target, target.Layout.Near(chase), now);
        }
    }

    bool SuperSiphonIsHis => Variety.Id == AtlasBosses.Elder;

    /// <summary>Plays a clip whose contacts the controller times itself, and gives the time it started; null when the
    /// order was refused (a flinch, a freeze), which owes no contact and is tried again shortly. The aim is a cell, so that
    /// a clip with a blink in it can face the way he has to look once he has moved.</summary>
    async Task<double?> Cast(int effect, (int X, int Y) aim, double seconds)
    {
        if (await Order(AtlasBosses.Skill(Variety, effect), _ => aim) is not { } start)
        {
            Log($"skill {effect} clip not sent");
            if (Actor() is { } actor) busyUntil = Math.Max(busyUntil, AreaTime(actor) + 0.25);
            return null;
        }
        busyUntil = Math.Max(busyUntil, start) + seconds;
        return start;
    }

    /// <summary>One of his own basic actions (TheElder.ot): a stance change.</summary>
    async Task<bool> Basic(Player player, string action)
    {
        if (Game.SkillsFor(player).ActionSkillId(action) is not { } skill) { Log($"{action}: no such action"); return true; }
        bool sent = await Order(skill, at => boss.Walk.Position(at)) is not null;
        Log($"{action} {(sent ? "played" : "not sent")}");
        return sent;
    }

    async Task<double?> Order(ushort skill, Func<double, (int X, int Y)> aim)
    {
        if (Actor() is not { } actor) return null;
        ExecutorFor(area).CancelOwned(boss);
        int generation = ++boss.ActionGeneration;
        double start = 0;
        bool sent = await SendMonsterAction(actor, id, boss, generation, () =>
        {
            start = AreaTime(actor);
            return StartNow(actor, aim(start), skill);
        });
        return sent ? start : null;
    }

    byte[] StartNow(Player player, (int X, int Y) aim, ushort skill)
    {
        double at = AreaTime(player);
        var here = boss.Walk.Position(at);
        boss.Walk.Order(here.X, here.Y, at);
        ushort sequence = player.Connection.LockstepClient ? boss.NextSequence() : player.NextActionSequence();
        return InstanceProtocol.ActionStartedNow(id, here.X, here.Y, aim.X, aim.Y, skill, sequence, player.MonsterOrderFlags, id);
    }

    /// <summary>The ice spears, in turn: three sets of two, four at once, then the charged five.</summary>
    void IceSpears(Player player, double now)
    {
        int kind = volley % 3;
        bool thrown = kind == 2 ? Spears(player, AtlasBosses.ProjectileSpellcastEffect, 5)
            : Spears(player, AtlasBosses.ElderSpearSetEffect, kind == 1 ? 4 : 2);
        if (!thrown) return;
        volley++;
        if (kind != 0) return;
        busyUntil = Math.Max(busyUntil, now + 3.2);
        for (int i = 1; i < 3; i++)
            At(now + i * 1.05, (_, _) =>
            {
                if (Rotating && Here(player)) Spears(player, AtlasBosses.ElderSpearSetEffect, 2);
                return Task.CompletedTask;
            });
    }

    bool Spears(Player player, int effect, int count)
    {
        double busy = busyUntil;
        int before = boss.ActionGeneration;
        var attack = Attack(player, effect);
        if (attack.Projectile is { } shot) attack = attack with { Projectile = shot with { Count = count } };
        SwingWith(player, attack, effect);
        if (boss.ActionGeneration == before) return false;
        // A set within a volley must not add its own clip to the time the volley already holds.
        busyUntil = Math.Max(busy, AreaTime(player) + attack.Seconds + 0.2);
        Log($"ice spears {effect} x{count}, {attack.Damage.MaxTotal:0} max");
        return true;
    }

    bool Rotating => !boss.Dead && Phases is not { Active: true };

    /// <summary>The siphon (9058) and super siphon (9061): he sinks, comes up behind the player and drains a half disc in
    /// front of him. The drain feeds his energy shield. The super siphon holds whoever it catches until it ends.</summary>
    async Task<bool> Siphon(Player player, (int X, int Y) playerAt, bool super)
    {
        int effect = super ? AtlasBosses.SuperSiphonEffect : AtlasBosses.SiphonEffect;
        var pos = boss.Walk.Position(AreaTime(player));
        double angle = Math.Atan2(playerAt.Y - pos.Y, playerAt.X - pos.X);
        var behind = player.Layout.Near((playerAt.X + (int)Math.Round(Math.Cos(angle) * 14), playerAt.Y + (int)Math.Round(Math.Sin(angle) * 14)));
        (double blink, double start, double end) = super ? (1.18, 3.12, 4.61) : (1.15, 2.99, 6.49);
        double dx = playerAt.X - behind.X, dy = playerAt.Y - behind.Y, length = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
        // The clip faces where it is aimed from the start, so it is aimed along the cone, not at the player.
        if (await Cast(effect, (pos.X + (int)Math.Round(dx / length * 20), pos.Y + (int)Math.Round(dy / length * 20)), end + 0.6) is not { } now) return false;
        Log($"{(super ? "super " : "")}siphon from {behind} at {playerAt}");
        At(now + blink, async (actor, t) =>
        {
            if (!Rotating) return;
            await Teleport(actor, behind, t);
            if (!super) return;
            // Crystallised Fear takes hold as he comes up, before the drain, and lasts until the Shaper breaks it.
            double held = end - blink;
            foreach (var peer in Fighters())
            {
                if (Distance(peer.Walk.Position(t), behind) > SiphonReach || InGracePeriod(peer)) continue;
                await AddPlayerDebuff(peer, CrystallisedFearRow, id,
                    new Dictionary<uint, int> { [Stat.ImmobilisedByElderPct] = 100, [Stat.ActionSpeedMinusPct] = 100 }, held);
                At(now + end, (other, s) => Here(peer) ? Effect(other, peer.Walk.Position(s), FreezeBreakArt, 1.5) : Task.CompletedTask);
                Log($"super siphon holds a player for {held:0.0} s");
            }
            At(now + 3.81, (other, _) => Effect(other, other.Layout.Near((behind.X + 10, behind.Y + 6)), AtlasBosses.ShaperTeleportArt, 1.2));
        });
        At(now + start, async (actor, t) =>
        {
            if (!Rotating) return;
            siphonDamage = AtlasBosses.DamageOverTime(actor, effect, boss.Level);
            siphonFrom = boss.Walk.Position(t);
            siphonFacing = (dx / length, dy / length);
            siphonExposure.Clear();
            siphonUntil = now + end;
            siphonNext = t;
            await Effect(actor, siphonFrom, AtlasBosses.ElderSiphonArt, end - start,
                rotation: MathF.Atan2((float)dx, (float)-dy));
        });
        return true;
    }

    bool InsideSiphon((int X, int Y) at)
    {
        double x = at.X - siphonFrom.X, y = at.Y - siphonFrom.Y;
        return x * x + y * y <= SiphonReach * SiphonReach && x * siphonFacing.X + y * siphonFacing.Y >= 0;
    }

    async Task SiphonTick(double now)
    {
        if (siphonDamage.IsZero || now < siphonNext) return;
        if (now >= siphonUntil || !Rotating) { siphonDamage = DamagePacket.Empty; return; }
        siphonNext = now + 0.5;
        bool fed = false;
        foreach (var peer in Fighters())
        {
            if (!InsideSiphon(peer.Walk.Position(now))) continue;
            if (!siphonExposure.TryGetValue(peer, out var exposure)) siphonExposure[peer] = exposure = new();
            uint life = peer.PlayerLife, shield = peer.EnergyShield.Current;
            // Only what he really takes feeds him: a grace period, an immunity or full recovery gives him nothing.
            fed |= await DamageOverTime(peer, exposure, siphonDamage, now, InsideSiphon);
            if (ServerTrace.Combat) Log($"siphon drain: life {life} -> {peer.PlayerLife}, energy shield {shield} -> {peer.EnergyShield.Current}");
            if (peer.PlayerLife > 0 && !InGracePeriod(peer) && siphonUntil - now > 0)
                await AddPlayerDebuff(peer, SproutingMadnessRow, id, new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = 80 },
                    Math.Min(0.5, siphonUntil - now));
        }
        if (!fed || Actor() is not { } player) return;
        // base_energy_shield_regeneration_rate_per_minute_% 1200, i.e. 20% a second. His live shield is 12.1% of his life
        // (poedb 5,698,668 of 47,135,222), so a larger maximum here must not heal more than that.
        uint most = MonsterEnergyShieldOf(boss).Max;
        if (most == 0) return;
        double share = Math.Min(0.1, 0.0121 * boss.MaxLife / most);
        using (ProjectileMutation(player))
            RestoreMonsterEnergyShieldLocked(area, id, boss, 0, (int)(share * 1_000_000), 1_000_000);
    }

    /// <summary>The ring of death (9066): a ring around each centre, blasting everything that is in none of them. The safe
    /// place is inside, next to him.</summary>
    async Task<bool> Ring(Player player, (int X, int Y)[] centres)
    {
        const double contact = 2.23;
        var attack = Attack(player, AtlasBosses.ExpandingNovaEffect) with { Projectile = null, Ranged = false };
        if (await Cast(AtlasBosses.ExpandingNovaEffect, player.Walk.Position(AreaTime(player)), 3.2) is not { } now) return false;
        double blast = now + contact + RingSeconds;
        ringUntil = blast + 0.3;
        Log($"ring of death at {string.Join(", ", centres)}: safe within {RingSafeRadius}, {attack.Damage.MaxTotal:0} max, blast in {blast - now:0.0} s");
        At(now + contact, async (actor, _) =>
        {
            if (boss.Dead) return;
            foreach (var centre in centres) await Effect(actor, centre, RingArt, RingSeconds + 0.5);
        });
        At(blast, async (actor, t) =>
        {
            if (boss.Dead) return;
            foreach (var centre in centres) await Effect(actor, centre, RingBlastArt, 2);
            foreach (var peer in Fighters())
            {
                var at = peer.Walk.Position(t);
                bool safe = centres.Any(c => Distance(at, c) <= RingSafeRadius) || InBubble(at);
                Log($"ring blast: player {centres.Min(c => Distance(at, c)):0} cells from a centre, {(safe ? "safe" : "hit")}");
                if (!safe && centres.Min(c => Distance(at, c)) <= ArenaReach) await Strike(peer, attack, centres[0], "ring");
            }
        });
        if (!arena && zanaId != 0) await ZanaBubble(player, blast + 0.5);
        return true;
    }

    /// <summary>The slamming tentacles (9062): one after another at the clip's five contacts, each where the player then
    /// stands; 30% more damage than his melee. Without <paramref name="clip"/> the arena strikes while he is held, and no
    /// action of his is needed.</summary>
    async Task<bool> Tentacles(Player player, double now, int count, bool clip)
    {
        var slam = Attack(player, AtlasBosses.SlammingTentaclesEffect);
        slam = slam with { Damage = slam.Damage.Scale(1.3) };
        if (clip)
        {
            if (await Cast(AtlasBosses.SlammingTentaclesEffect, player.Walk.Position(now), 4.6) is not { } start) return false;
            now = start;
        }
        Log($"tentacles x{count}, {slam.Damage.MaxTotal:0} max");
        for (int i = 0; i < count; i++)
            At(now + 1.5 + 0.6 * i, async (actor, t) =>
            {
                if (boss.Dead || !Here(player)) return;
                var at = player.Walk.Position(t);
                var where = player.Layout.Near((at.X + AreaRng(player).Next(-3, 4), at.Y + AreaRng(player).Next(-3, 4)));
                await Effect(actor, where, AtlasBosses.ElderTentaclePortalArt, 2.4);
                At(t + 0.85, async (other, s) => // the portal clip's own contacts: 0.74-0.91 s
                {
                    if (boss.Dead) return;
                    await Effect(other, where, AtlasBosses.ElderTentacleSlamArt, 1.6);
                    foreach (var peer in Fighters())
                        if (Distance(peer.Walk.Position(s), where) <= TentacleRadius) await Strike(peer, slam, where, "tentacle");
                });
            });
        return true;
    }

    /// <summary>The rising slam (9351): he spins and throws shards that fall in a ring around him, vanishes, comes back over
    /// the player and slams there.</summary>
    async Task<bool> RisingSlam(Player player)
    {
        var attack = Attack(player, AtlasBosses.DoomProjectileEffect) with { Projectile = null, Ranged = false };
        double at0 = AreaTime(player);
        var from = boss.Walk.Position(at0);
        if (await Cast(AtlasBosses.DoomProjectileEffect, player.Walk.Position(at0), 5.83) is not { } now) return false;
        Log($"rising slam from {from}, {attack.Damage.MaxTotal:0} max");
        At(now + 2.2, async (actor, t) =>
        {
            if (!Rotating) return;
            const int shards = 10;
            var spots = Enumerable.Range(0, shards).Select(i => actor.Layout.Near((
                from.X + (int)Math.Round(Math.Cos(Math.Tau * i / shards) * 18), from.Y + (int)Math.Round(Math.Sin(Math.Tau * i / shards) * 18)))).ToArray();
            foreach (var spot in spots) await Effect(actor, spot, SlamShardArt, 1.5);
            foreach (var peer in Fighters())
            {
                var at = peer.Walk.Position(t);
                if (spots.Any(s => Distance(at, s) <= ShardRadius)) await Strike(peer, attack, from, "slam shard");
            }
        });
        At(now + 3.15, async (actor, t) =>
        {
            if (Rotating && Here(player)) await Teleport(actor, actor.Layout.Near(player.Walk.Position(t)), t);
        });
        At(now + 4.5, async (actor, t) =>
        {
            if (!Rotating) return;
            var at = boss.Walk.Position(t);
            await Effect(actor, at, AtlasBosses.ElderDoomHitArt, 2);
            foreach (var peer in Fighters())
                if (Distance(peer.Walk.Position(t), at) <= SlamRadius) await Strike(peer, attack, at, "rising slam");
        });
        return true;
    }

    /// <summary>Madness Propagators in the first phase, at the arena's fiend spawn points; one left alive turns the ground
    /// under it into lasting Eldritch Decay (9357).</summary>
    async Task PropagatorTick(Player player, double now)
    {
        if (!arena || !started) return;
        foreach (var (add, born) in propagators.ToArray())
        {
            if (!area.Monsters.TryGetValue(add, out var m) || m.Dead || m.Life == 0) { propagators.Remove(add); continue; }
            if (born < 0 || now - born < DecayAfter || decays >= MaxDecays) continue;
            propagators[add] = -1;
            if (GroundKindOf("Spores", 1) is not { } ground) continue;
            decays++;
            int perMinute = (int)Math.Round(AtlasBosses.DamageOverTime(player, AtlasBosses.ElderSporesEffect, boss.Level)[DamageType.Physical].Max * 60);
            var at = m.Walk.Position(now);
            await PlaceHostileGround(player, id, ground with { BuffRow = EldritchDecayRow },
                new Dictionary<uint, int> { [Stat.BasePhysicalDamageTakenPerMinute] = perMinute }, at, DecayRadius, DecaySeconds);
            Log($"eldritch decay at {at}: {perMinute / 60} physical/s");
        }
        if (unstable || !Rotating || now < nextPropagator || propagators.Count >= MaxPropagators || Fighters().Length == 0) return;
        nextPropagator = now + PropagatorEvery;
        var points = CampaignBossHelpers.AreaPlacements(player).Of(ArenaObjects + "ElderFiendSpawnLocation");
        var spawn = points.Count > 0 ? points[AreaRng(player).Next(points.Count)] is { } p ? (p.X, p.Y) : Stage(player) : Stage(player);
        uint made = await CampaignBossHelpers.SpawnAdd(player, PropagatorVariety, boss.Level, spawn, id, ownedCurrent: () => Running);
        if (made != 0) propagators[made] = now;
        Log($"madness propagator 0x{made:x} at {spawn} ({propagators.Count} up)");
    }

    // ---- life thresholds

    bool intermission;
    double waveAt;
    int waves;

    protected override async Task Intermission(Player player, double now)
    {
        player = Actor() ?? player;
        if (arena)
        {
            if (Phases is { Completed: 0 }) await ShaperEscort(player, now);
            else await LastShockwave(player, now);
            return;
        }

        if (!intermission)
        {
            intermission = true;
            waves = 0;
            later.Clear();
            await Shield(player, true);
            await Teleport(player, Stage(player), now);
            waveAt = busyUntil = now;
        }
        if (waves == 0)
        {
            // His ring opens it; a refused cast is tried again before the wave goes on.
            if (now < busyUntil || Fighters().FirstOrDefault() is not { } first || !await Ring(first, [Stage(player)])) return;
            waves = 1;
            waveAt = busyUntil = ringUntil;
            return;
        }
        if (now < waveAt) return;
        if (waves == 2)
        {
            intermission = false;
            await Shield(player, false);
            EndIntermission();
            nextTentacles = now + 2;
            busyUntil = now + 1;
            return;
        }
        waves++;
        var target = Fighters().MinBy(p => Distance(boss.Walk.Position(now), p.Walk.Position(now)));
        if (target is not null) await Tentacles(target, now, 4, clip: false);
        waveAt = now + 4.6;
        busyUntil = now + 4.6;
    }

    protected override async Task OnIntermissionAborted(Player player)
    {
        intermission = false;
        waves = 0;
        later.Clear();
        await ClearZanaBubble();
    }

    protected override async Task OnCleanup(Player player)
    {
        later.Clear();
        await ClearEscort();
        await ClearPropagators();
        await ClearZanaBubble();
        if (arena)
        {
            // Live nothing of him is left after the shockwave; here his body hung in the air and the runes stayed lit.
            RetireArenaObjects(0.5);
            Later(4, RetireBody); // his "death" clip
        }
        // ZanaElderBossComplete: "So that was the Elder..."
        if (arena && zanaId != 0) await ZanaSays(1900, 178);
    }

    // The fight stops while he lives only when the module unloads: the next one starts its phase again, so what this one
    // made goes, and he does not stay immune.
    protected override void OnStop()
    {
        if (!arena || boss.Dead || boss.Life == 0) return;
        if (Phases is { Active: true }) CampaignBossHelpers.ClearInvulnerableOnUnload(area, id, boss, ImmunityRow);
        ArenaHazards.RetireObjects(area, [.. seals.Append(rune).Where(o => o != 0)]);
        Retire([.. EscortActors(), .. propagators.Keys]);
    }

    void RetireBody(GameArea a)
    {
        if (!ReferenceEquals(a.Monsters.GetValueOrDefault(id), boss)) return;
        boss.CorpseConsumed = true;
        foreach (var peer in world.Frames.Players()) peer.ReleaseCorpseBody(id, boss);
        CampaignBossHelpers.RetireMonsters(a, world, [id]);
        Log("body and runes gone");
    }

    void Retire(uint[] ids)
    {
        if (ids.Length == 0) return;
        void Remove(GameArea a) => CampaignBossHelpers.RetireMonsters(a, world, ids);
        if (area.Driven && !area.Owned) area.Defer(Remove);
        else Remove(area);
    }

    /// <summary>Takes actors out of this arena, whoever is still in it.</summary>
    Task RetireActors(params uint[] ids)
    {
        if (ids.Length == 0) return Task.CompletedTask;
        if (Actor() is { } actor) return Shown(() => CampaignBossHelpers.RetireMonsters(actor, ids));
        Retire(ids);
        return Task.CompletedTask;
    }

    Task ClearPropagators()
    {
        uint[] ids = [.. propagators.Keys];
        propagators.Clear();
        return RetireActors(ids);
    }

    /// <summary>Her lines are ZanaCombat and Zana files, which only sound from her own object.</summary>
    async Task ZanaSays(ushort line, ushort speaker)
    {
        foreach (var peer in Present())
            await Shown(() => Send(peer, InstanceNpcs.TextAudio(zanaId, speaker, line), $"{Name} NPCTextAudio {line}"));
        Log($"Zana line {line} from 0x{zanaId:x}");
    }
}
