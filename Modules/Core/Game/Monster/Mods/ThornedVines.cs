using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    // The rare mod "Inflicts Grasping Vines" (MonsterModGraspingVines): its daemon's one skill, GrantedEffects
    // AddSpecialBuffToTargetArchnemesisGraspingVines, puts Thorned Vines (BuffDefinitions
    // archnemesis_grasping_vines_buff) on a player every 3 s (the skill's cooldown): the skill's stats give the vines a
    // use puts on, the slow per vine and the chaos damage over time. Vines break by moving, as Grasping Vines here do.
    // OUR choices, to confirm on a real client: the daemon acts while its rare is aggroed, on players within the
    // daemon's aggro range; 2 s between two rares' vines on one player (the wiki's global cooldown); the damage is
    // not per vine.
    const string ThornedVinesModId = "MonsterModGraspingVines";
    const string ThornedVinesDaemon = "Metadata/Monsters/Daemon/Archnemesis/ArchnemesisGraspingVinesDaemon";
    const string ThornedVinesEffect = "AddSpecialBuffToTargetArchnemesisGraspingVines";
    const ushort ThornedVinesBuffRow = 2000;
    const double ThornedVinesGlobalCooldown = 2, ThornedVinesScan = .25;

    sealed class ThornedVinesArea { public double NextScan; }
    sealed class ThornedVinesCaster { public double Next; }

    sealed class ThornedVines
    {
        public GameArea? Area;
        public double MovedBase, NextAllowed;
        public int Initial, SlowPerVine, ChaosPerMinute;
        public uint Source;
        public bool Held;
    }

    static readonly RuleTable<GameArea, ThornedVinesArea> ThornedVinesAreas = new();
    static readonly RuleTable<SpawnedMonster, ThornedVinesCaster> ThornedVinesCasters = new();
    static readonly RuleTable<Player, ThornedVines> ThornedVinesOn = new();

    static bool HasThornedVinesMod(SpawnedMonster monster)
    {
        if (monster.Mods.Mods.Count == 0 || Items.Mods.ById(ThornedVinesModId) is not { } mod) return false;
        foreach (var applied in monster.Mods.Mods)
            if (applied.Hash == mod.Hash) return true;
        return false;
    }

    static void TickThornedVines(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused
            || !IsMonsterRunner(player)) return;
        var area = player.Area;
        double now = AreaTime(player);
        var scan = ThornedVinesAreas.GetOrCreateValue(area);
        if (now < scan.NextScan) return;
        scan.NextScan = now + ThornedVinesScan;
        var daemon = Monsters.Find(ThornedVinesDaemon);
        if (daemon is null) return;
        // Only the carriers are copied: most areas have none, and the casts below run outside the lock.
        List<(uint Id, SpawnedMonster Monster)>? casters = null;
        lock (area.Monsters)
            foreach (var (id, monster) in area.Monsters)
            {
                if (monster.Rarity < MonsterRarity.Rare || !monster.Aggro || monster.Asleep
                    || !monster.Hostile || monster.Dead || monster.Life == 0
                    || !HasThornedVinesMod(monster)) continue;
                (casters ??= []).Add((id, monster));
            }
        if (casters is null) return;
        foreach (var (id, monster) in casters)
        {
            var cast = ThornedVinesCasters.GetOrCreateValue(monster);
            if (now < cast.Next) continue;
            var catalog = SkillsFor(player);
            int effect = catalog.EffectRow(ThornedVinesEffect);
            if (effect < 0) continue;
            var stats = GolemData.Skill(catalog, effect, monster.Level).Stats;
            int vines = stats.GetValueOrDefault(Stat.GraspingVinesInitialStackCount);
            if (vines <= 0) continue;
            int slow = stats.GetValueOrDefault(Stat.GraspingVinesMovementSpeedPlusPctFinal);
            int chaos = stats.GetValueOrDefault(Stat.BaseChaosDamageTakenPerMinute);
            var at = monster.Walk.Position(now);
            foreach (var peer in AreaPlayers(player))
            {
                if (peer.Closed || peer.LeavingArea || peer.PlayerLife == 0 || !ReferenceEquals(peer.Area, area)
                    || InGracePeriod(peer)
                    || Dist(at, peer.Walk.Position(AreaTime(peer))) > daemon.AggroRange) continue;
                var state = ThornedVinesOn.GetOrCreateValue(peer);
                double time = AreaTime(peer);
                if (ReferenceEquals(state.Area, area) && time < state.NextAllowed) continue;
                cast.Next = now + catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, monster.Level)) / 1000d;
                (state.Area, state.NextAllowed) = (area, time + ThornedVinesGlobalCooldown);
                // Not under the runner's output guard: the vines stay on this player when the runner leaves.
                StartThornedVines(peer, area, id, vines, slow, chaos);
            }
        }
    }

    // Its own method: a lambda in the tick would allocate its closure on every tick, with no caster too.
    static void StartThornedVines(Player player, GameArea area, uint source, int vines, int slowPerVine,
        int chaosPerMinute) =>
        StagedAttack.After(player, 0, () =>
            BindThornedVines(player, area, source, vines, slowPerVine, chaosPerMinute));

    /// <summary>Thorned Vines on the player: a new use brings the count back up to <paramref name="vines"/>.</summary>
    static async Task BindThornedVines(Player player, GameArea area, uint source,
        int vines, int slowPerVine, int chaosPerMinute)
    {
        if (!ReferenceEquals(player.Area, area) || player.PlayerLife == 0) return;
        var state = ThornedVinesOn.GetOrCreateValue(player);
        (state.Source, state.Initial, state.SlowPerVine, state.ChaosPerMinute) =
            (source, vines, slowPerVine, chaosPerMinute);
        state.MovedBase = player.Walk.ObserveTravel(AreaTime(player)).Moving;
        if (state.Held) return;
        state.Held = true;
        var holder = new object();
        bool released = false;
        // A module reload drops the area's timers, so the finally below never runs: the icon is taken off here.
        using var unload = new StagedAttack(area, world =>
        {
            if (!released) world.Buffs.ClearRow(player.Id, ThornedVinesBuffRow);
        });
        try
        {
            int shown = 0;
            (uint Source, int Slow, int Chaos) sent = default;
            while (CurrentGameWork && !player.Closed && !player.LeavingArea && player.PlayerLife > 0
                && ReferenceEquals(player.Area, area))
            {
                double moving = Math.Max(0, player.Walk.ObserveTravel(AreaTime(player)).Moving - state.MovedBase);
                int stacks = Math.Clamp(state.Initial - (int)(moving / GraspingVineBreakSeconds), 0, ushort.MaxValue);
                if (stacks == 0) break;
                // A new use can bring the count back to the shown one with different values: resend then.
                if (stacks != shown || sent.Source != state.Source || sent.Slow != state.SlowPerVine
                    || sent.Chaos != state.ChaosPerMinute)
                {
                    // A new use during the send changes the state: what counts as sent is what went into it.
                    var sending = (state.Source, Slow: state.SlowPerVine, Chaos: state.ChaosPerMinute);
                    await HoldStackedPlayerDebuff(player, holder, ThornedVinesBuffRow, sending.Source,
                        new Dictionary<uint, int>
                        {
                            [Stat.GraspingVinesMovementSpeedPlusPctFinal] = stacks * sending.Slow,
                            [Stat.BaseChaosDamageTakenPerMinute] = sending.Chaos,
                        }, (ushort)stacks);
                    shown = stacks;
                    sent = sending;
                }
                await AreaDelay(player, .05);
            }
        }
        finally
        {
            released = true;
            state.Held = false;
            await ReleasePlayerDebuff(player, holder);
        }
    }
}
