public static partial class Game
{
    internal const int MercenaryPurifyingFlameEffect = 10404;

    static async Task ReleaseMercenaryPurifyingFlame(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, ushort sequence, (int X, int Y) from, (int X, int Y) aim)
    {
        var area = player.Area;
        var stats = GolemData.Skill(SkillsFor(player), MercenaryPurifyingFlameEffect, monster.Level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        double now = AreaTime(player);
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
        bool Current() => ReferenceEquals(player.Area, area) && MonsterActionCurrent(player, id, monster, action);
        bool Impact((int X, int Y) at) => PurifyingFlameImpactCovers(from, aim, direction, length, width, impact, at);
        bool StandingOnConsecration((int X, int Y) at, double time) =>
            MonsterConsecratedGrounds.TryGetValue(area, out var hostile) && hostile.Any(patch => patch.Ends > time && patch.Covers(at))
            || ActiveConsecratedGrounds(player, time).Any(patch => patch.Kind == FlaskGrounds.Kind.ConsecratedGround && patch.Covers(at));

        System.Diagnostics.Debug.Assert(wave > impact && duration > 0);
        if (ground > 0 && duration > 0)
            InArea(player, world =>
            {
                if (!ReferenceEquals(world, area) || !Current()) return;
                var viewers = AreaPlayers(player).Where(peer => ReferenceEquals(peer.Area, area)).ToArray();
                MonsterConsecratedGrounds.GetOrCreateValue(world).Add(
                    CreateMonsterConsecrationLocked(world, viewers, aim, AreaTime(player), ground, duration));
            });

        // The two stages use one victim set across the area's connections and their allies.
        var struck = new HashSet<uint>();
        foreach (var peer in AreaPlayers(player).ToArray())
            await MonsterPeerAreaHit(peer, area, id, monster, attack, aim, reach, sequence,
                hitOnce: struck, coverage: Impact, current: Current);

        double multiplier = DamageFactor(Get(Stat.SanctifyWaveDamagePlusPctFinal));
        if (wave <= 0 || multiplier <= 0) return;
        var delayed = attack with { AreaRadius = wave, Damage = attack.Damage.Scale(multiplier) };
        SendAfter(player, Math.Max(0, now + PurifyingFlameWaveDelay - AreaTime(player)), async () =>
        {
            if (!ReferenceEquals(player.Area, area) || !MonsterPresent(player, id, monster)) return;
            double contact = AreaTime(player);
            foreach (var peer in AreaPlayers(player).ToArray())
                await MonsterPeerAreaHit(peer, area, id, monster, delayed, aim, wave, sequence,
                    hitOnce: struck, coverage: at => StandingOnConsecration(at, contact),
                    current: () => MonsterPresent(peer, id, monster));
        });
    }
}
