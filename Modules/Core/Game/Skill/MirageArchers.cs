using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    static double MirageDamageFactor(IReadOnlyDictionary<uint, int> stats) =>
        Stat.SupportMirageArcherDamagePlusPctFinal is var k ? Math.Max(0, 1 + stats.GetValueOrDefault(k) / 100d) : 1;

    static ProjectileOffense MirageOffense(Player player, ProjectileOffense shot)
    {
        double factor = MirageDamageFactor(shot.SkillStats);
        var caster = CharacterPlayerStats(player);
        // Published graph maps are immutable. Shadow only restrictions that actually exist.
        if (caster is not StatsMap { IsFrozen: true, Parent: null }) caster = new Dictionary<uint, int>(caster);
        if (caster.ContainsKey(Stat.KeystoneAncestralBond) || caster.ContainsKey(Stat.DealNoDamageYourself))
        {
            var mirage = new StatsOverlay(caster, 2);
            mirage.Remove(Stat.KeystoneAncestralBond);
            mirage.Remove(Stat.DealNoDamageYourself);
            caster = mirage.Freeze();
        }
        return shot.ScaleHitAndAilmentDamage(factor) with
        {
            MirageSource = null, Mirage = true, CriticalTrigger = null, ClientPredicted = false,
            ActualCaster = caster, Leech = new(DamagePacket.Empty, DamagePacket.Empty, DamagePacket.Empty)
        };
    }

    public sealed partial class ProjectileSession
    {
        sealed class Archer(ushort skill, SupportedGem source, bool attached, (int X, int Y) origin)
        {
            public readonly ushort Skill = skill;
            public readonly SupportedGem Source = source;
            public readonly bool Attached = attached;
            public readonly (int X, int Y) Origin = origin;
            public long Expires, NextAttack, RefreshedAt = long.MinValue;
            public long VerifiedItemsChanges = -1, VerifiedRuleRuns = long.MinValue, CachedDurationQuanta;
            public uint Actor;
            public ushort Buff;
            public bool BuffShown;
        }
        readonly List<Archer> archers = [];

        // The archer's look (MirageArcherDisplayBuff reads list 0..2).
        static readonly Buff MirageDisplay = new(1748, Visual: 802, List: [0, 0, 0]);

        /// <summary>The id of the skill a player mirage's actor plays: its one granted skill, as a totem's proxy.</summary>
        internal const ushort MirageActionSkill = 0x4000;

        /// <summary>A mirage's shot, drawn by the server (an actor other than the player spawns no projectile on the
        /// client, ProjectileRelease's ClientDrawnVolley): the art the client plays for its own arrows goes with it. Hit
        /// art plays on each enemy the arrow strikes directly. A burst plays wherever the arrow lands, on an enemy or
        /// on the ground at the end of its flight: Caustic Arrow's cloud bursting under its ground.</summary>
        ProjectileOffense MirageShot(ProjectileOffense shot)
        {
            var offense = MirageOffense(Player, shot);
            if (offense.Presentation?.EventEffect is not null) return offense;
            var (hit, burst, primaryEnd) = MirageArt(shot.Effect, SkillArtVariation(Player, shot.Gem));
            if (hit is null && burst is null && primaryEnd is null) return offense;
            // A bow shot already carries its launch height (CaptureGemProjectile), so the art is laid over it.
            return offense with { Presentation = (offense.Presentation ?? new()) with
            {
                EffectLifetime = ProjectileRuntime.Time(1),
                EventEffect = e => e.Kind == ProjectileEventKind.End && primaryEnd is not null
                        && e.Projectile.ParentId == 0 && e.Projectile.Profile.DirectDamage
                        && e.Reason is ProjectileEndReason.Terrain or ProjectileEndReason.Distance or ProjectileEndReason.Lifetime
                            or ProjectileEndReason.Landing or ProjectileEndReason.Enemy ? primaryEnd
                    : e.Kind == ProjectileEventKind.Hit && e.Stage == "direct" ? hit ?? burst
                    : e.Kind == ProjectileEventKind.End && burst is not null && e.Projectile.Profile.DirectDamage
                        && e.Reason is ProjectileEndReason.Terrain or ProjectileEndReason.Distance or ProjectileEndReason.Lifetime
                            or ProjectileEndReason.Landing or ProjectileEndReason.Enemy && e.HitTarget is null ? burst : null,
            } };
        }

        /// <summary>A mirage's arrows as server objects. A profile hides the arrows the client draws for the player's own
        /// shot: Tornado Shot's arrow and its secondary arrows (GatewayProjectileSkillProfiles.TornadoShotChildren), Arrow
        /// Nova's volley. The client draws nothing for the mirage, so those arrows were invisible while they dealt damage.
        /// An arrow that deals no hit stays hidden (Arrow Nova's payload: the rain rig carries its art). Each arrow flies in
        /// the gem's skill effect cosmetic (<paramref name="variation"/>): CaptureGemProjectile already swapped the primary
        /// arrow's own Id, so only the child arrows are swapped here (Tornado Shot's secondary arrows kept the default art).
        /// </summary>
        static ProjectileProfile MirageDrawn(ProjectileProfile profile, int variation, bool child = false) => profile with
        {
            Id = child && variation != 0 ? Art.Projectile(profile.Id, variation) : profile.Id,
            HideVisual = profile.HideVisual && !profile.DirectDamage,
            EndEmission = profile.EndEmission is { } end ? end with { Child = MirageDrawn(end.Child, variation, child: true) } : null,
            TravelEmission = profile.TravelEmission is { } travel
                ? travel with { Child = MirageDrawn(travel.Child, variation, child: true) } : null,
        };

        /// <summary>The skill's own art from SkillArtVariations AnimatedArt (the lighter <c>*_lite</c> copies aside).
        /// Hit art is named <c>*_hit</c> or <c>*_impact</c>: Lightning Arrow's strike from the sky (lightning_arrow_hit),
        /// Ice Shot's cone (ice_shot_hit). Tornado Shot's burst (tornado_shot_impact) plays once when the primary arrow
        /// splits at the end of its flight, not on direct hits. A burst is named <c>*_explosion</c>: Caustic Arrow's
        /// caustic_arrow_explosion. Explosive Arrow's explosion is not a landing burst: ExplosiveArrow draws it when the
        /// fuse ends. Rains draw theirs in ArrowRain. Each is drawn in the gem's skill effect cosmetic
        /// (<paramref name="variation"/>) where the cosmetic has its own art.</summary>
        (string? Hit, string? Burst, string? PrimaryEnd) MirageArt(int effect, int variation)
        {
            string? effectId = SkillsFor(Player).EffectId(effect);
            bool tornadoShot = effectId?.StartsWith("TornadoShot", StringComparison.Ordinal) == true;
            bool skipBurst = effectId?.StartsWith("ExplosiveArrow", StringComparison.Ordinal) == true;
            string? hit = null, burst = null, primaryEnd = null;
            foreach (var (id, ao) in SkillsFor(Player).SkillAnimatedArt(effect))
            {
                if (tornadoShot && id == "tornado_shot_impact")
                    primaryEnd ??= ao;
                else if (hit is null && (id.EndsWith("_hit", StringComparison.Ordinal) || id.EndsWith("_impact", StringComparison.Ordinal)))
                    hit = ao;
                if (!skipBurst && burst is null && id.EndsWith("_explosion", StringComparison.Ordinal))
                    burst = ao;
            }
            string? Worn(string? ao) => ao is null ? null : Art.AnimatedInPlaceOf(ao, variation);
            return (Worn(hit), Worn(burst), Worn(primaryEnd));
        }

        void EndAllMirages(bool retire = false)
        {
            foreach (var a in archers.ToArray()) EndMirage(a, retire);
        }

        void StartMirage(Archer current, double attackSpeedFactor)
        {
            bool started = SpawnPlayerMirage(current.Skill, current.Source, current.Attached,
                () => current.Attached ? Player.Walk.Position(Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond) : current.Origin,
                () => Active && archers.Contains(current), id => current.Actor = id, () =>
                {
                    if (!current.Attached) return;
                    current.BuffShown = true;
                    // Native MirageArcherVisualBuff reads list[0] in its constructor and destructor.
                    Player.Area.Buffs.Set(Player.Id, new(1017, Player.Id, List: [0]));
                }, attackSpeedFactor);
            if (started) current.Buff = Player.NextBuff++;
        }

        /// <summary>Spawns the player's class mirage (Metadata/Monsters/Mirage/&lt;Class&gt;Mirage) in the player's looks,
        /// carrying one of the player's skills, as Mirage Archer and Vaal Ice Shot's Mirage Sharpshooters do. False when
        /// the mirage monster is unsupported; the spawn itself is queued and checks <paramref name="current"/>.</summary>
        bool SpawnPlayerMirage(ushort skillId, SupportedGem source, bool attached, Func<(int X, int Y)> at,
            Func<bool> current, Action<uint> spawned, Action? shown = null, double attackSpeedFactor = 1)
        {
            string name = Player.Character.ClassRow switch
            { 0 => "Marauder", 1 => "Witch", 2 => "Scion", 3 => "Ranger", 4 => "Duelist", 5 => "Shadow", _ => "Templar" };
            if (Monsters.Find($"Metadata/Monsters/Mirage/{name}Mirage") is not { Supported: true } variety) return false;
            // The actor's skill is the owner's, carried as a ballista's proxy carries it: with the owner's bow, its type
            // and the mirage's attack rate (the gem's stats alone played no attack: the archer neither drew nor turned),
            // no pathing (it shoots from where it stands) and the owner's skill as its parent.
            var stats = new Dictionary<uint, int>(source.Stats);
            if (Stat.SkillUsedByMirageArcher is var mirage) stats[mirage] = 1;
            stats[Stat.SkillIsNonPathing] = 1;
            if (SkillsFor(Player).IsAttack(source.Effect))
                AddProxyAttackStats(Player, stats, SupportedAttackSeconds(Player, skillId) / Math.Max(.01, attackSpeedFactor));
            var skill = SkillsFor(Player).FindByRow(MirageActionSkill, source.Effect, source.Level,
                [.. stats.Select(p => (p.Key, p.Value))]) is { } granted ? granted with { Parent = (Player.Id, skillId) } : null;
            var looks = Looks(Player, ItemsOf(Player));
            Enqueue(async () =>
            {
                if (!current()) return;
                var position = at();
                uint actorId = 0;
                await SpawnMonster(Player, variety, (byte)Math.Clamp(Player.Pools.Level, 1, 100),
                    MonsterRarity.Normal, position.X, position.Y, friendly: true, log: false,
                    ownedLooks: looks, ownedSkills: skill is null ? [] : [skill],
                    attachTo: attached ? (Player.Id, "Head_Attachment", 0, 3) : null, ownedCurrent: current,
                    owned: (id, actor) =>
                    {
                        actorId = id;
                        spawned(id);
                        actor.NoRewards = true; actor.EntranceGrace = true; actor.Attack = null;
                    });
                if (actorId == 0 || !current()) return;
                Player.Area.Buffs.Set(actorId, MirageDisplay);
                shown?.Invoke();
            });
            return true;
        }

        void EndMirage(Archer current, bool retire = false)
        {
            archers.Remove(current);
            if (current.Actor != 0)
            {
                Player.Area.Monsters.Remove(current.Actor);
                Player.MinionOrigins.TryRemove(current.Actor, out _);
            }
            if (retire)
            {
                if (current.Actor != 0) Player.RetiredCombatObjects.Add(current.Actor);
                if (current.BuffShown && !archers.Any(a => a.BuffShown)) Player.Area.Buffs.Clear(Player.Id, 1017, Player.Id);
                return;
            }
            Enqueue(async () =>
            {
                if (current.BuffShown && !archers.Any(a => a.BuffShown)) Player.Area.Buffs.Clear(Player.Id, 1017, Player.Id);
                if (current.Actor != 0)
                    await SendWorldRemoval(Player, current.Actor);
            });
        }

        static (uint Id, (int X, int Y) At)? MirageTarget(World area, (int X, int Y) from, double at)
        {
            const int range = 80;
            (uint Id, (int X, int Y) At)? target = null;
            double shortest = double.PositiveInfinity;
            foreach (var (id, monster) in area.MonstersNear(from, range))
            {
                // As a minion's: nothing held by an encounter (an imprisoned Essence monster) or that cannot be damaged.
                if (!monster.Hostile || monster.Dead || monster.Life == 0 || !MinionMayTarget(monster) || monster.WorldHidden) continue;
                var position = monster.Walk.Position(at);
                double distance = Dist(from, position);
                if (distance <= range && distance < shortest)
                {
                    target = (id, position);
                    shortest = distance;
                }
            }
            return target;
        }

        void MirageOnArrowHit(ProjectileOffense shot)
        {
            if (shot.MirageSource is not { } source) return;
            // Multi-target AoE arrow hits in the same frame/volley would otherwise re-validate SupportedSkill
            // and read stats hundreds of times to write the identical duration onto the same attached archer.
            if (archers.Count == 1 && archers[0].Attached && archers[0].Skill == shot.SourceSkill)
            {
                var existing = archers[0];
                if (ReferenceEquals(existing.Source, source) || SameTriggerSource(existing.Source, source))
                {
                    if (existing.RefreshedAt == Runtime.Now) return;
                    long curItems = ItemsOfUnread(this.Player).Changes;
                    long curRuns = this.Player.StatsComp.Graph?.RuleRuns ?? -1;
                    if (existing.CachedDurationQuanta > 0 && existing.VerifiedItemsChanges == curItems && existing.VerifiedRuleRuns == curRuns)
                    {
                        existing.Expires = Runtime.Now + existing.CachedDurationQuanta;
                        existing.RefreshedAt = Runtime.Now;
                        return;
                    }
                }
            }
            if (!WeaponProfileFor(this.Player, activeSet: true).Bow
                || !SameTriggerSource(source, SupportedSkill(this.Player, shot.SourceSkill))) return;
            int Own(uint key) => source.Stats.GetValueOrDefault(key);
            var playerStats = CharacterPlayerStats(this.Player);
            int PlayerStat(uint key) => playerStats.GetValueOrDefault(key);
            double seconds = SkillDurationModifiers.Seconds(Own(Stat.SupportMirageArcherBaseDuration), PlayerStat, Own)
                * Math.Max(0, 1 + (PlayerStat(Stat.MirageArcherDurationPlusPct) + Own(Stat.MirageArcherDurationPlusPct)) / 100d);
            if (seconds <= 0) return;
            long durationQuanta = ProjectileRuntime.Time(seconds);
            long end = Runtime.Now + durationQuanta;
            long verifiedItems = ItemsOfUnread(this.Player).Changes;
            long verifiedRuns = this.Player.StatsComp.Graph?.RuleRuns ?? -1;
            bool detached = PlayerStat(Stat.MirageArchersDoNotAttach) != 0;
            double nowAtSummon = Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
            var summonPos = this.Player.Walk.Position(nowAtSummon);
            if (detached)
            {
                int maxArchers = Math.Max(1, 1 + Math.Max(0, PlayerStat(Stat.AdditionalMaxMirageArchers)));
                int minRadius = Math.Max(0, PlayerStat(Stat.CannotSummonMirageArcherIfNearMirageArcherRadius));
                foreach (var existing in archers)
                {
                    if (!existing.Attached && minRadius > 0 && Dist(summonPos, existing.Origin) < minRadius)
                        return;
                }
                while (archers.Count >= maxArchers)
                    EndMirage(archers[0]);
            }
            else
            {
                if (archers.Count == 1 && archers[0].Attached && archers[0].Skill == shot.SourceSkill && SameTriggerSource(archers[0].Source, source))
                {
                    archers[0].Expires = end;
                    archers[0].RefreshedAt = Runtime.Now;
                    archers[0].CachedDurationQuanta = durationQuanta;
                    archers[0].VerifiedItemsChanges = verifiedItems;
                    archers[0].VerifiedRuleRuns = verifiedRuns;
                    return;
                }
                EndAllMirages();
            }
            var current = new Archer(shot.SourceSkill, source, attached: !detached, origin: summonPos)
            {
                Expires = end,
                RefreshedAt = Runtime.Now,
                CachedDurationQuanta = durationQuanta,
                VerifiedItemsChanges = verifiedItems,
                VerifiedRuleRuns = verifiedRuns,
            };
            archers.Add(current);
            double factor = Math.Max(.01, 1 + Own(Stat.SupportMirageArcherAttackSpeedPlusPctFinal) / 100d);
            StartMirage(current, factor);
            bool scourge = IsChannelledScourgeArrow(source.Effect);
            int scourgeStages = scourge ? ScourgeMaxStages(source) : 0;
            // The mirage releases Scourge Arrow after channelling all stages at its own attack speed.
            long Interval() => Math.Max(ProjectileRuntime.TickQuanta,
                ProjectileRuntime.Time(SupportedAttackSeconds(Player, current.Skill) / factor)) * Math.Max(1, scourgeStages);
            bool CanFire() => archers.Contains(current) && Runtime.Now < current.Expires && Player.PlayerLife != 0
                && WeaponProfileFor(Player, activeSet: true).Bow
                && SameTriggerSource(current.Source, SupportedSkill(Player, current.Skill));

            current.NextAttack = Runtime.Now + Interval();
            void Fire()
            {
                if (!archers.Contains(current)) return;
                if (!CanFire())
                {
                    EndMirage(current);
                    return;
                }
                if (Runtime.Now >= current.NextAttack)
                {
                    long interval = Interval();
                    double now = Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
                    var from = current.Attached ? this.Player.Walk.Position(now) : current.Origin;
                    var target = MirageTarget(Player.Area, from, now);
                    if (target is (var targetId, var aim))
                    {
                        var gem = GemSkillEffects(Player).FirstOrDefault(g => g.Id == current.Skill);
                        if (gem.Name is not null)
                        {
                            if (current.Actor != 0)
                            {
                                if (current.Attached && this.Player.Area.Monsters.TryGetValue(current.Actor, out var actor)) actor.Walk.Teleport(from.X, from.Y, now);
                                // The actor's own skill (MirageActionSkill) at the enemy, as a Mirage Warrior's: the client
                                // turns the archer to it and plays the bow's attack.
                                WorldRecords(current.Actor, () => archers.Contains(current)
                                    ? [InstanceProtocol.ActionStarted(current.Actor, from.X, from.Y, aim.X, aim.Y,
                                        MirageActionSkill, 0xffff, Player.MonsterOrderFlags, targetObjectId: targetId),
                                        InstanceProtocol.ActionEnded(current.Actor)] : null);
                            }
                            var crit = CaptureSkillCriticalRoll(this.Player, current.Skill);
                            // Occupying Force: a detached archer shoots from where it stands, so the volley's travel (Arrow
                            // Nova's payload) and a rain's line (Artillery) start there, not at the player.
                            (int X, int Y)? detachedFrom = current.Attached ? null : (from.X, from.Y);
                            string? effect = SkillsFor(Player).EffectId(gem.Effect);
                            if (ArrowRain(effect))
                                ReleaseArrowRain(this, current.Skill, gem, aim, crit, 0, mirage: true, from: detachedFrom);
                            else if (IsBarrageGem(effect))
                            {
                                ushort sequence = unchecked((ushort)++seed);
                                ScheduleBarrage(Player, this, current.Skill, gem.Effect, now,
                                    interval / (double)ProjectileRuntime.QuantaPerSecond, sequence, CanFire, firstRelease =>
                                    {
                                        var use = CaptureGemProjectile(Player, this, current.Skill, gem, aim, crit, sequence,
                                            releaseDelay: firstRelease, from: detachedFrom, fromMirage: true);
                                        return use with { Profile = MirageDrawn(use.Profile, SkillArtVariation(Player, gem.Gem)),
                                            Payload = MirageShot((ProjectileOffense)use.Payload!) };
                                    });
                            }
                            else if (ResolveProjectileDefinition(gem.Effect) is not null)
                            {
                                var use = CaptureGemProjectile(this.Player, this, current.Skill, gem, aim, crit,
                                    from: detachedFrom, fromMirage: true);
                                var shot = (ProjectileOffense)use.Payload!;
                                if (scourge) shot = ScourgeWithStages(shot, scourgeStages, scourgeStages);
                                Runtime.Release(use with { Seed = ++seed, Profile = MirageDrawn(use.Profile, SkillArtVariation(Player, gem.Gem)),
                                    Payload = MirageShot(shot) });
                            }
                        }
                    }
                    current.NextAttack = Runtime.Now + (target is null ? ProjectileRuntime.QuantaPerSecond / 10 : interval);
                }
                Runtime.Schedule(Math.Min(current.Expires, current.NextAttack), Fire);
            }
            Runtime.Schedule(Math.Min(current.Expires, current.NextAttack), Fire);
        }
    }
}

