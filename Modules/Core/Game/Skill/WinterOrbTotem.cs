using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

static partial class Game
{
    sealed class WinterOrbTotem
    {
        public int Stages;
        public double NextStageAt;
        public double NextFireAt;
        public double NextDecayAt;
        public double DecaySeconds;
    }

    static readonly RuleTable<TotemState.Totem, WinterOrbTotem> WinterOrbTotems = new();
    static readonly uint[] WinterOrbTotemStagesList = [0, 0, 1];
    static readonly uint[] WinterOrbCelestialTotemStagesList = [0, 1, 1];

    static void RetireWinterOrbTotem(Player player, TotemState.Totem totem)
    {
        if (WinterOrbTotems.Remove(totem))
            player.Area.Buffs.Clear(totem.Id, WinterOrbStagesBuffRow, totem.Id);
    }

    static void TickWinterOrbTotem(Player player, TotemState.Totem totem, double range, double now,
        WorldRecordBuilder bytes, uint gem)
    {
        range = Math.Min(range, SystemSettings.Default.ProjectileMaximumRangeCells);
        var target = PickSpellTotemTarget(player, totem, range, now, preferSight: true);
        if (TotemCastSeconds(player, totem, now) is not double castSeconds) return;
        if (target.Monster is not null && !WinterOrbTerrainClear(player, ProjectilesFor(player), totem.At, target.Pos))
            target = default;
        if (target.Monster is null && !WinterOrbTotems.TryGetValue(totem, out _)) return;

        var orb = WinterOrbTotems.GetValue(totem, static _ => new());
        var channel = TotemChannels.GetValue(totem, static _ => new());
        var supported = SupportedSkill(player, totem.SkillId);
        var own = supported.Stats;
        int additiveCastSpeed = TotemAdditiveCastSpeedPct(player, totem, now, own);
        bool changed = false;
        if (target.Monster is not null)
        {
            channel.UpdateHitFactor(supported);
            if (!channel.Active)
            {
                bool firstStage = orb.Stages == 0;
                orb.Stages = Math.Max(1, orb.Stages);
                orb.NextStageAt = now + castSeconds;
                double nextFire = now + WinterOrbFireSeconds(own, additiveCastSpeed, orb.Stages, channelling: true);
                orb.NextFireAt = firstStage ? nextFire : Math.Min(orb.NextFireAt, nextFire);
                channel.Active = true;
                channel.Sequence = ++totem.Sequence;
                var aim = NonZeroTotemAim(totem.At, target.Pos);
                bytes.World(totem.Id, InstanceProtocol.ActionStarted(totem.Id, totem.At.X, totem.At.Y, aim.X, aim.Y,
                    0x4000, channel.Sequence, player.MonsterOrderFlags));
                changed = true;
            }
            else if (now >= orb.NextStageAt)
            {
                int stages = Math.Min(orb.Stages + 1, WinterOrbMaxStages(own, CharacterPlayerStats(player)));
                changed = stages != orb.Stages;
                orb.Stages = stages;
                orb.NextStageAt = now + castSeconds;
            }
            if (now >= orb.NextFireAt)
            {
                double interval = WinterOrbFireSeconds(own, additiveCastSpeed, orb.Stages, channelling: true);
                do orb.NextFireAt += interval; while (orb.NextFireAt <= now);
                var session = ProjectilesFor(player);
                session.ReleaseWinterOrbTotemVolley(totem, supported, target.Pos, channel.Sequence, orb.Stages);
            }
            totem.NextCast = Math.Min(orb.NextStageAt, orb.NextFireAt);
        }
        else
        {
            if (channel.Active)
            {
                StopTotemChannel(player, totem, bytes);
                double duration = WinterOrbDuration(TotemCasterStats(CharacterPlayerStats(player)), own, orb.Stages);
                orb.DecaySeconds = duration / orb.Stages;
                orb.NextDecayAt = now + orb.DecaySeconds;
                changed = true;
            }
            while (orb.Stages > 0 && now >= orb.NextDecayAt)
            {
                orb.Stages--;
                orb.NextDecayAt += orb.DecaySeconds;
                changed = true;
            }
            if (orb.Stages == 0)
            {
                RetireWinterOrbTotem(player, totem);
                TotemChannels.Remove(totem);
                return;
            }
            // Check for a new target before the next stage falls.
            totem.NextCast = Math.Min(orb.NextDecayAt, now + castSeconds);
        }

        if (changed)
        {
            double remaining = channel.Active ? 0 : orb.NextDecayAt - now + (orb.Stages - 1) * orb.DecaySeconds;
            player.Area.Buffs.Set(totem.Id, new(WinterOrbStagesBuffRow, totem.Id, 0x4000,
                U68: remaining > 0 ? Buff.Seconds(remaining) : null, Stacks: (ushort)orb.Stages,
                List: SkillArtVariation(player, gem) == 1 ? WinterOrbCelestialTotemStagesList : WinterOrbTotemStagesList,
                KeepInstance: true));
        }
    }

    public sealed partial class ProjectileSession
    {
        internal void ReleaseWinterOrbTotemVolley(TotemState.Totem totem, SupportedGem spell,
            (int X, int Y) anchor, ushort sequence, int stages)
        {
            if (!Active) return;
            var caster = TotemCasterStats(CharacterPlayerStats(Player));
            var from = totem.At;
            var own = spell.Stats;
            float speed = WinterOrbProjectileSpeed(spell.Effect, caster, own);
            int radius = WinterOrbVolleyRadius(Player, spell.Effect, own, caster, stages)
                ?? SkillRadius(Player, SkillArea.BaseRadius(SkillsFor(Player).EffectId(spell.Effect),
                    own.GetValueOrDefault), own, spell: true, spell.Effect, caster);
            var critical = CaptureSkillCriticalRoll(Player, totem.SkillId);
            foreach (var landing in WinterOrbVolleyLandings(from, anchor, caster, own))
            {
                var at = WinterOrbTerrainStop(Player, this, from, landing);
                double seconds = WinterOrbFlightSeconds(speed, from, at);
                uint id = Player.TakeObjectId();
                Player.TrackProjectileObject(id);
                bool created = false;
                CreateFlight(id, () =>
                {
                    created = true;
                    return CreateProjectileObject(id, new ProjectileObject(WinterOrbProjectileArt, from.X, from.Y));
                }, () => [ProjectileHeight.Terrain.MoveTo(id, at.X, at.Y, (float)seconds)],
                    "winter orb totem mortar");
                ScheduleContact(Runtime.Now + ProjectileRuntime.Time(seconds), () => true, () =>
                {
                    WorldRecords(id, () =>
                    {
                        Player.UntrackProjectileObject(id);
                        return created ? [InstanceProtocol.RemoveObject(id)] : null;
                    }, remove: true);
                    if (!SpellTotemCurrent(Player, totem)) return;
                    Effect(at.X, at.Y, WinterOrbImpactArt, ProjectileRuntime.Time(WinterOrbImpactMilliseconds / 1000d));
                    TotemNovaLocked(Player, this, totem, at, radius, sequence, sharedCritical: critical, capturedGem: spell,
                        targetFilter: (targetId, targetAt) => Player.Area.Monsters.TryGetValue(targetId, out var monster)
                            && SpellTotemTargetable(Player, targetId, monster)
                            && WinterOrbTerrainClear(Player, this, at, targetAt));
                });
            }
        }
    }
}
