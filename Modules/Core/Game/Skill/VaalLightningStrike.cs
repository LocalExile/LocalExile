using GameServer.Core.Projectiles;

public static partial class Game
{
    const string VaalLightningStrikeEffect = "VaalLightningStrike";
    const string VaalLightningStrikeCorpseProtection = "VaalLightningStrike/AttachedOrb";

    public sealed partial class ProjectileSession
    {
        const ushort VaalLightningStrikeOrbBuff = 1132;
        const string VaalLightningStrikeOrbArt = "Metadata/Effects/Spells/lightning_strike/vaalorb.ao";
        const int VaalLightningStrikeTargetRange = 40;
        const double VaalLightningStrikeBasePulseSeconds = .5;
        readonly HashSet<Action> vaalLightningStrikeOrbRemovals = [];

        internal bool ScheduleVaalLightningStrike(
            (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            (int X, int Y) aim, uint targetId, ushort sequence, double contactAt, double attackSeconds, Func<bool> current,
            VaalUseReservation paid)
        {
            using var mutation = ProjectileMutation(Player, advance: false);
            if (!Active || !current() || !paid.Executed) return false;

            var area = Player.Area;
            var hand = AttackHandFor(Player, gem.Id, sequence);
            var weapon = hand == AttackHand.Off ? OffhandWeaponFor(Player) ?? WeaponFor(Player) : WeaponFor(Player);
            double speedAdjustedPulse = VaalLightningStrikeBasePulseSeconds * attackSeconds / (weapon.AttackMs / 1000d);
            long pulseInterval = Math.Max(ProjectileRuntime.TickQuanta, ProjectileRuntime.Time(speedAdjustedPulse));
            var source = SupportedSkill(Player, gem.Id);
            var sacrifice = new SacrificeUse(Player, gem.Id, gem.Effect, gem.Gem);
            var critical = paid.CriticalRoll ?? CaptureSkillCriticalRoll(Player, gem.Id);
            int Own(uint stat) => source.Stats.GetValueOrDefault(stat);
            double overheat = ConsumeOverheatAilmentMore(Player, Own, ProjectileWorldTime(Player));
            bool OrbCurrent() => Active && Player.PlayerLife > 0 && ReferenceEquals(Player.Area, area)
                && paid.Epoch == Player.ProjectileEpoch && sacrifice.Current
                && SameTriggerSource(source, SupportedSkill(Player, gem.Id));

            ScheduleContact(ProjectileRuntime.Time(contactAt), () => current() && OrbCurrent(), PlaceOrb);
            return true;

            void PlaceOrb()
            {
                double now = ProjectileWorldTime(Player);
                var from = Player.Walk.Position(now);
                double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration),
                    CharacterPlayerStats(Player).GetValueOrDefault, Own, DurationKinds(Player, gem.Effect));
                if (duration <= 0) return;

                int reach = MeleeSkillReach(Player, weapon, gem.Effect, source.Stats);
                var direction = Vector(aim) - Vector(from);
                var at = RoundCell(Vector(from) + direction.Unit * Math.Min(direction.Length, reach));
                if (!Player.Layout.WalkableFor(at.X, at.Y, 0) || !MeleeArcSight(Player, from, at)) at = from;
                var captured = CaptureGemProjectile(Player, this, gem.Id, gem, aim, critical, weaponHand: null,
                    sequence: sequence, sacrifice: sacrifice, from: at, capturedSkill: source,
                    hitAndAilmentMore: paid.PactDamageMore, capturedOverheat: overheat);
                uint hostId = LightningStrikeTarget(Player, from, aim, targetId, now, reach - WeaponFor(Player).Range);
                SpawnedMonster? host = null;
                if (area.Monsters.GetValueOrDefault(hostId) is { WorldHidden: false } target)
                {
                    ChangeCorpseProtection(target, 1);
                    bool landed = false;
                    try
                    {
                        HitHost(from, target.Walk.Position(now), hostId, strike: true, () => landed = true);
                    }
                    finally
                    {
                        if (!landed) ChangeCorpseProtection(target, -1);
                    }
                    if (landed)
                    {
                        host = target;
                        at = host.Walk.Position(now);
                    }
                }

                ushort tag = unchecked((ushort)paid.Action);
                long lifetime = ProjectileRuntime.Time(duration);
                long expires = Runtime.Now + lifetime;
                var offense = (ProjectileOffense)captured.Payload!;
                var profile = captured.Profile with { NativeVolley = null, SpreadRadians = Math.PI };
                Action? removeVisual = null;
                if (host is not null)
                {
                    area.Buffs.Set(hostId, new(VaalLightningStrikeOrbBuff, Player.Id, gem.Id,
                        U68: Buff.Seconds(duration), Tag: tag));
                    offense = offense with { ExcludedTarget = ActorKey(hostId, host) };
                }
                else
                    Effect(at.X, at.Y, VaalLightningStrikeOrbArt, lifetime, captureRemoval: remove => removeVisual = remove);

                vaalLightningStrikeOrbRemovals.Add(Remove);
                ScheduleContact(expires, () => true, Remove);
                SchedulePulse(Runtime.Now + pulseInterval);

                void SchedulePulse(long pulse)
                {
                    if (pulse >= expires) return;
                    ScheduleContact(pulse, () => true, () =>
                    {
                        if (!OrbCurrent()) { Remove(); return; }
                        double time = ProjectileWorldTime(Player);
                        if (host is not null && ReferenceEquals(area.Monsters.GetValueOrDefault(hostId), host))
                        {
                            at = host.Walk.Position(time);
                            if (!host.Dead && host.Life > 0) HitHost(at, at, hostId, strike: false, null);
                        }

                        var origin = Vector(at);
                        var nearby = area.MonstersNear(at, VaalLightningStrikeTargetRange)
                            .Where(e => (host is null || e.Key != hostId) && e.Value is { Hostile: true, Dead: false, Life: > 0,
                                OwnerId: null, WorldHidden: false, Invulnerable: false })
                            .Select(e => (e.Key, At: e.Value.Walk.Position(time)))
                            .Where(e => Dist(at, e.At) <= VaalLightningStrikeTargetRange && MeleeArcSight(Player, at, e.At))
                            .OrderBy(e => Dist(at, e.At)).ThenBy(e => e.Key).FirstOrDefault();
                        if (nearby.Key != 0)
                            ReleaseNow(captured with { Origin = origin, Aim = Vector(nearby.At), ReturnPoint = origin,
                                Profile = profile, Payload = offense, CanEmit = OrbCurrent });
                        SchedulePulse(pulse + pulseInterval);
                    });
                }

                void Remove()
                {
                    if (!vaalLightningStrikeOrbRemovals.Remove(Remove)) return;
                    if (host is not null)
                    {
                        area.Buffs.Clear(hostId, VaalLightningStrikeOrbBuff, Player.Id, tag: tag);
                        ChangeCorpseProtection(host, -1);
                    }
                    removeVisual?.Invoke();
                }
            }

            void HitHost((int X, int Y) from, (int X, int Y) at, uint id, bool strike, Action? landed)
            {
                var contact = AreaSkillHitForUse(null, Player, gem.Id, gem, from, at, immediate: true,
                    sequence: sequence, melee: strike, criticalRoll: critical, sacrifice: sacrifice, triggeredCurrent: OrbCurrent,
                    hitAndAilmentMore: paid.PactDamageMore, scheduledSession: this, savedVaalPayment: paid,
                    singleStrikeTarget: id, contactTargets: [id], onHit: landed is null ? null : _ => landed(),
                    allowMeleeSplash: strike, triggeredSpellSource: source, projectileImpact: !strike, ailmentMore: overheat);
                if (!contact.IsCompleted) throw new InvalidOperationException("Scheduled Vaal Lightning Strike contact must not yield.");
                contact.GetAwaiter().GetResult();
            }
        }

        static void ChangeCorpseProtection(SpawnedMonster host, int change)
        {
            int count = (host.TemporaryStats.GetValueOrDefault(VaalLightningStrikeCorpseProtection)
                ?.GetValueOrDefault(Stat.CorpseCannotBeDestroyed) ?? 0) + change;
            if (count > 0)
                host.SetTemporaryStats(VaalLightningStrikeCorpseProtection,
                    new Dictionary<uint, int> { [Stat.CorpseCannotBeDestroyed] = count });
            else
                host.RemoveTemporaryStats(VaalLightningStrikeCorpseProtection);
        }

        void ClearVaalLightningStrikeOrbs()
        {
            foreach (var remove in vaalLightningStrikeOrbRemovals.ToArray()) remove();
        }
    }
}
