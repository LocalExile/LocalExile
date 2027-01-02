using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Core.Projectiles;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    static readonly string[] UltimatumConquerRadiusInputs = ["radius_inc_pct"];

    /// <summary>A stone circle's capture radius in cells before modifiers. The client's rune arrow (`0x1417619f0`)
    /// turns off closer than 20 cells to a circle's centre and back on at 21 or more (`0x1415e42b0`), and modifiers
    /// don't change that. At the base radius the ring and pillars are drawn at 20 and capture reaches 21, inclusive;
    /// modifiers scale both.</summary>
    const double BaseCircleRadius = 21;
    const double DrawnCircleRadius = 20;

    static double ComputeUltimatumConquerRadius(int radiusIncPct)
    {
        double code = Math.Clamp(BaseCircleRadius * (1d + radiusIncPct / 100d), 1d, 60d);
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.OfDouble("wave18_ultimatum_conquer_radius", code, UltimatumConquerRadiusInputs,
            [radiusIncPct]);
        return Math.Clamp(value, 1, 60);
    }

    static readonly string[] UltimatumAltarLifeInputs = ["base_monster_life", "life_inc_pct"];

    static int ComputeUltimatumAltarLife(int baseMonsterLife, int lifeIncPct)
    {
        int code = (int)Math.Clamp((decimal)baseMonsterLife * 50L * Math.Max(1L, 100L + lifeIncPct) / 100L, 1, int.MaxValue);
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.Of("wave18_ultimatum_altar_life_live", code, UltimatumAltarLifeInputs,
            [baseMonsterLife, lifeIncPct]);
        return (int)Math.Clamp(value, 1, int.MaxValue);
    }

    static readonly string[] UltimatumSurvivalSecondsInputs = ["time_inc_pct"];

    static double ComputeUltimatumSurvivalSeconds(int timeIncPct, int completedRounds = 0)
    {
        // Survival base durations rise by round (15, 16, 17, 18, 20, 22, 24 s, +2 s per further wave)
        // before applying the map time modifier once (never double-scaling the observed effective factor).
        int round = Math.Max(0, completedRounds);
        double baseSeconds = 15 + Math.Min(round, 3) + 2 * Math.Max(0, round - 3);
        double code = Math.Clamp(baseSeconds * (1d + timeIncPct / 100d), 1d, 3600d);
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.OfDouble("wave18_ultimatum_survival_live", code, UltimatumSurvivalSecondsInputs,
            [timeIncPct]);
        return Math.Clamp(value, 1, 3600);
    }

    const string AltarType = "Metadata/Terrain/Leagues/Ultimatum/Objects/UltimatumChallengeInteractable";
    const string RuneType = "Metadata/Terrain/Leagues/Ultimatum/Objects/CaptureRune";
    static (IReadOnlyList<string> Components, StateMachineData? States) AltarData, RuneData;
    // MiscAnimated "UltimatumChallengeRangeIndicator" (arena_limit.ao): the ring on the edge of the trial's radius.
    static string? rangeArt;
    // MiscAnimated "UltimatumCaptureRuneRing" (koh_altar_zone01.ao) and "UltimatumCaptureRuneEdgePoint"
    // (koh_altar01.ao): the circle on the ground and a pillar on its edge.
    static string? circleArt, pillarArt;
    const int CirclePillars = 8;
    /// <summary>The ring's scale when drawn at <see cref="DrawnCircleRadius"/>: at this scale it reached about 20 cells
    /// from the centre in game, where the rune arrow turns off.</summary>
    const double DrawnCircleScale = 250.0 / 140;
    // The clips of both arts' rig, koh_altar/rig.amd. The art goes on from fade_in to idle_off by itself.
    // fade_out runs for a second and ends with the art's own Delete().
    const uint CircleFadeIn = 0, CircleFadeOut = 1, CircleIdle = 2, PillarLit = 3;
    const double CircleFadeSeconds = 1;
    sealed record AltarContact(SpawnedMonster Monster, MonsterAttack Attack, int Generation, double At);

    static void LoadObjectives()
    {
        var types = ClientTables.TableOrNull("object_types");
        var shared = ObjectTypes.SharedStates();
        (IReadOnlyList<string>, StateMachineData?) Read(string path) =>
            types is { Count: > 0 } && types.First("type", path) is { } row
                ? (ObjectTypes.Components(row), ObjectTypes.StateMachine(row, shared)) : ([], null);
        AltarData = Read(AltarType);
        RuneData = Read(RuneType);
        var effects = ClientTables.TableOrNull("MiscAnimated");
        string? Effect(string name) => effects?.First("Id", name)?.TextOrNull("AOFile");
        rangeArt = Effect("UltimatumChallengeRangeIndicator");
        circleArt = Effect("UltimatumCaptureRuneRing");
        pillarArt = Effect("UltimatumCaptureRuneEdgePoint");
    }

    static bool ObjectivesSupported()
    {
        var altar = AltarData; var rune = RuneData;
        return MonsterObject.CanSerializeActor(altar.Components, altar.States is not null)
            && QuestObject.CanSerialize(rune.Components, rune.States is not null);
    }

    static UltimatumObjective.Kind ObjectiveKind(Live live) => live.Run.BossRound ? UltimatumObjective.Kind.Exterminate
        : (UltimatumObjective.Kind)(UltimatumTables.Encounters.FirstOrDefault(e => e.Row == live.Encounter)?.Kind ?? 0);

    static UltimatumObjective MakeObjective(Player p, Live live, UltimatumObjective.Kind kind, int count)
    {
        // Duration, capture count and altar life are server calibration, not values exported by the retail server.
        if (kind == UltimatumObjective.Kind.Survival)
            return new(kind, ComputeUltimatumSurvivalSeconds(S(p, "map_ultimatum_survival_encounter_time_+%"),
                live.Run.Completed));
        if (kind == UltimatumObjective.Kind.Defense)
        {
            int baseMonsterLife = Monsters.BaseLife(UltimatumTables.Monsters[0], live.Level) ?? 100;
            int life = ComputeUltimatumAltarLife(baseMonsterLife, S(p, "map_ultimatum_defense_encounter_altar_life_+%"));
            return new(kind, count, (uint)life);
        }
        if (kind != UltimatumObjective.Kind.Conquer) return new(kind, count);
        if (live.Inscription is not null && p.Layout.Level is { } level)
        {
            var markers = level.RoomObjects.Where(o => o.Type == "Metadata/Terrain/Leagues/Ultimatum/Objects/UltimatumArenaCaptureMarker")
                .Select(o => p.Layout.Near((o.X, o.Y))).Distinct().Take(8).ToArray();
            if (markers.Length > 0)
                return new(kind, 5, circleRadius: BaseCircleRadius,
                    circles: [.. markers.Select(at => new UltimatumObjective.Circle(at.X, at.Y))]);
        }
        double circleRadius = ComputeUltimatumConquerRadius(S(p, "map_ultimatum_conquer_encounter_radius_+%"));
        return new(kind, 5, circleRadius: circleRadius,
            circles: PlaceCircles(p, live, Math.Min(4, 1 + live.Run.Completed / 3), circleRadius));
    }

    /// <summary>Whole circles inside the trial's radius, on ground the challengers reach without leaving it.</summary>
    static UltimatumObjective.Circle[] PlaceCircles(Player p, Live live, int count, double circleRadius)
    {
        int radius = Radius(p, live);
        double reach = Math.Max(8, radius - circleRadius);
        double distance = Math.Min(reach, circleRadius * 1.45);
        int straight = (int)distance, diagonal = (int)(distance / Math.Sqrt(2)), spread = (int)reach;
        // Alternate cardinal and diagonal sites. Consecutive waves used to reuse every earlier circle.
        (int X, int Y)[] offsets = live.Run.Completed % 2 == 0
            ? [(straight, 0), (-straight, 0), (0, straight), (0, -straight)]
            : [(diagonal, diagonal), (-diagonal, -diagonal), (-diagonal, diagonal), (diagonal, -diagonal)];
        var reached = ReachedInside(p.Layout, (live.X, live.Y), radius);
        var random = new Random(live.Run.Seed ^ live.Run.Completed * 3571);
        var cells = new List<UltimatumObjective.Circle>();
        foreach (var offset in offsets.Take(count))
        {
            (int X, int Y) at = (live.X + offset.X, live.Y + offset.Y);
            (int X, int Y)? overlapping = null;
            for (int tries = 0; ; tries++)
            {
                if (Distance(at, (live.X, live.Y)) <= reach && reached(at))
                {
                    if (cells.All(c => Distance(at, (c.X, c.Y)) >= circleRadius * 1.5)) break;
                    overlapping ??= at;
                }
                if (tries == 200)
                {
                    at = overlapping ?? p.Layout.Near((live.X, live.Y));
                    break;
                }
                at = (live.X + random.Next(-spread, spread + 1), live.Y + random.Next(-spread, spread + 1));
            }
            cells.Add(new(at.X, at.Y));
        }
        return [.. cells];
    }

    /// <summary>Whether a cell can be walked to from the centre without leaving the radius around it.</summary>
    static Func<(int X, int Y), bool> ReachedInside(AreaLayout layout, (int X, int Y) centre, int radius)
    {
        int side = 2 * radius + 1;
        bool Open(int x, int y) => Distance((x, y), (radius, radius)) <= radius
            && layout.WalkableFor(centre.X + x - radius, centre.Y + y - radius, 1);
        // The altar's own cell can be blocked. Start from the open cell next to it.
        (int X, int Y) start = (radius, radius);
        for (int r = 0; r <= 8 && !Open(start.X, start.Y); r++)
            for (int i = 0; i < 4 * r * r && !Open(start.X, start.Y); i++)
                start = (radius - r + i % (2 * r), radius - r + i / (2 * r));
        var cells = AreaPopulation.Reachable(side, side, Open, start);
        return at =>
        {
            int x = at.X - centre.X + radius, y = at.Y - centre.Y + radius;
            return cells is null ? layout.WalkableFor(at.X, at.Y, 1)
                : (uint)x < (uint)side && (uint)y < (uint)side && cells[y * side + x];
        };
    }

    async Task ResetObjectives(Player p, Live live)
    {
        await RemoveRunes(p, live);
        if (live.RangeRadius != Radius(p, live)) await RemoveRange(p, live);
        lock (live.Checkpoint)
        {
            live.Contacts.Clear(); live.Batches = 0; live.Outside.Clear();
        }
        Keep(p, live, defer: true);
    }

    async Task RemoveMarks(Player p, Live live)
    {
        if (live.Marks.Length == 0) return;
        await RemoveViewed(p, live.Marks, "Ultimatum circle removed");
        lock (live.Checkpoint) live.Marks = [];
        Keep(p, live, defer: true);
    }

    /// <summary>Takes captured circles away once their fade_out has played. Their ids stay until the next
    /// wave.</summary>
    async Task RemoveCaptured(Player p, Live live)
    {
        live.CapturedGoneAt = double.PositiveInfinity;
        const int each = 1 + CirclePillars;
        if (live.Run.Objective?.State is not { Kind: UltimatumObjective.Kind.Conquer } state
            || live.Marks.Length != state.Circles.Length * each) return;
        await RemoveViewed(p, [.. live.Marks.Where((_, i) => state.Circles[i / each].Seconds >= state.Target)],
            "Ultimatum circle removed");
    }

    async Task RemoveRunes(Player p, Live live)
    {
        await RemoveMarks(p, live);
        if (live.Runes.Length == 0) return;
        // Stage 4 hides the minimap icon only.
        await RemoveViewed(p, live.Runes, "Ultimatum capture rune removed");
        lock (live.Checkpoint) live.Runes = [];
        Keep(p, live, defer: true);
    }

    async Task RemoveRange(Player p, Live live)
    {
        if (live.Range == 0) return;
        await RemoveViewed(p, [live.Range], "Ultimatum range indicator removed");
        lock (live.Checkpoint) { live.Range = 0; live.RangeRadius = 0; }
        Keep(p, live, defer: true);
    }

    /// <summary>Removes objects that were created in each viewer's own stream. A viewer whose connection breaks is
    /// skipped, also before it is marked closed.</summary>
    async Task RemoveViewed(Player p, uint[] ids, string label)
    {
        var previous = Program.ViewOf.Value;
        try
        {
            foreach (var peer in Clients(p))
            {
                Program.ViewOf.Value = peer;
                views.TryGetValue(peer, out var view);
                bool tracked = peer.Connection.LockstepClient || (peer.Area.Owned && peer.Connection.WorldOutput.Started);
                bool broken = false;
                foreach (uint id in ids)
                {
                    bool had = view?.Objects.Remove(id) == true;
                    view?.Shown.Remove(id);
                    if (broken || peer.Closed || peer.LeavingArea || (tracked && peer.Connection.WorldOutput.Closed)) continue;
                    if (!peer.Connection.WorldOutput.Has(id) && (tracked || !had)) continue;
                    try { await SendWorldRemoval(peer, id, label); }
                    catch (Exception e) when (IsOutputFailure(peer, e)) { broken = true; }
                }
            }
        }
        finally { Program.ViewOf.Value = previous; }
    }

    async Task ShowAllObjectives(Player p, Live live)
    {
        foreach (var peer in Clients(p))
        {
            try { await ShowObjectives(peer, live); }
            catch (OutputWriteFailedException) { }
        }
    }

    async Task ShowObjectives(Player p, Live live)
    {
        if ((live.Runes.Length > 0 || live.Range != 0)
            && live.Run.Current is UltimatumRun.Stage.Complete or UltimatumRun.Stage.Claimed or UltimatumRun.Stage.Failed)
        {
            await RemoveRunes(p, live);
            await RemoveRange(p, live);
            Keep(p, live);
        }
        var previous = Program.ViewOf.Value;
        Program.ViewOf.Value = p;
        try { await ShowObjectiveView(p, live); }
        finally { Program.ViewOf.Value = previous; }
    }

    static int NpcAreaState(Live live) => live.Run.Current switch
    {
        UltimatumRun.Stage.Building or UltimatumRun.Stage.Fighting => 3,
        UltimatumRun.Stage.Complete => 4,
        UltimatumRun.Stage.Failed or UltimatumRun.Stage.Claimed => 5,
        _ => 2,
    };

    static StateMachineData? NpcStates(NpcCatalog.Npc npc, Live live) => npc.StateMachine?
        .Set("in_area", NpcAreaState(live))
        .Set("defeated_boss", live.Run.HasBoss && live.Run.Completed == live.Run.Limit ? 1 : 0);

    async Task ShowObjectiveView(Player p, Live live)
    {
        var view = views.GetValue(p, _ => new());
        // Keep the map altar and its decision UI out of the arena. The NPC returns after victory
        // so the winner can use the bloodline altar in the instance that recorded the defeat.
        if (p.Layout.Id == BossArena)
        {
            if (view.Npc == 0 && live.Run.Current == UltimatumRun.Stage.Claimed && live.Run.Completed == live.Run.Limit
                && Npcs.Find(UltimatumTables.Trialmaster) is { Supported: true } host)
            {
                lock (p.Npcs)
                    view.Npc = p.Npcs.FirstOrDefault(e => e.Value.Npc.Id == UltimatumTables.Trialmaster).Key;
                if (view.Npc == 0)
                {
                    var at = p.Layout.Near((live.X + 16, live.Y));
                    view.Npc = await SendChecked(p, () => SpawnNpc(
                        p, host with { StateMachine = NpcStates(host, live) }, at.X, at.Y, 0));
                }
            }
            return;
        }
        int npcState = NpcAreaState(live) + (live.Run.HasBoss && live.Run.Completed == live.Run.Limit ? 16 : 0);
        if (view.Npc != 0 && view.NpcState != npcState && Npcs.Find(UltimatumTables.Trialmaster) is { } npc
            && NpcStates(npc, live) is { } npcStates && npc.Components?.ToList().IndexOf("StateMachine") is >= 0 and var component)
        {
            await SendChecked(p, () => SendWorldRecord(
                p, view.Npc, InstanceEntities.StateMachineUpdate(view.Npc, (byte)component, npcStates), null));
            view.NpcState = npcState;
        }
        var altarType = AltarData;
        if (altarType.States is null) return;
        bool newAltar = false;
        lock (live.Checkpoint)
            if (live.Altar == 0) { live.Altar = p.TakeObjectId(); newAltar = true; }
        if (newAltar) Keep(p, live);
        var objective = live.Run.Objective;
        bool fighting = live.Run.Current == UltimatumRun.Stage.Fighting;
        bool failed = live.Run.Current == UltimatumRun.Stage.Failed;
        bool terminal = failed || live.Run.Current == UltimatumRun.Stage.Claimed;
        uint life = objective?.State.Kind == UltimatumObjective.Kind.Defense ? objective.State.AltarLife : 1;
        uint maximum = objective?.State.Kind == UltimatumObjective.Kind.Defense ? objective.State.AltarMaximum : 1;
        int damaged = life == 0 ? 3 : life * 3L <= maximum ? 2 : life * 3L <= maximum * 2L ? 1 : 0;
        var states = altarType.States.Set("encounter_started", live.Run.Current == UltimatumRun.Stage.Waiting ? 0 : 1)
            .Set("encounter_finished", terminal ? failed ? 2 : 1 : 0).Set("damaged", damaged)
            .Set("show_minimap_icon", terminal ? 0 : 1);
        int state = (live.Run.Current == UltimatumRun.Stage.Waiting ? 0 : 1) + (terminal ? failed ? 4 : 2 : 0) + damaged * 8;
        if (view.Objects.Add(live.Altar) && !p.Connection.WorldOutput.Has(live.Altar))
        {
            var body = new MonsterObject(live.X, live.Y, Math.Max(1u, life), altarType.Components,
                StateMachine: states, Team: 0, Stats: [(Stat.MaximumLife, (int)maximum), (Stat.BaseMaximumLife, (int)maximum)])
                { ObjectFlags = 2 };
            if (!await CreateInView(p, view, live.Altar, () => SendWorldCreate(p, live.Altar,
                () => InstanceEntities.CreateObject(live.Altar,
                    InstanceEntities.ObjectTypeHash(AltarType), body.Blob()),
                "Ultimatum altar", awaitBirth: false))) return;
        }
        else if (state != view.AltarState) await SendChecked(p, () => SendWorldRecord(
            p, live.Altar, InstanceEntities.StateMachineUpdate(live.Altar,
                (byte)altarType.Components.ToList().IndexOf("StateMachine"), states), null));
        if (view.AltarMaximum != maximum)
            await SendChecked(p, () => SendWorldRecord(p, live.Altar, InstanceEntities.StatsUpdate(live.Altar,
                [(Stat.MaximumLife, (int)maximum), (Stat.BaseMaximumLife, (int)maximum)]), null));
        if (view.AltarLife != life) await SendChecked(p, () => SendWorldRecord(
            p, live.Altar, InstanceProtocol.LifeUpdate(live.Altar, life), null));
        view.AltarState = state; view.AltarMaximum = maximum; view.AltarLife = life;
        await ShowRange(p, live, view);

        if (terminal || live.Run.Current == UltimatumRun.Stage.Complete || objective?.State.Kind != UltimatumObjective.Kind.Conquer) return;
        var runeType = RuneData;
        if (runeType.States is null) return;
        uint[] runes;
        lock (live.Checkpoint) runes = live.Runes;
        if (runes.Length != objective.State.Circles.Length)
        {
            lock (live.Checkpoint)
            {
                runes = objective.State.Circles.Select(_ => p.TakeObjectId()).ToArray();
                live.Runes = runes;
            }
            Keep(p, live);
        }
        for (int i = 0; i < runes.Length; i++)
        {
            var circle = objective.State.Circles[i]; uint id = runes[i];
            bool captured = circle.Seconds >= objective.State.Target;
            // CaptureRune has no Render: it is the minimap icon, which stages 3 and 4 hide.
            int stage = !fighting ? 4 : captured ? 3 : 1;
            var sm = runeType.States.Set("stage", stage);
            if (view.Objects.Add(id) && !p.Connection.WorldOutput.Has(id))
            {
                var body = new QuestObject(circle.X, circle.Y, runeType.Components)
                    { Awake = true, StateMachine = sm };
                if (!await CreateInView(p, view, id, () => SendWorldCreate(p, id,
                    () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(RuneType), body.Blob()),
                    "Ultimatum capture rune", awaitBirth: false))) return;
            }
            else if (view.Shown.GetValueOrDefault(id) != stage)
                await SendChecked(p, () => SendWorldRecord(p, id, InstanceEntities.StateMachineUpdate(id,
                    (byte)runeType.Components.ToList().IndexOf("StateMachine"), sm), null));
            view.Shown[id] = (uint)stage;
        }
        await ShowMarks(p, live, view, objective.State);
    }

    /// <summary>The circles as the player sees them: a ring on the ground and pillars on its edge, which light up one
    /// after another while the circle is captured. A captured circle fades out. The number of pillars is
    /// ours.</summary>
    async Task ShowMarks(Player p, Live live, View view, UltimatumObjective.Snapshot state)
    {
        if (circleArt is not { } ring || pillarArt is not { } pillar) return;
        const int each = 1 + CirclePillars;
        bool added = false;
        uint[] marks;
        lock (live.Checkpoint)
        {
            if (live.Marks.Length != state.Circles.Length * each)
            {
                live.Marks = [.. Enumerable.Range(0, state.Circles.Length * each).Select(_ => p.TakeObjectId())];
                added = true;
            }
            marks = live.Marks;
        }
        if (added) Keep(p, live);
        double drawn = state.CircleRadius * DrawnCircleRadius / BaseCircleRadius;
        for (int i = 0; i < marks.Length; i++)
        {
            var circle = state.Circles[i / each]; uint id = marks[i];
            int order = i % each; // 0 is the ring
            bool captured = circle.Seconds >= state.Target;
            if (captured && !view.Objects.Contains(id) && !p.Connection.WorldOutput.Has(id)) continue;
            bool lit = order > 0 && circle.Seconds >= state.Target * order / CirclePillars;
            uint clip = captured ? CircleFadeOut : lit ? PillarLit : CircleIdle;
            if (view.Objects.Add(id) && !p.Connection.WorldOutput.Has(id))
            {
                double angle = Math.Tau * order / CirclePillars;
                var (x, y) = order == 0 ? (0, 0) : (Math.Cos(angle), Math.Sin(angle));
                var effect = new EffectObject((int)Math.Round(circle.X + x * drawn),
                    (int)Math.Round(circle.Y + y * drawn), order == 0 ? ring : pillar)
                {
                    // A pillar faces the middle.
                    Rotation = order == 0 ? 0 : (float)Math.Atan2(-x, y),
                    Scale = order == 0 ? (float)(drawn / DrawnCircleRadius * DrawnCircleScale) : 1,
                    AnimatedFlags = 8, AnimationId = order > 0 && !lit ? CircleFadeIn : clip,
                };
                if (!await CreateInView(p, view, id, () => ShowEffect(p, id, effect,
                    order == 0 ? $"Ultimatum circle, radius {state.CircleRadius:0.#}" : null))) return;
            }
            else if (view.Shown.GetValueOrDefault(id) != clip)
            {
                await SendChecked(p, () => SendWorldRecord(p, id,
                    InstanceProtocol.AnimationUpdate(id, 0, clip, 1),
                    captured && order == 0 ? "Ultimatum circle captured: fades out" : null));
                if (captured) live.CapturedGoneAt = AreaTime(p) + CircleFadeSeconds;
            }
            view.Shown[id] = clip;
        }
    }

    /// <summary>The ring stays from the first wave to the end, between rounds too. Its art has a radius of 1090 units
    /// and draws with its rig's first clip, arena_limit. Leaving an Inscribed trial's altar is allowed, so that trial
    /// has no ring.</summary>
    async Task ShowRange(Player p, Live live, View view)
    {
        if (rangeArt is not { } art || live.Inscription is not null || live.Run.Current is not
            (UltimatumRun.Stage.Building or UltimatumRun.Stage.Fighting or UltimatumRun.Stage.Choosing)) return;
        bool added = false;
        uint id;
        int radius;
        lock (live.Checkpoint)
        {
            if (live.Range == 0) { live.Range = p.TakeObjectId(); live.RangeRadius = Radius(p, live); added = true; }
            (id, radius) = (live.Range, live.RangeRadius);
        }
        if (added) Keep(p, live);
        if (!view.Objects.Add(id) || p.Connection.WorldOutput.Has(id)) return;
        await CreateInView(p, view, id, () => ShowEffect(p, id,
            new(live.X, live.Y, art) { Scale = AreaArtScale(radius, art), AnimatedFlags = 8 },
            $"Ultimatum range indicator, radius {radius}"));
    }

    /// <summary>Creates a lasting effect in one viewer's stream. Animated bit 3 starts its clip (AnimationId, by the
    /// rig's order): a server effect may not play its default animation by itself, and then draws nothing.</summary>
    static Task<bool> ShowEffect(Player p, uint id, EffectObject effect, string? log) => SendWorldCreate(p, id,
        () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob()),
        log, wake: true, awaitBirth: false);

    /// <summary>Sends a create for an id just added to the view, and takes the id out again if it was not sent: the
    /// next update then tries again, and nothing is sent to an object the client does not have.</summary>
    static async Task<bool> CreateInView(Player p, View view, uint id, Func<Task<bool>> create)
    {
        bool sent = false;
        try { sent = await create(); }
        catch (Exception e) when (IsOutputFailure(p, e))
        {
            Console.WriteLine($"[ultimatum] object 0x{id:x} to {p.Connection.Remote} failed: {e.Message}");
        }
        finally { if (!sent) view.Objects.Remove(id); }
        return sent;
    }

    async Task Progress(Player p, Live live)
    {
        if (live.Total == 0) return;
        var channel = PlayerOf(p);
        var view = views.GetValue(p, _ => new());
        var objective = live.Run.Current == UltimatumRun.Stage.Fighting && Active(p, live) && !live.Run.BossRound
            ? live.Run.Objective : null;
        // The 0x0164 dispatcher receives instance +8 (0x142150b72). Kind 3 writes
        // +0xd7cc there (0x142156ce0), the fraction the HUD reads at instance +0xd7d4.
        await SendChecked(p, () => channel.Send(
            InstanceHeist.HudGauge(BitConverter.SingleToUInt32Bits(objective?.Progress ?? 0), 3)));
        if (objective?.State is { Kind: UltimatumObjective.Kind.Conquer } state)
        {
            (uint X, uint Y)[] cells = [.. state.Circles.Where(c => c.Seconds < state.Target).Select(c => ((uint)c.X, (uint)c.Y))];
            if (!view.RuneArrows.SequenceEqual(cells))
            {
                await SendChecked(p, () => channel.Send(
                    InstanceUltimatum.RuneArrows(cells), $"0x02c9 UltimatumRules rune arrows ({cells.Length})"));
                view.RuneArrows = cells;
            }
        }
        else if (view.RuneArrows.Length > 0)
        {
            await SendChecked(p, () => channel.Send(
                InstanceUltimatum.RuneArrows([]), "0x02c9 UltimatumRules rune arrows cleared"));
            view.RuneArrows = [];
        }
    }

    async Task ClearRuneArrows(Player p, View view)
    {
        if (view.RuneArrowsExitCleared) return;
        await SendChecked(p, () => PlayerOf(p).Send(
            InstanceUltimatum.RuneArrows([]), "0x02c9 UltimatumRules rune arrows cleared"));
        view.RuneArrowsExitCleared = true;
        view.RuneArrows = [];
    }

    async Task PublishProgress(Player p, Live live)
    {
        foreach (var peer in Clients(p))
        {
            try
            {
                await ShowObjectives(peer, live);
                await Progress(peer, live);
            }
            catch (OutputWriteFailedException) { }
        }
    }

    /// <summary>Damage comes from a living attacker's ordinary rolled skill contact, never elapsed-time altar decay.</summary>
    public static uint AltarHit(SpawnedMonster source, MonsterAttack attack, UltimatumObjective objective, double now, Random rng)
        => AltarDamage(null, source, attack, objective, now, rng, launched: false);

    public static uint AltarHit(Player victim, SpawnedMonster source, MonsterAttack attack, UltimatumObjective objective,
        double now, Random rng) => AltarDamage(victim, source, attack, objective, now, rng, launched: false);

    static uint AltarDamage(Player? victim, SpawnedMonster source, MonsterAttack attack, UltimatumObjective objective,
        double now, Random rng, bool launched)
    {
        if (!launched && (source.Dead || source.Life == 0 || source.FlinchUntil > now || MonsterActionFactor(source, now) <= 0)
            || source.Effects[Stat.CannotDamageUltimatumAltar] != 0
            || objective.State.Kind != UltimatumObjective.Kind.Defense) return 0;
        var hit = victim is null ? MonsterTemporaryHit(source, attack, rng) : MonsterTemporaryHit(victim, source, attack, rng);
        var rolled = MonsterModHit(source, hit.Roll(rng),
            objective.State.AltarLife, objective.State.AltarMaximum, rng, out _, now: now)
            .Scale(source.Ailments.ChillDamageDealtFactor(now) * SappedDamageFactor(source, now));
        uint damage = (uint)Math.Clamp(rolled.MinTotal, 0, int.MaxValue);
        objective.Damage(damage);
        return damage;
    }

    async Task Defend(Player p, Live live, double now)
    {
        if (live.Run.Objective is not { } objective) return;
        var altar = (live.X, live.Y);
        foreach (var pair in live.Contacts.ToArray())
        {
            var hit = pair.Value; var m = hit.Monster;
            if (m.Dead || m.Life == 0 || m.ActionGeneration != hit.Generation || !live.Run.Living.Contains(pair.Key))
            { live.Contacts.Remove(pair.Key); continue; }
            if (now < hit.At) continue;
            live.Contacts.Remove(pair.Key);
            if (hit.Attack.Projectile is { } shot)
            {
                LaunchAltarProjectile(p, live, objective, pair.Key, m, hit.Attack, shot, hit.Generation, altar);
                continue;
            }
            if (Distance(m.Walk.Position(now), altar) <= hit.Attack.Range + 5)
                lock (live.Checkpoint) AltarHit(p, m, hit.Attack, objective, now, p.IncomingHitRandom);
        }
        if (objective.Destroyed) return;
        var players = Challengers(p, live).Where(peer => peer.PlayerLife > 0 && !InGracePeriod(peer)).ToArray();
        foreach (uint id in live.Run.Living)
        {
            if (!p.Area.Monsters.TryGetValue(id, out var m) || m.Dead || m.Life == 0 || m.EntranceGrace
                || m.Attack is null || m.Busy(now) || now < m.FlinchUntil || MonsterActionFactor(m, now) <= 0
                || live.Contacts.ContainsKey(id)) continue;
            var here = m.Walk.Position(now);
            var target = m.TauntedUntil > now ? players.FirstOrDefault(peer => peer.Id == m.TauntingPlayerId) : null;
            target ??= players.MinBy(peer => Distance(here, peer.Walk.Position(now)));
            bool taunted = target is not null && m.TauntedUntil > now && m.TauntingPlayerId == target.Id;
            bool playerTarget = target is not null && (taunted || m.Effects[Stat.CannotDamageUltimatumAltar] != 0
                || Distance(here, target.Walk.Position(now)) < Distance(here, altar));
            var aim = playerTarget ? target!.Walk.Position(now) : altar;
            var attack = BossKits.Choose(m, now, Distance(here, aim), a => playerTarget
                || a.ComboSteps is null && a.Use is null && a.Summon is null && a.Trap is null && a.Storm is null && a.Strike is null) ?? m.Attack;
            if (Distance(here, aim) > attack.Range + (playerTarget ? 0 : 3))
            {
                if (m.Walk.MovementBlocked(now) || now < m.Walk.ArrivesAt && m.LastTarget == aim) continue;
                double d = Distance(here, aim), fraction = Math.Max(1, attack.Range - 1) / d;
                var to = p.Layout.Near(((int)(aim.X + (here.X - aim.X) * fraction), (int)(aim.Y + (here.Y - aim.Y) * fraction)));
                m.LastTarget = aim; m.ActionGeneration++; m.Walk.Order(to.X, to.Y, now);
                await SendWorldRecord(p, id, InstanceProtocol.ActionStarted(id, here.X, here.Y, to.X, to.Y,
                    0x2909, m.NextSequence(), p.MonsterOrderFlags), "Ultimatum defender chase");
                continue;
            }
            int generation = ++m.ActionGeneration;
            BossKits.Consume(m, attack, now);
            m.Walk.StopAt(now); m.LastTarget = null;
            double seconds = MonsterBuffedSkillSeconds(m, attack, attack.Seconds) / MonsterActionFactor(m, now);
            m.BusyUntil = now + seconds;
            if (playerTarget) { _ = MonsterSwing(target!, id, m, generation, use: attack); continue; }
            live.Contacts[id] = new(m, attack, generation, now + seconds * (attack.Release?.Fraction ?? .5));
            await SendWorldRecord(p, id, InstanceProtocol.ActionStarted(id, here.X, here.Y, live.X, live.Y,
                attack.SkillId, m.NextSequence(), p.MonsterOrderFlags, targetObjectId: live.Altar), "Ultimatum altar attack");
        }
    }

    void LaunchAltarProjectile(Player p, Live live, UltimatumObjective objective, uint id, SpawnedMonster body,
        MonsterAttack attack, SkillCatalog.MonsterProjectileInfo projectile, int generation, (int X, int Y) altar)
    {
        var session = ProjectilesFor(p);
        session.Advance();
        session.Schedule(session.Runtime.Now,
            () => !stopped && ReferenceEquals(live.Run.Objective, objective) && MonsterActionCurrent(p, id, body, generation),
            () =>
            {
                var use = MonsterProjectileUse(session, id, body, attack, projectile, generation,
                    orderedAim: altar, sequence: body.Sequence);
                var offense = (HostileProjectileOffense)use.Payload!;
                var ground = offense.OnEnd;
                return use with
                {
                    Profile = projectile.Lobbed ? use.Profile : use.Profile with
                    { Range = (use.Aim - use.Origin).Length, Chain = 0, TerrainChainChance = 0 },
                    Payload = offense with { OnEnd = async at =>
                    {
                        if (ground is not null) await ground(at);
                        double radius = projectile.Lobbed ? Math.Max(1, projectile.AreaRadius > 0 ? projectile.AreaRadius : MonsterMortarRadius())
                            : Math.Max(3, projectile.CollisionRadius);
                        if (Distance(at, altar) > radius) return;
                        await SendWorldRecord(p, live.Altar, [], null, atGate: () =>
                        {
                            if (!stopped && live.Run.Current == UltimatumRun.Stage.Fighting && ReferenceEquals(live.Run.Objective, objective))
                            {
                                lock (live.Checkpoint)
                                    AltarDamage(p, body, attack, objective, AreaTime(p), p.IncomingHitRandom, launched: true);
                                Keep(p, live, defer: true);
                            }
                            return null;
                        });
                    } },
                };
            });
    }
}
