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
        Bind("EmptyActionAttackGraviciusCombo", ("contact", "BetrayalGraviciusComboSlam"), ("throw", "BetrayalGraviciusWeaponThrow"));
        Bind("EmptyActionAttackGrennCombo1", ("trigger1", "BetrayalGrennCombo1"), ("trigger2", "BetrayalGrennCombo2"), ("trigger3", "BetrayalGrennCombo3"));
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
            string? animation = SkillCatalog.EffectAnimationName(effect) ?? (SkillCatalog.ActionTypeId(effect) switch
            {
                "GeometryAttack" => "GroundSlam",
                "GeometrySpell" => "SpellAreaOfEffect",
                "MonsterMortar" => catalog.MonsterProjectile(effect)?.AnimationKey ?? "SpellProjectile",
                _ => null,
            });
            return animation == null || catalog.MonsterContactPool(variety.Id, animation) != null;
        }
        var allowed = effects.Where(Playable).ToArray();
        return allowed.Length == effects.Count ? null : BossKits.KitFromEffects(player, variety, level, allowed, modifiers);
    }
}
