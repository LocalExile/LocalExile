using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

sealed partial class ShaperFight
{
    const int FragmentBeamEffect = 6094;
    const ushort FragmentSkill = 0x4000;
    const string FragmentArrival = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/TheShaper/bullet_hell/release_projectile/release_projectile.ao";
    // SummonedSpecificMonsters ID 194 -> MonsterGroupEntries group 40.
    static readonly (int Variety, int Effect)[] Fragments =
        [(5283, FragmentBeamEffect), (5284, 6107), (5287, AtlasBosses.ShaperMeleeEffect)];

    double fragmentReadyAt, nextFragment;
    int fragmentCastGeneration;
    uint fragmentId;
    double fragmentLeavesAt, fragmentBeamTick;
    (int X, int Y) fragmentBeamStart, fragmentBeamEnd;
    DamagePacket fragmentBeamDamage = DamagePacket.Empty;
    readonly Dictionary<Player, ArenaHazards.Exposure> fragmentBeamExposure = [];

    bool TrySummonFragment(Player target, double now)
    {
        if (!realm || Variety.Id != AtlasBosses.Shaper || Phases is not { NextPercent: 0 }
            || fragmentId != 0 || fragmentReadyAt != 0 || now < nextFragment || !FragmentTarget(target))
            return false;

        const int effect = AtlasBosses.ShaperSummonFragmentEffect;
        var cast = Attack(target, effect) with { NoContact = true, AreaAtSelf = true };
        int previous = boss.ActionGeneration;
        SwingWith(target, cast, effect);
        if (boss.ActionGeneration == previous) return false;
        fragmentCastGeneration = boss.ActionGeneration;
        fragmentReadyAt = now + cast.Seconds;
        var catalog = SkillsFor(target);
        nextFragment = now + catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, boss.Level)) / 1000.0;
        return true;
    }

    bool FragmentTarget(Player peer) =>
        ReferenceEquals(peer.Instance?.World, world) && InstancePresence.IsInGame(peer) && peer.PendingTransfer is null
        && !peer.Paused && !peer.Immune && !InGracePeriod(peer);

    async Task StepFragment(Player player, double now)
    {
        if (fragmentId != 0 && (now >= fragmentLeavesAt || InArena(now).Length == 0
            || !area.Monsters.TryGetValue(fragmentId, out var body) || body.Dead || body.Life == 0))
            await RetireFragment(player);

        if (fragmentReadyAt != 0 && now >= fragmentReadyAt)
        {
            fragmentReadyAt = 0;
            if (boss.ActionGeneration == fragmentCastGeneration)
                await SummonFragment(player, now);
        }

        if (fragmentBeamDamage.IsZero || now < fragmentBeamTick) return;
        fragmentBeamTick = now + 0.5;
        foreach (var peer in InArena(now).Where(FragmentTarget))
        {
            if (!fragmentBeamExposure.TryGetValue(peer, out var exposure))
                fragmentBeamExposure[peer] = exposure = new();
            await DamageOverTime(peer, exposure, fragmentBeamDamage, now,
                at => LineDistance(at, fragmentBeamStart, fragmentBeamEnd) <= 7);
        }
    }

    async Task SummonFragment(Player player, double now)
    {
        var from = boss.Walk.Position(now);
        var target = InArena(now).Where(FragmentTarget).MinBy(p => Distance(from, p.Walk.Position(now)));
        if (target is null || !MonsterActionCurrent(target, id, boss, fragmentCastGeneration)) return;

        var (row, effect) = Fragments[AreaRng(player).Next(Fragments.Length)];
        if (Monsters.Find(row) is not { Supported: true } variety) return;
        var aim = target.Walk.Position(now);
        var at = FragmentLanding(player, from, aim, effect);
        var attack = AtlasBosses.Attack(player, variety, boss.Level, effect) with
        {
            SkillId = FragmentSkill,
            Effect = effect,
            NoContact = effect == FragmentBeamEffect,
            Range = effect == AtlasBosses.ShaperMeleeEffect ? variety.AttackRange : 45,
        };
        var skills = BossKits.SkillsOf(player, variety, boss.Level, [new(effect, attack, 0)]);
        if (skills.Count == 0) return;

        fragmentId = await SpawnMonster(player, variety, boss.Level, MonsterRarity.Normal, at.X, at.Y,
            scripted: true, nonBlocking: true, ownedSkills: skills,
            ownedAdmission: () => Running && FragmentTarget(target) && MonsterActionCurrent(target, id, boss, fragmentCastGeneration),
            extraStats: [(Stat.BaseCannotBeDamaged, 1)],
            shape: obj => obj with { IsMinion = true },
            owned: (_, body) =>
            {
                body.SummonerId = id;
                body.NoRewards = true;
                body.DamageImmune = true;
            });
        if (fragmentId == 0) return;
        if (!Running || !area.Monsters.TryGetValue(fragmentId, out var fragment) || !FragmentTarget(target))
        {
            await RetireFragment(player);
            return;
        }
        at = fragment.Walk.Position(now);
        await Effect(player, at, FragmentArrival, 0.5);
        fragmentLeavesAt = now + Math.Max(attack.Seconds, effect == FragmentBeamEffect ? 3 : 2);

        uint actor = fragmentId;
        int generation = ++fragment.ActionGeneration;
        var action = ExecutorFor(player.Area).Start(fragment, generation,
            () => MonsterSwingCore(target, actor, fragment, generation, attack));
        if (action is null || effect != FragmentBeamEffect) return;

        fragmentBeamStart = at;
        fragmentBeamEnd = aim;
        fragmentBeamTick = now + 0.6;
        fragmentBeamDamage = AtlasBosses.DamageOverTime(player, effect, boss.Level);
        await Effect(player, aim, AtlasBosses.CelestialBeamArt, 3.0);
    }

    static (int X, int Y) FragmentLanding(Player player, (int X, int Y) from, (int X, int Y) aim, int effect)
    {
        double distance = Distance(from, aim);
        // The registered summon adds 120% to the standard 20-cell placement radius.
        double angle = effect == AtlasBosses.ShaperMeleeEffect
            ? Math.Atan2(aim.Y - from.Y, aim.X - from.X)
            : AreaRng(player).NextDouble() * Math.Tau;
        double radius = effect == AtlasBosses.ShaperMeleeEffect ? Math.Clamp(distance - 8, 0, 44) : 44;
        return player.Layout.Near(((int)Math.Round(from.X + radius * Math.Cos(angle)),
            (int)Math.Round(from.Y + radius * Math.Sin(angle))));
    }

    async Task RetireFragment(Player player)
    {
        if (fragmentId == 0) return;
        uint gone = fragmentId;
        fragmentId = 0;
        fragmentBeamDamage = DamagePacket.Empty;
        fragmentBeamExposure.Clear();
        await CampaignBossHelpers.RetireMonsters(player, [gone]);
    }
}
