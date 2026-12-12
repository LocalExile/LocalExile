using GameServer.Core;

namespace GameServer.Modules.Betrayal;

internal static class MemberSkills
{
    // The member's .act supplies each named event and its time. These child skills are
    // granted on the same actor. In particular Aisling's BlastRain clip emits a sequence
    // of mortar releases, not an independent SpellProjectile action.
    public static IDisposable Register()
    {
        var effects = ClientTables.TableOrEmpty("GrantedEffects");
        var bindings = new Dictionary<int, MonsterKitHooks.ComboEventBinding[]>();
        void Bind(string parent, params (string Event, string Skill)[] events)
        {
            if (effects.First("Id", parent) is not { } action) return;
            var steps = new List<MonsterKitHooks.ComboEventBinding>();
            foreach (var (name, id) in events)
                if (effects.First("Id", id) is { } child)
                    steps.Add(new(name, child.Index));
            if (steps.Count > 0) bindings[action.Index] = [.. steps];
        }

        Bind("EmptyActionAttackAislinBackflip", ("dagger_left", "BetrayalAislinKnifeLeft"), ("dagger_right", "BetrayalAislinKnifeRight"));
        Bind("EmptyActionAttackAislinBombThrow", ("contact", "BetrayalAislinBombMortar"));
        // The other ten events in flying_spellcast_aoe_01 control the warp and its effects.
        Bind("TeleportBetrayalCatarinaSlam", ("womp", "BetrayalCatarinaUnearthSlam"));
        Bind("EmptyActionSpellCameriaOrbShatter", ("contact", "BetrayalCameriaIceShard"));
        Bind("EmptyActionBetrayalBreachProjectile", ("projectile1", "BetrayalBreachProjectile2"), ("projectile2", "BetrayalBreachProjectile3"));
        Bind("EmptyActionAttackBreachCombo", ("projectile", "BetrayalBreachProjectile4"), ("stomp", "BetrayalBreachSlamHand"));
        Bind("EmptyActionAttackGraviciusCombo", ("contact", "BetrayalGraviciusComboSlam"), ("throw", "BetrayalGraviciusWeaponThrow"));
        Bind("EmptyActionAttackGrennCombo1", ("trigger1", "BetrayalGrennCombo1"), ("trigger2", "BetrayalGrennCombo2"), ("trigger3", "BetrayalGrennCombo3"));
        Bind("EmptyActionAttackGrennCombo2", ("bolt", "BetrayalGrennDashBolt"), ("contact", "BetrayalGrennDashEnd"));
        Bind("EmptyActionSpellKeemaMortar", ("mortar", "BetrayalKeemaMortar"));
        Bind("EmptyActionAttackLeoCombo", ("trigger1", "BetrayalLeoCombo1"), ("trigger2", "BetrayalLeoCombo2"), ("trigger3", "BetrayalLeoCombo3"));
        Bind("EmptyActionAttackRikerMultiShot", ("arrow_shot", "BetrayalRikerMultiShot"));
        Bind("EmptyActionAttackRinMultiProjectile", ("projectile", "DeceleratingProjectileRin"),
            ("projectile_detonate", "BetrayalRinDeceleratingProjectileDetonationWave"));
        Bind("EmptyActionAttackThaneCombo1", ("combo1_lowkick", "BetrayalThaneCombo1Sweep1"), ("combo1_highkick", "BetrayalThaneCombo1Kick1"),
            ("cleave_shot", "BetrayalThaneCleaveShot"), ("combo1_slam", "BetrayalThaneCombo1Slam1"));
        Bind("EmptyActionAttackThaneCombo2", [("combo2_cleaveright", "BetrayalThaneCombo2Punch1"),
            ("combo2_cleaveleft", "BetrayalThaneCombo2Punch2"), ("combo2_slam", "BetrayalThaneCombo2Backflip1"),
            .. Enumerable.Range(1, 12).Select(i => ("mortar" + i, "BetrayalThaneMortar"))]);
        Bind("EmptyActionAttackToraFlip", ("contact", "BetrayalToraDashArrow"));
        Bind("EmptyActionAttackToraSnipe", ("contact", "BetrayalToraScourgeArrow"));
        Bind("EmptyActionAttackToraButterfly", ("contact", "DeceleratingProjectileTora"));
        Bind("EmptyActionAttackVaganCleave", ("contact1", "BetrayalVaganCleave1"), ("sword1", "BetrayalVaganCurvedSword1"),
            ("contact2", "BetrayalVaganCleave2"), ("sword2", "BetrayalVaganCurvedSword2"));
        Bind("EmptyActionAttackVoriciWhirl", ("whirlyaoe", "BetrayalVoriciWhirlyAoE"), ("cleave", "BetrayalVoriciWhirlyCleave"));

        return MonsterKitHooks.AddComboBindings((variety, parent) =>
            bindings.TryGetValue(parent, out var events) && variety.Id.StartsWith("Metadata/Monsters/LeagueBetrayal/Betrayal", StringComparison.Ordinal)
                && events.All(e => variety.GrantedEffects?.Contains(e.ChildEffect) == true) ? events : null);
    }

    // Child hits also appear among the monster's granted effects. Keep them available to
    // the combo builder but never ask the client to play a standalone action whose clip
    // is absent. Hillock's leap landing, for example, has no GroundSlam animation.
    public static IReadOnlyList<MonsterKitSkill>? Kit(Player player, MonsterCatalog.Variety variety, byte level, MonsterModEffects modifiers)
    {
        var catalog = SkillsFor(player);
        if (variety.GrantedEffects is not { Count: > 0 } effects || !catalog.HasMonsterContacts(variety.Id)) return null;
        bool Playable(int effect)
        {
            // EAASanctumRinSnipe repeats the Snipe animation without firing
            // an arrow. Her native shot already plays it with a six-second cooldown.
            if (effect == 8275 && effects.Contains(5156)) return false;
            string? animation = SkillCatalog.EffectAnimationName(effect) ?? (SkillCatalog.ActionTypeId(effect) switch
            {
                "Melee" => "Melee",
                "GeometryAttack" => "GroundSlam",
                // The untimed Riker and Aisling bomb novas have no Animation override.
                // A standalone cast asks their rigs for SpellProjectile (absent).
                // A mortar's release art can name another clip, but without
                // GrantedEffects.Animation its action starts SpellProjectile
                // (confirmed on Riker 10056 despite SpellProjectileLightning).
                "GeometrySpell" or "MonsterMortar" => "SpellProjectile",
                _ => null,
            });
            return animation == null || catalog.MonsterContactPool(variety.Id, animation) != null;
        }
        var allowed = effects.Where(Playable).ToArray();
        if (allowed.Length == effects.Count && !allowed.Any(e => e is 6281 or 6930 or 6931 or 8886 or 8889)) return null;
        var kit = BossKits.KitFromEffects(player, variety, level, allowed, modifiers);
        if (kit.FirstOrDefault(k => k.Effect == 7967)?.Attack is { ComboSteps: { Count: > 0 } events } dash
            && dash.ComboControls?.FirstOrDefault(c => c.Kind == "MoveEventType") is { } move
            && kit.FirstOrDefault(k => k.Effect == 9164) is { } sweep)
        {
            // MoveEventType is a control event, so the combo binder consumes it
            // before matching child hits. Grenn's damage starts with the slide.
            ushort id = (ushort)(kit.SelectMany(k => k.Attack.ComboSteps ?? []).Max(s => s.ChildAttack.SkillId) + 1);
            var child = sweep.Attack with { SkillId = id };
            var hit = new MonsterComboStep("move", move.Ms, move.Fraction, sweep.Effect, child, MonsterComboDispatch.TriggeredAction);
            var attack = dash with { ComboSteps = events.Append(hit).OrderBy(s => s.Ms).ToArray() };
            kit = kit.Where(k => k.Effect != sweep.Effect).Select(k => k.Effect == 7967 ? k with { Attack = attack } : k).ToArray();
        }
        MonsterAttack? arrowImpact = null;
        return kit.Select(k => k with { Attack = Shape(k.Effect, k.Attack) }).ToArray();

        MonsterAttack Shape(int effect, MonsterAttack attack)
        {
            if (attack.ComboSteps is { Count: > 0 } steps)
                return attack with { ComboSteps = steps.Select(s => s with { ChildAttack = Shape(s.ChildEffect, s.ChildAttack) }).ToArray() };
            if (effect == 500)
            {
                // This is an owned kit. Apply MeleeTora's attack speed to her
                // ordinary shot only, not to the three separate combo clocks.
                var stats = catalog.EffectStats(effect, catalog.MaxLevelAt(effect, level));
                int Get(uint stat) => stats.FirstOrDefault(s => s.Item1 == stat).Item2;
                return attack with { Seconds = modifiers.AttackSeconds(variety.AttackMs / 1000d,
                    Get(Stat.AttackSpeedPlusPct), Get(Stat.ActiveSkillAttackSpeedPlusPctFinal)) };
            }
            // DeceleratingProjectile is a carrier with no hit damage. The
            // companion GeometrySpell supplies the blast, including its art.
            if (effect is 8886 or 8889 && attack.Projectile is { } arrow && attack.Damage.IsZero)
            {
                if (arrowImpact != null) return arrowImpact;
                int explosion = effect == 8886 ? 6942 : 9220;
                if (!effects.Contains(explosion)) return attack;
                var geometry = ClientTables.Table("GeometryAttack").By("Id")[catalog.BehaviourVariation(explosion)].Single();
                if (geometry.Ints("Animation") is not [int art]
                    || ClientTables.Table("MiscAnimated")[art].Text("AOFile") is not { Length: > 0 } ao) return attack;
                var hit = Shape(explosion, BossKits.AttackFor(player, variety, level, explosion, attack.SkillId));
                if (hit.Damage.IsZero || hit.AreaRadius <= 0) return attack;
                return arrowImpact = attack with
                {
                    Damage = modifiers.Hit(hit.Damage, level, hit.SkillPhysicalToFire, hit.SkillPhysicalToCold, hit.SkillPhysicalToLightning),
                    Projectile = arrow with { AreaRadius = hit.AreaRadius * modifiers.AreaScaleFactor, LandingArt = ao },
                };
            }
            // Some child effects share generic monster action classes. An unshaped
            // ranged spell would otherwise fall through to the ordinary arrow flight.
            if (SkillCatalog.ActionTypeId(effect) is "GeometrySpell" or "GeometryAttack"
                && ClientTables.Table("GeometryAttack").By("Id")[catalog.BehaviourVariation(effect)].SingleOrDefault() is { Table: not null } row
                && row.IntOrNull("__col6") is > 0 and var radius && row.Int("__col4") == 1)
            {
                var stats = catalog.EffectStats(effect, catalog.MaxLevelAt(effect, level));
                return attack with
                {
                    AreaRadius = SkillArea.Radius(radius, key => stats.FirstOrDefault(s => s.Item1 == key).Item2, attack.Spell),
                    AreaHitsAllPlayers = true,
                };
            }
            // LunarisGlaiveProjectile reads skill_art_variation (0x141cb50a0 →
            // 0x141cb5d70), not the behaviour id. Vagan's two swords use 7 and 8.
            if (attack.Projectile is { } glaive && SkillCatalog.ActionTypeId(effect) == "LunarisGlaiveProjectile"
                && catalog.ArtVariation(effect) is var side && side is 7 or 8
                && catalog.Projectile("Metadata/Projectiles/BetrayalVaganCleaveProjectile" + (side == 7 ? "Left" : "Right")) is { } blade)
                return attack with
                {
                    Projectile = glaive with { Metadata = blade.Id, Speed = blade.Speed, CollisionRadius = catalog.ProjectileContactCells(blade.Id) ?? 2 },
                };
            if (effect == 6281 && catalog.Projectile("Metadata/Projectiles/ShieldThrowBetrayalGrenn") is { } shield)
            {
                var shot = new SkillCatalog.MonsterProjectileInfo(shield.Id, shield.Speed, false,
                    catalog.ProjectileContactCells(shield.Id) ?? 2) { AnimationKey = "ThrowOff" };
                return attack with { Projectile = shot, ReleaseEffect = effect,
                    Release = MonsterReleaseFor(player, variety, effect, level, shot) };
            }
            if (effect == 1830 && GeometryShot(catalog, effect) is { } shard)
                return attack with { Projectile = shard, Ranged = true };
            return attack;
        }
    }

    internal static SkillCatalog.MonsterProjectileInfo? GeometryShot(SkillCatalog catalog, int effect)
    {
        var row = ClientTables.Table("GeometryProjectiles").By("Id")[catalog.BehaviourVariation(effect)].Single();
        var metadata = ClientTables.Table("Projectiles")[row.Int("Projectile")].Text("Id");
        if (metadata == null || catalog.Projectile(metadata) is not { } art) return null;
        return new(art.Id, art.Speed, false, catalog.ProjectileContactCells(metadata) ?? 2)
            { Count = Math.Max(1, row.Int("__col3")), SpreadRadians = Math.Tau };
    }
}
