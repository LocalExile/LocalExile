using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // Vaal Ice Shot (GrantedEffects 12350, ActiveSkills vaal_ice_shot): fires Ice Shot's arrow and summons a squad of
    // Mirage Sharpshooters (MinionType 58 VaalIceShotMirage). Gem text: "Summons 6 Mirage Sharpshooters which use this
    // Skill", "Mirage Sharpshooters fire at your target when you use Ice Shot", "Modifiers to number of Projectiles do
    // not apply to this Skill when used by Mirage Sharpshooters".
    const string VaalIceShotEffect = "VaalIceShot";

    // Local choice: the squad stands in an arc behind the player, this many cells away, over this many degrees.
    const double SharpshooterDistance = 10, SharpshooterArcDegrees = 120;

    static (int X, int Y) SharpshooterPosition((int X, int Y) source, (int X, int Y) aim, int index, int count)
    {
        double behind = source == aim ? Math.PI : Math.Atan2(source.Y - aim.Y, source.X - aim.X);
        double offset = count == 1 ? 0 : (index / (double)(count - 1) - .5) * SharpshooterArcDegrees * Math.PI / 180;
        return ((int)Math.Round(source.X + Math.Cos(behind + offset) * SharpshooterDistance),
            (int)Math.Round(source.Y + Math.Sin(behind + offset) * SharpshooterDistance));
    }

    static bool TriggersSharpshooters(string? effect) =>
        GatewayProjectileSkillProfiles.IsIceShot(effect) && effect != VaalIceShotEffect;

    public sealed partial class ProjectileSession
    {
        sealed class SharpshooterSquad(ushort skill, SupportedGem source, long expires)
        {
            public readonly ushort Skill = skill;
            public readonly SupportedGem Source = source;
            public readonly long Expires = expires;
            public readonly List<uint> Actors = [];
        }
        SharpshooterSquad? sharpshooters;

        // Called at the paid Vaal Ice Shot's release: a new squad replaces the old one.
        internal void SummonSharpshooters(ushort skillId, (int X, int Y) aim)
        {
            EndSharpshooters();
            var source = SupportedSkill(Player, skillId);
            int Own(uint key) => source.Stats.GetValueOrDefault(key);
            var playerStats = CharacterPlayerStats(Player);
            int count = Own(Stat.MaximumNumberOfVaalIceShotMirages);
            double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration),
                key => playerStats.GetValueOrDefault(key), Own, DurationKinds(Player, source.Effect));
            if (count <= 0 || seconds <= 0) return;
            var squad = new SharpshooterSquad(skillId, source, Runtime.Now + ProjectileRuntime.Time(seconds));
            sharpshooters = squad;
            var player = Player.Walk.Position(Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond);
            for (int i = 0; i < count; i++)
            {
                var at = SharpshooterPosition(player, aim, i, count);
                squad.Actors.Add(0);
                int index = i;
                SpawnPlayerMirage(skillId, source, attached: false, () => at, () => Active && sharpshooters == squad,
                    id => squad.Actors[index] = id);
            }
            Runtime.Schedule(squad.Expires, () => { if (sharpshooters == squad) EndSharpshooters(); });
        }

        // The player's death ends the squad (called from the death cleanup).
        internal void EndSharpshootersOnDeath() => EndSharpshooters();

        // Called at the contact of each of the player's own (non-Vaal) Ice Shot releases.
        internal void SharpshootersFire((int X, int Y) aim)
        {
            if (sharpshooters is not { } squad) return;
            if (Runtime.Now >= squad.Expires || Player.PlayerLife == 0 || !WeaponProfileFor(Player, activeSet: true).Bow
                || !SameTriggerSource(squad.Source, SupportedSkill(Player, squad.Skill)))
            {
                EndSharpshooters();
                return;
            }
            var gem = GemSkillEffects(Player).FirstOrDefault(g => g.Id == squad.Skill);
            if (gem.Name is null) return;
            // The mirages' uses carry no projectile-count modifiers (vaal_ice_shot_modifiers_to_projectile_count_do_not_apply_to_mirages).
            var stats = new Dictionary<uint, int>(squad.Source.Stats) { [Stat.ModifiersToProjectileCountDoNotApply] = 1 };
            var captured = squad.Source with { Stats = stats };
            long stagger = ProjectileRuntime.Time(Math.Max(0, squad.Source.Stats.GetValueOrDefault(Stat.VaalIceShotMinionDelayAttackMs)) / 1000d);
            for (int i = 0; i < squad.Actors.Count; i++)
            {
                int index = i;
                Runtime.Schedule(Runtime.Now + i * stagger, () =>
                {
                    if (sharpshooters != squad) return;
                    if (Runtime.Now >= squad.Expires || Player.PlayerLife == 0
                        || !WeaponProfileFor(Player, activeSet: true).Bow
                        || !SameTriggerSource(squad.Source, SupportedSkill(Player, squad.Skill)))
                    {
                        EndSharpshooters();
                        return;
                    }
                    // A mirage fires from where it stands: the spawn moves a point in a wall onto walkable floor.
                    uint actor = squad.Actors[index];
                    if (actor == 0 || !Player.Area.Monsters.TryGetValue(actor, out var mirage)) return;
                    var from = mirage.Walk.Position(Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond);
                    WorldRecords(actor, () => sharpshooters == squad
                        ? [InstanceProtocol.ActionStarted(actor, from.X, from.Y, aim.X, aim.Y, MirageActionSkill, 0xffff, Player.MonsterOrderFlags),
                            InstanceProtocol.ActionEnded(actor)] : null);
                    var crit = CaptureSkillCriticalRoll(Player, squad.Skill);
                    var use = CaptureGemProjectile(Player, this, squad.Skill, gem, aim, crit, from: from,
                        capturedSkill: captured, fromMirage: true);
                    var shot = (ProjectileOffense)use.Payload!;
                    var emitter = new ProjectileActorKey(actor, Player.ProjectileEpoch);
                    Runtime.Release(use with
                    {
                        Emitter = emitter, ReturnAnchor = emitter, Seed = ++seed, Profile = MirageDrawn(use.Profile, shot.ArtVariation),
                        Payload = MirageShot(shot),
                    });
                });
            }
        }

        void EndSharpshooters(bool retire = false)
        {
            if (sharpshooters is not { } squad) return;
            sharpshooters = null;
            foreach (uint actor in squad.Actors)
            {
                if (actor == 0) continue;
                Player.Area.Monsters.Remove(actor);
                Player.MinionOrigins.TryRemove(actor, out _);
                if (retire) Player.RetiredCombatObjects.Add(actor);
                else Enqueue(async () => await SendWorldRemoval(Player, actor));
            }
        }
    }
}
