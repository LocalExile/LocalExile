public static partial class Game
{
    const int FleetfreakBladeVortex = 5349;
    const ushort MonsterBladeVortexBuff = 809;

    sealed class MonsterBladeVortexRun(SpawnedMonster owner, MonsterAttack attack, double radius,
        double baseInterval, int hitRate, int damagePerBlade, ushort? action)
    {
        public readonly SpawnedMonster Owner = owner;
        public readonly MonsterAttack Attack = attack;
        public readonly double Radius = radius;
        public readonly ushort? Action = action;
        public readonly Queue<double> Blades = new();
        public double HitAt;
        public double Interval => baseInterval / Math.Max(.01, 1 + Blades.Count * hitRate / 100d);
        public double DamageFactor => Math.Max(0, 1 + Blades.Count * damagePerBlade / 100d);

        public void RemoveExpired(double now)
        {
            while (Blades.TryPeek(out double expiry) && expiry <= now) Blades.Dequeue();
        }
    }

    static readonly RuleTable<GameArea, Dictionary<uint, MonsterBladeVortexRun>> MonsterBladeVortices = new();

    static void AddMonsterBladeVortex(Player player, uint id, SpawnedMonster monster, MonsterAttack attack)
    {
        var catalog = SkillsFor(player);
        var stats = GolemData.Skill(catalog, FleetfreakBladeVortex, monster.Level).Stats;
        int cap = stats.GetValueOrDefault(Stat.MaximumNumberOfSpinningBlades);
        double duration = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        if (cap <= 0 || duration <= 0) return;

        var runs = MonsterBladeVortices.GetOrCreateValue(player.Area);
        double now = AreaTime(player);
        if (!runs.TryGetValue(id, out var run) || !ReferenceEquals(run.Owner, monster))
        {
            double radius = BossKits.AreaRadius(catalog, FleetfreakBladeVortex, monster.Level)
                ?? SkillArea.Radius(14, key => stats.GetValueOrDefault(key), spell: true);
            run = new(monster, attack, radius,
                stats.GetValueOrDefault(Stat.BaseBladeVortexHitRateMs, 600) / 1000d,
                stats.GetValueOrDefault(Stat.BladeVortexHitRatePlusPctPerBlade),
                stats.GetValueOrDefault(Stat.BladeVortexDamagePlusPctPerBladeFinal),
                catalog.ActionHash(FleetfreakBladeVortex));
            runs[id] = run;
        }

        run.RemoveExpired(now);
        bool hasBlades = run.Blades.Count > 0;
        while (run.Blades.Count >= cap) run.Blades.Dequeue();
        run.Blades.Enqueue(now + duration);
        if (!hasBlades) run.HitAt = now + run.Interval;
        PresentMonsterBlades(player.Area, id, run);
    }

    static void PresentMonsterBlades(GameArea area, uint id, MonsterBladeVortexRun run)
    {
        int count = run.Blades.Count;
        area.Stats.Set(id, Stat.CurrentNumberOfSpinningBlades, count);
        area.Stats.Set(id, Stat.VirtualCurrentNumberOfSpinningBlades, count);
        if (count == 0)
        {
            area.Buffs.Clear(id, MonsterBladeVortexBuff, id);
            return;
        }
        area.Buffs.Set(id, BuffRows.Spec(MonsterBladeVortexBuff, id, null) with
        {
            SourceSkill = run.Attack.SkillId,
            ActiveSkill = run.Action is ushort hash ? (run.Attack.SkillId, hash) : null,
            Stacks = (ushort)count, Values = [0], List = [0], KeepInstance = true,
        });
    }

    static async Task MonsterBladeVorticesTick(Player player)
    {
        var area = player.Area;
        if (!MonsterBladeVortices.TryGetValue(area, out var runs) || runs.Count == 0) return;
        double now = AreaTime(player);
        foreach (var (id, run) in runs.ToArray())
        {
            bool Current() => ReferenceEquals(player.Area, area) && MonsterPresent(player, id, run.Owner)
                && !run.Owner.Dead && run.Owner.Life > 0;
            if (!Current())
            {
                runs.Remove(id);
                continue;
            }
            int before = run.Blades.Count;
            run.RemoveExpired(now);
            if (before != run.Blades.Count) PresentMonsterBlades(area, id, run);
            if (run.Blades.Count == 0)
            {
                runs.Remove(id);
                continue;
            }
            if (now < run.HitAt) continue;
            run.HitAt = now + run.Interval;
            var at = run.Owner.Walk.Position(now);
            double radius = run.Radius * run.Owner.Effects.AreaScaleFactor;
            var attack = run.Attack with { Damage = run.Attack.Damage.Scale(run.DamageFactor) };
            foreach (var peer in AreaPlayers(player))
                await ArenaHazards.Hit(peer, id, run.Owner, attack,
                    point => Dist(at, point) <= radius && MeleeArcSight(peer, at, point),
                    () => Current() && ReferenceEquals(peer.Area, area));
        }
    }
}
