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
        var caster = new Dictionary<uint, int>(CharacterPlayerStats(player));
        // These restrictions belong to the player using the skill himself, not to the mirage.
        foreach (uint name in new[] { Stat.KeystoneAncestralBond, Stat.DealNoDamageYourself })
            caster.Remove(name);
        return shot with
        {
            MirageSource = null, Mirage = true, CriticalTrigger = null, ClientPredicted = false,
            ActualCaster = caster, Leech = new(DamagePacket.Empty, DamagePacket.Empty, DamagePacket.Empty),
            Hit = shot.Hit.Scale(factor), AreaHit = shot.AreaHit?.Scale(factor),
            Ignite = shot.Ignite.ScaleDamage(factor),
            Poison = shot.Poison with { Min = shot.Poison.Min * factor, Max = shot.Poison.Max * factor,
                CriticalMin = shot.Poison.CriticalMin * factor, CriticalMax = shot.Poison.CriticalMax * factor },
            Bleed = shot.Bleed with { Min = shot.Bleed.Min * factor, Max = shot.Bleed.Max * factor,
                CriticalMin = shot.Bleed.CriticalMin * factor, CriticalMax = shot.Bleed.CriticalMax * factor }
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
            public long Expires, NextAttack;
            public uint Actor;
            public ushort Buff;
            public bool BuffShown;
        }
        readonly List<Archer> archers = [];

        // The archer's look (MirageArcherDisplayBuff reads list 0..2).
        static readonly Buff MirageDisplay = new(1748, Visual: 802, List: [0, 0, 0]);

        void EndAllMirages(bool retire = false)
        {
            foreach (var a in archers.ToArray()) EndMirage(a, retire);
        }

        void StartMirage(Archer current)
        {
            string name = Player.Character.ClassRow switch
            { 0 => "Marauder", 1 => "Witch", 2 => "Scion", 3 => "Ranger", 4 => "Duelist", 5 => "Shadow", _ => "Templar" };
            if (Monsters.Find($"Metadata/Monsters/Mirage/{name}Mirage") is not { Supported: true } variety) return;
            current.Buff = Player.NextBuff++;
            Enqueue(async () =>
            {
                bool Current() => Active && archers.Contains(current);
                if (!Current()) return;
                var at = current.Attached ? Player.Walk.Position(Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond) : current.Origin;
                var stats = new Dictionary<uint, int>(current.Source.Stats);
                if (Stat.SkillUsedByMirageArcher is var mirage) stats[mirage] = 1;
                var skill = SkillsFor(Player).FindByRow(current.Skill, current.Source.Effect, current.Source.Level,
                    [.. stats.Select(p => (p.Key, p.Value))]);
                await SpawnMonster(Player, variety, (byte)Math.Clamp(Player.Pools.Level, 1, 100),
                    MonsterRarity.Normal, at.X, at.Y, friendly: true, log: false,
                    ownedLooks: Looks(Player, ItemsOf(Player)), ownedSkills: skill is null ? [] : [skill],
                    attachTo: current.Attached ? (Player.Id, "Head_Attachment", 0, 3) : null, ownedCurrent: Current,
                    owned: (id, actor) =>
                    {
                        current.Actor = id;
                        actor.NoRewards = true; actor.EntranceGrace = true; actor.Attack = null;
                    });
                if (current.Actor == 0) return;
                if (!Current()) return;
                Player.Area.Buffs.Set(current.Actor, MirageDisplay);
                if (current.Attached)
                {
                    current.BuffShown = true;
                    // Native MirageArcherVisualBuff reads list[0] in its constructor and destructor.
                    Player.Area.Buffs.Set(Player.Id, new(1017, Player.Id, List: [0]));
                }
            });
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

        static (int X, int Y)? MirageTarget(GameArea area, (int X, int Y) from, double at)
        {
            const int range = 80;
            (int X, int Y)? target = null;
            double shortest = double.PositiveInfinity;
            foreach (var (_, monster) in area.MonstersNear(from, range))
            {
                if (!monster.Hostile || monster.Dead || monster.Life == 0) continue;
                var position = monster.Walk.Position(at);
                double distance = Dist(from, position);
                if (distance <= range && distance < shortest)
                {
                    target = position;
                    shortest = distance;
                }
            }
            return target;
        }

        sealed class VaalIceShotMirage(ushort skill, SupportedGem source, (int X, int Y) at, double damageMore)
        {
            public readonly ushort Skill = skill;
            public readonly SupportedGem Source = source;
            public readonly (int X, int Y) At = at;
            public readonly double DamageMore = damageMore;
            public long Expires, NextAttack;
        }
        readonly List<VaalIceShotMirage> vaalIceShotMirages = [];

        static readonly uint MaxVaalIceShotMiragesStat = Stat.Of("maximum_number_of_vaal_ice_shot_mirages");

        internal void SpawnVaalIceShotMirage(ushort skillId,
            (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            VaalUseReservation paid, (int X, int Y) aim)
        {
            var source = SupportedSkill(Player, skillId);
            if (!WeaponProfileFor(Player, activeSet: true).Bow) return;
            var playerStats = CharacterPlayerStats(Player);
            int Own(uint key) => source.Stats.GetValueOrDefault(key);
            int PlayerStat(uint key) => playerStats.GetValueOrDefault(key);
            double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), PlayerStat, Own,
                SkillDurationModifiers.Kinds.Vaal);
            if (seconds <= 0) return;
            int maxMirages = Math.Max(1, Own(MaxVaalIceShotMiragesStat));
            while (vaalIceShotMirages.Count >= maxMirages)
                EndVaalIceShotMirage(vaalIceShotMirages[0]);
            double now = ProjectileWorldTime(Player);
            var at = Player.Walk.Position(now);
            var mirage = new VaalIceShotMirage(skillId, source, at, paid.PactDamageMore)
            {
                Expires = Runtime.Now + ProjectileRuntime.Time(seconds),
            };
            vaalIceShotMirages.Add(mirage);
            long Interval() => Math.Max(ProjectileRuntime.TickQuanta, ProjectileRuntime.Time(SupportedAttackSeconds(Player, skillId)));
            mirage.NextAttack = Runtime.Now + ProjectileRuntime.Time(0.25);

            void Fire()
            {
                if (!vaalIceShotMirages.Contains(mirage)) return;
                if (!Active || Runtime.Now >= mirage.Expires || Player.PlayerLife == 0 || !WeaponProfileFor(Player, activeSet: true).Bow)
                {
                    EndVaalIceShotMirage(mirage);
                    return;
                }
                if (Runtime.Now >= mirage.NextAttack)
                {
                    double fireNow = Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
                    var target = MirageTarget(Player.Area, mirage.At, fireNow) ?? aim;
                    var currentGem = GemSkillEffects(Player).FirstOrDefault(g => g.Id == mirage.Skill);
                    if (currentGem.Name is not null && ResolveProjectileDefinition(currentGem.Effect) is not null)
                    {
                        var crit = CaptureSkillCriticalRoll(Player, mirage.Skill);
                        var use = CaptureGemProjectile(Player, this, mirage.Skill, currentGem, target, crit,
                            fromMirage: true, reoccurrenceMore: mirage.DamageMore);
                        // vaal_ice_shot_modifiers_to_projectile_count_do_not_apply_to_mirages: each mirage fires a single arrow.
                        var single = use with
                        {
                            Seed = ++seed,
                            Origin = Vector(mirage.At),
                            Profile = use.Profile with { Count = 1, NativeVolley = null },
                            Payload = MirageOffense(Player, (ProjectileOffense)use.Payload!) with
                            {
                                Hit = ((ProjectileOffense)use.Payload!).Hit,
                                AreaHit = ((ProjectileOffense)use.Payload!).AreaHit,
                                Ignite = ((ProjectileOffense)use.Payload!).Ignite,
                                Poison = ((ProjectileOffense)use.Payload!).Poison,
                                Bleed = ((ProjectileOffense)use.Payload!).Bleed,
                            },
                        };
                        Runtime.Release(single);
                    }
                    mirage.NextAttack = Runtime.Now + Interval();
                }
                Runtime.Schedule(Math.Min(mirage.Expires, mirage.NextAttack), Fire);
            }
            Runtime.Schedule(Math.Min(mirage.Expires, mirage.NextAttack), Fire);
        }

        void EndVaalIceShotMirage(VaalIceShotMirage mirage) =>
            vaalIceShotMirages.Remove(mirage);

        void EndVaalIceShotMirages()
        {
            vaalIceShotMirages.Clear();
        }

        void MirageOnArrowHit(ProjectileOffense shot)
        {
            if (shot.MirageSource is not { } source || !WeaponProfileFor(this.Player, activeSet: true).Bow
                || !SameTriggerSource(source, SupportedSkill(this.Player, shot.SourceSkill))) return;
            int Own(uint key) => source.Stats.GetValueOrDefault(key);
            var playerStats = CharacterPlayerStats(this.Player);
            int PlayerStat(uint key) => playerStats.GetValueOrDefault(key);
            double seconds = SkillDurationModifiers.Seconds(Own(Stat.SupportMirageArcherBaseDuration), PlayerStat, Own)
                * Math.Max(0, 1 + (PlayerStat(Stat.MirageArcherDurationPlusPct) + Own(Stat.MirageArcherDurationPlusPct)) / 100d);
            if (seconds <= 0) return;
            long end = Runtime.Now + ProjectileRuntime.Time(seconds);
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
                    return;
                }
                EndAllMirages();
            }
            var current = new Archer(shot.SourceSkill, source, attached: !detached, origin: summonPos) { Expires = end };
            archers.Add(current);
            StartMirage(current);
            double factor = Math.Max(.01, 1 + Own(Stat.SupportMirageArcherAttackSpeedPlusPctFinal) / 100d);
            long Interval() => Math.Max(ProjectileRuntime.TickQuanta, ProjectileRuntime.Time(SupportedAttackSeconds(this.Player, current.Skill) / factor));
            current.NextAttack = Runtime.Now + Interval();
            void Fire()
            {
                if (!archers.Contains(current)) return;
                if (Runtime.Now >= current.Expires || this.Player.PlayerLife == 0 || !WeaponProfileFor(this.Player, activeSet: true).Bow
                    || !SameTriggerSource(current.Source, SupportedSkill(this.Player, current.Skill)))
                {
                    EndMirage(current);
                    return;
                }
                if (Runtime.Now >= current.NextAttack)
                {
                    double now = Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
                    var from = current.Attached ? this.Player.Walk.Position(now) : current.Origin;
                    var target = MirageTarget(Player.Area, from, now);
                    if (target is { } aim)
                    {
                        var gem = GemSkillEffects(Player).FirstOrDefault(g => g.Id == current.Skill);
                        if (gem.Name is not null)
                        {
                            if (current.Actor != 0)
                            {
                                if (current.Attached && this.Player.Area.Monsters.TryGetValue(current.Actor, out var actor)) actor.Walk.Teleport(from.X, from.Y, now);
                                WorldRecords(current.Actor, () => archers.Contains(current)
                                    ? [InstanceProtocol.ActionStarted(current.Actor, from.X, from.Y, aim.X, aim.Y,
                                        current.Skill, 0xffff, 0x0408), InstanceProtocol.ActionEnded(current.Actor)] : null);
                            }
                            var crit = CaptureSkillCriticalRoll(this.Player, current.Skill);
                            // Occupying Force: a detached archer shoots from where it stands, so the volley's travel (Arrow
                            // Nova's payload) and a rain's line (Artillery) start there, not at the player.
                            (int X, int Y)? detachedFrom = current.Attached ? null : (from.X, from.Y);
                            if (ArrowRain(SkillsFor(this.Player).EffectId(gem.Effect)))
                                ReleaseArrowRain(this, current.Skill, gem, ((int X, int Y))aim, crit, 0, mirage: true, from: detachedFrom);
                            else if (ResolveProjectileDefinition(gem.Effect) is not null)
                            {
                                var use = CaptureGemProjectile(this.Player, this, current.Skill, gem, ((int X, int Y))aim, crit,
                                    from: detachedFrom, fromMirage: true);
                                Runtime.Release(use with { Seed = ++seed, Payload = MirageOffense(this.Player, (ProjectileOffense)use.Payload!) });
                            }
                        }
                    }
                    current.NextAttack = Runtime.Now + (target is null ? ProjectileRuntime.QuantaPerSecond / 10 : Interval());
                }
                Runtime.Schedule(Math.Min(current.Expires, current.NextAttack), Fire);
            }
            Runtime.Schedule(Math.Min(current.Expires, current.NextAttack), Fire);
        }
    }
}

