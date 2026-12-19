/// <summary>
/// 1:1 port of Path of Exile's static component registry (<c>0x142fe6f10</c>, <c>Agents/docs/re/components.md</c>):
/// maps every native <see cref="ComponentId"/> (<c>0..47</c> + server <see cref="ComponentId.MonsterAi"/>)
/// to its exact native name and default component factory.
/// </summary>
public static class ComponentRegistry
{
    public sealed record Entry(ComponentId Id, string Name, Func<Component>? Factory);

    static readonly Entry?[] ById = BuildById();
    static readonly Dictionary<string, Entry> ByName = BuildByName();

    static Entry?[] BuildById()
    {
        var table = new Entry?[(int)ComponentId.Count];
        void Reg(ComponentId id, string name, Func<Component>? factory) =>
            table[(int)id] = new Entry(id, name, factory);

        Reg(ComponentId.Cart, "Cart", static () => new CartComponent());
        Reg(ComponentId.Sector, "Sector", static () => new SectorComponent());
        Reg(ComponentId.SectorEvents, "SectorEvents", static () => new SectorEventsComponent());
        Reg(ComponentId.BeamController, "BeamController", static () => new BeamControllerComponent());
        Reg(ComponentId.Magnetic, "Magnetic", static () => new MagneticComponent());
        Reg(ComponentId.Animated, "Animated", static () => new AnimatedComponent());
        Reg(ComponentId.DelveLight, "DelveLight", static () => new DelveLightComponent());
        Reg(ComponentId.DelveNode, "DelveNode", static () => new DelveNodeComponent());
        Reg(ComponentId.AreaTransition, "AreaTransition", static () => new AreaTransitionComponent(0));
        Reg(ComponentId.Chest, "Chest", static () => new ChestComponent(""));
        Reg(ComponentId.Inventories, "Inventories", static () => new InventoriesComponent());
        Reg(ComponentId.Life, "Life", static () => new LifeComponent());
        Reg(ComponentId.Buffs, "Buffs", static () => new BuffsComponent());
        Reg(ComponentId.ObjectMagicProperties, "ObjectMagicProperties", static () => new ObjectMagicPropertiesComponent());
        Reg(ComponentId.Pathfinding, "Pathfinding", static () => new PathfindingComponent());
        Reg(ComponentId.Movement, "Movement", static () => new MovementComponent());
        Reg(ComponentId.Player, "Player", null);
        Reg(ComponentId.DiesAfterTime, "DiesAfterTime", static () => new DiesAfterTimeComponent(0f));
        Reg(ComponentId.Positioned, "Positioned", static () => new PositionedComponent());
        Reg(ComponentId.Stats, "Stats", static () => new StatsComponent());
        Reg(ComponentId.WorldItem, "WorldItem", null);
        Reg(ComponentId.NPC, "NPC", null);
        Reg(ComponentId.LimitedLifespan, "LimitedLifespan", static () => new LimitedLifespanComponent(float.PositiveInfinity));
        Reg(ComponentId.Transitionable, "Transitionable", static () => new TransitionableComponent());
        Reg(ComponentId.BaseEvents, "BaseEvents", static () => new BaseEventsComponent());
        Reg(ComponentId.TriggerableBlockage, "TriggerableBlockage", static () => new TriggerableBlockageComponent());
        Reg(ComponentId.Monster, "Monster", null);
        Reg(ComponentId.Projectile, "Projectile", null);
        Reg(ComponentId.Portal, "Portal", static () => new PortalComponent(""));
        Reg(ComponentId.Shrine, "Shrine", static () => new ShrineComponent(0));
        Reg(ComponentId.MinimapIcon, "MinimapIcon", static () => new MinimapIconComponent(""));
        Reg(ComponentId.HideoutDoodad, "HideoutDoodad", null);
        Reg(ComponentId.Pointer, "Pointer", static () => new PointerComponent());
        Reg(ComponentId.Beam, "Beam", static () => new BeamComponent());
        Reg(ComponentId.GroundEffect, "GroundEffect", static () => new GroundEffectComponent(0, 0f, 0f));
        Reg(ComponentId.Actor, "Actor", static () => new ActorComponent());
        Reg(ComponentId.LabyrinthTrigger, "LabyrinthTrigger", static () => new LabyrinthTriggerComponent());
        Reg(ComponentId.Monolith, "Monolith", static () => new MonolithComponent());
        Reg(ComponentId.PetAi, "PetAi", static () => new PetAiComponent(0));
        Reg(ComponentId.Preload, "Preload", static () => new PreloadComponent());
        Reg(ComponentId.BlightTower, "BlightTower", static () => new BlightTowerComponent());
        Reg(ComponentId.PlayerClass, "PlayerClass", static () => new PlayerClassComponent());
        Reg(ComponentId.ProximityTrigger, "ProximityTrigger", null);
        Reg(ComponentId.HarvestWorldObject, "HarvestWorldObject", static () => new HarvestWorldObjectComponent());
        Reg(ComponentId.HeistRewardDisplay, "HeistRewardDisplay", static () => new HeistRewardDisplayComponent());
        Reg(ComponentId.ItemDisplayCase, "ItemDisplayCase", static () => new ItemDisplayCaseComponent());
        Reg(ComponentId.Mercenary, "Mercenary", static () => new MercenaryComponent());
        Reg(ComponentId.MonsterAi, "MonsterAi", static () => new MonsterAiComponent());
        return table;
    }

    static Dictionary<string, Entry> BuildByName()
    {
        var map = new Dictionary<string, Entry>(StringComparer.Ordinal);
        for (int i = 0; i < ById.Length; i++)
            if (ById[i] is { } e) map[e.Name] = e;
        return map;
    }

    public static string? NameOf(ComponentId id) =>
        (uint)id < (uint)ById.Length ? ById[(int)id]?.Name : null;

    public static bool TryResolve(string name, out ComponentId id)
    {
        if (ByName.TryGetValue(name, out var e)) { id = e.Id; return true; }
        id = default;
        return false;
    }

    public static Component? CreateDefault(ComponentId id) =>
        (uint)id < (uint)ById.Length ? ById[(int)id]?.Factory?.Invoke() : null;
}
