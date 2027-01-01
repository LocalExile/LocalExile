using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Modules.Deepwater;

/// <summary>The room traps of a run: Hazardous Depths' sea mines and barnacles (<c>sand_hazardboat_01.arm</c> places a
/// server-only <c>SeamineTrapPlacementController</c> or <c>BarnacleTrapPlacementController</c> for each). GGG's
/// <c>DeepwaterSeamineTrap</c> and <c>DeepwaterBarnacleTrap</c> carry Life and Actor components no writer here has, so
/// their art is drawn as an effect and the server plays its clips and lands its hit. Client values: the hits
/// (<c>GSSeamineTrapExplode</c> 40% fire, <c>GSBarnacleTrapChomp</c> 30% cold, at the run's level), their radius
/// (GeometryAttack of the effect), the clips (rig.ast order) and contacts (the mine's <c>arming</c> 2 s, then
/// <c>detonate</c> 0.539 s, chained by its .ot; the barnacle's <c>attack_01</c> 0.293 s), the barnacle's 1 s cast time
/// and the scales (the .ots' <c>Random( 2.0, 2.3 )</c> and <c>Random( 0.6, 0.9 )</c>). G: a player sets one off at its
/// hit radius (no client file holds a trigger radius), the barnacle bites again as soon as its cast time is over, a
/// mine goes when its detonate clip ends, and the trap stands where the controller's blocking barnacle was.</summary>
internal static class DeepwaterTraps
{
    const string Objects = "Metadata/Terrain/Leagues/Deepwater/Objects/";
    public const string MineController = Objects + "SeamineTrapPlacementController";
    public const string BarnacleController = Objects + "BarnacleTrapPlacementController";
    const uint ArmingClip = 0, DetonateClip = 1, ChompClip = 0;
    const double ArmingSeconds = 2.0, ContactSeconds = 0.5393, DetonateSeconds = 1.333;
    const double ChompContactSeconds = 0.2929, ChompSeconds = 1.0;
    const ushort SkillId = 0x4000;

    public sealed record Kind(string Name, string Controller, string Art, string Effect,
        DamageType Element, uint Conversion,
        float Scale);

    static readonly Kind Mine = new("Sea Mine", MineController, Objects + "Deepwaterminebombdetonate.ao",
        "GSSeamineTrapExplode", DamageType.Fire, Stat.SkillPhysicalDamagePctToConvertToFire, 2.0f);

    static readonly Kind Barnacle = new("Barnacle", BarnacleController,
        "Metadata/Terrain/Leagues/Deepwater/GiantBarnacles/GiantBarnaclesTrapBlocking01.ao",
        "GSBarnacleTrapChomp", DamageType.Cold, Stat.SkillPhysicalDamagePctToConvertToCold, 0.6f);

    /// <summary>A trap of the run: its place, its object, whether a mine went off and when a barnacle bites
    /// again.</summary>
    public sealed class Trap
    {
        public required Kind Kind { get; init; }
        public required int X { get; init; }
        public required int Y { get; init; }
        public required uint Id { get; init; }
        public required float Scale { get; init; }
        public float Rotation { get; init; }
        public required double Radius { get; init; }
        public bool Triggered, Gone;
        public double ReadyAt;
    }

    // A spent mine stays spent for the instance, across a module reload.
    static string Spent(Trap t) => $"Deepwater.trap.{t.X}.{t.Y}";

    public static void Plan(Player player, DeepwaterRun run)
    {
        var random = new Random(AreaPopulation.PopulationSeed(player.Layout.Hash, player.Seed) ^ 0x54524150);
        var traps = new List<Trap>();
        foreach (var o in player.Layout.Level?.RoomObjects ?? [])
        {
            var kind = o.Type == Mine.Controller ? Mine : o.Type == Barnacle.Controller ? Barnacle : null;
            if (kind is null || run.Board.CellAt((o.X, o.Y)) is null
                || Radius(player, kind) is not { } radius) continue;
            var trap = new Trap
            {
                Kind = kind, X = o.X, Y = o.Y, Rotation = o.Rotation,
                Scale = kind.Scale + 0.3f * random.NextSingle(), Radius = radius, Id = player.TakeObjectId(),
            };
            if (kind == Mine && player.Instance.HasState(Spent(trap))) trap.Triggered = trap.Gone = true;
            traps.Add(trap);
        }
        lock (run.Gate) run.Traps.AddRange(traps);
    }

    public static async Task Show(Player player, DeepwaterRun run)
    {
        Trap[] traps;
        lock (run.Gate) traps = [.. run.Traps];
        foreach (var trap in traps)
        {
            if (trap.Gone) continue;
            var blob = new EffectObject(trap.X, trap.Y, trap.Kind.Art)
                { Rotation = trap.Rotation, Scale = trap.Scale }.Blob();
            if (!await global::Game.SendWorldCreate(player, trap.Id, InstanceEntities.CreateObject(trap.Id,
                    InstanceEntities.ObjectTypeHash(EffectObject.TypePath), blob),
                    $"0x02bb Allflame {trap.Kind.Name} 0x{trap.Id:x} at ({trap.X}, {trap.Y})")) continue;
            // A removal during the create found no view of this player's yet, so it is sent here.
            if (trap.Gone) await global::Game.SendWorldRemoval(player, trap.Id, null);
            else await global::Game.SendWorldRecord(player, trap.Id, InstanceProtocol.EnterWakeZone(trap.Id), null);
        }
    }

    /// <summary>Each tick of a run: a living, unpaused member within a trap's radius sets it off (a paused one
    /// takes no hit, so a mine would be spent on nothing). A walk over the run's few traps (none outside
    /// Hazardous Depths) with no allocation until one goes off.</summary>
    public static Task Tick(IModuleContext module, Player player, DeepwaterRun run)
    {
        if (run.Traps.Count == 0 || run.Failed || run.Phase == DeepwaterRun.RunPhase.Ended
            || player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.Paused
                || InGracePeriod(player)) return Task.CompletedTask;
        double now = AreaTime(player);
        var at = player.Walk.Position(now);
        Trap? due = null;
        lock (run.Gate)
            foreach (var trap in run.Traps)
                if (Within(at, trap) && (trap.Kind == Mine
                        ? !trap.Triggered && player.Instance.SetState(Spent(trap))
                        : now >= trap.ReadyAt))
                {
                    trap.Triggered = true;
                    trap.ReadyAt = now + ChompSeconds;
                    due = trap;
                    break;
                }
        // Its own method: a lambda capturing a parameter here would allocate on every tick.
        return due is null ? Task.CompletedTask : SetOff(module, player, run, due, now);
    }

    // Each step is scheduled before the current one sends anything, so a failed send cannot leave a mine standing.
    static async Task SetOff(IModuleContext module, Player player, DeepwaterRun run, Trap due, double now)
    {
        if (due.Kind == Barnacle)
        {
            run.After(now + ChompContactSeconds, landing => Explode(module, landing, run, due));
            await Play(module, player, due, ChompClip);
            return;
        }
        // Only a mine: a barnacle bites every second while stood in.
        module.Log($"{CharacterName(player)}: Allflame {due.Kind.Name} at ({due.X}, {due.Y}) set off");
        run.After(now + ArmingSeconds, async ticking =>
        {
            // The mine is spent already: a run that ended meanwhile takes it without its blast.
            if (Over(run)) { await Remove(module, ticking, due); return; }
            run.After(AreaTime(ticking) + ContactSeconds, async landing =>
            {
                run.After(AreaTime(landing) + DetonateSeconds - ContactSeconds, last => Remove(module, last, due));
                await Explode(module, landing, run, due);
            });
            await Play(module, ticking, due, DetonateClip);
        });
        await Play(module, player, due, ArmingClip);
    }

    // Also after the run ended: a death to the mine itself fails a run, and the dead player still holds the object.
    static Task Remove(IModuleContext module, Player player, Trap trap)
    {
        trap.Gone = true;
        return ToMembers(module, player, trap, "removal",
            member => global::Game.SendWorldRemoval(member, trap.Id, null));
    }

    static Task Play(IModuleContext module, Player player, Trap trap, uint clip) =>
        ToMembers(module, player, trap, "clip", member => global::Game.SendWorldRecord(member, trap.Id,
            InstanceProtocol.AnimationUpdate(trap.Id, 0, clip, 1),
                $"0x01b2 Allflame {trap.Kind.Name} 0x{trap.Id:x} clip {clip}"));

    // Each member has its own object of the trap (Show runs in that member's view), so a record about it goes to each
    // who holds one, under that view; one still entering has none yet.
    static Task ToMembers(IModuleContext module, Player player, Trap trap, string step, Func<Player, Task> send) =>
        DeepwaterLoot.SendOwn(DeepwaterLoot.Members(player).ToArray(),
            member => member.Area.Delta.ViewerOf(trap.Id, member) is not null,
            $"{trap.Kind.Name} {step}", module.Log, send);

    static bool Over(DeepwaterRun run) => run.Failed || run.Phase == DeepwaterRun.RunPhase.Ended;

    static bool Within((int X, int Y) at, Trap trap)
    {
        double x = at.X - trap.X, y = at.Y - trap.Y;
        return x * x + y * y <= trap.Radius * trap.Radius;
    }

    // GeometryAttack's circle radius (__col6) of the effect's behaviour variation, as a Heist landmine's.
    static double? Radius(Player player, Kind kind)
    {
        var catalog = SkillsFor(player);
        int effect = catalog.EffectRow(kind.Effect);
        if (effect < 0) return null;
        return ClientTables.Table("GeometryAttack").By("Id")[catalog.BehaviourVariation(effect)]
            .Select(r => (double?)r.Int("__col6")).FirstOrDefault();
    }

    static async Task Explode(IModuleContext module, Player player, DeepwaterRun run, Trap trap)
    {
        var catalog = SkillsFor(player);
        int effect = catalog.EffectRow(trap.Kind.Effect);
        if (effect < 0 || Over(run)) return;
        byte level = (byte)Math.Clamp(run.Level, 1, 100);
        var native = GolemData.Skill(catalog, effect, level);
        int Get(uint stat) => native.Stats.GetValueOrDefault(stat);
        var damage = DamagePacket.Of(DamageType.Physical, Get(Stat.SpellMinimumBasePhysicalDamage),
            Get(Stat.SpellMaximumBasePhysicalDamage))
            .Scale(native.Multiplier)
            .Convert(new DamageConversion().AddSkill(DamageType.Physical, trap.Kind.Element,
                Get(trap.Kind.Conversion)));
        var attack = new MonsterAttack(SkillId, 1, trap.Radius, damage)
            { Spell = true, Scripted = true, Effect = effect };
        var source = new SpawnedMonster(trap.Kind.Name, new(trap.X, trap.Y, 0), 0, 0, 1)
        {
            ObjectId = trap.Id, Level = level, Hostile = true, NoRewards = true, Life = 1,
        };
        // monster_penalty_against_minions_damage_+%_final_vs_player_minions, the effect's own.
        double minions = Math.Max(0, 1 +
            Get(Stat.MonsterPenaltyAgainstMinionsDamagePlusPctFinalVsPlayerMinions) / 100d);
        var instance = player.Instance;
        foreach (var member in DeepwaterLoot.Members(player))
            try
            {
                await ArenaHazards.Hit(member, trap.Id, source, attack, pos => Within(pos, trap),
                    () => !Over(run) && ReferenceEquals(member.Instance, instance), minions, actorSource: false);
            }
            catch (Exception ex) when (DeepwaterExtraction.IsDisconnect(ex, member))
            { module.Log($"{CharacterName(member)}: Allflame {trap.Kind.Name} hit failed: {ex.Message}"); }
    }
}
