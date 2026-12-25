using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string SuspendInTimeEffect = "SuspendInTime";
    const ushort SuspendedSpellId = 0x4000;
    const int SuspendedMiragesPerRelease = 3;

    readonly record struct SuspendInTimeSource(int Effect, int Level, uint Item, ushort Passive);

    static SuspendInTimeSource? SuspendInTimeGrant(Player player)
    {
        var worn = AllWornGrantedSkillsOf(player).Where(g => g.EffectId == SuspendInTimeEffect && !IsInactive(player, g.Host))
            .OrderByDescending(g => g.Level).FirstOrDefault();
        if (worn.Host != 0) return new(worn.Effect, worn.Level, worn.Host, 0);
        var passive = PassiveSkillGrants(player, EffectivePassiveGrantNodes(player))
            .FirstOrDefault(g => g.EffectId == SuspendInTimeEffect);
        return passive.Node != 0 ? new(passive.Effect, passive.Level, 0, passive.Node) : null;
    }

    sealed record SuspendedAreaSpell(SupportedGem Source, SupportedHitInputs HitInputs,
        int CriticalChance, int? CriticalVsBlind, GroundCritical? CriticalVsGround, int CriticalMultiplier,
        int CriticalExtraRolls, int ExtraDamageRolls, uint Actor = 0, (int X, int Y)? Origin = null,
        bool CriticalStable = false, int Art = 0);

    public sealed partial class ProjectileSession
    {
        sealed class SuspendedMirage(SuspendInTimeSource grant, (int X, int Y) from, (int X, int Y) aim,
            MonsterCatalog.Variety variety, GrantedSkill skill,
            Func<uint, SpawnedMonster, Task<long>> replay)
        {
            public readonly SuspendInTimeSource Grant = grant;
            public readonly (int X, int Y) From = from, Aim = aim;
            public readonly MonsterCatalog.Variety Variety = variety;
            public readonly GrantedSkill Skill = skill;
            public readonly Func<uint, SpawnedMonster, Task<long>> Replay = replay;
            public uint Actor;
            public SpawnedMonster? Body;
        }

        List<SuspendedMirage>? suspendedMirages;
        List<SuspendedMirage>? releasingMirages;
        long suspendedMirageExpiry, nextSuspendedMirage;

        internal void SuspendProjectileSpell(ProjectileUse use, (int X, int Y) aim)
        {
            if (use.Payload is not ProjectileOffense { Spell: true, ActualCaster: null, FromTrapOrMine: false } shot)
                return;
            if (SuspendInTimeSourceFor(shot.Effect, SupportedSkill(Player, shot.SourceSkill)) is not { } source)
                return;
            var catalog = SkillsFor(Player);
            var from = Player.Walk.Position(ProjectileWorldTime(Player));
            var caster = new Dictionary<uint, int>(source.Owner);
            caster.Remove(Stat.KeystoneAncestralBond);
            caster.Remove(Stat.DealNoDamageYourself);
            var replay = shot.ScaleDamage(source.More) with
            {
                ActualCaster = caster,
                CriticalTrigger = null,
                CriticalRoll = new(CriticalExtraRollsFor(Player, caster, shot.SkillStats),
                    CriticalStrikePolicy.IsUnexciting(caster, shot.SkillStats)),
                FirstHit = null,
                ForbiddenRite = shot.ForbiddenRite is { } rite ? rite with { Backlash = 0 } : null,
                Leech = new(DamagePacket.Empty, DamagePacket.Empty, DamagePacket.Empty),
                ClientPredicted = false,
                ActionSequence = null,
                Valid = null,
                Presentation = WithProjectileClips(shot.Presentation, catalog.Clips(use.Profile.Id),
                    use.Profile.Range / Math.Max(1, use.Profile.Speed)),
            };
            QueueSuspendedMirage(source, shot.Effect, shot.Level, shot.SkillStats, from, aim, (id, body) =>
            {
                ReleaseNow(use with { Emitter = ActorKey(id, body), Payload = replay });
                return Task.FromResult(0L);
            }, art: shot.ArtVariation);
        }

        readonly record struct Suspension(SuspendInTimeSource Grant, IReadOnlyDictionary<uint, int> Owner,
            double Duration, double More);

        Suspension? SuspendInTimeSourceFor(int effect, SupportedGem spell)
        {
            if (Runtime.Now < nextSuspendedMirage) return null;
            var owner = CharacterPlayerStats(Player);
            if (owner.GetValueOrDefault(Stat.CreateSandMirageOnContactForDamagingNonChannelSpells) <= 0) return null;
            var catalog = SkillsFor(Player);
            if (!catalog.IsSpell(effect) || !(catalog.HasType(effect, "Damage") || catalog.HasType(effect, "DamageOverTime"))
                || catalog.IsVaal(effect) || catalog.IsChannelled(effect) || catalog.IsInstant(effect)
                || catalog.HasType(effect, "Minion") || catalog.HasType(effect, "Triggered")
                || TriggerOnlyReason(Player, spell) is not null || SuspendInTimeGrant(Player) is not { } grant) return null;
            var own = catalog.EffectStats(grant.Effect, grant.Level).ToDictionary(p => p.Item1, p => p.Item2);
            double duration = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                owner.GetValueOrDefault, own.GetValueOrDefault, DurationKinds(Player, grant.Effect));
            return duration > 0 ? new(grant, owner, duration,
                Math.Max(0, 1 + own.GetValueOrDefault(Stat.SandMirageTriggeredSkillDamagePlusPctFinal) / 100d)) : null;
        }

        internal void SuspendAreaSpell((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            SupportedGem spell, (int X, int Y) from, (int X, int Y) aim, int radius,
            IReadOnlyList<(int X, int Y)> extraAreas, double damageMore,
            double hitAndAilmentMore, int addedChaos, DischargeUse? discharge, int? publishedArt)
        {
            if (SuspendInTimeSourceFor(gem.Effect, spell) is not { } suspension
                || CaptureSuspendedAreaSpell(gem.Id, spell, area: true, addedChaos, discharge) is not { } snapshot)
                return;
            int art = publishedArt ?? SuspendedSpellArt(gem.Effect, spell, WornSkillArt(Player, gem.Gem));
            QueueSuspendedMirage(suspension, gem.Effect, gem.Level, spell.Stats, from, aim, async (id, body) =>
            {
                bool Current() => Active && Player.PlayerLife > 0
                    && ReferenceEquals(Player.Area.Monsters.GetValueOrDefault(id), body);
                var critical = new SkillCriticalRoll(snapshot.CriticalExtraRolls, snapshot.CriticalStable);
                Task Land((int X, int Y) to) => AreaSkillHitForUse(null, Player, gem.Id, gem, from, to, immediate: true,
                    sequence: 0xffff, damageMore: damageMore, criticalRoll: critical, radiusOverride: radius,
                    triggeredCurrent: Current, discharge: discharge, scheduledSession: this,
                    hitAndAilmentMore: hitAndAilmentMore * suspension.More, suspendedSpell: snapshot with { Actor = id, Art = art });
                await Task.WhenAll(extraAreas.Prepend(aim).Select(Land));
                return 0;
            }, art);
        }

        SuspendedAreaSpell? CaptureSuspendedAreaSpell(ushort skill, SupportedGem spell, bool area, int addedChaos,
            DischargeUse? discharge = null, long criticalIncrease = 0)
        {
            if (SupportedHitInputsFor(Player, skill, area: area, charges: discharge?.Charges, capturedGem: spell)
                is not { } inputs) return null;
            inputs = WithSuspendedChaos(inputs, addedChaos);
            inputs.Caster.Remove(Stat.KeystoneAncestralBond);
            inputs.Caster.Remove(Stat.DealNoDamageYourself);
            return new(spell, inputs, SupportedCriticalChanceFor(Player, skill, release: false, extraIncrease: criticalIncrease),
                SupportedCriticalChanceVsBlinded(Player, skill, false, weaponCritical: null, extraIncrease: criticalIncrease),
                SupportedCriticalChanceVsGround(Player, skill, false, weaponCritical: null, extraIncrease: criticalIncrease),
                SupportedCriticalMultiplier(Player, skill), CriticalExtraRollsFor(Player, inputs.Caster, spell.Stats),
                ArcExtraRolls(Player, SkillsFor(Player).EffectId(spell.Effect), inputs.Caster),
                CriticalStable: CriticalStrikePolicy.IsUnexciting(inputs.Caster, spell.Stats));
        }

        static SupportedHitInputs WithSuspendedChaos(SupportedHitInputs inputs, int addedChaos)
        {
            if (addedChaos <= 0) return inputs;
            double added = addedChaos * inputs.AddedDamageEffectiveness;
            return inputs with { Raw = inputs.Raw.Add(DamageType.Chaos, new(added, added)) };
        }

        internal void SuspendArcSpell((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            SupportedGem spell, (int X, int Y) origin, (int X, int Y) aim, uint target, SacrificeUse? sacrifice,
            double damageMore, double hitAndAilmentMore, int extraChains, int art)
        {
            if (SuspendInTimeSourceFor(gem.Effect, spell) is not { } suspension
                || CaptureSuspendedAreaSpell(gem.Id, spell, area: false, sacrifice?.AddedChaos() ?? 0) is not { } snapshot)
                return;
            var stats = MergeSkillStats(snapshot.HitInputs.Caster, spell.Stats);
            int range = stats.GetValueOrDefault(Stat.ArcChainDistance);
            int chains = Math.Max(0, stats.GetValueOrDefault(Stat.NumberOfChains)) + extraChains;
            double chainMore = stats.GetValueOrDefault(Stat.ArcDamagePlusPctFinalForEachRemainingChain) / 100d;
            bool oscillate = SkillsFor(Player).EffectId(gem.Effect) == "ArcAltY";
            QueueSuspendedMirage(suspension, gem.Effect, gem.Level, spell.Stats, origin, aim, async (id, body) =>
            {
                double now = ProjectileWorldTime(Player);
                uint first = target != 0 && Player.Area.Monsters.TryGetValue(target, out var enemy)
                    && ArcProxyTarget(Player, target, enemy) ? target
                    : PlacedSpellTarget(Player, aim, PlacedArcTargetRange, now).Key;
                if (first == 0) return 0;
                bool Current() => Active && Player.PlayerLife > 0
                    && ReferenceEquals(Player.Area.Monsters.GetValueOrDefault(id), body);
                var rolled = new SkillCriticalRoll(snapshot.CriticalExtraRolls, snapshot.CriticalStable);
                var saved = snapshot with { Actor = id };
                var contacts = new List<Task>();
                ArcChainTargets(Player, first, origin, now, range, chains, oscillate, (victim, remaining, from) =>
                    contacts.Add(AreaSkillHitForUse(null, Player, gem.Id, gem, from, Player.Area.Monsters[victim].Walk.Position(now),
                        immediate: true, sequence: 0xffff, radiusOverride: 1, damageMore: damageMore, criticalRoll: rolled,
                        triggeredCurrent: Current, scheduledSession: this, targetFilter: (key, _) => key == victim,
                        hitAndAilmentMore: hitAndAilmentMore * suspension.More * Math.Max(0, 1 + remaining * chainMore),
                        suspendedSpell: saved)));
                await Task.WhenAll(contacts);
                return 0;
            }, art);
        }

        int SuspendedSpellArt(int effect, SupportedGem spell, int? wornArt) =>
            SkillArtBase.Variation(SkillsFor(Player), effect, wornArt, spell.Stats.GetValueOrDefault(Stat.SkillArtVariation));

        void ReplayDelayedMirageHit((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            SuspendedAreaSpell saved, (int X, int Y) at, int radius, SkillCriticalRoll critical, Func<bool> current,
            double damageMore, double hitAndAilmentMore, double hitMore = 1, double ailmentMore = 1,
            Func<uint, (int X, int Y), bool>? targetFilter = null, Action<uint>? onDirectHit = null,
            int extraCriticalMultiplier = 0)
        {
            var contact = AreaSkillHitForUse(null, Player, gem.Id, gem, at, at, immediate: true,
                sequence: 0xffff, radiusOverride: radius, damageMore: damageMore, criticalRoll: critical,
                triggeredCurrent: current, scheduledSession: this, hitAndAilmentMore: hitAndAilmentMore,
                hitMore: hitMore, ailmentMore: ailmentMore, suspendedSpell: saved,
                targetFilter: targetFilter, onDirectHit: onDirectHit,
                extraCriticalMultiplier: extraCriticalMultiplier);
            if (!contact.IsCompleted) throw new InvalidOperationException("Scheduled suspended spell hit must not yield.");
            contact.GetAwaiter().GetResult();
        }

        void QueueSuspendedMirage(Suspension source, int effect, int level, IReadOnlyDictionary<uint, int> stats,
            (int X, int Y) from, (int X, int Y) aim, Func<uint, SpawnedMonster, Task<long>> replay, int art)
        {
            var grant = source.Grant;
            string cls = VisualClassRow(Player) switch
            {
                0 => "Marauder", 1 => "Witch", 2 => "Scion", 3 => "Ranger", 4 => "Duelist", 5 => "Shadow", _ => "Templar",
            };
            if (Monsters.Find($"Metadata/Monsters/Mirage/{cls}ReplicateClone") is not { Supported: true } variety) return;
            var payload = new Dictionary<uint, int>(stats)
            {
                [Stat.SkillIsNonPathing] = 1,
                [Stat.UsesNoMana] = 1,
                [Stat.ManaCost] = 0,
            };
            var catalog = SkillsFor(Player);
            int originalArt = payload.GetValueOrDefault(Stat.SkillArtVariation);
            // The unparented skill row has its own bounds; separately spawned effects can keep their skin.
            int actorArt = SkillArtBase.ProxyVariation(catalog, effect, art, originalArt);
            if (actorArt != originalArt) payload[Stat.SkillArtVariation] = actorArt;
            if (catalog.FindByRow(SuspendedSpellId, effect, level, [.. payload.Select(kv => (kv.Key, kv.Value))])
                is not { } skill) return;
            if (suspendedMirages is { Count: > 0 } previous
                && (previous[0].Grant != grant || Runtime.Now >= suspendedMirageExpiry))
                ExpireSuspendedMirages();

            var mirage = new SuspendedMirage(grant, from, aim, variety, skill, replay);
            var waiting = suspendedMirages ??= [];
            waiting.Add(mirage);
            // A rate of 0 never recovers. Time takes finite seconds only, and no cooldown at that rate would be 0 / 0.
            int cooldownMs = catalog.CooldownMs(grant.Effect, grant.Level);
            nextSuspendedMirage = Runtime.Now + ProjectileRuntime.Time(cooldownMs <= 0 ? 0
                : Math.Min(1e9, cooldownMs / 1000d / TriggerRecoveryRate(Player, source.Owner)));
            Enqueue(() => SpawnSuspendedMirage(mirage));
            if (waiting.Count == SuspendedMiragesPerRelease)
            {
                suspendedMirages = null;
                (releasingMirages ??= []).AddRange(waiting);
                Enqueue(() => ReleaseSuspendedMirages(waiting));
                return;
            }

            long expiry = suspendedMirageExpiry = Runtime.Now + ProjectileRuntime.Time(source.Duration);
            ScheduleContact(expiry, () => ReferenceEquals(suspendedMirages, waiting) && suspendedMirageExpiry == expiry,
                ExpireSuspendedMirages);
        }

        async Task SpawnSuspendedMirage(SuspendedMirage mirage)
        {
            bool Current() => Active && Player.PlayerLife > 0
                && (suspendedMirages?.Contains(mirage) == true || releasingMirages?.Contains(mirage) == true);
            using (ProjectileMutation(Player, advance: false))
                if (!Current()) return;
            await SpawnMonster(Player, mirage.Variety, (byte)Math.Clamp(Player.Pools.Level, 1, 100), MonsterRarity.Normal,
                mirage.From.X, mirage.From.Y, friendly: true, log: false, scripted: true, nonBlocking: true,
                placement: MonsterPlacement.Established, extraStats: [(Stat.HideMiniLifeBar, 1)],
                ownedLooks: Looks(Player, ItemsOf(Player)), ownedSkills: [mirage.Skill], ownedCurrent: Current,
                owned: (id, body) =>
                {
                    body.DamageImmune = true;
                    body.NoRewards = true;
                    body.Attack = null;
                    mirage.Actor = id;
                    mirage.Body = body;
                });
        }

        Task ReleaseSuspendedMirages(List<SuspendedMirage> group)
        {
            using var mutation = ProjectileMutation(Player, advance: false);
            var grant = SuspendInTimeGrant(Player);
            foreach (var mirage in group)
            {
                if (releasingMirages?.Remove(mirage) != true) continue;
                if (!Active || Player.PlayerLife == 0 || grant != mirage.Grant || mirage.Body is not { } body)
                {
                    RemoveSuspendedMirage(mirage);
                    continue;
                }

                uint actor = mirage.Actor;
                World(actor, InstanceProtocol.ActionStarted(actor, mirage.From.X, mirage.From.Y,
                    mirage.Aim.X, mirage.Aim.Y, SuspendedSpellId, 0xffff, Player.MonsterOrderFlags));
                (releasingMirages ??= []).Add(mirage);
                _ = ReplaySuspendedMirage(mirage, actor, body);
            }
            return Task.CompletedTask;
        }

        async Task ReplaySuspendedMirage(SuspendedMirage mirage, uint actor, SpawnedMonster body)
        {
            long keepUntil = 0;
            try { keepUntil = await mirage.Replay(actor, body); }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
            {
                if (Active) Console.WriteLine($"[gateway] {Player.Connection.Remote} suspended spell could not release: {ex.Message}");
            }
            finally
            {
                using var mutation = ProjectileMutation(Player, advance: false);
                // Let the cast animation finish after the saved spell's last contact.
                ScheduleContact(Math.Max(Runtime.Now, keepUntil) + ProjectileRuntime.Time(1),
                    () => releasingMirages?.Remove(mirage) == true,
                    () => RemoveSuspendedMirage(mirage));
            }
        }

        void ExpireSuspendedMirages()
        {
            if (suspendedMirages is not { } waiting) return;
            suspendedMirages = null;
            foreach (var mirage in waiting) RemoveSuspendedMirage(mirage);
        }

        void RemoveSuspendedMirage(SuspendedMirage mirage, bool retire = false)
        {
            uint actor = mirage.Actor;
            if (actor == 0) return;
            mirage.Actor = 0;
            if (ReferenceEquals(Player.Area.Monsters.GetValueOrDefault(actor), mirage.Body)) Player.Area.Monsters.Remove(actor);
            Player.MinionOrigins.TryRemove(actor, out _);
            if (retire) Player.RetiredCombatObjects.Add(actor);
            else Enqueue(() => SendWorldRemoval(Player, actor));
        }

        void ClearSuspendedMirages()
        {
            if (suspendedMirages is { } waiting)
                foreach (var mirage in waiting) RemoveSuspendedMirage(mirage, retire: true);
            if (releasingMirages is { } released)
                foreach (var mirage in released) RemoveSuspendedMirage(mirage, retire: true);
            suspendedMirages = releasingMirages = null;
        }
    }
}
