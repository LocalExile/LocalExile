using System.Runtime.CompilerServices;
using GameServer.Modding;

/// <summary>
/// The game's systems in an area's own world (World): added when the area starts (GameEvents.AreaStarted), or when the
/// game module loads while areas run, with the module's lifetime as their source, and dropped from every area at its next
/// frame when the module unloads. Each system is a function of the area, run in the area's frame.
/// </summary>
public static class AreaSetup
{
    public static void Load(IModuleContext module)
    {
        var source = module.Lifetime;
        GameEvents.AreaStarted.Add(module.Manifest.Id, (area, player) => Start(area, player, source));
        AreaFrames.RefreshModuleRules(module.Manifest.Id);
        module.Lifetime.Own(new Removal(source));
    }

    static void Start(World area, Player player, IModuleLifetime source)
    {
        // A reload reaches an area that already has this module's ticks from an earlier start.
        if (area.HasTicksFrom(source)) return;
        // Unload either sees this area and schedules its removal, or stops this generation before it installs.
        lock (Running)
        {
            if (!source.IsActive) return;
            Running.AddOrUpdate(area, source);
        }
        // Register all static AreaTransition entities from the layout into World.EntityManager.
        foreach (var (tid, t) in player.Layout.AreaTransitions)
            area.RegisterWorldObject(tid, t.GridX, t.GridY, SpatialGrid.RankStatic, t.Type,
                new AreaTransitionComponent(t.DestinationHash16), new MinimapIconComponent("AreaTransition"));
        MonsterRegeneration.Start(area, player, source);
        Game.StartMonsterDamageOverTime(area, player, source);
        area.Effects.Add(new WorldTickEffect(area, Game.AdvanceScorchingRays, source, "ScorchingRays"));
        area.Effects.Add(new WorldTickEffect(area, Game.ProjectileSession.AdvanceAreaDamageGrounds, source, "DamageGrounds"));
        Game.StartMonsterAilments(area, player, source);
        Game.StartMonsterAi(area, player, source);
        Game.StartMonsterContacts(area, player, source);
        Game.StartStats(area, player, source);
        // The area's walkers, once a frame for everyone (AreaMovement); whoever needs them current between frames steps
        // them to its time first, and this pass then has nothing left to do. The zones' membership follows.
        var frames = player.Frames;
        area.AddTick("movement", WorldTickStage.PostEntities, a =>
        {
            var players = frames.Players();
            if (players.Length == 0) return;
            bool moved;
            if (Game.AreaSteps(players[0]))
            {
                Game.StepAreaWalkers(players[0], a.Time);
                moved = Game.PlaceWalkers(players, a.Time, a.SpatialGrid) | a.AnyPositionedMoved;
            }
            else
            {
                // PositionedComponent.Update(dt) already updated awake entities' SpatialGrid slots natively in World.Step!
                moved = a.SpatialGrid.EndPass() | a.AnyPositionedMoved;
            }
            Game.AdvanceBrineGround(a, players);
            // Who is inside each zone (auras, grounds, burning radii) follows the walkers' moves.
            a.Proximity.Update(moved);
            if (moved) foreach (var p in players) Game.PresentNearby(p);
        }, order: 10, source: source);
        // The area's wake zone (SharedMonsters.cs): every half second, as GGG checks it.
        area.AddTick("wake zone", WorldTickStage.PostEntities, _ =>
        {
            if (frames.View is { } view) Game.StepAreaWake(view);
        }, order: 11, every: 15, source: source);
        Console.WriteLine($"[area] {player.Layout.Id}: {area.CountTicksFrom(source)} native tick(s) in World");
    }

    // The areas that run the game's systems, with the rules (module lifetime) that started them there.
    static readonly ConditionalWeakTable<World, object> Running = new();

    /// <summary>Whether this connection's area runs the game's systems of the rules loaded now: the loops they replace
    /// (each connection's AI, its tick's monster damage over time, ...) then leave that work to the area.</summary>
    public static bool Runs(Player player) =>
        player.Instance is not null && player.Frames.Running && player.Frames.Area is { } area
        && Running.TryGetValue(area, out var source) && ReferenceEquals(source, Game.CombatLifetime);

    sealed class WorldTickEffect(World world, Action<World> run, object source, string label) : ITimedEffect
    {
        public bool Active => true;
        public bool Dead => false;
        public object? Source => source;
        public string? Label => label;
        public void Update(float dt) => run(world);
    }

    sealed class Removal(IModuleLifetime source) : IDisposable
    {
        public void Dispose()
        {
            lock (Running)
                foreach (var (area, installed) in Running)
                    if (ReferenceEquals(installed, source))
                    {
                        Running.Remove(area);
                        area.Defer(a => a.Drop(source));
                    }
        }
    }
}
