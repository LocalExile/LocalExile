using GameServer.Core.Projectiles;

public static partial class Game
{
    const int SandwornFrostBladesEffect = 5052;
    const string SandwornFrostBladeArt = "Metadata/Projectiles/IceStrikeProjectileNew";

    internal static bool IsSandwornFrostBlades(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 711 && effect == SandwornFrostBladesEffect;

    static void QueueSandwornFrostBlades(Player player, uint primary, uint id, SpawnedMonster monster,
        MonsterAttack attack, (int X, int Y) from, (int X, int Y) at, ushort sequence)
    {
        var catalog = SkillsFor(player);
        if (catalog.Projectile(SandwornFrostBladeArt) is not { } blade) return;
        var skill = NativeMonsterSkillStats(catalog, SandwornFrostBladesEffect, monster.Level);
        int count = Math.Clamp(NativeMonsterStat(skill, Stat.NumberOfAdditionalProjectiles)
            + monster.Effects.AdditionalProjectiles, 0, 32);
        if (count == 0) return;

        var origin = ProjectileSession.Vector(at);
        var forward = (origin - ProjectileSession.Vector(from)).Unit;
        double speed = ProjectileSpeed.CellsPerSecond(blade.Speed, key => monster.Effects[key], _ => 0);
        var shot = new SkillCatalog.MonsterProjectileInfo(blade.Id, blade.Speed, false, 2) { Count = count };
        var profile = MonsterProjectileProfile(shot, Math.Max(.1, speed), 0, 45);
        double spread = Math.Clamp(NativeMonsterStat(skill, Stat.TotalProjectileSpreadAngleOverride), 0, 360);
        double half = (spread > 0 ? spread : 90) * Math.PI / 360;
        double heading = Math.Atan2(forward.Y, forward.X);
        double now = AreaTime(player);
        var instance = player.Instance;
        var angles = instance.PlayersSnapshot.Where(peer => peer.Id != primary && StagedAttack.Eligible(peer, instance))
            .Select(peer => ProjectileSession.Vector(peer.Walk.Position(now)) - origin)
            .Where(delta => delta.Length > 0 && delta.Length <= profile.Range)
            .OrderBy(delta => delta.Length)
            .Select(delta => Math.IEEERemainder(Math.Atan2(delta.Y, delta.X) - heading, Math.Tau))
            .Where(angle => Math.Abs(angle) <= half).Take(count).ToList();
        int free = count - angles.Count;
        for (int i = 0; i < free; i++)
            angles.Add(free == 1 ? 0 : -half + 2 * half * i / (free - 1));

        var session = ProjectilesFor(player);
        var owner = session.ActorKey(id, monster);
        var payload = new HostileProjectileOffense(id, monster, attack with { Projectile = shot, Ranged = true },
            monster.ActionGeneration, "Sandworn Watchman Frost Blades") { Sequence = sequence, ExcludedReceiver = primary };
        session.Schedule(session.Runtime.Now, () => MonsterPresent(player, id, monster),
            () => new ProjectileUse(profile with { NativeVolley = new() { Angles = [.. angles] } },
                owner, owner, 2, origin, origin + forward) { Sequence = sequence, Payload = payload });
    }
}
