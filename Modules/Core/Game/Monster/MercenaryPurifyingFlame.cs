public static partial class Game
{
    internal const int MercenaryPurifyingFlameEffect = 10404;

    static async Task ReleaseMercenaryPurifyingFlame(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, ushort sequence, (int X, int Y) from, (int X, int Y) aim)
    {
        if (player.Instance is not { } instance) return;
        var area = player.Area;
        var stats = GolemData.Skill(SkillsFor(player), MercenaryPurifyingFlameEffect, monster.Level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        double now = AreaTime(player);
        bool ActionAlive() => MonsterActionRunning(area, id, monster, action);
        bool Alive(Player peer) => ReferenceEquals(peer.Area, area) && MonsterAreaAlive(area, id, monster);
        bool MonsterAlive() => MonsterAreaAlive(area, id, monster);
        int targetingArea = StandingOnConsecration(aim, now) ? Get(Stat.SanctifyAreaOfEffectPlusPctWhenTargetingConsecratedGround) : 0;
        int AreaStat(uint key) => key == SkillArea.Increase ? Get(key) + targetingArea : Get(key);
        double Radius(int size) => SkillArea.Radius(size, AreaStat, spell: true) * monster.Effects.AreaScaleFactor;
        int basePlus = Get(Stat.ActiveSkillBaseRadiusPlus);
        double width = Radius(PurifyingFlamePathWidth - basePlus);
        double impact = Radius(PurifyingFlameImpactRadius);
        double wave = Radius(PurifyingFlameWaveRadius);
        double ground = Radius(PurifyingFlameGroundRadius - basePlus + Get(Stat.ActiveSkillGroundConsecrationRadiusPlus));
        double duration = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), key => monster.Effects[key], Get);
        var direction = GroundSlamWave.Direction(from, aim);
        double length = Dist(from, aim);
        double reach = Math.Max(impact, Math.Sqrt(length * length + width * width));
        bool Impact((int X, int Y) at) => PurifyingFlameImpactCovers(from, aim, direction, length, width, impact, at);
        bool StandingOnConsecration((int X, int Y) at, double time) =>
            MonsterConsecratedGrounds.TryGetValue(area, out var hostile) && hostile.Any(patch => patch.Active(area, time) && patch.Covers(at))
            || PlayerConsecratedGrounds(instance, area, time).Any(patch => patch.Kind == FlaskGrounds.Kind.ConsecratedGround && patch.Covers(at));

        System.Diagnostics.Debug.Assert(wave > impact && duration > 0);
        if (ground > 0 && duration > 0)
        {
            void Place(GameArea world)
            {
                if (!ReferenceEquals(world, area) || !ActionAlive()) return;
                var viewers = AreaPlayersIn(instance, area);
                MonsterConsecratedGrounds.GetOrCreateValue(world).Add(
                    CreateMonsterConsecrationLocked(world, viewers, aim, now, ground, duration));
            }
            if (area.Driven && !area.Owned) area.Defer(Place);
            else Place(area);
        }

        // The two stages use one victim set across the area's connections and their allies.
        var struck = new HashSet<uint>();
        foreach (var peer in AreaPlayersIn(instance, area))
            await MonsterPeerAreaHit(peer, area, id, monster, attack, aim, reach, sequence,
                hitOnce: struck, coverage: Impact, current: () => ActionAlive() && Alive(peer));

        double multiplier = DamageFactor(Get(Stat.SanctifyWaveDamagePlusPctFinal));
        if (wave <= 0 || multiplier <= 0) return;
        var delayed = attack with { AreaRadius = wave, Damage = attack.Damage.Scale(multiplier) };
        double waveDelay = Math.Max(0, now + PurifyingFlameWaveDelay - AreaTime(player));
        MonsterAreaAfter(player, area, waveDelay, async () =>
        {
            if (!MonsterAlive()) return;
            var view = AreaViewer(player, instance, area);
            if (view is null) return;
            double contact = AreaTime(view);
            foreach (var peer in AreaPlayersIn(instance, area))
                await MonsterPeerAreaHit(peer, area, id, monster, delayed, aim, wave, sequence,
                    hitOnce: struck, coverage: at => StandingOnConsecration(at, contact),
                    current: () => Alive(peer) && MonsterAlive());
        });
    }

    static FlaskGrounds.Ground[] PlayerConsecratedGrounds(InstanceState instance, GameArea area, double time) =>
        [.. AreaPlayersIn(instance, area).SelectMany(p => p.FlaskGrounds.Grounds)
            .Where(g => g.Kind == FlaskGrounds.Kind.ConsecratedGround && time < g.Ends && (g.SourceAlive?.Invoke(time) ?? true))];

}
