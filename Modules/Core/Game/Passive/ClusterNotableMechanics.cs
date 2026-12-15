using GameServer.Core.World;

/// <summary>
/// Helpers for Cluster Jewel notables (<c>affliction_notable*</c>) whose behaviour cannot be expressed purely as a
/// passive stat condition: Overlord Fortification, Fiery Aegis Hallowing Flame magnitude,
/// Vicious Skewering impale scaling, Unwaveringly Evil stun avoidance, Mob Mentality &amp; Holy Word warcry triggers,
/// and Smoking Remains smoke clouds on kill.
/// </summary>
public static class ClusterNotableMechanics
{
    public const double SmokeCloudRadius = 15;
    public const double SmokeCloudDurationSeconds = 4;

    static bool IsMaceSceptreOrStaff(string? weaponClass) =>
        weaponClass is "One Hand Mace" or "Two Hand Mace" or "Sceptre" or "Staff" or "Warstaff";

    /// <summary>Overlord: melee hits with Maces, Sceptres, or Staves Fortify for X seconds (in milliseconds, zero-allocation).</summary>
    public static int OverlordFortifyMs(IReadOnlyDictionary<uint, int> playerStats,
        string? weaponClass, string? secondWeaponClass = null)
    {
        if (!IsMaceSceptreOrStaff(weaponClass) && !IsMaceSceptreOrStaff(secondWeaponClass)) return 0;
        int seconds = playerStats.GetValueOrDefault(Stat.GainFortifyForXSecondsOnMeleeHitWithMaceSceptreStaff);
        return seconds <= 0 ? 0 : (int)Math.Clamp((long)seconds * 1000, 0, int.MaxValue);
    }

    /// <summary>Fiery Aegis + Hallow Support: total percentage increase to Hallowing Flame magnitude.</summary>
    public static long HallowingFlameMagnitudePct(IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? skill, int attackBlockChance)
    {
        long magnitude = (skill?.GetValueOrDefault(Stat.HallowingFlameMagnitudePlusPct) ?? 0)
            + (!ReferenceEquals(skill, playerStats) ? playerStats.GetValueOrDefault(Stat.HallowingFlameMagnitudePlusPct) : 0);
        int perTwoBlock = playerStats.GetValueOrDefault(Stat.HallowingFlameMagnitudePlusPctPer2PctAttackBlockChance);
        if (perTwoBlock != 0 && attackBlockChance > 0)
            magnitude += (long)(attackBlockChance / 2) * perTwoBlock;
        return magnitude;
    }
}

public static partial class Game
{
    static readonly ChargeType[] MobMentalityCharges = [ChargeType.Endurance, ChargeType.Frenzy, ChargeType.Power];

    /// <summary>Vicious Skewering: scales impale stacks added by the exact same hit (<paramref name="impaleToken"/>)
    /// when that hit also inflicts bleeding.</summary>
    internal static void ApplyViciousSkeweringOnBleed(SpawnedMonster target, IReadOnlyDictionary<uint, int> playerStats, ulong impaleToken)
    {
        if (impaleToken == 0) return;
        int extra = playerStats.GetValueOrDefault(Stat.ImpaleDebuffEffectPlusPctFromHitsThatAlsoInflictBleeding);
        if (extra != 0) target.Impale.ScaleStoredByToken(impaleToken, extra);
    }

    /// <summary>Unwaveringly Evil: Chaos skills ignore interruption from Stuns.</summary>
    internal static bool ActiveChaosSkillCannotBeStunned(Player player, double now)
    {
        if (player.StatSourcesCache?.Sources is { } cached
            && cached.GetValueOrDefault(Stat.CannotBeStunnedWhileUsingChaosSkill) == 0)
            return false;
        if (CharacterPlayerStats(player).GetValueOrDefault(Stat.CannotBeStunnedWhileUsingChaosSkill) == 0)
            return false;
        int effect = -1;
        if (player.PaidChannel is { } channel && PaidChannelCurrent(player, channel))
            effect = channel.Effect;
        else if (CurrentActiveSkillImmunity(player, now, includeStunAvoidanceRepeats: true) is { Effect: >= 0 } active)
            effect = active.Effect;
        return effect >= 0 && SkillsFor(player).HasType(effect, "Chaos");
    }

    /// <summary>Mob Mentality &amp; Holy Word (with Fiery Aegis scaling): warcry charge generation and Hallowing Flame.</summary>
    internal static void OnWarcryReleasedLocked(Player player, (int X, int Y) at, int radius, double now,
        string effectId, IReadOnlyDictionary<uint, int> stats, Random? random = null)
    {
        int perPower = stats.GetValueOrDefault(Stat.WarcryChanceToGainFrenzyPowerEnduranceChargePctPerPower);
        bool hallowingFlame = stats.GetValueOrDefault(Stat.WarcriesInflictHallowingFlame) != 0;
        if (perPower <= 0 && !hallowingFlame) return;

        if (perPower > 0)
        {
            int allies = effectId == "RallyingCry" ? (player.Instance?.PlayersExcept(player.Id) ?? [])
                .Count(ally => !ally.LeavingArea && ally.PlayerLife > 0 && Dist(ally.Walk.Position(now), at) <= radius) : 0;
            int totems = effectId == "RallyingCry" ? NearbyRallyingTotems(player, at, radius) : 0;
            int power = WarcryPowerAt(player, at, radius, now, effectId, stats, allies, totems);
            int chance = (int)Math.Clamp((long)power * perPower, 0, 100);
            var rng = random ?? AreaRng(player);
            if (chance > 0 && RandomRolls.Chance(chance, 100, rng))
            {
                var charge = MobMentalityCharges[rng.Next(MobMentalityCharges.Length)];
                ChargesOf(player).Enqueue(new ChargeEvent.Grant(charge, 1,
                    Stats.Name(Stat.WarcryChanceToGainFrenzyPowerEnduranceChargePctPerPower)));
            }
        }

        if (hallowingFlame)
        {
            foreach (var (_, enemy) in player.Area.MonstersNear(at, radius))
            {
                if (!enemy.Hostile || enemy.Dead || enemy.Life == 0 || enemy.Invulnerable
                    || Dist(enemy.Walk.Position(now), at) > radius) continue;
                InflictHallowingFlameLocked(player, enemy, stats, stats, now, seconds: 6.0);
            }
        }
    }

    /// <summary>Overwhelming Malice: chance on player critical strike to gain Unholy Might for 4 seconds.</summary>
    internal static void OverwhelmingMaliceOnCritLocked(Player player, IReadOnlyDictionary<uint, int> playerStats,
        double now, Random random)
    {
        if (player.PlayerLife == 0) return;
        int chance = playerStats.GetValueOrDefault(Stat.ChanceToGainUnholyMightOnCritFor4SecondsPct);
        if (chance > 0 && RandomRolls.Chance(chance, 100, random))
            GrantTimedUnholyMightLocked(player, now, 4);
    }

    /// <summary>Stormrider: chance to gain a Power Charge when you Shock a Chilled enemy.</summary>
    internal static void OnShockEnemyLocked(Player player, SpawnedMonster m, int chance, bool chilledBeforeHit,
        Random random)
    {
        if (!chilledBeforeHit || !m.Hostile || player.PlayerLife == 0)
            return;
        if (chance > 0 && RandomRolls.Chance(chance, 100, random))
            ChargesOf(player).Enqueue(new ChargeEvent.Grant(ChargeType.Power, 1,
                Stats.Name(Stat.ChanceToGrantPowerChargeOnShockingChilledEnemyPct)));
    }

    /// <summary>Arcane Pyrotechnics: grants Arcane Surge when a trap is triggered by an enemy or a mine detonates
    /// targeting an enemy.</summary>
    internal static void OnPlacedTriggerArcaneSurgeLocked(Player player, bool mine, bool hasEnemyTarget, double now,
        IReadOnlyDictionary<uint, int> ownerStats)
    {
        if (!hasEnemyTarget || player.PlayerLife == 0) return;
        uint stat = mine ? Stat.GainArcaneSurgeWhenMineDetonatedTargetingAnEnemy
            : Stat.GainArcaneSurgeWhenTrapTriggeredByAnEnemy;
        if (ownerStats.GetValueOrDefault(stat) != 0)
            GainArcaneSurgeLocked(player, now);
    }

    /// <summary>Smoking Remains: chance to create a Smoke Cloud on kill (runs under <c>area.Gate</c> and publishes ground art).</summary>
    public static void ClusterNotableOnKill(KillContext kill) => ClusterNotableOnKill(kill, random: null);

    internal static void ClusterNotableOnKill(KillContext kill, Random? random)
    {
        if (!kill.PlayerKill) return;
        var player = kill.Player;
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        if (player.StatSourcesCache?.Sources is { } cached
            && cached.GetValueOrDefault(Stat.CreateSmokeCloudOnKillPctChance) <= 0)
            return;
        int chance = CharacterPlayerStats(player).GetValueOrDefault(Stat.CreateSmokeCloudOnKillPctChance);
        if (chance <= 0 || !RandomRolls.Chance(chance, 100, random ?? AreaRng(player))) return;
        var area = player.Area;
        kill.Later(() => CreateSmokeCloudOnKillAsync(player, area, kill.At));
    }

    static async Task CreateSmokeCloudOnKillAsync(Player player, GameArea area, (int X, int Y) at)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0
            || !ReferenceEquals(player.Area, area)) return;
        bool added = false;
        await RunOnAreaFrame(player, () =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0
                || !ReferenceEquals(player.Area, area)) return Task.CompletedTask;
            using (ProjectileMutation(player, advance: false))
            {
                double now = AreaTime(player);
                int radius = (int)ClusterNotableMechanics.SmokeCloudRadius;
                uint? art = FlaskGroundArt is not null
                    ? QueueGroundArtLocked(player, FlaskGrounds.Kind.SmokeCloud, at, radius)
                    : null;
                player.FlaskGrounds.Add(new(FlaskGrounds.Kind.SmokeCloud, at.X, at.Y, radius,
                    now + ClusterNotableMechanics.SmokeCloudDurationSeconds, art));
                PresentNearby(player);
                added = true;
            }
            return Task.CompletedTask;
        });
        if (added) await PublishFlaskChanges(player);
    }
}
