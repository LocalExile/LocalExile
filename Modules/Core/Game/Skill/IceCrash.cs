using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    const int BestiaryRootSpiderIceCrash = 4821;

    internal static bool UsesMonsterIceCrash(MonsterCatalog.Variety? variety, int? effect) =>
        (variety?.Row, effect) is (6574, BestiaryRootSpiderIceCrash);

    static async Task RunMonsterIceCrash(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, double startsAt, double duration, (int X, int Y) origin, (int X, int Y) aim)
    {
        const int effect = BestiaryRootSpiderIceCrash;
        var stats = GolemData.Skill(SkillsFor(player), effect, monster.Level).Stats;
        var centre = IceCrashUse.Impact(player, origin, aim, Math.Min(monster.Variety?.AttackRange ?? 12,
            (int)Math.Ceiling(Dist(origin, aim))));
        // RootSpiderBestiary's GroundSlam uses attack2, with contact at 708 ms in its 1500 ms clip.
        const double fraction = 708d / 1500;
        double contact = startsAt + duration * fraction;
        monster.BusyUntil = Math.Max(monster.BusyUntil, contact + 2 * IceCrashUse.Interval + player.LockstepActionTail);
        uint[] multipliers = [Stat.IceCrashFirstStageDamagePlusPctFinal, Stat.IceCrashSecondHitDamagePlusPctFinal,
            Stat.IceCrashThirdHitDamagePlusPctFinal];
        var attempted = new HashSet<uint>();
        bool Current() => MonsterActionCurrent(player, id, monster, action);

        var instance = player.Instance;
        for (int phase = 0; phase < multipliers.Length; phase++)
        {
            if (!await WaitMonsterActionTime(player, id, monster, action, contact + phase * IceCrashUse.Interval)) return;
            double radius = SkillArea.Radius(IceCrashUse.BaseRadius(phase, stats), stats.GetValueOrDefault, spell: false)
                * monster.Effects.AreaScaleFactor;
            var hit = attack with { Damage = attack.Damage.Scale(DamageFactor(stats.GetValueOrDefault(multipliers[phase]))) };
            foreach (var target in instance.Presence.PlayersExcept(player.Id).Prepend(player))
            {
                if (target.Closed || target.LeavingArea || !ReferenceEquals(target.Instance, instance)) continue;
                await ArenaHazards.Hit(target, id, monster, hit, at => Dist(centre, at) <= radius, Current,
                    minionFactor: 1, actorSource: true, affectsMinions: true, contact: actor => attempted.Add(actor));
            }
        }
    }

    // The IceCrash_ contact fixes the impact cell. Its update advances to the next ring every 0.4 seconds.
    internal sealed class IceCrashUse
    {
        internal const double Interval = .4;
        internal const ushort Action = 0x53d9;

        readonly Player player;
        readonly (int X, int Y) centre;
        readonly int epoch;
        readonly double start;
        readonly (int Radius, double More)[] stages;
        readonly uint excluded;
        readonly uint? onlyTarget;
        readonly ISet<uint>? once;
        readonly Func<uint, (int X, int Y), bool>? filter;
        readonly HashSet<uint> attempted = [];
        int next;

        internal double DamageMore { get; private set; } = 1;
        internal int Extent => stages[^1].Radius;
        internal int StageCount => stages.Length;

        internal static bool Cadence(string? effect) => effect == "IceCrashAltX";

        internal static bool Handles(string? effect) =>
            effect is "IceCrash" or "IceCrashAltX" or "IceCrashAltY" or "IceCrashRoyale";

        internal static int BaseRadius(int phase, IReadOnlyDictionary<uint, int> stats)
        {
            var (key, fallback) = phase switch
            {
                1 => (Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius, 21),
                2 => (Stat.ActiveSkillBaseTertiaryAreaOfEffectRadius, 31),
                _ => (Stat.ActiveSkillBaseAreaOfEffectRadius, 11)
            };
            return stats.GetValueOrDefault(key) is > 0 and var radius ? radius : fallback;
        }

        internal static (int X, int Y) Impact(Player player, (int X, int Y) from, (int X, int Y) aim, int reach)
        {
            if (from == aim) return from;
            var dir = GroundSlamWave.Direction(from, aim);
            var intended = (from.X + (int)Math.Truncate(dir.X * reach), from.Y + (int)Math.Truncate(dir.Y * reach));
            int Floor(int x, int y) => x >= 0 && y >= 0 && x < player.Layout.GridW && y < player.Layout.GridH
                && player.Layout.WalkableFor(x, y, 0) && !player.Barrier.Contains((x, y)) ? 1 : 0;
            return ClientPathfinder.LineBelow(from, intended, Floor, 1, out var last) ? last : intended;
        }

        internal IceCrashUse(Player player, (int X, int Y) centre, int epoch, AttackHand hand, bool cadence,
            IReadOnlyDictionary<uint, int> area, IReadOnlyDictionary<uint, int> skill, double size, int? radiusOverride,
            uint excluded, uint? onlyTarget, ISet<uint>? once, Func<uint, (int X, int Y), bool>? filter)
        {
            this.player = player;
            this.centre = centre;
            this.epoch = epoch;
            this.excluded = excluded;
            this.onlyTarget = onlyTarget;
            this.once = once;
            this.filter = filter;
            start = AreaTime(player);

            int Get(uint key) => area.GetValueOrDefault(key);
            int Radius(int phase) => (int)Math.Round((radiusOverride ?? SkillArea.Radius(BaseRadius(phase, area), Get, spell: false)) * size);
            double More(uint key) => Math.Max(0, 1 + skill.GetValueOrDefault(key) / 100d);
            stages = cadence
                ? [(Radius(hand == AttackHand.Off ? 1 : 0), 1)]
                : [(Radius(0), More(Stat.IceCrashFirstStageDamagePlusPctFinal)),
                    (Radius(1), More(Stat.IceCrashSecondHitDamagePlusPctFinal)),
                    (Radius(2), More(Stat.IceCrashThirdHitDamagePlusPctFinal))];
        }

        internal async Task<bool> AppendContacts(List<(uint Id, SpawnedMonster M)> targets)
        {
            int before = targets.Count;
            while (next < stages.Length)
            {
                if (!CurrentGameWork || !await WaitProjectileTime(player, start + next * Interval, epoch)) return false;
                using (ProjectileMutation(player))
                {
                    if (!CurrentGameWork || !player.ProjectileActive(epoch) || player.PlayerLife == 0) return false;
                    var stage = AppendStage(next++, ProjectileWorldTime(player), targets);
                    if (targets.Count > before)
                    {
                        DamageMore = stage.More;
                        return true;
                    }
                }
            }
            return false;
        }

        internal (int Radius, double More) AppendStage(int phase, double now,
            List<(uint Id, SpawnedMonster M)> targets)
        {
            var stage = stages[phase];
            if (stage.Radius <= 0) return stage;
            foreach (var (id, monster) in player.Area.MonstersNear(centre, stage.Radius))
            {
                if (id == excluded || (onlyTarget is uint target && id != target)
                    || monster is not { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false }
                    || attempted.Contains(id) || once?.Contains(id) == true) continue;
                var at = monster.Walk.Position(now);
                if (Dist(centre, at) > stage.Radius + LivingCollision.Size(monster) || filter?.Invoke(id, at) == false) continue;
                attempted.Add(id);
                once?.Add(id);
                targets.Add((id, monster));
            }
            return stage;
        }
    }

    static void ScheduleMirageIceCrash(Player player, MirageWarrior warrior, SupportedGem admitted,
        SkillCatalog.Unarmed weapon, SkillCriticalRoll critical, (int X, int Y) from, (int X, int Y) to, double now, double damageFactor)
    {
        var session = ProjectilesFor(player);
        var gem = warrior.LinkedEffect;
        var centre = IceCrashUse.Impact(player, from, to, MeleeSkillReach(player, weapon, gem.Effect, admitted.Stats));
        var area = SkillAreaStats(player, admitted.Stats, gem.Effect);
        var rings = new IceCrashUse(player, centre, player.ProjectileEpoch, warrior.Hand,
            IceCrashUse.Cadence(SkillsFor(player).EffectId(gem.Effect)), area, admitted.Stats, 1,
            radiusOverride: null, excluded: 0, onlyTarget: null, once: null, filter: null);
        var attack = CaptureAreaAttack(player, gem.Id, admitted, warrior.Hand, weapon, null,
            damageFactor, damageFactor, "ring") with { ProxyActor = (warrior.Id, from), MirageProxy = true };
        bool Current() => session.Active && player.PlayerLife > 0;
        for (int i = 0; i < rings.StageCount; i++)
        {
            int phase = i;
            long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(now + phase * IceCrashUse.Interval));
            session.Runtime.Schedule(due, () =>
            {
                if (!Current()) return;
                var targets = new List<(uint Id, SpawnedMonster M)>();
                var stage = rings.AppendStage(phase, ProjectileWorldTime(player), targets);
                if (targets.Count == 0) return;
                var source = attack with { HitMore = attack.HitMore * stage.More, AilmentMore = attack.AilmentMore * stage.More };
                var hit = AreaSkillHitForUse(RuthlessUse.None, player, gem.Id, gem, centre, centre, immediate: true, sequence: 0xffff,
                    criticalRoll: critical, radiusOverride: stage.Radius, triggeredCurrent: Current, scheduledSession: session,
                    retainedAttack: source, contactTargets: targets.Select(t => t.Id).ToArray(), allowMeleeSplash: false);
                if (!hit.IsCompleted) throw new InvalidOperationException("Scheduled Mirage Warrior Ice Crash must not yield.");
                hit.GetAwaiter().GetResult();
            });
        }
    }
}
