using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    internal const int MercenaryGigaRaiseZombie = 672, MercenaryRaiseFallingZombie = 670;
    // The alt gem Gemling's zombie (active_skill_minion_from_alternate_gem_index 2: the gem's second alternate).
    internal const int GemlingRaiseZombie = 676;
    const int FallingMercenaryZombieImpact = 7133;

    static SkillCatalog.MonsterSummonInfo? MercenaryZombieSummon(SkillCatalog catalog, int effect, byte level)
    {
        bool falls = effect != MercenaryGigaRaiseZombie;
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
            // The fall retires itself at its impact; a longer expiry is only the safety net for a lost callback.
            Lifetime = falls ? Math.Max(4, 2 * catalog.CastTimeMs(FallingMercenaryZombieImpact) / 1000d) : double.PositiveInfinity,
        };
    }

    static MonsterAttack FallingMercenaryZombieAttack(Player player, MonsterCatalog.Variety variety, byte level)
    {
        var attack = BossKits.AttackFor(player, variety, level, FallingMercenaryZombieImpact, 0x4000);
        // shortcut: use the player's falling-zombie radius until the GeometryAttack shape is verified.
        double radius = BossKits.AreaRadius(SkillsFor(player), FallingMercenaryZombieImpact, level) ?? 10;
        return attack with { Effect = FallingMercenaryZombieImpact, AreaRadius = radius };
    }

    static MonsterAttack ScaleFallingMercenaryZombieAttack(SpawnedMonster zombie, MonsterAttack attack)
    {
        var effects = zombie.Mods.Effects;
        return attack with
        {
            // The spotting radius and the fall's hit both use the zombie's own area and permanent hit modifiers once.
            AreaRadius = attack.AreaRadius * zombie.Effects.AreaScaleFactor,
            Damage = effects.Hit(attack.Damage, zombie.Level, attack.SkillPhysicalToFire,
                attack.SkillPhysicalToCold, attack.SkillPhysicalToLightning),
            SkillPhysicalToFire = 0, SkillPhysicalToCold = 0, SkillPhysicalToLightning = 0,
            Seconds = effects.AttackSeconds(attack.Seconds, attack.Spell),
        };
    }

    static void StartFallingMercenaryZombie(Player player, uint id, SpawnedMonster zombie, MonsterAttack rawAttack)
    {
        if (player.Instance is not { } instance) return;
        var area = player.Area;
        var attack = ScaleFallingMercenaryZombieAttack(zombie, rawAttack);
        // The fall's impact happens half-way through the summon's cast; keep the body until after it so expiry
        // cannot race the contact.
        double now = AreaTime(player);
        double delay = Math.Max(.05, attack.Seconds * .5);
        zombie.ExpiresAt = Math.Max(zombie.ExpiresAt, now + delay + 1);
        MonsterAreaAfter(player, area, 0, async () =>
        {
            if (!area.Monsters.ContainsKey(id)) return;
            if (!MonsterAreaAlive(area, id, zombie))
            {
                await RetireSummonedMonsters(player, area, instance, [id], "falls");
                return;
            }
            var view = AreaViewer(player, instance, area);
            if (view is null) return;
            var at = zombie.Walk.Position(AreaTime(view));
            ushort sequence = view.NextActionSequence();
            if (!await SendWorldRecord(view, id, () => MonsterAreaAlive(area, id, zombie)
                ? InstanceProtocol.ActionStarted(id, at.X, at.Y, at.X, at.Y, attack.SkillId, sequence, view.MonsterOrderFlags)
                : null)) return;

            // shortcut: use mid-cast contact until the falling body's impact frame is measured.
            await AreaClockDelay(area, delay);
            if (MonsterAreaAlive(area, id, zombie))
            {
                var struck = new HashSet<uint>();
                foreach (var peer in AreaPlayersIn(instance, area))
                    await MonsterPeerAreaHit(peer, area, id, zombie, attack, at,
                        attack.AreaRadius, sequence, hitOnce: struck,
                        current: () => MonsterAreaAlive(area, id, zombie));
            }
            await RetireSummonedMonsters(player, area, instance, [id], "falls");
        });
    }
}
