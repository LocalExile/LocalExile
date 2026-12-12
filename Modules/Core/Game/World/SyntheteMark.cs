using GameServer.Core;
using GameServer.Core.World;
using static Game;

internal static class SyntheteMark
{
    internal const string Area = "Synthesis_MapGuardian2";
    internal const int MarkEffect = 6828, TurretEffect = 10592;
    internal const ushort MarkBuff = 1284;
    static readonly Store<InstanceState, MarkState> Marks = new();
    static readonly IReadOnlyDictionary<uint, int> NoStats = new Dictionary<uint, int>();

    sealed class MarkState
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public Mark? Active;
    }

    sealed class Mark(Player target, uint caster, SpawnedMonster boss, double now, double duration)
    {
        public readonly Player Target = target;
        public readonly uint Caster = caster;
        public readonly SpawnedMonster Boss = boss;
        public readonly double Until = now + duration;
        public double NextPulse = now + 1;
        public (int X, int Y) LastPosition = target.Walk.Position(now);
        public bool Moved;
        public int Charge;
        public int NextTurret;
    }

    internal readonly record struct Response(int Charge, bool Fire, bool Large);

    internal static Response Respond(bool moved, int charge) => moved ? new(0, true, charge == 2)
        : charge == 2 ? new(0, true, true) : new(charge + 1, false, false);

    internal static bool Handles(MonsterCatalog.Variety? variety, int? effect) => variety?.Row == 7586 && effect == MarkEffect;
    internal static bool IsTurret(string area, int row) => area == Area && row == 7653;

    internal static MonsterSkillUse Use(SkillCatalog catalog, byte level)
    {
        int duration = GolemData.Skill(catalog, MarkEffect, level).Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration);
        return new(MonsterSkillShape.TargetDebuff, MarkBuff, duration / 1000d, NoStats);
    }

    internal static SkillCatalog.MonsterProjectileInfo Shot(bool large) => new(
        large ? "Metadata/Projectiles/SynthesisGuardian2TurretCharge" : "Metadata/Projectiles/SynthesisGuardian2Turret",
        1000, Lobbed: true, 2) { AreaRadius = large ? 16 : 8 };

    internal static MonsterKitSkill TurretSkill(Player player, MonsterCatalog.Variety variety, byte level)
    {
        var attack = BossKits.AttackFor(player, variety, level, TurretEffect, 0x4000);
        return new(TurretEffect, attack with
        {
            Effect = TurretEffect, Seconds = SkillsFor(player).CastTimeMs(TurretEffect) / 1000d,
            Range = variety.AggroRange, Spell = true, Ranged = true,
            NoContact = false, Projectile = Shot(false),
        }, 0) { ContinuationOnly = true };
    }

    public static async Task Start(Player player, uint id, SpawnedMonster boss, int action, MonsterSkillUse use)
    {
        if (player.Layout.Id != Area || player.Instance is not { } instance || use.Seconds <= 0) return;
        var state = Marks.GetValue(instance, _ => new());
        await state.Gate.WaitAsync();
        try
        {
            if (!ReferenceEquals(player.Instance, instance) || !MonsterActionCurrent(player, id, boss, action)
                || player.PlayerLife == 0 || InGracePeriod(player) || state.Active is not null) return;
            state.Active = new(player, id, boss, AreaTime(player), use.Seconds);
            await AddPlayerDebuff(player, MarkBuff, id, NoStats, use.Seconds, endsOnDeath: true);
        }
        finally { state.Gate.Release(); }
    }

    public static async Task Tick(Player runner)
    {
        if (runner.Instance is not { } instance || !Marks.TryGetValue(instance, out var state) || !state.Gate.Wait(0)) return;
        try
        {
            if (state.Active is not { } mark) return;
            var target = mark.Target;
            double now = AreaTime(runner);
            var turrets = runner.Area.Monsters.Where(pair => !pair.Value.Dead && pair.Value.Variety is { Row: 7653 })
                .OrderBy(pair => pair.Key).ToArray();
            bool TargetPresent() => ReferenceEquals(target.Instance, instance) && !target.Closed
                && !target.LeavingArea && target.PlayerLife > 0;
            if (now >= mark.Until || !TargetPresent() || mark.Boss.Dead
                || !MonsterPresent(runner, mark.Caster, mark.Boss))
            {
                state.Active = null;
                if (TargetPresent()) await RemoveTimedPlayerDebuff(target, MarkBuff);
                foreach (var (id, turret) in turrets)
                    await SetMonsterStateAsync(runner, id, turret, [("active", 0), ("charging", 0), ("charge", 0)]);
                return;
            }

            var position = target.Walk.Position(now);
            mark.Moved |= position != mark.LastPosition;
            mark.LastPosition = position;
            if (turrets.Length == 0 || now < mark.NextPulse) return;
            var response = Respond(mark.Moved, mark.Charge);
            mark.Moved = false;
            mark.Charge = response.Charge;
            var (turretId, selected) = turrets[mark.NextTurret % turrets.Length];
            var skill = selected.Kit.FirstOrDefault(skill => skill.Effect == TurretEffect);
            double cast = skill?.Attack.Seconds ?? 1;
            mark.NextPulse = now + Math.Max(1, cast);
            foreach (var (id, turret) in turrets)
            {
                bool active = id == turretId;
                await SetMonsterStateAsync(runner, id, turret,
                    [("active", active ? 1 : 0), ("charging", active && mark.Charge > 0 ? 1 : 0),
                        ("charge", active ? mark.Charge : 0)]);
            }
            if (!response.Fire || skill is null) return;
            mark.NextTurret++;
            var shot = Shot(response.Large);
            var attack = skill.Attack with { Projectile = shot };
            if (await Act6To8Driver.CastAction(runner, turretId, selected, TurretEffect, position, cast, now,
                targetObjectId: target.Id) is int generation && TargetPresent())
                LaunchMonsterProjectile(target, turretId, selected, attack, shot, generation, releaseAt: now + cast / 2);
        }
        finally { state.Gate.Release(); }
    }
}
