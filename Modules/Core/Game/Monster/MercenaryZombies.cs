using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    internal const int MercenaryGigaRaiseZombie = 672, MercenaryRaiseFallingZombie = 670;
    const int FallingMercenaryZombieImpact = 7133;

    static SkillCatalog.MonsterSummonInfo? MercenaryZombieSummon(SkillCatalog catalog, int effect, byte level)
    {
        bool falls = effect == MercenaryRaiseFallingZombie;
        var definition = SummonData.Find(falls ? "RaiseZombieAltY" : "RaiseZombieAltX");
        if (definition is null || Monsters.Find(definition.Variety) is not { Supported: true } variety) return null;
        var stats = GolemData.Skill(catalog, effect, level).Stats;
        if (stats.GetValueOrDefault(Stat.RaiseZombieDoesNotUseCorpses) == 0) return null;
        int limit = stats.GetValueOrDefault(Stat.BaseNumberOfZombiesAllowed);
        System.Diagnostics.Debug.Assert(limit > 0);
        return new(variety.Row, 1, 0, NoRewards: true, catalog.CastTimeMs(effect) / 1000d,
            catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d)
        {
            Limit = Math.Max(1, limit),
            AtTarget = true,
            DiesWithParent = true,
            DiesWhenParentDeleted = true,
            ActorScalePct = stats.GetValueOrDefault(Stat.MinionActorScalePlusPct),
            FallsOnSpawn = falls,
            Lifetime = falls ? 2 * catalog.CastTimeMs(FallingMercenaryZombieImpact) / 1000d : double.PositiveInfinity,
        };
    }

    static MonsterAttack FallingMercenaryZombieAttack(Player player, MonsterCatalog.Variety variety, byte level)
    {
        var attack = BossKits.AttackFor(player, variety, level, FallingMercenaryZombieImpact, 0x4000);
        // shortcut: use the player's falling-zombie radius until the GeometryAttack shape is verified.
        double radius = BossKits.AreaRadius(SkillsFor(player), FallingMercenaryZombieImpact, level) ?? 10;
        return attack with { Effect = FallingMercenaryZombieImpact, AreaRadius = radius };
    }

    static void StartFallingMercenaryZombie(Player player, uint id, SpawnedMonster zombie, MonsterAttack attack)
    {
        var area = player.Area;
        _ = AreaFrames.Start(async () =>
        {
            bool Current() => ReferenceEquals(player.Area, area) && MonsterPresent(player, id, zombie);
            var at = zombie.Walk.Position(AreaTime(player));
            ushort sequence = player.NextActionSequence();
            if (!await SendWorldRecord(player, id, () => Current()
                ? InstanceProtocol.ActionStarted(id, at.X, at.Y, at.X, at.Y, attack.SkillId, sequence, player.MonsterOrderFlags)
                : null)) return;

            // shortcut: use mid-cast contact until the falling body's impact frame is measured.
            await AreaDelay(player, attack.Seconds * .5);
            if (!Current()) return;
            var struck = new HashSet<uint>();
            foreach (var peer in AreaPlayers(player).ToArray())
                await MonsterPeerAreaHit(peer, area, id, zombie, attack, at,
                    attack.AreaRadius, sequence, hitOnce: struck, current: Current);
            if (!Current()) return;
            await SendWorldRecord(player, id, () =>
            {
                if (!Current()) return null;
                EndMonsterSummonLocked(null, id, zombie, AreaTime(player));
                return InstanceProtocol.LifeUpdate(id, 0);
            });
        });
    }
}
