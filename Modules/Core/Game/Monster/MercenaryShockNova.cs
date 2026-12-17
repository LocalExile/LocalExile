public static partial class Game
{
    internal const int MercenaryShockNovaEffect = 1048;

    static int MercenaryShockNovaRepeats(Player player, int level) => SpellRepeats(player, MercenaryShockNovaEffect,
        GolemData.Skill(SkillsFor(player), MercenaryShockNovaEffect, level).Stats.GetValueOrDefault);

    static async Task RunMercenaryShockNova(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, ushort sequence, double startedAt, double seconds)
    {
        if (player.Instance is not { } instance) return;
        var area = player.Area;
        var stats = GolemData.Skill(SkillsFor(player), MercenaryShockNovaEffect, monster.Level).Stats;
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        int repeats = SpellRepeats(player, MercenaryShockNovaEffect, Get);
        double ringMore = DamageFactor(Get(Stat.NewshocknovaFirstRingDamagePlusPctFinal));
        int ringShock = Get(Stat.ShockNovaRingChanceToShockPlusPct);
        var ringAilments = attack.Ailments with { ShockChance = Math.Min(100, attack.Ailments.ShockChance + ringShock) };
        bool Current() => MonsterActionRunning(area, id, monster, action);
        double firstContact = MonsterLaunchDelay(attack, attack.Release?.Fraction ?? .5, seconds);
        for (int repeat = 0; repeat <= repeats; repeat++)
        {
            double due = startedAt + repeat * seconds + firstContact;
            if (!ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, monster, action, due))) return;
            int increased = RepeatSpellAreaIncrease(Get, repeat, repeat == repeats);
            int AreaStat(uint stat) => stat == SkillArea.Increase ? Get(stat) + increased : Get(stat);
            double Radius(int basis) => SkillArea.Radius(basis, AreaStat, spell: true) * monster.Effects.AreaScaleFactor;
            var centre = monster.Walk.Position(AreaTime(player));
            double inner = Radius(ShockNovaRingInner), outer = Radius(ShockNovaRingOuter);
            double nova = Radius(ShockNovaRadius);
            var hit = attack with { AreaRadius = nova, Damage = attack.Damage.Scale(GreaterEchoHitMore(repeat, Get)) };
            var ring = hit with { AreaRadius = outer, Damage = hit.Damage.Scale(ringMore), Ailments = ringAilments };
            var peers = AreaPlayersIn(instance, area);
            await Task.WhenAll(peers.Select(peer => MonsterPeerAreaHit(peer, area, id, monster, ring,
                centre, outer, sequence, coverage: at => Dist(centre, at) >= inner, current: Current)));
            // shortcut: use the existing Shock Nova ring delay, until the native contact frame is measured.
            if (!ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, monster, action, due + .045))) return;
            await Task.WhenAll(AreaPlayersIn(instance, area).Select(peer => MonsterPeerAreaHit(peer, area, id, monster, hit,
                centre, nova, sequence, current: Current)));
        }
    }
}
