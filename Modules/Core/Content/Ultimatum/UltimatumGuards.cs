using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    // Only the Ruin variant grants the two named clone strikes. Infer a single base stack
    // on their actual contacts from the special-ability description, never on the windup.
    static int SkillRuin(MonsterAttack attack)
    {
        int stacks = attack.Ailments.SourceStats?.Invoke(Stat.ApplyUltimatumRuinOnHit) ?? 0;
        return stacks == 0 && UltimatumTables.IsRuinStrike(attack.Effect) ? 1 : stacks;
    }

    // The cold archer's barrage applies Ruin on its five projectile contacts. The combo
    // parent's damage is only a preview and must never count as another hit on the altar.
    static bool AppliesRuin(MonsterAttack attack) => attack.ComboSteps is { Count: > 0 } steps
        ? steps.Any(step => AppliesRuin(step.ChildAttack))
        : !attack.Damage.IsZero && SkillRuin(attack) > 0;

    static int[] RuinFamilies(int seed)
    {
        // Keep the first family when upgrading from one to two, across refills and reloads.
        var rng = new Random(seed ^ 0x5255494e);
        return UltimatumTables.RuinGuards.Select(g => g.MonsterType).Distinct()
            .OrderBy(_ => rng.Next()).ToArray();
    }

    static IReadOnlyList<MonsterKitSkill> GuardKit(Player p, MonsterCatalog.Variety guard, byte level, MonsterModEffects mods)
    {
        var catalog = SkillsFor(p);
        var effects = guard.GrantedEffects ?? [];
        // The post-leap geometry has no independent clip on the dagger guard.
        var kit = BossKits.KitFromEffects(p, guard, level,
            [.. effects.Where(e => catalog.EffectId(e) != "GAVaalGuardPostLeap")], mods);
        // Blast Rain already has a landing area. Resolve it for every player in that area.
        if (guard.Id.EndsWith("/GuardBowFireRuin", StringComparison.Ordinal))
            return [.. kit.Select(skill => catalog.EffectId(skill.Effect) == "BlastRainUltimatumRuin"
                ? skill with { Attack = skill.Attack with { AreaHitsAllPlayers = true } } : skill)];
        if (guard.Id == Goliath)
            return GoliathKit(p, guard, level, mods, kit);

        // The lightning bow ACT has Snipe / OffFrenzy, but no GroundSlam. The arrow
        // deals no direct damage. Its GeometryAttack is the explosion at the end of flight.
        var impact = kit.FirstOrDefault(s => catalog.EffectId(s.Effect) is
            "UltimatumGuardProjectileImpact" or "UltimatumGuardProjectileImpactRuin");
        if (impact is null) return kit;

        var geometry = AttackGeometry(catalog, impact.Effect);
        var art = geometry.Ints("Animation") is [int row] ? ClientTables.Table("MiscAnimated")[row].TextOrNull("AOFile") : null;
        var stats = GolemData.Skill(catalog, impact.Effect, level).Stats;
        double radius = SkillArea.Radius(geometry.Int("__col6"), stats.GetValueOrDefault, spell: false) * mods.AreaScaleFactor;
        var result = new List<MonsterKitSkill>();
        foreach (var entry in kit)
        {
            if (entry.Effect == impact.Effect) continue;
            var attack = entry.Attack;
            if (SkillCatalog.ActionTypeId(entry.Effect) == "DeceleratingProjectile" && attack.Projectile is { } arrow)
                attack = attack with
                {
                    Projectile = arrow with { Lobbed = true, AreaRadius = radius, LandingArt = art },
                    Damage = impact.Attack.Damage, Ailments = impact.Attack.Ailments,
                };
            result.Add(entry with { Attack = attack with { SkillId = (ushort)(0x4000 + result.Count) } });
        }
        return result;
    }

    static ClientRow AttackGeometry(SkillCatalog catalog, int effect) =>
        ClientTables.Table("GeometryAttack").By("Id")[catalog.BehaviourVariation(effect)].Single();

    const string Goliath = "Metadata/Monsters/LeagueUltimatum/Guard/GuardGoliathRuin";

    static IReadOnlyList<MonsterKitSkill> GoliathKit(Player p, MonsterCatalog.Variety guard, byte level,
        MonsterModEffects mods, IReadOnlyList<MonsterKitSkill> kit)
    {
        // The shared base AO lacks the Ruin override's tendril_01 event. VaalGoliath_Physics_Ruin.ao
        // fires "tendril" at 2.01945s in the 3s SpellAreaOfEffectFire clip.
        var catalog = SkillsFor(p);
        var effects = guard.GrantedEffects ?? [];
        int cast = effects.FirstOrDefault(e => catalog.EffectId(e) == "EASVaalGoliathBloodSiphonRuin", -1);
        int cone = effects.FirstOrDefault(e => catalog.EffectId(e) == "GSVaalGoliathTendrilsRuin", -1);
        if (cast < 0 || cone < 0 || kit.Any(s => s.Effect == cast)) return kit;

        var stats = GolemData.Skill(catalog, cone, level).Stats;
        double reach = SkillArea.Radius(AttackGeometry(catalog, cone).Int("__col6"), stats.GetValueOrDefault,
            spell: true) * mods.AreaScaleFactor;
        var raw = BossKits.AttackFor(p, guard, level, cone, MonsterCombos.ChildSkillIdBase);
        var hit = raw with
        {
            Effect = cone, Range = reach,
            Damage = mods.Hit(raw.Damage, level, raw.SkillPhysicalToFire, raw.SkillPhysicalToCold, raw.SkillPhysicalToLightning),
        };
        var parent = new MonsterAttack((ushort)(0x4000 + kit.Count), mods.AttackSeconds(3, true), reach, hit.Damage)
        {
            Effect = cast, Ranged = true, Spell = true, StationaryAttack = true,
            ComboSteps = [new("tendril", 2019, 2.01945 / 3, cone, hit, MonsterComboDispatch.TriggeredAction)],
        };
        double cooldown = catalog.CooldownMs(cast, catalog.MaxLevelAt(cast, level)) / 1000d;
        return [.. kit, new MonsterKitSkill(cast, parent, Math.Max(4.5, cooldown))];
    }

    bool OwnTendrils(Player p, uint id, SpawnedMonster m, MonsterAttack attack)
    {
        if (attack.ComboSteps is not [{ EventName: "tendril" } step] || m.Variety?.Id != Goliath
            || Of(p) is not { } live || !live.Members.ContainsKey(id)) return false;
        // The generic combo would hit a disk at the target. Lock this cone's aim on cast.
        double now = AreaTime(p);
        double factor = MonsterActionFactor(m, now);
        if (factor > 0)
            _ = Tendrils(p, live, id, m, m.ActionGeneration, m.Sequence, step, p.Walk.Position(now),
                now + attack.Seconds * step.Fraction / factor);
        return true;
    }

    async Task Tendrils(Player p, Live live, uint id, SpawnedMonster m, int action, ushort sequence,
        MonsterComboStep step, (int X, int Y) aim, double contact)
    {
        bool Current() => !stopped && live.Run.Current == UltimatumRun.Stage.Fighting
            && live.Members.ContainsKey(id) && MonsterActionCurrent(p, id, m, action);
        if (!await WaitMonsterActionTime(p, id, m, action, contact) || !Current()) return;
        var hit = step.ChildAttack;
        if (!await SendMonsterAction(p, id, m, action, () => InstanceProtocol.InstantAction(id, hit.SkillId,
            aim.X, aim.Y, targetObjectId: p.Id, sequence: sequence, triggered: true), "Ultimatum tendrils")) return;
        var origin = m.Walk.Position(AreaTime(p));
        double halfAngle = AttackGeometry(SkillsFor(p), step.ChildEffect).Int("__col23") * Math.PI / 360;
        double threshold = Distance(origin, aim) * Math.Cos(halfAngle);
        bool Inside((int X, int Y) at)
        {
            if (origin == aim) return at == origin;
            double distance = Distance(origin, at);
            return distance <= hit.Range && (at.X - origin.X) * (aim.X - origin.X)
                + (at.Y - origin.Y) * (aim.Y - origin.Y) >= distance * threshold;
        }
        foreach (var peer in Challengers(p, live))
            await ArenaHazards.Hit(peer, id, m, hit, Inside, Current);
    }
}
