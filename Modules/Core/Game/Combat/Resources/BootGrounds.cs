using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    static readonly RuleTable<ActiveCompanion, HashSet<SpawnedMonster>> CompanionScorchContacts = new();
    static readonly RuleTable<GolemState.Golem, HashSet<SpawnedMonster>> GuardianScorchContacts = new();

    public static void ClearCompanionBootEffectsLocked(ActiveCompanion companion)
    {
        if (CompanionScorchContacts.TryGetValue(companion, out var previous))
        {
            int kind = (int)AlternateKind.Scorch;
            foreach (var monster in previous)
                monster.RuleAilments.Release(kind, companion.EntityId, monster.ActiveArea?.Time ?? double.NaN);
            CompanionScorchContacts.Remove(companion);
        }
        CompanionBootTrails.Remove(companion);
        CompanionDeathWalkSteps.Remove(companion);
    }

    public static void ClearGuardianBootEffectsLocked(GolemState.Golem guardian)
    {
        if (GuardianScorchContacts.TryGetValue(guardian, out var previous))
        {
            int kind = (int)AlternateKind.Scorch;
            foreach (var monster in previous)
                monster.RuleAilments.Release(kind, guardian.Id, monster.ActiveArea?.Time ?? double.NaN);
            GuardianScorchContacts.Remove(guardian);
        }
        GuardianBootTrails.Remove(guardian);
    }

    public static void TickGuardianBootScorchLocked(Player player, GolemState.Golem guardian, double now)
    {
        if (guardian.Definition.Kind != "AnimatedGuardian") return;
        GuardianScorchContacts.TryGetValue(guardian, out var previous);
        var monster = guardian.Monster;
        bool active = !monster.Dead && monster.Life > 0
            && guardian.Equipment.GetValueOrDefault(PlayerInventories.Boots) is { } boots
            && ItemModStats.LocalAuraParameter(boots, ItemsFor(player).Mods, LegacyOfFuryBuffTemplate,
                Stat.LocalDisplayNearbyEnemiesScorched) != 0;
        if (!active && previous is null) return;
        var nearby = RefreshNearbyBootScorchLocked(player, guardian.Id, monster.Walk.Position(now), now,
            active ? monster.Effects.Stats : null, previous);
        if (nearby.Count == 0) GuardianScorchContacts.Remove(guardian);
        else GuardianScorchContacts.AddOrUpdate(guardian, nearby);
    }

    public static void TickCompanionBootScorchLocked(Player player, ActiveCompanion companion, double now)
    {
        CompanionScorchContacts.TryGetValue(companion, out var previous);
        var monster = companion.Monster;
        bool active = !monster.Dead && monster.Life > 0 && monster.Effects[Stat.LocalDisplayNearbyEnemiesScorched] != 0;
        if (!active && previous is null) return;
        var nearby = RefreshNearbyBootScorchLocked(player, companion.EntityId, monster.Walk.Position(now), now,
            active ? monster.Effects.Stats : null, previous);
        if (nearby.Count == 0) CompanionScorchContacts.Remove(companion);
        else CompanionScorchContacts.AddOrUpdate(companion, nearby);
    }

    static HashSet<SpawnedMonster> RefreshNearbyBootScorchLocked(Player player, uint source, (int X, int Y) at, double now,
        IReadOnlyDictionary<uint, int>? stats, HashSet<SpawnedMonster>? previous)
    {
        int kind = (int)AlternateKind.Scorch;
        HashSet<SpawnedMonster> nearby = [];
        if (stats is not null)
        {
            const int radius = 30;
            var ailment = AlternateAilmentOf(AlternateKind.Scorch);
            if (!CannotInflictAlternate(ailment, stats.GetValueOrDefault))
                foreach (var (_, monster) in player.Area.MonstersNear(at, radius))
                {
                    if (monster is not { Hostile: true, Dead: false, Life: > 0, EntranceGrace: false }
                        || Dist(at, monster.Walk.Position(now)) > radius) continue;
                    int Target(uint stat) => monster.Effects[stat];
                    if (AlternateImmune(ailment, Target)) continue;
                    double magnitude = Math.Min(ailment.Cap,
                        Math.Floor(ailment.WithoutHit * AlternateEffectModifier(ailment, stats.GetValueOrDefault, Target)));
                    if (magnitude <= 0) continue;
                    // The deadline also removes the effect if the source disconnects and stops ticking.
                    monster.RuleAilments.Hold(kind, source, now, now + .5, magnitude);
                    nearby.Add(monster);
                }
        }
        if (previous is not null)
            foreach (var monster in previous)
                if (!nearby.Contains(monster)) monster.RuleAilments.Release(kind, source, now);
        return nearby;
    }

    static readonly (uint Duration, AlternateKind? Ailment, string Ground)[] BootGroundKinds =
    [
        (Stat.BootsImplicitGroundScorchedDurationMs, AlternateKind.Scorch, "Scorch"),
        (Stat.BootsImplicitGroundBrittleDurationMs, AlternateKind.Brittle, "Brittle"),
        (Stat.BootsImplicitGroundSappingDurationMs, AlternateKind.Sap, "Sapping"),
        (Stat.WakeOfDestructionGroundLightningDurationMs, null, "Lightning"),
    ];

    sealed class BootTrail
    {
        public int Epoch;
        public (int X, int Y)? Last;
        public double Next;
    }

    sealed record BootGround(uint Object, uint Owner, AlternateAilment? Ailment, (int X, int Y) At, double Radius,
        double Until, double SourceEffect, IReadOnlyDictionary<uint, int>? ShockStats)
    {
        public readonly HashSet<SpawnedMonster> Contacts = [];
        public ulong AuraSource => (1UL << 32) | Object;

        public void Release(SpawnedMonster monster, double now)
        {
            if (Ailment is { } ailment) monster.RuleAilments.Release((int)ailment.Kind, Object, now);
            else monster.Ailments.RemoveAura(MonsterElementalAilments.Kind.Shock, AuraSource, now);
        }
    }

    static readonly RuleTable<Player, BootTrail> BootTrails = new();
    static readonly RuleTable<GameArea, List<BootGround>> BootGrounds = new();

    static readonly RuleTable<Player, HashSet<SpawnedMonster>> NearbyScorchContacts = new();

    const int LegacyOfFuryBuffTemplate = 471;

    static void TickNearbyBootScorchLocked(Player player, double now)
    {
        NearbyScorchContacts.TryGetValue(player, out var previous);
        var boots = ItemsOf(player).EquipmentSnapshot().FirstOrDefault(entry => entry.Row == PlayerInventories.Boots).Item;
        bool active = player.PlayerLife > 0 && !player.Closed && !player.LeavingArea
            && boots is not null && !IsInactive(player, boots.Id)
            && ItemModStats.LocalAuraParameter(boots.Item, ItemsFor(player).Mods, LegacyOfFuryBuffTemplate,
                Stat.LocalDisplayNearbyEnemiesScorched) != 0;
        if (!active && previous is null) return;

        int kind = (int)AlternateKind.Scorch;
        HashSet<SpawnedMonster> nearby = [];
        if (active)
        {
            const int radius = 30;
            var at = player.Walk.Position(now);
            var ailment = AlternateAilmentOf(AlternateKind.Scorch);
            var stats = CharacterPlayerStats(player);
            if (!CannotInflictAlternate(ailment, stats.GetValueOrDefault))
                foreach (var (_, monster) in player.Area.MonstersNear(at, radius))
                {
                    if (monster is not { Hostile: true, Dead: false, Life: > 0, EntranceGrace: false }
                        || Dist(at, monster.Walk.Position(now)) > radius) continue;
                    int Target(uint stat) => monster.Effects[stat];
                    if (AlternateImmune(ailment, Target)) continue;
                    double magnitude = Math.Min(ailment.Cap,
                        Math.Floor(ailment.WithoutHit * AlternateEffectModifier(ailment, stats.GetValueOrDefault, Target)));
                    if (magnitude <= 0) continue;
                    // The deadline also removes the effect if the source disconnects and stops ticking.
                    monster.RuleAilments.Hold(kind, player.Id, now, now + .5, magnitude);
                    nearby.Add(monster);
                }
        }
        if (previous is not null)
            foreach (var monster in previous)
                if (!nearby.Contains(monster)) monster.RuleAilments.Release(kind, player.Id, now);
        if (nearby.Count == 0) NearbyScorchContacts.Remove(player);
        else NearbyScorchContacts.AddOrUpdate(player, nearby);
    }

    static void LeaveBootGroundsLocked(Player player, double now)
    {
        if (player.PlayerLife == 0 || !player.Walk.Moving(now) || InGracePeriod(player))
        {
            if (BootTrails.TryGetValue(player, out var stopped)) stopped.Last = null;
            return;
        }
        var trail = BootTrails.GetValue(player, _ => new());
        var at = player.Walk.Position(now);
        if (trail.Epoch != player.ProjectileEpoch || trail.Last is null)
        {
            trail.Epoch = player.ProjectileEpoch;
            trail.Last = at;
            trail.Next = now;
            return;
        }
        if (now < trail.Next || trail.Last == at) return;
        trail.Last = at;
        trail.Next = now + .25;

        var cached = PlayerStatValues(player);
        bool any = false;
        foreach (var (duration, _, _) in BootGroundKinds)
            if (cached.GetValueOrDefault(duration) > 0) { any = true; break; }
        if (!any) return;
        var stats = CharacterPlayerStats(player);
        int Read(uint stat) => stats.GetValueOrDefault(stat);
        foreach (var (duration, kind, name) in BootGroundKinds)
        {
            int ms = Read(duration);
            if (ms <= 0) continue;
            var ailment = kind is AlternateKind alternate ? AlternateAilmentOf(alternate) : null;
            if (ailment is { } source ? CannotInflictAlternate(source, Read)
                : MonsterElementalAilments.CannotInflict("shock", Read)) continue;
            double effect = ailment is null ? 1 : AlternateEffectModifier(ailment, Read, static _ => 0);
            AddBootGroundLocked(player, player.Id, at, now, name, ms, ailment, effect, stats);
        }
    }

    static readonly RuleTable<ActiveCompanion, BootTrail> CompanionBootTrails = new();
    static readonly RuleTable<GolemState.Golem, BootTrail> GuardianBootTrails = new();

    public static void LeaveGuardianBootGroundLocked(Player player, GolemState.Golem guardian, double now)
    {
        if (guardian.Definition.Kind != "AnimatedGuardian") return;
        var monster = guardian.Monster;
        var stats = monster.Effects.Stats;
        int Read(uint stat) => stats.GetValueOrDefault(stat);
        bool any = false;
        foreach (var (duration, _, _) in BootGroundKinds)
            if (Read(duration) > 0) { any = true; break; }
        if (!monster.Walk.Moving(now) || !any)
        {
            GuardianBootTrails.Remove(guardian);
            return;
        }
        var trail = GuardianBootTrails.GetValue(guardian, _ => new());
        var at = monster.Walk.Position(now);
        int teleports = monster.Walk.ObserveTravel(now).Teleports;
        if (trail.Last is null || trail.Epoch != teleports)
        {
            trail.Epoch = teleports;
            trail.Last = at;
            return;
        }
        if (now < trail.Next || at == trail.Last) return;
        trail.Last = at;
        trail.Next = now + .25;
        foreach (var (duration, kind, name) in BootGroundKinds)
        {
            int ms = Read(duration);
            if (ms <= 0) continue;
            var ailment = kind is AlternateKind alternate ? AlternateAilmentOf(alternate) : null;
            if (ailment is { } source ? CannotInflictAlternate(source, Read)
                : MonsterElementalAilments.CannotInflict("shock", Read)) continue;
            double effect = ailment is null ? 1 : AlternateEffectModifier(ailment, Read, static _ => 0);
            AddBootGroundLocked(player, guardian.Id, at, now, name, ms, ailment, effect, stats);
        }
    }

    public static void LeaveCompanionBootGroundLocked(Player player, ActiveCompanion companion, double now)
    {
        var monster = companion.Monster;
        var stats = monster.Effects.Stats;
        int Read(uint stat) => stats.GetValueOrDefault(stat);
        bool any = false;
        foreach (var (duration, _, _) in BootGroundKinds)
            if (Read(duration) > 0) { any = true; break; }
        if (!monster.Walk.Moving(now) || !any)
        {
            CompanionBootTrails.Remove(companion);
            return;
        }
        var trail = CompanionBootTrails.GetValue(companion, _ => new());
        var at = monster.Walk.Position(now);
        int teleports = monster.Walk.ObserveTravel(now).Teleports;
        if (trail.Last is null || trail.Epoch != teleports)
        {
            trail.Epoch = teleports;
            trail.Last = at;
            return;
        }
        if (now < trail.Next || at == trail.Last) return;
        trail.Last = at;
        trail.Next = now + .25;
        foreach (var (duration, kind, name) in BootGroundKinds)
        {
            int ms = Read(duration);
            if (ms <= 0) continue;
            var ailment = kind is AlternateKind alternate ? AlternateAilmentOf(alternate) : null;
            if (ailment is { } source ? CannotInflictAlternate(source, Read)
                : MonsterElementalAilments.CannotInflict("shock", Read)) continue;
            double effect = ailment is null ? 1 : AlternateEffectModifier(ailment, Read, static _ => 0);
            AddBootGroundLocked(player, companion.EntityId, at, now, name, ms, ailment, effect, stats);
        }
    }

    static void AddBootGroundLocked(Player player, uint source, (int X, int Y) at, double now, string name,
        int ms, AlternateAilment? ailment, double effect, IReadOnlyDictionary<uint, int> stats)
    {
        if (GroundKindOf(name) is not { ArtCells: > 0 } ground) return;
        double seconds = ms / 1000d;
        uint id = player.TakeObjectId();
        BootGrounds.GetValue(player.Area, _ => []).Add(new(id, source, ailment, at, ground.ArtCells,
            now + seconds, effect, ailment is null ? stats : null));
        var art = new GroundEffectObject(at.X, at.Y, ground.ArtRow, ground.Art, (float)seconds) { Team = 0 };
        player.Minions.OutputQueue.Add(new(InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath),
            art.Blob()), null, WorldId: id, CreatesObject: true));
        player.Minions.OutputQueue.Add(new(InstanceProtocol.EnterWakeZone(id), null, WorldId: id));
    }

    static void TickBootGroundsLocked(Player player, double now)
    {
        if (!BootGrounds.TryGetValue(player.Area, out var grounds)) return;
        for (int i = grounds.Count - 1; i >= 0; i--)
        {
            var ground = grounds[i];
            if (now >= ground.Until)
            {
                foreach (var monster in ground.Contacts) ground.Release(monster, now);
                player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(ground.Object), null,
                    WorldId: ground.Object, RemovesObject: true));
                grounds.RemoveAt(i);
                continue;
            }

            HashSet<SpawnedMonster> standing = [];
            foreach (var (_, monster) in player.Area.MonstersNear(ground.At, ground.Radius))
            {
                if (monster is not { Hostile: true, Dead: false, Life: > 0, EntranceGrace: false }
                    || Dist(ground.At, monster.Walk.Position(now)) > ground.Radius) continue;
                int Target(uint stat) => monster.Effects[stat];
                if (ground.Ailment is { } ailment)
                {
                    if (AlternateImmune(ailment, Target)) continue;
                    int magnitude = (int)Math.Min(ailment.Cap,
                        Math.Floor(ailment.WithoutHit * ground.SourceEffect * AlternateEffectOnSelf(ailment, Target)));
                    monster.RuleAilments.Hold((int)ailment.Kind, ground.Object, now, ground.Until, magnitude, ground.Owner);
                }
                else if (ground.ShockStats is { } shockStats)
                    monster.Ailments.KeepGroundAura(MonsterElementalAilments.Kind.Shock, ground.AuraSource,
                        ground.Until, now, shockStats.GetValueOrDefault, Target, ground.Owner,
                        MonsterShockRules(shockStats.GetValueOrDefault));
                standing.Add(monster);
            }
            foreach (var monster in ground.Contacts)
                if (!standing.Contains(monster)) ground.Release(monster, now);
            ground.Contacts.Clear();
            ground.Contacts.UnionWith(standing);
        }
    }
}
