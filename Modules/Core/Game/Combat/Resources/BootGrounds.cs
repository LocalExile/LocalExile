using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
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

        public void Release(SpawnedMonster monster)
        {
            if (Ailment is { } ailment) monster.RuleAilments.Release((int)ailment.Kind, Object);
            else monster.Ailments.RemoveAura(MonsterElementalAilments.Kind.Shock, AuraSource);
        }
    }

    static readonly RuleTable<Player, BootTrail> BootTrails = new();
    static readonly RuleTable<GameArea, List<BootGround>> BootGrounds = new();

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

        var boots = ItemsOf(player).Items(PlayerInventories.Boots).FirstOrDefault()?.Item;
        if (boots is null) return;
        var bootStats = PlainItemSum(boots, ItemsFor(player).Mods);
        bool burning = bootStats.GetValueOrDefault(Stat.EssenceBuffGroundFireDamageToDealPerSecond) > 0;
        if (!burning && !BootGroundKinds.Any(kind => bootStats.GetValueOrDefault(kind.Duration) > 0)) return;
        var stats = CharacterPlayerStats(player);
        int Read(uint stat) => stats.GetValueOrDefault(stat);
        if (burning && Read(Stat.EssenceBuffGroundFireDurationMs) is > 0 and var burningMs
            && Read(Stat.EssenceBuffGroundFireDamageToDealPerSecond) is > 0 and var burningDps
            && GroundKindOf("Fire") is { ArtCells: > 0 } fire)
        {
            double increased = (double)Read(Stat.DamagePlusPct) + Read(Stat.FireDamagePlusPct) + Read(Stat.ElementalDamagePlusPct)
                + Read(Stat.DamageOverTimePlusPct) + Read(Stat.FireDamageOverTimePlusPct) + Read(Stat.BurnDamagePlusPct);
            double multiplier = Math.Max(0, 1 + ((double)Read(Stat.DotMultiplierPlus) + Read(Stat.FireDotMultiplierPlus)) / 100d);
            double dps = burningDps * Math.Max(0, 1 + increased / 100d) * multiplier
                * DamageStats.ElementalMore(Read(Stat.CombinedElementalDamagePlusPctFinal)) * ChargeDamageMore(stats);
            using (ProjectileMutation(player))
            {
                var session = ProjectilesFor(player);
                if (session.Active)
                    session.PlaceDamageGround(ProjectileSession.Vector(at), fire.ArtCells, burningMs / 1000d,
                        DamageType.Fire, dps, ProjectileRuntime.Time(now));
            }
        }
        foreach (var (duration, kind, name) in BootGroundKinds)
        {
            int ms = Read(duration);
            if (ms <= 0 || GroundKindOf(name) is not { ArtCells: > 0 } ground) continue;
            var ailment = kind is AlternateKind alternate ? AlternateAilmentOf(alternate) : null;
            if (ailment is { } source ? CannotInflictAlternate(source, Read)
                : MonsterElementalAilments.CannotInflict("shock", Read)) continue;
            double seconds = ms / 1000d;
            double effect = ailment is null ? 1 : Math.Max(0, 1 + Read(ailment.VirtualEffect) / 100d);
            uint id = player.TakeObjectId();
            BootGrounds.GetValue(player.Area, _ => []).Add(new(id, player.Id, ailment, at, ground.ArtCells,
                now + seconds, effect, ailment is null ? stats : null));
            var art = new GroundEffectObject(at.X, at.Y, ground.ArtRow, ground.Art, (float)seconds) { Team = 0 };
            player.Minions.OutputQueue.Add(new(InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath),
                art.Blob()), null, WorldId: id, CreatesObject: true));
            player.Minions.OutputQueue.Add(new(InstanceProtocol.EnterWakeZone(id), null, WorldId: id));
        }
    }

    static void TickBootGroundsLocked(Player player, double now)
    {
        if (!BootGrounds.TryGetValue(player.Area, out var grounds)) return;
        for (int i = grounds.Count - 1; i >= 0; i--)
        {
            var ground = grounds[i];
            if (now >= ground.Until)
            {
                foreach (var monster in ground.Contacts) ground.Release(monster);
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
                    monster.RuleAilments.Hold((int)ailment.Kind, ground.Object, now, ground.Until, magnitude);
                }
                else if (ground.ShockStats is { } shockStats)
                    monster.Ailments.KeepGroundAura(MonsterElementalAilments.Kind.Shock, ground.AuraSource,
                        ground.Until, now, shockStats.GetValueOrDefault, Target, ground.Owner);
                standing.Add(monster);
            }
            foreach (var monster in ground.Contacts)
                if (!standing.Contains(monster)) ground.Release(monster);
            ground.Contacts.Clear();
            ground.Contacts.UnionWith(standing);
        }
    }
}
