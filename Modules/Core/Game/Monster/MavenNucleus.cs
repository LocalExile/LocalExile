using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    /// <summary>
    /// Maven's Writ (Absence of Mercy): The Maven's first granted effects are teleports, Nucleus starts un-emerged
    /// without a boss bar, and neither fights at 15-cell melee. Live 2026-11-01: The Maven died in ~2 s, Nucleus formed
    /// at mapboss2 with <c>emerged</c> 0, and the arena never spawned orbs or volatile cores.
    /// </summary>
    public static class MavenNucleus
    {
        public const string Area = "MavenBoss";
        public const string Maven = "Metadata/Monsters/MavenBoss/TheMaven";
        public const string Nucleus = "Metadata/Monsters/MavenBoss/MavenBrainBoss";
        /// <summary>The frost orb entity (volatile orb): variety MavenBrainOrbitDaemon (Volatile Core,
        /// ACT TheCollectorBrainOrbitDaemon.act -> brain/projectiles/sml_projectile.ao, idle clip: the round blue
        /// orb with crackling electric arcs and an orb trail, matching the reference footage). The TheMavenMap*Orb
        /// kit (buffing_orbs/buff_orbs.ao) is the crystal ring orb and was the wrong look.</summary>
        public const string OrbVariety = "Metadata/Monsters/MavenBoss/MavenBrainOrbitDaemon";
        public const int HitCapPct = 8;
        public const int Phase1Radius = 22;
        public const int Phase2Radius = 12;

        public static readonly string[] Phase1Orbs =
        [
            "Metadata/Monsters/MavenBoss/TheMavenMapVolatileOrb",
            "Metadata/Monsters/MavenBoss/TheMavenMapChillOrb",
            "Metadata/Monsters/MavenBoss/TheMavenMapDegenOrb",
            "Metadata/Monsters/MavenBoss/TheMavenMapBeamOrb",
        ];

        public static readonly string[] Phase2Cores =
        [
            "Metadata/Monsters/MavenBoss/MavenBrainOrbitDaemon",
            "Metadata/Monsters/MavenBoss/MavenBrainOrbitDaemon",
            "Metadata/Monsters/MavenBoss/MavenBrainOrbitDaemon",
            "Metadata/Monsters/MavenBoss/MavenBrainOrbitDaemon",
        ];

        public static bool Is(string? varietyId) => varietyId is Maven or Nucleus;

        /// <summary>A hit on The Maven or Nucleus takes at most this much of maximum life, so the 100M% damage boost
        /// cannot skip the phase and the orbs.</summary>
        public static int CapHit(string? varietyId, uint maxLife, int damage)
        {
            if (!Is(varietyId) || damage <= 0) return damage;
            int cap = Math.Max(1, (int)(maxLife * (long)HitCapPct / 100));
            return Math.Min(damage, cap);
        }

        // The Writ controls emergence. Standalone invitation copies have no arena to wake them.
        public static StateMachineData? StartStates(MonsterCatalog.Variety variety) => StartStates(variety, string.Empty);

        public static StateMachineData? StartStates(MonsterCatalog.Variety variety, string area) =>
            variety.Id == Nucleus ? variety.StateMachine?.Set("emerged", area == Area ? 0 : 1) : null;

        /// <summary>The first granted effect the AI can actually use: skip teleports, daemons and the memory game, then
        /// prefer a projectile the server can fly.</summary>
        public static int CombatEffect(SkillCatalog skills, MonsterCatalog.Variety variety)
        {
            if (variety.GrantedEffects is not { Count: > 0 } effects) return -1;
            int? fallback = null;
            foreach (int effect in effects)
            {
                // A corpse skill does nothing without a corpse (MonsterSkills.OnCorpse): it is never the plain attack.
                // Nor is a trigger on damage taken (the damage sets it off: BossKits.IsDamageTakenTrigger) or an aura (it stands on
                // the monster: MonsterSkills.Auras).
                if (skills.IsMovement(effect) || skills.CastsOnDeath(effect) || MonsterSkills.IsCorpseSkill(effect)
                    || BossKits.IsDamageTakenTrigger(skills, effect) || skills.IsAura(effect)
                    || MonsterCandidateCues.IsPayloadOnly(variety, effect)
                    || MonsterCandidateCues.IsDisgustVomit(variety, effect)
                    // A mercenary's way out is no attack: a variety with nothing else has no combat effect here (-1), so the
                    // duel opponent's kit has to supply the swing (MercenaryEncounter.KitOf); nothing here falls back to a plain hit.
                    || BossKits.IsLeavePortal(skills, effect)) continue;
                string? id = skills.EffectId(effect);
                if (id is not null && (id.Contains("Teleport", StringComparison.Ordinal)
                    || id.Contains("Daemon", StringComparison.Ordinal)
                    || id.Contains("MemoryGame", StringComparison.Ordinal)
                    // A bond, mark or soul skill links the monster to a second object the server does not create: Dominus'
                    // first effect, DominusChillingBond, as his plain attack crashed the client at 0x1401297ca when the
                    // client linked it to entity 0 (0x141a2bbb0, live 2026-11-05). His DominusLightningSlam is the swing.
                    || id.Contains("Bond", StringComparison.Ordinal)
                    || id.Contains("Mark", StringComparison.Ordinal)
                    || id.Contains("Souls", StringComparison.Ordinal)
                    // Corpse-utility spells deal no direct hit damage and require a corpse target the ordinary AI does
                    // not supply (e.g. Stygian Revenant's RevenantReviveUndead, Avian Retch's BirdmanConsumeCorpse).
                    || id.Contains("Revive", StringComparison.Ordinal)
                    || id.Contains("ConsumeCorpse", StringComparison.Ordinal)
                    || id.Contains("Emerge", StringComparison.Ordinal))) continue;
                if (!(skills.IsAttack(effect) || skills.IsSpell(effect) || skills.IsProjectile(effect))) continue;
                if (Shot(skills, effect) is not null) return effect;
                fallback ??= effect;
            }
            // A GA* GeometryAttack payload (e.g. GAGoatmanLeapSlamDamage, GANavaliGoatmanLeapDamage) is a secondary
            // hit paired with a leap rather than an ordinary swing. Use the monster's ordinary swing when it has one;
            // keep the damage row for payload-only actors.
            if (fallback is int chosen && skills.EffectId(chosen) is { } fallbackId
                && BossKits.IsLeapDamagePayload(fallbackId, chosen))
                foreach (int effect in effects)
                    if (skills.EffectId(effect)?.StartsWith("MeleeAtAnimationSpeed", StringComparison.Ordinal) == true)
                        return effect;
            return fallback ?? effects.FirstOrDefault(e => !skills.CastsOnDeath(e) && !BossKits.IsLeavePortal(skills, e)
                && !MonsterCandidateCues.IsPayloadOnly(variety, e) && !MonsterCandidateCues.IsDisgustVomit(variety, e), -1);
        }

        public static bool AttackIsRanged(SkillCatalog skills, int effect) =>
            effect >= 0
            && SkillCatalog.ActionTypeId(effect) is not ("SuicideExplosion" or "SuicideExplosionSelf")
            && (skills.IsRangedAttack(effect)
                || skills.IsProjectile(effect) && !skills.IsMelee(effect)
                || skills.IsSpell(effect) && !skills.IsMelee(effect));

        public static SkillCatalog.MonsterProjectileInfo? Shot(SkillCatalog skills, int effect)
        {
            if (skills.MonsterProjectile(effect) is { } mortar) return mortar;

            // Essence Drain variants use the projectile of their shared Siphon action.
            if (SkillCatalog.ActionTypeId(effect) == "Siphon" && skills.SharedProjectile(effect) is { } siphon)
                return new(siphon.Id, siphon.Speed, Lobbed: false, siphon.CollisionRadius)
                {
                    AnimationKey = "SpellProjectileChaos",
                    FallbackAnimationKey = "SpellProjectile",
                };

            return skills.EffectId(effect) switch
            {
                "MavenProjectile" => Named("MavenProjectile", 2250),
                "MavenBrainProjectileBlastMPS" => Named("MavenBrainProjectileBlast", 750),
                "MavenBrainLargeProjectileBarrageMPS" => Named("MavenBrainLargeProjectileBarrage", 300),
                "MavenBrainSmallProjectileBarrage" => Named("MavenBrainSmallProjectileBarrage", 750),
                // Shaper Guardians (Hydra, Phoenix).
                "HydraDoomArrow" or "HydraForkArrow" or "HydraTeleportShot" or "HydraTeleportShotStandalone" => Named("HydraSnipeArrow", 2200),
                "HydraBarrage" => Named("HydraBarrage", 3260) with { Count = 5, SpreadRadians = 0.6 },
                "PhoenixFirebomb" => Named("PhoenixFireball", 1040) with { Count = 8, SpreadRadians = Math.Tau },
                // Elder Guardians (Enslaver, Eradicator, Constrictor, Purifier).
                "ElderGuardianCurveProjectile1" or "ElderGuardianCurveProjectile2" => Named("ElderGuardianObsidianCurvingProjectile", 1200) with { Count = 3, SpreadRadians = 0.5 },
                "ElderSparkTriggered" or "LightningElderBouncingOrb" => Named("ElderGuardianLightningSpark", 400) with { Count = 5, SpreadRadians = 0.9 },
                "MonsterSnipeElder1" => Named("ElderGuardianChaosSnipe", 4000),
                "ElderGuardianStrafe" or "ElderGuardianStrafeCombo" => Named("ElderGuardianChaosStrafe", 750) with { Count = 4, SpreadRadians = 0.5 },
                "ElderGuardianCurveProjectileChaos1" or "ElderGuardianCurveProjectileChaos2" => Named("ElderGuardianChaosBarrage", 750) with { Count = 4, SpreadRadians = 0.6 },
                "HolyElderSwordSpray" => Named("ElderGuardianHolySpray", 650) with { Count = 5, SpreadRadians = 0.7 },
                "HolyElderWeaponThrow" => Named("ElderGuardianGoldWeaponThrow", 750),
                // Conquerors (Veritania, Al-Hezmin).
                "AtlasExilesEyrieIceShardProjectile" => Named("AtlasExileEyrieIceShards", 3000) with { Count = 4, SpreadRadians = 0.5 },
                "AtlasExilesEyrieIceShardProjectileBarrage" => Named("AtlasExileEyrieIceShardBarrage", 2500) with { Count = 7, SpreadRadians = 0.8 },
                "AtlasBossEyrieTornadoes" => Named("AtlasExileEyrieSparkTornado", 250) with { Count = 4, SpreadRadians = 1.2 },
                "AtlasBasiliskDualProjectile" => Named("AtlasExileBasiliskDualProjectile", 2500) with { Count = 3, SpreadRadians = 0.45 },
                "AtlasBasiliskDualProjectile2" => Named("AtlasExileBasiliskDualProjectile2", 2000) with { Count = 5, SpreadRadians = 0.7 },
                _ => null,
            };
        }

        static SkillCatalog.MonsterProjectileInfo Named(string id, int speed) =>
            new($"Metadata/Projectiles/{id}", speed, false, 1) { AnimationKey = "SpellProjectile" };

        public static IEnumerable<(string Id, int X, int Y)> Around(IReadOnlyList<string> ids, (int X, int Y) centre, int radius)
        {
            int n = ids.Count;
            for (int i = 0; i < n; i++)
            {
                double a = 2 * Math.PI * i / n;
                yield return (ids[i], centre.X + (int)Math.Round(Math.Cos(a) * radius),
                    centre.Y + (int)Math.Round(Math.Sin(a) * radius));
            }
        }
    }
}
