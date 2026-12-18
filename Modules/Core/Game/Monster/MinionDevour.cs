using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const double SpectreSoulEaterSeconds = 20;

    sealed class SpectreSoulEaterWindow
    {
        public double Until;
        public readonly SoulEaterState Souls = new();
    }

    sealed class MinionSoulSentState
    {
        public ushort Row;
        public int Stacks;
    }

    static readonly RuleTable<GolemState.Golem, SpectreSoulEaterWindow> SpectreSoulEaters = new();
    static readonly RuleTable<GolemState.Golem, MinionSoulSentState> MinionSoulEaterSent = new();
    static readonly RuleTable<GolemState.Golem, SoulEaterState> InheritedSoulEaters = new();
    static readonly RuleTable<GolemState.Golem, SoulEaterState> GuardianWeaponSouls = new();

    static void GuardianWeaponSoulEaterOnKillLocked(Player player, GolemState.Golem guardian, SpawnedMonster victim, double now)
    {
        if (!victim.Hostile || victim.Rarity is not (MonsterRarity.Rare or MonsterRarity.Unique)) return;
        int stacks = guardian.Weapon?.LocalSources?.GetValueOrDefault(Stat.LocalGainXSoulEaterStacksOnKillVsRareOrUniqueWithThisWeapon) ?? 0;
        if (stacks <= 0 || guardian.Monster.Dead || !GolemCurrent(player, guardian)) return;
        GuardianWeaponSouls.GetValue(guardian, static _ => new(nonPlayer: true)).GainSouls(now, stacks);
        PresentMinionDevouredSoulsLocked(player, guardian, now);
        guardian.InputHash = 0;
    }

    const ushort MinionSoulEaterBuffRow = 278;

    static bool InheritsSoulEater(GolemState.Golem fighter) =>
        fighter.InheritedMods.Effects[Stat.GrantAttackSpeedPlusPctToAuraOwnerOnDeath] > 0;

    static int InheritedSoulEaterStacks(GolemState.Golem fighter, double now) =>
        InheritedSoulEaters.TryGetValue(fighter, out var souls) ? souls.Stacks(now) : 0;

    static double MinionSoulEaterDamageTaken(GolemState.Golem fighter, double now)
    {
        int reduction = 2 * (fighter.DevouredSouls?.Stacks(now) ?? 0)
            - InheritedSoulEaterStacks(fighter, now) * fighter.InheritedMods.Effects[Stat.GrantDamageReductionPctToAuraOwnerOnDeath];
        return (100 - Math.Clamp(reduction, 0, 90)) / 100.0;
    }

    static void MinionDevourKillingBlowLocked(Player player, GolemState.Golem fighter, uint id,
        SpawnedMonster corpse, IReadOnlyDictionary<uint, int> skill, double now)
    {
        int life = GolemStat(skill, Stat.KillingBlowConsumesCorpseRestoreXLife);
        int mana = GolemStat(skill, Stat.KillingBlowConsumesCorpseRestoreXMana);
        if ((life <= 0 && mana <= 0) || fighter.Monster.Dead || !GolemCurrent(player, fighter)
            || corpse.Ailments.Shattered || !IsCorpse(corpse)) return;

        corpse.DevourCorpse = true;
        if (!ConsumeDevouredCorpseLocked(player, id, corpse, now, playerConsumes: false)) return;
        fighter.LastDevouredCorpseAt = now;
        player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(id), "minion devours corpse", WorldId: id, RemovesObject: true));
        RecoverMinionLifeLocked(player, fighter, life);

        int chance = GolemStat(skill, Stat.KillingBlowConsumesCorpseChanceToGainSoulPerPowerPermillage);
        if (!RollDevouredSoul(player, corpse, chance)) return;
        (fighter.DevouredSouls ??= new(nonPlayer: true)).Soul(now);
        PresentMinionDevouredSoulsLocked(player, fighter, now);
    }

    static void SpectreSoulEaterOnKillLocked(Player player, GolemState.Golem fighter, double now)
    {
        if (fighter.Definition.Kind != "Spectre" || fighter.Monster.Dead || !GolemCurrent(player, fighter)) return;
        int chance = GolemStat(PlayerStatValues(player), Stat.SpectresGainSoulEaterFor20SecondsOnKillPctChance);
        if (chance <= 0 || !RandomRolls.Chance(Math.Clamp(chance, 0, 100), 100, AreaRng(player))) return;
        var window = SpectreSoulEaters.GetValue(fighter, static _ => new());
        if (now >= window.Until)
            window.Souls.LoseSouls();
        window.Until = Math.Max(window.Until, now + SpectreSoulEaterSeconds);
        player.Area.Buffs.Set(fighter.Id, new(SoulEaterAuraRow, fighter.Id, AuraSource: true,
            U68: Buff.Seconds(SpectreSoulEaterSeconds)));
        fighter.InputHash = 0;
    }

    static bool HasAreaSummons(Player player)
    {
        if (player.Summons.Fighters.Count > 0) return true;
        if (player.Instance is { } instance)
            foreach (var peer in instance.PlayersExcept(player.Id))
                if (peer is { Closed: false, LeavingArea: false } other && ReferenceEquals(other.Area, player.Area)
                    && other.Summons.Fighters.Count > 0)
                    return true;
        return false;
    }

    static void MinionSoulEaterSoulLocked(Player player, SpawnedMonster victim, (int X, int Y) at, double now)
    {
        if (victim.Effects[Stat.MonsterDoNotGiveSoulToSoulEater] != 0) return;
        Player? bestOwner = null;
        GolemState.Golem? bestFighter = null;
        SoulEaterState? bestSouls = null;
        double bestDist = double.PositiveInfinity;
        void Consider(Player owner)
        {
            if (owner.Summons.Fighters.Count == 0) return;
            foreach (var fighter in owner.Summons.Fighters.Values)
            {
                if (fighter.Monster.Dead || !GolemCurrent(owner, fighter)) continue;
                SoulEaterState? souls;
                if (InheritsSoulEater(fighter))
                    InheritedSoulEaters.TryGetValue(fighter, out souls);
                else if (SpectreSoulEaters.TryGetValue(fighter, out var window) && now < window.Until)
                    souls = window.Souls;
                else
                    continue;
                if (souls is not null && souls.Stacks(now) >= souls.Limit) continue;
                double dist = Dist(at, fighter.Monster.Walk.Position(now));
                if (dist > SoulEaterRadius) continue;
                if (dist < bestDist || (dist == bestDist && fighter.Id < bestFighter!.Id))
                {
                    bestDist = dist;
                    bestOwner = owner;
                    bestFighter = fighter;
                    bestSouls = souls;
                }
            }
        }
        Consider(player);
        if (player.Instance is { } instance)
            foreach (var peer in instance.PlayersExcept(player.Id))
                if (peer is { Closed: false, LeavingArea: false } other && ReferenceEquals(other.Area, player.Area))
                    Consider(other);
        if (bestOwner is null || bestFighter is null) return;
        if (bestSouls is null)
        {
            bestSouls = InheritedSoulEaters.GetValue(bestFighter, static _ => new(nonPlayer: true));
            bestOwner.Area.Buffs.Set(bestFighter.Id, new(SoulEaterAuraRow, bestFighter.Id, AuraSource: true));
        }
        bestSouls.Soul(now);
        PresentMinionDevouredSoulsLocked(bestOwner, bestFighter, now);
        bestFighter.InputHash = 0;
    }

    static bool MinionSoulEaterAuraActiveLocked(GolemState.Golem fighter, double now) =>
        InheritedSoulEaters.TryGetValue(fighter, out _)
        || SpectreSoulEaters.TryGetValue(fighter, out var window) && now < window.Until;

    static int MinionSoulEaterStacksLocked(GolemState.Golem fighter, double now)
    {
        int devoured = fighter.DevouredSouls?.Stacks(now) ?? 0;
        int spectre = SpectreSoulEaters.TryGetValue(fighter, out var window) && now < window.Until
            ? window.Souls.Stacks(now) : 0;
        int weapon = GuardianWeaponSouls.TryGetValue(fighter, out var souls) ? souls.Stacks(now) : 0;
        return Math.Min(SoulEaterState.MaximumStacks, devoured + spectre + weapon + InheritedSoulEaterStacks(fighter, now));
    }

    internal static int PresentMinionDevouredSoulsLocked(Player player, GolemState.Golem fighter, double now)
    {
        if (SpectreSoulEaters.TryGetValue(fighter, out var window) && now >= window.Until)
        {
            player.Area.Buffs.Clear(fighter.Id, SoulEaterAuraRow, fighter.Id, auraSource: true);
            window.Souls.LoseSouls();
            SpectreSoulEaters.Remove(fighter);
        }
        if (fighter.DevouredSouls is { } souls && souls.Stacks(now) == 0)
            fighter.DevouredSouls = null;
        if (GuardianWeaponSouls.TryGetValue(fighter, out var guardianSouls) && guardianSouls.Stacks(now) == 0)
            GuardianWeaponSouls.Remove(fighter);
        int count = MinionSoulEaterStacksLocked(fighter, now);
        if (count == 0 && !MinionSoulEaterSent.TryGetValue(fighter, out _))
        {
            if (fighter.DevouredSouls is not null)
                fighter.DevouredSouls.SentStacks = 0;
            return 0;
        }
        var sentState = MinionSoulEaterSent.GetValue(fighter, static _ => new());
        ushort row = count == 0 ? (ushort)0
            : fighter.DevouredSouls is not null || InheritsSoulEater(fighter) ? MinionSoulEaterBuffRow : SoulEaterBuffRow;
        if (sentState.Row != 0 && sentState.Row != row)
            player.Area.Buffs.Clear(fighter.Id, sentState.Row, fighter.Id);
        if (row != 0 && (sentState.Row != row || count != sentState.Stacks))
            player.Area.Buffs.Set(fighter.Id, new(row, fighter.Id, Stacks: (ushort)count));
        sentState.Row = row;
        sentState.Stacks = count;
        if (fighter.DevouredSouls is not null)
            fighter.DevouredSouls.SentStacks = count;
        if (count == 0)
            MinionSoulEaterSent.Remove(fighter);
        return count;
    }

    static void ClearMinionSoulEaterLocked(Player player, GolemState.Golem fighter)
    {
        fighter.DevouredSouls = null;
        InheritedSoulEaters.Remove(fighter);
        SpectreSoulEaters.Remove(fighter);
        GuardianWeaponSouls.Remove(fighter);
        MinionSoulEaterSent.Remove(fighter);
        player.Area.Buffs.Clear(fighter.Id, SoulEaterAuraRow, fighter.Id, auraSource: true);
        player.Area.Buffs.Clear(fighter.Id, SoulEaterBuffRow, fighter.Id);
        player.Area.Buffs.Clear(fighter.Id, MinionSoulEaterBuffRow, fighter.Id);
    }
}
