using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const int CleaveBaseRadius = 20;
    const int CleaveNearbyRadius = 20;
    const int CleaveNearbyBonusLimit = 10;
    const ushort VaalCleaveStolenModsBuffRow = 2138; // vaal_cleave_stolen_mods_buff
    const ushort VaalCleaveExecutionerBuffRow = 2139; // vaal_cleave_executioner_buff

    static readonly uint VaalCleaveStealModsOnKillStat = Stat.Of("vaal_cleave_steal_mods_on_kill");
    static readonly uint VaalCleaveExecutionerAoeStat = Stat.Of("vaal_cleave_executioner_area_of_effect_+%");
    static readonly uint VaalCleaveExecutionerLowLifeStat = Stat.Of("vaal_cleave_executioner_damage_against_enemies_on_low_life_+%");

    sealed class VaalCleaveStolenState(GameArea area, uint owner)
    {
        public GameArea Area { get; } = area;
        public uint Owner { get; } = owner;
        public double Until;
    }

    sealed class VaalCleaveExecutionerState(GameArea area, uint owner)
    {
        public GameArea Area { get; } = area;
        public uint Owner { get; } = owner;
        public double Until;
        public int AoeMorePct, LowLifeMorePct;
    }

    static readonly RuleTable<Player, VaalCleaveStolenState> VaalCleaveStolenBuffs = new();
    static readonly RuleTable<Player, VaalCleaveExecutionerState> VaalCleaveExecutionerBuffs = new();

    internal static bool CleaveAttack(string? effect) =>
        effect is "Cleave" or "CleaveAltX" or "CleaveAltY" or "CleaveRoyale" or "VaalCleave";

    static bool CleaveHasAxeAndSword(Player player)
    {
        if (ActiveMainHand(player) is not { Type: { } mainType } main
            || ActiveOffHand(player) is not { Type: { } offType } off
            || !WeaponIdentity.OneHandMelee(mainType.Class) || !WeaponIdentity.OneHandMelee(offType.Class))
            return false;

        var mods = ItemsFor(player).Mods;
        bool mainAll = WeaponIdentity.AllOneHandMelee(main.Item, mods);
        bool offAll = WeaponIdentity.AllOneHandMelee(off.Item, mods);
        string? mainFamily = WeaponTypeDamage.FamilyOf(mainType.Class);
        string? offFamily = WeaponTypeDamage.FamilyOf(offType.Class);
        return (mainAll || mainFamily == "axe") && (offAll || offFamily == "sword")
            || (mainAll || mainFamily == "sword") && (offAll || offFamily == "axe");
    }

    // The Cleave action scans its forward semicircle and its separate nearby-enemy radius from the actor.
    // A body's size extends the radial test, while a centre behind the player still misses.
    internal readonly record struct CleaveArc((int X, int Y) Origin, (double X, double Y) Direction, int Radius)
    {
        internal bool Covers((int X, int Y) target, double distance, int body) =>
            Radius > 0 && distance <= Radius + Math.Max(0, body)
            && (target.X - Origin.X) * Direction.X + (target.Y - Origin.Y) * Direction.Y >= 0;
    }

    internal static bool MeleeArcSight(Player player, (int X, int Y) origin, (int X, int Y) target) =>
        player.Layout?.Sight is not { } sight || !ClientPathfinder.LineBelow(target, origin, sight, 1);

    static int CleaveRadius(Player player, int effect, IReadOnlyDictionary<uint, int> own,
        (int X, int Y) origin, double now)
    {
        var merged = SkillAreaStats(player, own, effect);
        int perEnemy = merged.GetValueOrDefault(Stat.CleavePlus1BaseRadiusPerNearbyEnemyUpTo10);
        int nearby = 0;
        if (perEnemy > 0)
        {
            foreach (var (_, monster) in player.Area.MonstersNear(origin, CleaveNearbyRadius))
            {
                if (monster is not { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false }) continue;
                var position = monster.Walk.Position(now);
                if (Dist(origin, position) > CleaveNearbyRadius + Math.Max(0, LivingCollision.Size(monster))
                    || !MeleeArcSight(player, origin, position)) continue;
                nearby = (int)Math.Min(CleaveNearbyBonusLimit, (long)nearby + perEnemy);
                if (nearby == CleaveNearbyBonusLimit) break;
            }
        }

        int divisor = merged.GetValueOrDefault(Stat.ChainStrikeConeRadiusPlusPerXRage);
        int rageBonus = divisor > 0 ? Math.Max(0, merged.GetValueOrDefault(Stat.CurrentRage)) / divisor : 0;
        if (VaalCleaveExecutionerAoeMore(player, now) is int execAoe and > 0)
        {
            var boosted = new Dictionary<uint, int>(merged);
            boosted[Stat.ActiveSkillAreaOfEffectPlusPctFinal] =
                ActorScale.Saturate((long)boosted.GetValueOrDefault(Stat.ActiveSkillAreaOfEffectPlusPctFinal) + execAoe);
            return SkillArea.Radius(CleaveBaseRadius + nearby + rageBonus, boosted.GetValueOrDefault, spell: false);
        }
        return SkillArea.Radius(CleaveBaseRadius + nearby + rageBonus, merged.GetValueOrDefault, spell: false);
    }

    internal static void VaalCleaveOnKillLocked(Player player, SpawnedMonster victim,
        IReadOnlyDictionary<uint, int> skill, IReadOnlyDictionary<uint, int> playerStats)
    {
        if (!victim.Hostile || victim.Rarity is not (MonsterRarity.Rare or MonsterRarity.Unique)
            || player.PlayerLife == 0 || player.LeavingArea) return;
        var area = player.Area;
        double now = area.Time;
        int execMs = skill.GetValueOrDefault(Stat.BaseSecondarySkillEffectDuration);
        if (execMs <= 0) execMs = 20000;
        double execSec = SkillDurationModifiers.Seconds(execMs, playerStats.GetValueOrDefault, skill.GetValueOrDefault);
        if (execSec > 0)
        {
            int aoeMore = skill.GetValueOrDefault(VaalCleaveExecutionerAoeStat);
            int lowLifeMore = skill.GetValueOrDefault(VaalCleaveExecutionerLowLifeStat);
            bool active = VaalCleaveExecutionerBuffs.TryGetValue(player, out var exec)
                && ReferenceEquals(exec.Area, area) && exec.Until > now;
            if (!active)
            {
                ClearVaalCleaveExecutioner(player);
                exec = new(area, player.Id);
                VaalCleaveExecutionerBuffs.AddOrUpdate(player, exec);
                var admitted = exec;
                AfterSeconds(player, execSec, () => ExpireVaalCleaveExecutioner(player, admitted));
            }
            exec!.Until = now + execSec;
            exec.AoeMorePct = aoeMore;
            exec.LowLifeMorePct = lowLifeMore;
            area.Buffs.Set(exec.Owner, new(VaalCleaveExecutionerBuffRow, exec.Owner, U68: Buff.Seconds(execSec)));
        }

        if (victim.Rarity != MonsterRarity.Rare || skill.GetValueOrDefault(VaalCleaveStealModsOnKillStat) == 0) return;
        var catalog = ItemsFor(player).Mods;
        var eligible = StolenMods.EligibleAffixes(victim.Mods, catalog).ToArray();
        if (eligible.Length == 0) return;
        var stats = new Dictionary<uint, int>();
        foreach (var affix in eligible)
        {
            if (catalog.ByHash(affix.Hash) is not { } mod) continue;
            for (int i = 0; i < Math.Min(mod.Stats.Count, affix.Values.Count); i++)
            {
                uint id = mod.Stats[i].Id;
                stats[id] = ActorScale.Saturate((long)stats.GetValueOrDefault(id) + affix.Values[i]);
            }
        }
        if (stats.Count == 0) return;
        int stealMs = skill.GetValueOrDefault(Stat.BaseSkillEffectDuration);
        if (stealMs <= 0) stealMs = 20000;
        double stealSec = SkillDurationModifiers.Seconds(stealMs, playerStats.GetValueOrDefault, skill.GetValueOrDefault);
        if (stealSec <= 0) return;
        bool stolenActive = VaalCleaveStolenBuffs.TryGetValue(player, out var stolen)
            && ReferenceEquals(stolen.Area, area) && stolen.Until > now;
        if (!stolenActive)
        {
            ClearVaalCleaveStolen(player);
            stolen = new(area, player.Id);
            VaalCleaveStolenBuffs.AddOrUpdate(player, stolen);
            var admitted = stolen;
            AfterSeconds(player, stealSec, () => ExpireVaalCleaveStolen(player, admitted));
        }
        stolen!.Until = now + stealSec;
        area.SetStatBuff(new EntityId(player.Id), stolen, stats);
        area.Buffs.Set(stolen.Owner, new(VaalCleaveStolenModsBuffRow, stolen.Owner, U68: Buff.Seconds(stealSec)));
    }

    internal static bool VaalCleaveExecutionerCullingActive(Player player, double now) =>
        VaalCleaveExecutionerBuffs.TryGetValue(player, out var state)
        && ReferenceEquals(state.Area, player.Area) && state.Until > now;

    internal static int VaalCleaveExecutionerAoeMore(Player player, double now) =>
        VaalCleaveExecutionerBuffs.TryGetValue(player, out var state)
        && ReferenceEquals(state.Area, player.Area) && state.Until > now
            ? state.AoeMorePct : 0;

    internal static double VaalCleaveExecutionerLowLifeMore(Player player, SpawnedMonster target, double now) =>
        VaalCleaveExecutionerBuffs.TryGetValue(player, out var state)
        && ReferenceEquals(state.Area, player.Area) && state.Until > now && state.LowLifeMorePct > 0
        && FlaskRecovery.LowLife(target.Life, target.MaxLife)
            ? 1 + state.LowLifeMorePct / 100d : 1;

    static void ExpireVaalCleaveExecutioner(Player player, VaalCleaveExecutionerState state)
    {
        if (!ReferenceEquals(player.Area, state.Area)
            || !VaalCleaveExecutionerBuffs.TryGetValue(player, out var current)
            || !ReferenceEquals(current, state)) return;
        double remaining = state.Until - state.Area.Time;
        if (remaining > 0) AfterSeconds(player, remaining, () => ExpireVaalCleaveExecutioner(player, state));
        else ClearVaalCleaveExecutioner(player);
    }

    static void ExpireVaalCleaveStolen(Player player, VaalCleaveStolenState state)
    {
        if (!ReferenceEquals(player.Area, state.Area)
            || !VaalCleaveStolenBuffs.TryGetValue(player, out var current)
            || !ReferenceEquals(current, state)) return;
        double remaining = state.Until - state.Area.Time;
        if (remaining > 0) AfterSeconds(player, remaining, () => ExpireVaalCleaveStolen(player, state));
        else ClearVaalCleaveStolen(player);
    }

    static void ClearVaalCleaveExecutioner(Player player)
    {
        if (!VaalCleaveExecutionerBuffs.TryGetValue(player, out var state)
            || !VaalCleaveExecutionerBuffs.Remove(player)) return;
        state.Area.Buffs.Clear(state.Owner, VaalCleaveExecutionerBuffRow, state.Owner);
    }

    static void ClearVaalCleaveStolen(Player player)
    {
        if (!VaalCleaveStolenBuffs.TryGetValue(player, out var state)
            || !VaalCleaveStolenBuffs.Remove(player)) return;
        state.Area.RemoveStatBuff(new EntityId(state.Owner), state);
        state.Area.Buffs.Clear(state.Owner, VaalCleaveStolenModsBuffRow, state.Owner);
    }

    static void ClearVaalCleaveBuffs(Player player)
    {
        ClearVaalCleaveExecutioner(player);
        ClearVaalCleaveStolen(player);
    }
}
