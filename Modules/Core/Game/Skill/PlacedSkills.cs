using GameServer.Core.Diagnostics;
using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.Projectiles;
using GameServer.Core.World;
using GameServer.Core;

public static partial class Game
{
    sealed record SpectralTrapHand(AttackHand Hand);
    sealed record MinedTrapPayload(GrantedSkill Proxy, MasterDistillerCast? Distiller);
    sealed record PlacedTrapBirth(uint Id, (int X, int Y) From, (int X, int Y) At, double Land, byte[] Create);
    // Skitterbot rearming replaces the placement record but retains this immutable skill snapshot.
    static readonly RuleTable<IReadOnlyDictionary<uint, int>, MinedTrapPayload> MinedLightningTraps = new();
    sealed record MineFlight((int X, int Y) From, double ThrownAt);
    const string TriggeredTrapEvent = StatConditions.TriggeredTrap;
    static readonly RuleTable<PlacedSkills.Placed, SpectralTrapHand> SpectralTrapHands = new();
    static readonly RuleTable<PlacedSkills.Placed, MineFlight> MineFlights = new();

    static Penetration.PerType WithPlacedPenetration(Penetration.PerType hit, IReadOnlyDictionary<uint, int> caster,
        IReadOnlyDictionary<uint, int> skill, bool mine)
    {
        if (caster.GetValueOrDefault(Penetration.ElementalProhibition) != 0
            || skill.GetValueOrDefault(Penetration.ElementalProhibition) != 0) return hit;
        uint stat = mine ? Stat.MineDamagePenetratesPctElementalResistance : Stat.TrapDamagePenetratesPctElementalResistance;
        long extra = (long)caster.GetValueOrDefault(stat) + skill.GetValueOrDefault(stat);
        return extra == 0 ? hit : hit with
        {
            Fire = ActorScale.Saturate(hit.Fire + extra),
            Cold = ActorScale.Saturate(hit.Cold + extra),
            Lightning = ActorScale.Saturate(hit.Lightning + extra),
        };
    }

    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadPlacedSkillsData()
    {
        TrapVisuals = LoadTrapVisuals();
        (MineVisuals, MineKinds) = LoadMineVisuals();
        LoadSmokeMineData();
    }

    /// <summary>Deerstalker: increased Movement Speed for a time on throwing a trap. Its old version states only the time and means 30%.</summary>
    static void GainTrapThrowSpeedLocked(Player player, IReadOnlyDictionary<uint, int> playerStats, double now)
    {
        int milliseconds = playerStats.GetValueOrDefault(Stat.MovementSpeedBonusWhenThrowingTrapMs);
        if (milliseconds <= 0) return;
        int speed = playerStats.GetValueOrDefault(Stat.MovementSpeedPlusPctOnThrowingTrap);
        var buff = BuffsByValues.GetOrAdd(("movement_speed_buff", (speed == 0 ? 30 : speed).ToString()),
            static key => BuffWithValues(key.Item1, [int.Parse(key.Item2)]));
        GainTimedBuffLocked(player, buff, milliseconds / 1000.0, 1, now);
    }

    static IReadOnlyDictionary<int, string> TrapVisuals = default!;
    static IReadOnlyDictionary<(int Kind, int Art), string> MineVisuals = default!;
    static IReadOnlyDictionary<int, int> MineKinds = default!;

    const string PlainMine = "Metadata/MiscellaneousObjects/RemoteMine";

    /// <summary>The mine objects (SkillMineVariations: SkillMinesKey, art variation → MiscObjects) and each skill effect's
    /// kind of mine: its ActiveSkills SkillMine (5 cold, 6 fire, 7 lightning for the mine skills), and for a skill made a
    /// mine (8) the one of its gem's attribute (GrantedEffects Attribute 1/2/3: RemoteMineStr/Dex/Int, which add the
    /// coloured gem, Gem_STR/DEX/INT.epk), else the plain RemoteMine (1). Live 3.30: Fireball as a mine shows the blue gem.</summary>
    static (IReadOnlyDictionary<(int, int), string>, IReadOnlyDictionary<int, int>) LoadMineVisuals()
    {
        var objects = ClientTables.Table("MiscObjects");
        var visuals = new Dictionary<(int, int), string>();
        foreach (var row in ClientTables.Table("SkillMineVariations"))
            if (objects.Row(row.Int("MiscObject"))?.Text("EffectVirtualPath") is { Length: > 0 } path)
                visuals.TryAdd((row.Int("SkillMinesKey"), row.Int("__col1")), path);
        var actives = ClientTables.Table("ActiveSkills");
        var kinds = new Dictionary<int, int>();
        foreach (var effect in ClientTables.Table("GrantedEffects"))
        {
            if (effect.IntOrNull("ActiveSkill") is not int active || actives.Row(active)?.IntOrNull("SkillMine") is not int kind)
                continue;
            if (kind == 8) kind = effect.Int("Attribute") switch { 1 => 2, 2 => 3, 3 => 4, _ => 1 };
            kinds[effect.Index] = kind;
        }
        return (visuals, kinds);
    }

    /// <summary>The object a mine of this skill effect is thrown as (<see cref="LoadMineVisuals"/>), in the art variation
    /// mine_art_variation names (0 the ordinary one), the plain RemoteMine without a row.</summary>
    public static string MineObjectPath(int effect, Func<uint, int> get)
    {
        int kind = MineKinds.GetValueOrDefault(effect, 1);
        return MineVisuals.GetValueOrDefault((kind, get(Stat.MineArtVariation)))
            ?? MineVisuals.GetValueOrDefault((kind, 0)) ?? PlainMine;
    }

    static IReadOnlyDictionary<int, string> LoadTrapVisuals()
    {
        return ClientTables.Table("SkillTrapVariations").ToDictionary(r => r.Int("Id"), r => r.Text("Metadata")!);
    }
    /// <summary>A trap's or mine's object type: Metadata/MiscellaneousObjects/RemoteMine, or the SkillTrapVariations row
    /// its trap_variation names (the Rogue Exiles' 12: TrapVisible), LightningTrap without one.</summary>
    public static string PlacedObjectPath(bool mine, Func<uint, int> get) => mine ? "Metadata/MiscellaneousObjects/RemoteMine"
        : TrapVisuals.GetValueOrDefault(get(Stat.TrapVariation), "Metadata/MiscellaneousObjects/LightningTrap");

    /// <summary>How long a thrown trap or placed mine takes to fly and arm (trap_throw_arm_time_override, else .975 s
    /// for a trap, .6 s for a mine). The client's BeThrown action plays the combined throw+arm clip over this duration;
    /// a thrown mine hits the ground at <see cref="MineLandSeconds"/> (~0.2 s, live 3.30 capture) and can be detonated
    /// immediately (even mid-air). <see cref="PlacedArmSeconds"/> is used when Skitterbots re-arm a mine.</summary>
    public static double PlacedFlightSeconds(bool mine, Func<uint, int> get) =>
        get(Stat.TrapThrowArmTimeOverride) is > 0 and var armMs ? armMs / 1000d : mine ? .6 : .975;
    const double MineLandSeconds = .2;
    const double PlacedMineTargetRange = 60;
    static bool PlacedHostileNear(Player player, PlacedSkills.Placed placed, double radius, double now) =>
        player.Area.MonstersNear(placed.At, radius).Any(m => ArcProxyTarget(player, m.Key, m.Value)
            && Dist(m.Value.Walk.Position(now), placed.At) <= radius);

    static bool SkitterPlacedHasTarget(Player player, PlacedSkills.Placed placed, double now) => now < placed.Until
        && PlacedHostileNear(player, placed, placed.Mine ? PlacedMineTargetRange : placed.TriggerRadius, now);

    public const double PlacedArmSeconds = .5;
    const double TrapRearmSeconds = .4;
    public const double PlacedThrowMaxRange = 70;
    // MinionType.dat rows for the client's top-left deployed-object HUD counter (Actor 0x0100, 0x142199c20).
    const ushort TrapMinionType = 6;
    const ushort MineMinionType = 12;
    static ushort PlacedMinionType(bool mine) => mine ? MineMinionType : TrapMinionType;

    static readonly string[] s_placedDurationSecondsInputs = ["base_seconds", "increased"];
    static readonly string[] s_trapTriggerRadiusInputs = ["increased"];
    static readonly string[] s_placedThrowSecondsInputs = ["base_seconds", "speed"];

    /// <summary>A trap's or mine's lifetime after landing: base_trap_duration (else 4 s) or base_mine_duration (else 5 s)
    /// with trap_duration_+% or mine_duration_+%. A mine converted by High-Impact Mine or Locus Mine Support has no
    /// base_mine_duration of its own: its support carries the base mine duration override (Mine lasts 5 seconds,
    /// the High-Impact Mine and Locus Mine support stat sets).</summary>
    public static double PlacedDurationSeconds(bool mine, Func<uint, int> get)
    {
        int ms = get(mine ? Stat.BaseMineDuration : Stat.BaseTrapDuration);
        if (mine && ms <= 0)
        {
            ms = get(Stat.SupportRemoteMine2BaseMineDuration);
            if (ms <= 0) ms = get(Stat.SupportLocusMineBaseMineDuration);
        }
        double baseSeconds = ms > 0 ? ms / 1000d : mine ? 5 : 4;
        int increased = get(mine ? Stat.MineDurationPlusPct : Stat.TrapDurationPlusPct);
        double code = Math.Max(0, baseSeconds) * Math.Max(.01, 1 + increased / 100d);
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("placed_duration_seconds", code, s_placedDurationSecondsInputs, [baseSeconds, increased]);
    }

    /// <summary>How near an enemy sets a trap off (cells), with trap_trigger_radius_+%. The player's traps have used
    /// 10; Trap.ot and the stats name no base radius.</summary>
    public static double TrapTriggerRadius(Func<uint, int> get)
    {
        int increased = get(Stat.TrapTriggerRadiusPlusPct);
        double code = 10 * Math.Sqrt(Math.Max(0, 1 + increased / 100d));
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("trap_trigger_radius", code, s_trapTriggerRadiusInputs, [increased]);
    }

    /// <summary>The object's stats: one life, no mana, and which kind it is (Trap.ot's is_trap_object), with the
    /// flight it was thrown for.</summary>
    static double TrapProtectionDeadline(double now, Func<uint, int> get) =>
        get(Stat.TrapsInvulnerable) != 0 ? double.PositiveInfinity
            : now + Math.Max(2000, get(Stat.TrapsInvulnerableForDurationMs)) / 1000d;

    public static List<(uint, int)> PlacedObjectStats(bool mine, double flight)
    {
        var stats = new List<(uint, int)>();
        foreach (var (name, value) in new[] { (Stat.MaximumLife, 1), (Stat.UsesNoMana, 1),
            (Stat.IsTrapObject, mine ? 0 : 1), (Stat.IsRemoteMine, mine ? 1 : 0) })
            if (name is var key) stats.Add((key, value));
        if (Stat.TrapThrowArmTimeOverride is var armTime) stats.Add((armTime, (int)Math.Round(flight * 1000)));
        return stats;
    }

    /// <summary>The throw as the client draws it: the object's BeThrown action from the thrower to the aim, which natively
    /// calls Positioned::StartMove to fly to the aim at hit_ground and then plays the arming tail over throw_arm
    /// (0x141c11350). Pairs 0x01ab with 0x01ac so predictive clients release the queued action immediately
    /// (0x141e9afc0 / 0x14219aa10). Only fall back to MoveTo if BeThrown is absent, because sending MoveTo after
    /// BeThrown overwrites its faster flight speed with a full-duration glide.</summary>
    public static List<byte[]> PlacedThrowRecords(Player player, uint id, (int X, int Y) from, (int X, int Y) aim, double flight)
    {
        if (SkillsFor(player).ActionSkillId("BeThrown") is ushort thrown)
            return
            [
                InstanceProtocol.ActionStarted(id, from.X, from.Y, aim.X, aim.Y, thrown, 0xffff, player.MonsterOrderFlags),
                InstanceProtocol.ActionEnded(id),
            ];
        return [InstanceProtocol.MoveTo(id, aim.X, aim.Y, (float)Math.Max(0, flight), InstanceProtocol.FollowTerrain)];
    }

    /// <summary>Starts a non-channelled placed-object action and pairs it with 0x01ac so predictive clients do not
    /// stall the queued action waiting for release (0x141e9afc0).</summary>
    static void PlacedActionRecords(WorldRecordBuilder bytes, uint id, (int X, int Y) from, (int X, int Y) aim,
        ushort skillId, ushort sequence, ushort flags, uint? targetObjectId = null)
    {
        bytes.World(id, InstanceProtocol.ActionStarted(id, from.X, from.Y, aim.X, aim.Y, skillId, sequence, flags,
            targetObjectId: targetObjectId));
        bytes.World(id, InstanceProtocol.ActionEnded(id));
    }

    /// <summary>The landing once BeThrown's combined throw+arm finishes: confirm the cell.
    /// Do not play Arm here. BeThrown already played throw_arm, and Arm is reserved for rearming.</summary>
    static void PlacedLandRecords(uint id, (int X, int Y) at, WorldRecordBuilder bytes)
    {
        bytes.World(id, InstanceProtocol.Teleport(id, at.X, at.Y, worldZ: InstanceProtocol.FollowTerrainZ));
    }

    public static (bool Trap, bool Mine) PlacedKind(SupportedGem gem)
    {
        var types = Supports.Of(gem.Effect)?.Types;
        bool Has(int type) => types?.Contains(type) == true || gem.Supports.Any(s => s.Effect.Added.Contains(type));
        return (Has(32), Has(35));
    }

    private sealed record PlacedCastAdmission(ushort Skill, int Effect, bool Trap, bool Mine,
        GemSkillIds.Gem Identity, object Area, object? Lifetime, GemSourceLifetimes.SourceLifetime Source);

    // The family decision belongs to the original cast, before its first output/grace/payment await. The captured
    // lifetime keeps the numeric skill id from adopting a physical source that was removed and reinserted.
    private static bool TryCapturePlacedCastAdmissionLocked(Player player, ushort skill,
        out PlacedCastAdmission? admission)
    {
        admission = null;
        if (!CurrentGameWork || !CurrentGameRules
            || CurrentPlayerSkillSourceLocked(player, skill) is not { Active: true } source)
            return false;
        using var scope = new PlayerStatScope(player, fresh: true);
        var supported = SupportedSkill(player, skill);
        var kind = PlacedKind(supported);
        if (supported.Effect < 0 || supported.Effect != source.Effect) return false;
        // A valid ordinary source has no placed family and keeps its existing path without a physical lease binding.
        if (!kind.Trap && !kind.Mine) return true;
        if (!supported.RequirementsMet) return false;
        admission = new(skill, source.Effect, kind.Trap, kind.Mine, source.Identity, player.Instance, CombatLifetime,
            CaptureGemSourceLifetimeLocked(player, source));
        return true;
    }

    private static bool PlacedCastStructuralOwnerCurrentLocked(Player player, PlacedCastAdmission admission,
        int? recovery = null)
    {
        return CurrentGameWork && CurrentGameRules && !player.Closed && !player.LeavingArea && !player.RageRetired
            && player.PlayerLife != 0 && ReferenceEquals(player.Instance, admission.Area)
            && ReferenceEquals(CombatLifetime, admission.Lifetime)
            && (recovery is not int generation || generation == player.ActionInterruptionGeneration)
            && player.GemSourceLifetimes.IsCurrent(admission.Source);
    }

    private static bool PlacedCastAdmissionCurrentLocked(Player player, PlacedCastAdmission admission,
        SupportedGem supported, int? recovery = null)
    {
        if (!PlacedCastStructuralOwnerCurrentLocked(player, admission, recovery))
            return false;
        var source = CurrentPlayerSkillSourceLocked(player, admission.Skill);
        var kind = PlacedKind(supported);
        return supported.Effect >= 0 && supported.RequirementsMet && supported.Effect == admission.Effect
            && kind.Trap == admission.Trap && kind.Mine == admission.Mine
            && source is { Active: true } && source.Effect == admission.Effect
            && source.Identity == admission.Identity && source.Identity == admission.Source.Key;
    }

    private static bool PlacedCastFamilyCurrent(Player player, ushort skill, PlacedCastAdmission? admission)
    {
        {
            if (admission is not null && !PlacedCastStructuralOwnerCurrentLocked(player, admission))
                return false;
            using var scope = new PlayerStatScope(player, fresh: true);
            var supported = SupportedSkill(player, skill);
            if (admission is not null) return PlacedCastAdmissionCurrentLocked(player, admission, supported);
            var kind = PlacedKind(supported);
            return supported.Effect >= 0 && !kind.Trap && !kind.Mine;
        }
    }

    private static bool PlacedCastAdmissionCurrent(Player player, PlacedCastAdmission admission, int? recovery = null)
    {
        {
            if (!PlacedCastStructuralOwnerCurrentLocked(player, admission, recovery))
                return false;
            using var scope = new PlayerStatScope(player, fresh: true);
            return PlacedCastAdmissionCurrentLocked(player, admission, SupportedSkill(player, admission.Skill), recovery);
        }
    }

    public static int PlacedSkillLimit(Player player, SupportedGem gem, bool mine)
    {
        var playerStats = CharacterPlayerStats(player);
        int Get(uint n) => GolemStat(gem.Stats, n) + GolemStat(playerStats, n);
        int basis = Get(mine ? Stat.BaseNumberOfRemoteMinesAllowed : Stat.BaseNumberOfTrapsAllowed);
        return Math.Clamp((basis > 0 ? basis : 15)
            + Get(mine ? Stat.NumberOfAdditionalRemoteMinesAllowed : Stat.NumberOfAdditionalTrapsAllowed), 0, 200);
    }

    public static int PlacedSkillCount(Player player, SupportedGem gem, bool mine)
    {
        var playerStats = CharacterPlayerStats(player);
        uint additional = mine ? Stat.NumberOfAdditionalMinesToPlace : Stat.NumberOfAdditionalTrapsToThrow;
        long count = 1L + GolemStat(gem.Stats, additional) + GolemStat(playerStats, additional);
        if (mine)
        {
            if (player.Pools.Intelligence >= 800) count += GolemStat(playerStats, Stat.NumberOfAdditionalMinesToPlaceWithAtLeast500Int);
            if (player.Pools.Dexterity >= 800) count += GolemStat(playerStats, Stat.NumberOfAdditionalMinesToPlaceWithAtLeast500Dex);
        }
        else
        {
            int playerExtra = GolemStat(playerStats, Stat.ThrowXAdditionalTrapsIfDualWielding);
            if (playerExtra != 0 && WeaponProfileFor(player).DualWield) count += playerExtra;
            int gemExtra = GolemStat(gem.Stats, Stat.ThrowXAdditionalTrapsIfDualWielding);
            if (gemExtra != 0 && HandsFit(player, gem) is (true, true)) count += gemExtra;
        }
        return (int)Math.Clamp(count, 1, 200);
    }

    static bool CanReserveMineThrow(Player player, ushort skill, SupportedGem gem) =>
        ReservableMineCount(player, skill, gem, PlacedSkillCount(player, gem, mine: true),
            PlacedSkillLimit(player, gem, mine: true)) > 0;

    static int ReservableMineCount(Player player, ushort skill, SupportedGem gem, int count, int limit)
    {
        count = Math.Min(count, limit);
        if (count <= 0) return 0;
        if (SupportedReservation(player, skill) is not { } reserve) return count;
        var context = ReservationContext(player, skill);
        var newMine = new PlacedSkills.Placed(0, skill, gem.Effect, default, true, 0, 0,
            DamagePacket.Empty, gem.Stats, reserve.Flat, reserve.Percent, context.Life, context.Efficiency);
        var existing = player.Placed.All.Values.Where(p => p.Mine).OrderBy(p => (p.Armed, p.Id)).ToArray();
        // Trial replacements in the same order as the throw. Sum their reservations together so percentage
        // reservations use the normal cumulative rounding.
        for (; count > 0; count--)
        {
            int replaced = Math.Max(0, existing.Length + count - limit);
            if (ReservationBudgetFits(player, existing.Skip(replaced).Concat(Enumerable.Repeat(newMine, count))))
                return count;
        }
        return 0;
    }

    static int PlacedWeaponThrowSpeed(Player player, Func<uint, int> get, bool mine)
    {
        int bonus = mine ? 0 : get(Stat.TrapThrowingSpeedPlusPctWhileWielding2hand);
        return bonus != 0 && IsTwoHandMeleeClass(ActiveMainHand(player)?.Type?.Class) ? bonus : 0;
    }

    // Throwing takes its own time, not the supported spell's cast time: 0.5 s for a trap (3.29.3c ThrowTrap::Start
    // 0x1419660b8 = 0.5f) and 0.3 s for a mine, over the summed throwing speed and each support's "more" throwing
    // speed. The caller applies action speed.
    static readonly uint[] TrapThrowFinal =
        [Stat.SupportTrapAndMineDamageTrapThrowingSpeedPlusPctFinal, Stat.ActiveSkillTrapThrowingSpeedPlusPctFinal];
    static readonly uint[] MineThrowFinal =
        [Stat.SupportTrapAndMineDamageMineThrowingSpeedPlusPctFinal, Stat.SupportMinefieldMineThrowingSpeedPlusPctFinal];
    public static double PlacedThrowSeconds(Func<uint, int> get, bool mine, int frenzyCharges = 0) =>
        PlacedThrowSeconds(get, mine, frenzyCharges, 0);

    static double PlacedThrowSeconds(Func<uint, int> get, bool mine, int frenzyCharges, int weaponSpeed)
    {
        double speed = Math.Max(0, 1 + PlacedThrowIncrease(get, mine, frenzyCharges, weaponSpeed) / 100d);
        foreach (uint stat in mine ? MineThrowFinal : TrapThrowFinal) speed *= Math.Max(0, 1 + get(stat) / 100d);
        double baseSeconds = mine ? .3 : .5;
        if (Quantities.HasOverrides)
            baseSeconds = Quantities.Constant(mine ? "mine_base_throw_seconds" : "trap_base_throw_seconds", baseSeconds);
        double code = baseSeconds / Math.Max(.01, speed);
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("placed_throw_seconds", code, s_placedThrowSecondsInputs, [baseSeconds, speed]);
    }

    // Each additional mine repeats a tenth of the original throw clip.
    const double ExtraMineThrowFraction = .1;
    static double MineThrowTimeMultiplier(int mines) => 1 + ExtraMineThrowFraction * Math.Max(0, mines - 1);

    sealed record MineThrowMoveWindow(int Epoch, int Action, double Until);
    static readonly RuleTable<Player, MineThrowMoveWindow> MineThrowMoveWindows = new();

    static bool MineThrowAllowsMove(Player player, double at) =>
        MineThrowMoveWindows.TryGetValue(player, out var window) && window.Epoch == player.ProjectileEpoch
            && player.ActionCount == window.Action && at < window.Until
            && player.LockstepBusyUntil <= window.Until + 1e-9;

    static double PlacedThrowActionSeconds(Player player, int effect, Func<uint, int> get, bool mine, int mineCount)
    {
        double duration = PlacedThrowSeconds(get, mine, StandardChargeCount(player, ChargeType.Frenzy),
            PlacedWeaponThrowSpeed(player, get, mine));
        int barrage = get(Stat.SupportBarrageTrapAndMineThrowingTimePlusPctFinalPerProjectileFired);
        if (barrage > 0)
            duration *= 1 + (double)barrage * BarrageTimingProjectileCount(effect, get) / 100;
        return Math.Max(TickSeconds, duration * MineThrowTimeMultiplier(mineCount) / PlayerActionFactor(player));
    }

    static int PlacedThrowIncrease(Func<uint, int> get, bool mine, int frenzyCharges, int weaponSpeed)
    {
        // Charged Traps and Charged Mines add increased throwing speed per Frenzy Charge.
        long increased = (long)get(mine ? Stat.MineLayingSpeedPlusPct : Stat.TrapThrowingSpeedPlusPct)
            + get(Stat.TrapAndMineThrowingSpeedPlusPct) + weaponSpeed + (long)frenzyCharges
                * get(mine ? Stat.MineThrowingSpeedPlusPctPerFrenzyCharge : Stat.TrapThrowingSpeedPlusPctPerFrenzyCharge);
        if (!mine && get(Stat.AdditiveCastSpeedModifiersApplyToTrapThrowingSpeed) != 0)
            increased += get(Stat.CastSpeedPlusPct);
        return ActorScale.Saturate(increased);
    }

    static double PlacedThrowContactFraction(Player player)
    {
        string ao = Environment.GetEnvironmentVariable("Game_PLAYER_AO")
            ?? SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject;
        if (Animations?.SkillAttackContact(ao, AnimationWeaponProfileFor(player), "throwfast") is { } clip)
            return clip.Contact;
        return ao.Contains("/Int/", StringComparison.OrdinalIgnoreCase) ? .2 : .266;
    }

    static (int X, int Y)? ClampPlacedThrowAim(AreaLayout layout, (int X, int Y) from, (int X, int Y) aim)
    {
        int maxX = Math.Max(0, layout.GridW - 1), maxY = Math.Max(0, layout.GridH - 1);
        int dx = aim.X - from.X, dy = aim.Y - from.Y;
        double dist = Math.Sqrt((double)dx * dx + (double)dy * dy);
        if (dist > PlacedThrowMaxRange)
        {
            double scale = PlacedThrowMaxRange / dist;
            aim = (from.X + (int)Math.Truncate(dx * scale), from.Y + (int)Math.Truncate(dy * scale));
        }
        (int X, int Y) clamped = (Math.Clamp(aim.X, 0, maxX), Math.Clamp(aim.Y, 0, maxY));
        if (!layout.WalkableFor(clamped.X, clamped.Y, 0))
        {
            int rx = clamped.X - from.X, ry = clamped.Y - from.Y;
            int steps = (int)Math.Ceiling(Math.Sqrt((double)rx * rx + (double)ry * ry));
            bool found = false;
            for (int step = steps - 1; step >= 0; step--)
            {
                double t = steps > 0 ? (double)step / steps : 0;
                int cx = Math.Clamp(from.X + (int)Math.Round(rx * t), 0, maxX);
                int cy = Math.Clamp(from.Y + (int)Math.Round(ry * t), 0, maxY);
                if (layout.WalkableFor(cx, cy, 0))
                {
                    clamped = (cx, cy);
                    found = true;
                    break;
                }
            }
            if (!found)
                clamped = CollisionEscape.Find(clamped, layout.GridW, layout.GridH,
                    (x, y) => layout.WalkableFor(x, y, 0), [], moverSize: 0) ?? from;
            if (!layout.WalkableFor(clamped.X, clamped.Y, 0)) return null;
        }
        return clamped;
    }

    // Swift Assembly: three separate chances, of 1, 2 and 3 additional traps or mines. Each is rolled on its own and
    // the successes add up, so one use throws up to 6 more (3.8.0 patch notes).
    static readonly uint[] SwiftAssemblyStats =
    [
        Stat.SupportAdditionalTrapMinePctChanceFor1AdditionalTrapMine,
        Stat.SupportAdditionalTrapMinePctChanceFor2AdditionalTrapMine,
        Stat.SupportAdditionalTrapMinePctChanceFor3AdditionalTrapMine,
    ];
    public static int SwiftAssemblyExtra(Func<uint, int> get, Random random)
    {
        int total = 0;
        for (int i = 0; i < SwiftAssemblyStats.Length; i++)
            if (random.Next(100) < get(SwiftAssemblyStats[i])) total += i + 1;
        return total;
    }

    // Random placement for skills without a line or arc. Several scatter within throw_traps_in_circle_radius
    // when the support gives one (Cluster Traps, Swift Assembly), or a radius that grows by 2 cells per mine. They cluster
    // near the aim with a few outliers: the distance is the radius times a uniform roll to the power 1.5, so about
    // five in eight land within half of it. The growing radius and the clustering are a player's description of the live game, not a
    // client measurement.
    public static double PlacedScatterRadius(int count, int circle) => count <= 1 ? 0 : circle > 0 ? circle : 4 + 2 * count;

    const double BaseMineDetonationChainRadius = 40;

    public static (int X, int Y) PlacedThrowPoint((int X, int Y) aim, int count, int circle, Random random)
    {
        double radius = PlacedScatterRadius(count, circle);
        return radius > 0 ? ScatterPlacedPoint(aim, radius, random, uniform: false) : aim;
    }

    static (int X, int Y) ScatterPlacedPoint((int X, int Y) aim, double radius, Random random, bool uniform)
    {
        double angle = random.NextDouble() * Math.Tau;
        double roll = random.NextDouble();
        double distance = radius * (uniform ? Math.Sqrt(roll) : Math.Pow(roll, 1.5));
        return (aim.X + (int)Math.Round(Math.Cos(angle) * distance), aim.Y + (int)Math.Round(Math.Sin(angle) * distance));
    }

    public static (int X, int Y) PlacedThrowPoint((int X, int Y) from, (int X, int Y) aim, int index, int count,
        int circle, int multiFlags, bool locusArc, Random random)
    {
        if (count <= 1) return aim;
        if (locusArc)
        {
            double baseAngle = from == aim ? 0 : Math.Atan2(aim.Y - from.Y, aim.X - from.X);
            double arcRadius = Math.Clamp(Dist(from, aim) * 0.35, 10, 22);
            double t = (double)index / (count - 1) - 0.5;
            double theta = baseAngle + t * (Math.PI * 0.5);
            double cx = aim.X - Math.Cos(baseAngle) * arcRadius;
            double cy = aim.Y - Math.Sin(baseAngle) * arcRadius;
            return ((int)Math.Round(cx + Math.Cos(theta) * arcRadius), (int)Math.Round(cy + Math.Sin(theta) * arcRadius));
        }
        if ((multiFlags & 2) != 0 && circle <= 0)
        {
            // Multiple Traps ends its line at the cursor. Split the throw evenly; exact retail spacing is unmeasured.
            double fraction = (index + 1d) / count;
            return (from.X + (int)Math.Round((aim.X - from.X) * fraction),
                from.Y + (int)Math.Round((aim.Y - from.Y) * fraction));
        }
        return PlacedThrowPoint(aim, count, circle, random);
    }

    static readonly RuleTable<PlacedSkills.DamageSnapshot, PlacedSkills.DamageSnapshot> RecentMineAreaProfiles = new();
    sealed record PlacedHitInputs(SupportedHitInputs Inputs, long DeviceDamage);
    static readonly RuleTable<PlacedSkills.DamageSnapshot, PlacedHitInputs> PlacedDeviceDamage = new();
    static long ActiveDeviceDamage(Player player, IReadOnlyDictionary<uint, int> stats)
    {
        int perDevice = stats.GetValueOrDefault(Stat.DamagePlusPctForEachTrapAndMineActive);
        if (perDevice == 0) return 0;
        var (mines, traps) = OwnedCountItemStats.ActivePlacements(player, AreaTime(player));
        return (long)(mines + traps) * perDevice;
    }
    sealed record HydrospherePlacedProfiles(PlacedSkills.DamageSnapshot? Lightning, PlacedSkills.DamageSnapshot? Mixed);
    static readonly RuleTable<PlacedSkills.DamageSnapshot, HydrospherePlacedProfiles> PlacedHydrosphereDamage = new();
    sealed record PlacedTornadoElement(DamageType Type);
    static readonly RuleTable<PlacedSkills.DamageSnapshot, PlacedTornadoElement> PlacedTornadoElements = new();

    // Preserve the placement-time offensive inputs. A mine chooses the recent-detonation area profile at release.
    static PlacedSkills.DamageSnapshot? CapturePlacedDamage(Player player, ushort skill, SupportedGem gem,
        SkillCatalog.Unarmed? weapon = null)
    {
        if (SupportedHitInputsFor(player, skill, weapon: weapon, capturedGem: gem) is not { } inputs) return null;
        inputs = inputs with { Caster = TotemCasterStats(inputs.Caster) };
        string? effect = SkillsFor(player).EffectId(gem.Effect);
        if (effect == "FireTrap" && !PlacedKind(gem).Mine)
        {
            // The initial blast reads the owner's current Righteous Fire multiplier at release.
            var capturedGet = inputs.Get;
            var stats = new Dictionary<uint, int>(inputs.FrozenStats);
            stats.Remove(Stat.RighteousFireSpellDamagePlusPctFinal);
            inputs = inputs with
            {
                FrozenStats = stats,
                Get = key => key == Stat.RighteousFireSpellDamagePlusPctFinal ? 0 : capturedGet(key),
            };
        }
        if (IsPyroclastMine(effect))
            inputs = inputs with { Projectile = false };
        int recentArea = inputs.Area && PlacedKind(gem).Mine
            ? inputs.Get(Stat.MineAreaDamagePlusPctIfDetonatedMineRecently) : 0;
        if (recentArea == 0) return CapturePlacedProfile(player, skill, gem, inputs);
        bool recent = player.RecentEvents.Happened(StatConditions.DetonatedMine, AreaTime(player));
        var normal = CapturePlacedProfile(player, skill, gem, recent ? AddAreaDamage(inputs, -(long)recentArea) : inputs);
        var active = CapturePlacedProfile(player, skill, gem, recent ? inputs : AddAreaDamage(inputs, recentArea));
        RecentMineAreaProfiles.Add(normal, active);
        return normal;
    }

    static SupportedHitInputs AddAreaDamage(SupportedHitInputs inputs, long increase)
    {
        int area = ActorScale.Saturate((long)inputs.Get(Stat.AreaDamagePlusPct) + increase);
        var stats = new Dictionary<uint, int>(inputs.FrozenStats) { [Stat.AreaDamagePlusPct] = area };
        return inputs with
        {
            FrozenStats = stats,
            Get = name => name == Stat.AreaDamagePlusPct ? area : inputs.Get(name),
        };
    }

    static PlacedSkills.DamageSnapshot CapturePlacedProfile(Player player, ushort skill, SupportedGem gem, SupportedHitInputs inputs)
    {
        bool spell = !inputs.Attack;
        long additionalIncreased = inputs.Get(PlayerHitDamage.VsBlindedDamageStat);
        PlacedSkills.DamageProfile Profile(long increased, long paid = 0) =>
            BuildPlacedDamageProfile(player, skill, inputs, increased, paid);
        var normal = Profile(0);
        var snapshot = new PlacedSkills.DamageSnapshot(normal, additionalIncreased == 0 ? normal : Profile(additionalIncreased), inputs.Caster, spell)
        {
            Spider = CaptureSpiderDamage(player, inputs, AddedEffectiveness(player, gem.Effect, gem.Level), context: true,
                local: inputs.Attack ? MainHandLocalSources(player) : null, bow: false, offHand: false,
                forMarkedTarget: true),
            WeaponLocal = inputs.Attack ? inputs.WeaponStats : null,
            NormalWithBaseChaos = paid => Profile(0, paid),
            BlindedWithBaseChaos = paid => Profile(additionalIncreased, paid),
            RecomputeProfile = (blinded, paid, extra) => Profile((blinded ? additionalIncreased : 0) + extra, paid),
        };
        PlacedDeviceDamage.Add(snapshot, new(inputs, ActiveDeviceDamage(player, inputs.Caster)));
        return snapshot;
    }

    static PlacedSkills.DamageProfile BuildPlacedDamageProfile(Player player, ushort skill, SupportedHitInputs inputs, long increased, long paid = 0)
    {
        if (paid > 0) inputs = inputs with { Raw = inputs.Raw.Add(DamageType.Chaos, new(paid, paid)) };
        bool spell = !inputs.Attack;
        return new(SupportedHitFrom(inputs, suppress: true, additionalIncreased: increased),
            SupportedIgnite(player, skill, spell, inputs.Caster, additionalIncreased: increased, capturedInputs: inputs),
            SupportedBleed(player, skill, spell, inputs.Caster, melee: inputs.Melee,
                additionalIncreased: increased, capturedInputs: inputs),
            SupportedPoison(player, skill, spell, inputs.Caster, additionalIncreased: increased, capturedInputs: inputs));
    }

    static PlacedSkills.DamageSnapshot WithCurrentDeviceDamage(Player player, ushort skill,
        PlacedSkills.DamageSnapshot snapshot, IReadOnlyDictionary<uint, int> owner)
    {
        long current = ActiveDeviceDamage(player, owner);
        if (!PlacedDeviceDamage.TryGetValue(snapshot, out var saved) || current == saved.DeviceDamage) return snapshot;
        long delta = current - saved.DeviceDamage;
        long blinded = saved.Inputs.Get(PlayerHitDamage.VsBlindedDamageStat);
        var normal = BuildPlacedDamageProfile(player, skill, saved.Inputs, delta);
        return snapshot with
        {
            Normal = normal,
            Blinded = blinded == 0 ? normal : BuildPlacedDamageProfile(player, skill, saved.Inputs, delta + blinded),
            NormalWithBaseChaos = paid => BuildPlacedDamageProfile(player, skill, saved.Inputs, delta, paid),
            BlindedWithBaseChaos = paid => BuildPlacedDamageProfile(player, skill, saved.Inputs, delta + blinded, paid),
            RecomputeProfile = (blind, paid, extra) => BuildPlacedDamageProfile(player, skill, saved.Inputs,
                delta + (blind ? blinded : 0) + extra, paid),
            Spider = snapshot.Spider is { } spider ? spider with { ExtraIncreased = spider.ExtraIncreased + delta } : null,
        };
    }

    static int AdditionalPlacedCopies(Func<uint, int> get, bool mine, Random random)
    {
        int extra = SwiftAssemblyExtra(get, random);
        if (!mine && RandomRolls.Chance(get(Stat.ChanceToThrow4AdditionalTrapsPct), 100, random)) extra += 4;
        return extra;
    }

    static VaalUseReservation? PlanVaalPlacedProxy(Player player, VaalUseReservation use, bool mine)
    {
        var gem = SupportedSkill(player, use.Skill);
        var playerStats = CharacterPlayerStats(player);
        int Get(uint n) => GolemStat(gem.Stats, n) + GolemStat(playerStats, n);
        int limit = PlacedSkillLimit(player, gem, mine);
        int count = Math.Min(limit, PlacedSkillCount(player, gem, mine) + AdditionalPlacedCopies(Get, mine, AreaRng(player)));
        if (mine) count = ReservableMineCount(player, use.Skill, gem, count, limit);
        for (; count > 0; count--)
        {
            long total = (long)use.Souls * count;
            if (total > uint.MaxValue) continue;
            var plan = use with { Souls = (uint)total, PlacedCopies = count };
            if (CanPayVaalUse(player, plan)) return plan;
        }
        return null;
    }

    static VaalUseReservation? PlanVaalTotemProxy(Player player, ushort skill, VaalUseReservation use)
    {
        // Each totem proxy spends its own stored Vaal use. Try the maximum placements this cast allows, then less.
        int desired = TotemLimit(player, skill) >= 2 && WantsTwoTotems(player, skill) ? 2 : 1;
        for (; desired > 0; desired--)
        {
            long total = (long)use.Souls * desired;
            if (total > uint.MaxValue) continue;
            var plan = use with { Souls = (uint)total, TotemPlacements = desired };
            if (desired == 1 || CanPayVaalUse(player, plan)) return plan;
        }
        return null;
    }

    static async Task<bool> PlaceSkill(Player player,
        (int X, int Y) from, (int X, int Y) aim, PlacedCastAdmission admission, int recovery, Func<bool> current,
        VaalUseReservation? vaalUse, uint manaCost, bool triggered, CooldownUseTicket? cooldownUse)
    {
        double seconds;
        int randomExtra;
        int admittedMines = 0;
        {
            if (!PlacedCastStructuralOwnerCurrentLocked(player, admission, recovery)) return false;
            using var scope = new PlayerStatScope(player, fresh: true);
            var gem = SupportedSkill(player, admission.Skill);
            if (!PlacedCastAdmissionCurrentLocked(player, admission, gem, recovery)) return false;
            var playerStats = CharacterPlayerStats(player);
            int Get(uint n) => GolemStat(gem.Stats, n) + GolemStat(playerStats, n);
            randomExtra = vaalUse?.PlacedCopies is null ? AdditionalPlacedCopies(Get, admission.Mine, AreaRng(player)) : 0;
            if (admission.Mine)
            {
                int count = vaalUse?.PlacedCopies ?? (PlacedSkillCount(player, gem, true) + randomExtra);
                admittedMines = ReservableMineCount(player, admission.Skill, gem, count, PlacedSkillLimit(player, gem, true));
                if (admittedMines == 0) return false;
            }
            seconds = PlacedThrowActionSeconds(player, gem.Effect, Get, admission.Mine, admittedMines);
        }
        double started = AreaTime(player);
        double baseSeconds = seconds / MineThrowTimeMultiplier(admittedMines);
        double contact = baseSeconds * PlacedThrowContactFraction(player);
        double interval = baseSeconds * ExtraMineThrowFraction;
        if (admittedMines > 1 && player.Connection.LockstepClient && current())
            MineThrowMoveWindows.AddOrUpdate(player, new(player.ProjectileEpoch, player.ActionCount, player.LockstepBusyUntil));
        Console.WriteLine($"[gateway] {(admission.Mine ? "mine" : "trap")} throw of skill 0x{admission.Skill:x4}: {seconds:0.000} s (contact {contact:0.000} s)");
        for (int index = 0; index < Math.Max(1, admittedMines); index++)
        {
            double release = started + contact + index * interval;
            bool replaced = false;
            while (true)
            {
                if (!PlacedCastStructuralOwnerCurrentLocked(player, admission)) return index > 0;
                double now = AreaTime(player);
                if (!current() || recovery != player.ActionInterruptionGeneration)
                {
                    if (index > 0 || now < release) return index > 0;
                    replaced = true;
                    break;
                }
                if (!player.Paused && now >= release) break;
                if (AreaUpdateContext.Value is not null)
                    await AreaWait(PlayerUpdateRole.Minions, player.Paused ? 25 : Math.Clamp((int)Math.Ceiling((release - now) * 1000), 1, 25));
                else
                    await AreaDelay(player, player.Paused ? FrameSeconds : Math.Clamp(release - now, .001, FrameSeconds));
            }
            if (!await Release(index, replaced ? null : recovery)) return index > 0;
            if (replaced) break;
        }
        return true;

        async Task<bool> Release(int mineIndex, int? action)
        {
            bool accepted = false;
            bool splitBirths = false;
            var trapUse = !admission.Mine && cooldownUse is { Reserved: true, State: not null } ? cooldownUse : null;
            bool refreshCooldown = false;
            var born = new List<(uint Id, double Land, (int X, int Y) At, byte[]? DeferredCreate)>();
            void PublishBirth(WorldRecordBuilder bytes, uint id, (int X, int Y) point, double flight, byte[] create)
            {
                bytes.Create(id, create);
                bytes.Presentation(id, InstanceProtocol.EnterWakeZone(id));
                if (!player.Connection.LockstepClient)
                    foreach (var record in PlacedThrowRecords(player, id, from, point, flight)) bytes.Presentation(id, record);
            }
            await SendWorldBatch(player, [], worldAdmission =>
                {
                    if (!PlacedCastStructuralOwnerCurrentLocked(player, admission, action)
                        || (action is not null && !current())) return null;
                    if (ClampPlacedThrowAim(player.Layout, from, aim) is not { } clamped) return null;
                    aim = clamped;
                    using var scope = new PlayerStatScope(player, fresh: true);
                    var gem = SupportedSkill(player, admission.Skill);
                    if (!PlacedCastAdmissionCurrentLocked(player, admission, gem, action)) return null;
                    var playerStats = CharacterPlayerStats(player);
                    int Get(uint n) => GolemStat(gem.Stats, n) + GolemStat(playerStats, n);
                    int count = vaalUse?.PlacedCopies ?? (PlacedSkillCount(player, gem, admission.Mine) + randomExtra);
                    int circle = Get(Stat.ThrowTrapsInCircleRadius);
                    int sunblastRadius = admission.Mine ? 0 : Get(Stat.UniqueSunblastThrowTrapsInCircleRadius);
                    bool enemiesCanTrigger = Get(Stat.TrapsCannotBeTriggeredByEnemies) == 0;
                    int limit = PlacedSkillLimit(player, gem, admission.Mine);
                    count = admission.Mine
                        ? ReservableMineCount(player, admission.Skill, gem, 1, limit)
                        : Math.Min(count, limit);
                    if (count <= 0 || limit <= 0) return null;
                    var context = ReservationContext(player, admission.Skill);
                    var reserve = admission.Mine ? SupportedReservation(player, admission.Skill) : null;
                    string? placedEffect = SkillsFor(player).EffectId(gem.Effect);
                    DamageType? tornadoElement = TornadoEffect(placedEffect) ? TornadoElement(player, gem) : null;
                    var offense = CapturePlacedDamage(player, admission.Skill, TornadoDamageSource(gem, tornadoElement));
                    if (offense is not null && tornadoElement is DamageType kindElement)
                        PlacedTornadoElements.Add(offense, new(kindElement));
                    if (offense is not null && HydrosphereEffect(placedEffect))
                        PlacedHydrosphereDamage.Add(offense, new(
                            CapturePlacedDamage(player, admission.Skill, HydroDamageSource(gem, 0, 100)),
                            CapturePlacedDamage(player, admission.Skill, HydroDamageSource(gem, 50, 50))));
                    var damage = offense?.Normal.Hit ?? SupportedHitFor(player, admission.Skill, suppress: false);
                    var payload = new Dictionary<uint, int>(gem.Stats);
                    foreach (uint flag in new[] { Stat.IsTrap, Stat.IsRemoteMine, Stat.BaseSkillIsTrapped,
                        Stat.BaseSkillIsMined, Stat.SkillIsTrapped, Stat.SkillIsMined })
                        payload[flag] = 0;
                    payload[Stat.UsesNoMana] = 1;
                    payload[Stat.ManaCost] = 0;
                    payload[Stat.SkillIsNonPathing] = 1;
                    int castMs = SkillsFor(player).CastTimeMs(gem.Effect);
                    if (castMs > 0)
                    {
                        payload[Stat.BaseSpellCastTimeMs] = castMs;
                        payload[Stat.VirtualBaseSpellCastTimeMs] = castMs;
                    }
                    if (!SkillsFor(player).IsAttack(gem.Effect))
                        payload[Stat.CastSpeedPlusPct] = FinalCastSpeedPct(player, MergeSkillStats(playerStats, gem.Stats),
                            CastSpeedPct(playerStats) + GolemStat(gem.Stats, Stat.BaseCastSpeedPlusPct));
                    if (GolemStat(gem.Stats, Stat.BaseSkillEffectDuration) is int baseDuration and > 0)
                        payload[Stat.SkillEffectDuration] = (int)Math.Round(1000 * SkillDurationModifiers.Seconds(baseDuration,
                            n => GolemStat(playerStats, n), n => GolemStat(gem.Stats, n), DurationKinds(player, gem.Effect)));
                    if (IsWaveOfConviction(SkillsFor(player).EffectId(gem.Effect)))
                        payload[Stat.SkillBehaviourVariation] = SkillsFor(player).BehaviourVariation(gem.Effect);
                    if (SkillsFor(player).IsNova(gem.Effect) && playerStats.GetValueOrDefault(Stat.NovaSpellsCastAtTargetLocation) != 0)
                        payload[Stat.VirtualSelfTargetedSkillsTargetLocationInstead] = 1;
                    bool spellArea = !SkillsFor(player).IsAttack(gem.Effect);
                    var areaStats = SkillAreaStats(player, gem.Stats, gem.Effect, playerStats);
                    int AreaGet(uint key) => areaStats.GetValueOrDefault(key);
                    var effectId = SkillsFor(player).EffectId(gem.Effect);
                    var bladeTrap = CaptureBladeTrap(player, admission.Skill, gem, effectId, playerStats, offense, payload);
                    if (IsSpectralHelix(effectId))
                        payload[Stat.SkillBehaviourVariation] = SkillsFor(player).BehaviourVariation(gem.Effect);
                    int baseRadius = SkillArea.BaseRadius(effectId, Get);
                    // Manabond's action adds its built-in 18-cell radius to the transmitted base stat.
                    payload[Stat.ActiveSkillBaseAreaOfEffectRadius] = effectId == ManabondEffect
                        ? Get(Stat.ActiveSkillBaseAreaOfEffectRadius) : baseRadius;
                    payload[Stat.ActiveSkillAreaOfEffectRadius] = SkillArea.Radius(baseRadius, AreaGet, spellArea);
                    payload[Stat.TotalSkillAreaOfEffectRadiusPlusPctIncludingFinal] = SkillArea.RadiusPercent(AreaGet, spellArea);
                    payload[Stat.SkillAreaOfEffectPlusPct] = SkillArea.Increased(AreaGet, spellArea);
                    var explosiveTrap = CaptureExplosiveTrap(effectId, payload, areaStats);
                    var iceTrap = CaptureIceTrap(effectId, payload, areaStats);
                    var flamethrower = CaptureFlamethrower(effectId, payload, Get, areaStats);
                    var lightningSpire = CaptureLightningSpireTrap(player, gem.Effect, effectId, payload, Get);
                    var seismic = CaptureSeismicTrap(player, gem.SourceGem?.TypeHash ?? 0, effectId, payload, Get);
                    var proxy = SkillsFor(player).FindByRow(0x4000, gem.Effect, gem.Level, [.. payload.Select(p => (p.Key, p.Value))]);
                    if (proxy is null) return null;
                    proxy = proxy with { Parent = (player.Id, admission.Skill) };
                    var distiller = CastingMasterDistiller(player, admission.Skill);
                    MinedTrapPayload? nestedTrap = null;
                    if (admission is { Mine: true, Trap: true } && LightningTrapEffect(effectId))
                    {
                        nestedTrap = new(proxy, distiller);
                        // The mine's proxy throws the trap. The trap keeps the unwrapped projectile proxy.
                        payload[Stat.BaseSkillIsTrapped] = 1;
                        payload[Stat.SkillIsTrapped] = 1;
                        proxy = proxy with { Stats = [.. payload.Select(p => (p.Key, p.Value))] };
                    }
                    string path = admission.Mine ? MineObjectPath(gem.Effect, Get) : PlacedObjectPath(false, Get);
                    double now = AreaTime(player);
                    double flight = PlacedFlightSeconds(admission.Mine, Get);
                    var stats = PlacedObjectStats(admission.Mine, flight);
                    AddPlacedInvulnerableStats(playerStats, admission.Mine, stats);
                    var bytes = new WorldRecordBuilder(player, worldAdmission);
                    if (!admission.Mine && !ReservationBudgetFits(player)) return null;
                    if (trapUse?.State is { } trapCooldown && count > 1)
                    {
                        // The accepted action already owns its first use. Each additional trap needs another stored use.
                        trapCooldown.Refresh(now, trapCooldown.Rate);
                        int stored = trapCooldown.UseVersion == trapUse.UseVersion
                            ? Math.Min(trapCooldown.Uses, trapCooldown.Uses - trapCooldown.SpentUses + (trapUse.CooldownReset ? 0 : 1))
                            : 1;
                        count = Math.Min(count, Math.Max(1, stored));
                        if (count > 1 && !trapUse.CooldownReset)
                        {
                            if (!trapCooldown.CompleteReservedUse(now, trapUse.UseVersion, count)) return null;
                            player.SkillReadyAt[CooldownKey(player, gem.Effect, admission.Skill)] = now + trapCooldown.RemainingSeconds;
                            refreshCooldown = true;
                        }
                    }
                    // Replace only placements for which the throw actually reached contact.
                    int excess = player.Placed.All.Values.Count(p => p.Mine == admission.Mine) + count - limit;
                    while (excess-- > 0 && player.Placed.All.Values.Where(p => p.Mine == admission.Mine)
                        .MinBy(p => (p.Armed, p.Id)) is { } oldest)
                        RemovePlacedLocked(player, oldest, bytes);
                    splitBirths = bytes.Count > 0;
                    bool committed = false;
                    bool spectralTrap = !admission.Mine
                        && (GatewayProjectileSkillProfiles.IsSpectralThrowTrap(effectId) || effectId == SpectralHelixTrapEffect);
                    var spectralHands = spectralTrap ? HandsFit(player, gem) : default;
                    int multiFlags = Get(Stat.MultiTrapAndMineSupportFlags);
                    bool locusArc = admission.Mine && Get(Stat.SupportLocusMineThrowMinesInAnArc) != 0;
                    for (int i = 0; i < count; i++)
                    {
                        // Several from one use form a line (Multiple Traps), an arc (Locus Mine), or scatter around the aim.
                        var random = AreaRng(player);
                        var point = sunblastRadius > 0
                            ? ScatterPlacedPoint(aim, sunblastRadius, random, uniform: true)
                            : PlacedThrowPoint(from, aim, admission.Mine ? mineIndex : i, admission.Mine ? admittedMines : count,
                                circle, multiFlags, locusArc, random);
                        if (!player.Layout.WalkableFor(point.X, point.Y, 0)) point = aim;
                        uint id = player.TakeObjectId();
                        double land = now + (admission.Mine ? Math.Min(flight, MineLandSeconds) : flight);
                        double armed = admission.Mine ? now : land;
                        var placement = new PlacedSkills.Placed(id, admission.Skill, gem.Effect, point, admission.Mine, armed,
                            land + PlacedDurationSeconds(admission.Mine, Get),
                            damage, new Dictionary<uint, int>(gem.Stats), reserve?.Flat ?? 0, reserve?.Percent ?? 0,
                            context.Life, context.Efficiency)
                        {
                            TrapProtectedUntil = TrapProtectionDeadline(now, Get),
                            LandAt = land, PlacedAt = now, Landed = false, Offense = offense, TriggerRadius = TrapTriggerRadius(Get),
                            Source = admission.Source,
                            TrapPayload = admission.Mine && IsSiphoningTrap(effectId) ? proxy : null,
                            OwnerMineManaEfficiencyAtPlacement = MineManaEfficiency(playerStats),
                            VaalPreventionSeconds = vaalUse?.PlacedCopies is not null ? vaalUse.PreventionSeconds : 0,
                            VaalTemptationPerMinute = vaalUse?.PlacedCopies is not null ? vaalUse.TemptationPerMinute : 0,
                            VaalDamageMore = vaalUse?.PactDamageMore ?? 1,
                            EnemiesCanTrigger = enemiesCanTrigger,
                            TrapRepeatChance = admission.Mine ? 0 : Get(Stat.TrapPctChanceToTriggerTwice),
                            ExtraUses = admission.Mine ? Math.Max(0, Get(Stat.MineExtraUses)) : 0,
                            EffectDurationSeconds = GolemStat(payload, Stat.SkillEffectDuration) / 1000d,
                        };
                        if (admission.Mine) MineFlights.Add(placement, new(from, now));
                        player.Placed.All.Add(id, placement);
                        if (distiller is not null) PlacedDistillers.Add(placement, distiller);
                        if (nestedTrap is not null) MinedLightningTraps.Add(placement.Own, nestedTrap);
                        if (bladeTrap is not null) BladeTrapSpins.Add(placement, bladeTrap);
                        if (explosiveTrap is not null) ExplosiveTrapBursts.Add(placement, explosiveTrap);
                        if (iceTrap is not null) IceTrapLayouts.Add(placement, iceTrap);
                        if (flamethrower is not null) FlamethrowerTraps.Add(placement, flamethrower);
                        if (lightningSpire is not null) LightningSpireTraps.Add(placement, lightningSpire);
                        if (seismic is not null) SeismicTraps.Add(placement, seismic);
                        // Register the zone during flight so the movement phase finds targets before the mine arms.
                        if (admission.Mine) KeepEnemyMineAura(player, placement, pyroclast: false);
                        if (spectralTrap)
                        {
                            ushort roll = spectralHands is (true, true) ? (ushort)AreaRng(player).Next(2) : (ushort)0;
                            SpectralTrapHands.Add(placement, new(AttackHands.Choose(spectralHands.Main, spectralHands.Off,
                                doubleHits: false, sequence: roll)));
                        }
                        byte[] create = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(path),
                            new TrapMineObject(from.X, from.Y, admission.Mine, [proxy], stats).Blob());
                        if (!splitBirths) PublishBirth(bytes, id, point, flight, create);
                        born.Add((id, land, point, splitBirths ? create : null));
                        committed = true;
                    }
                    if (!committed) return null;
                    if (mineIndex == 0)
                    {
                        player.RecentEvents.Record(StatConditions.PlacedTrapOrMine, now);
                        if (!admission.Mine && !triggered) GainTrapThrowSpeedLocked(player, playerStats, now);
                        PhaseRunOnSkillUse(player, admission.Skill);
                        WitheringStepOnSkillUse(player, admission.Skill);
                        RecordAcceptedGemUse(player, gem.Effect, clamped, triggered: triggered, manaCost: manaCost);
                        TryTriggerShadeFormOnChestSkillUse(player, admission.Skill, now);
                        if (player.ProjectileRuntime is { Active: true } stormRuntime && stormRuntime.HasStormOrb(player.Id))
                            stormRuntime.StormOrbOnLightningUse(gem.Effect, now);
                    }
                    player.Placed.Dirty = true;
                    player.Minions.StatRevision++;
                    ClampReservedResources(player);
                    if (!splitBirths) PublishRoster(bytes);
                    accepted = true;
                    return bytes.Build();
                });
            void PublishRoster(WorldRecordBuilder bytes)
            {
                PlacedResourcesLocked(player);
                bool detonation = CanDetonateMines(player);
                var added = new List<MinionOwnershipChange>(born.Count);
                foreach (var birth in born)
                    if (player.Placed.All.ContainsKey(birth.Id))
                        added.Add(new(birth.Id, admission.Skill, PlacedMinionType(admission.Mine)));
                if (added.Count == 0) return;
                bytes.World(player.Id, InstanceEntities.PlayerMinionsChange(player.Id, [.. added], detonation));
                RecordDetonationPublished(player, detonation);
            }
            // Publish replacements after the old objects' packet. Sending them together made the client move an old
            // object to the new mine's position instead (live 2026-11-17).
            if (splitBirths)
                await SendWorldBatch(player, [], worldAdmission =>
                {
                    if (!CurrentGameWork || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, admission.Area)
                        || !ReferenceEquals(CombatLifetime, admission.Lifetime)) return null;
                    var bytes = new WorldRecordBuilder(player, worldAdmission);
                    double now = AreaTime(player);
                    foreach (var (id, land, point, create) in born)
                        if (create is not null && player.Placed.All.ContainsKey(id))
                            PublishBirth(bytes, id, point, Math.Max(0, land - now), create);
                    PublishRoster(bytes);
                    return bytes.Build();
                });
            if (refreshCooldown) await SendNativeCooldownRefresh(player);
            if (player.Connection.LockstepClient)
                foreach (var (id, landsAt, point, _) in born)
                    await SendWorldRecords(player, id, () =>
                    {
                        if (player.Closed || player.LeavingArea || !player.Placed.All.ContainsKey(id)) return null;
                        return [.. PlacedThrowRecords(player, id, from, point, Math.Max(0, landsAt - AreaTime(player)))];
                    }, "throw trap/mine after birth");
            return accepted;
        }
    }

    static bool RemovePlacedStateLocked(Player player, PlacedSkills.Placed placed)
    {
        if (!player.Placed.All.Remove(placed.Id)) return false;
        RemoveEnemyMineAura(player.Area, placed.Id);
        player.Area.Buffs.Clear(placed.Id, TrarthanRuin, placed.Id);
        player.Placed.Dirty = true;
        player.Minions.StatRevision++;
        return true;
    }

    internal static void RemovePlacedLocked(Player player, PlacedSkills.Placed placed, WorldRecordBuilder bytes)
    {
        if (!RemovePlacedStateLocked(player, placed)) return;
        if (!player.Placed.Grounds.Any(g => g.Object == placed.Id))
            bytes.Remove(placed.Id);
        bool detonation = CanDetonateMines(player);
        bytes.World(player.Id, InstanceEntities.PlayerMinionsChange(player.Id,
            [new(placed.Id, 0, PlacedMinionType(placed.Mine))], detonation));
        RecordDetonationPublished(player, detonation);
    }

    internal static bool HostileAreaHitsMinesLocked(Player player, double now, Func<PlacedSkills.Placed, DamagePacket?> damageAt)
    {
        if (player.Placed.All.Count == 0 || CharacterPlayerStats(player).GetValueOrDefault(Stat.MinesInvulnerable) != 0)
            return false;
        List<MinionOwnershipChange>? removed = null;
        foreach (var mine in player.Placed.All.Values.Where(p => p.Mine && p.Landed && p.Armed <= now
            && now >= p.PlacedAt + 2 && now < p.Until).ToArray())
        {
            if (damageAt(mine) is not { } damage || damage.RollTotal(AreaRng(player)) < 1
                || !RemovePlacedStateLocked(player, mine)) continue;
            if (!player.Placed.Grounds.Any(g => g.Object == mine.Id))
                player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(mine.Id), "mine destroyed by hostile area hit",
                    WorldId: mine.Id, RemovesObject: true));
            (removed ??= []).Add(new(mine.Id, 0, PlacedMinionType(true)));
        }
        if (removed is null) return false;
        bool detonation = CanDetonateMines(player);
        player.Minions.OutputQueue.Add(new(InstanceEntities.PlayerMinionsChange(player.Id, removed, detonation),
            "destroyed mines removed from roster", WorldId: player.Id));
        RecordDetonationPublished(player, detonation);
        PlacedResourcesLocked(player);
        return true;
    }

    // A trap or mine that has gone off stays for its activation to play, then is removed (0.6 s, a local value):
    // removed in the packet that started the action, it vanished without showing it.
    static void RetirePlacedLocked(Player player, PlacedSkills.Placed placed, double now, WorldRecordBuilder bytes, double warpDelay)
    {
        if (!player.Placed.All.Remove(placed.Id)) return;
        RemoveEnemyMineAura(player.Area, placed.Id);
        player.Area.Buffs.Clear(placed.Id, TrarthanRuin, placed.Id);
        double displaySeconds = BladeTrapSpins.TryGetValue(placed, out var blades) ? Math.Max(.6, blades.Seconds) : .6;
        if (ExplosiveTrapBursts.TryGetValue(placed, out var burst))
            displaySeconds += burst.Count * ExplosiveTrapMaxBurstIntervalMs / 1000d;
        if (IceTrapLayouts.TryGetValue(placed, out _)) displaySeconds += 2 * IceTrapRuneInterval;
        if (FlamethrowerTraps.TryGetValue(placed, out var flames)) displaySeconds += flames.Seconds;
        if (LightningSpireTraps.TryGetValue(placed, out var strikes)) displaySeconds += strikes.Seconds;
        if (SeismicTraps.TryGetValue(placed, out var seismic))
            displaySeconds += Math.Max(SeismicFirstWaveSeconds, seismic.Seconds) + SeismicFissureSeconds;
        if (IsSiphoningTrap(SkillsFor(player).EffectId(placed.Effect))) displaySeconds += placed.EffectDurationSeconds;
        if (!player.Placed.Grounds.Any(g => g.Object == placed.Id)) player.Placed.Leaving.Add((placed.Id, now + displaySeconds + warpDelay));
        bool detonation = CanDetonateMines(player);
        bytes.World(player.Id, InstanceEntities.PlayerMinionsChange(player.Id,
            [new(placed.Id, 0, PlacedMinionType(placed.Mine))], detonation));
        RecordDetonationPublished(player, detonation);
        player.Placed.Dirty = true;
        player.Minions.StatRevision++;
    }



    // A sustained trap keeps its first release until the effect ends before replaying its Arm action.
    static double TrapRepeatReadyAt(PlacedSkills.Placed trap, string? effect, double now)
    {
        double activeSeconds = 0;
        if (BladeTrapSpins.TryGetValue(trap, out var blades)) activeSeconds = blades.Seconds;
        else if (ExplosiveTrapBursts.TryGetValue(trap, out var burst))
            activeSeconds = burst.Count * ExplosiveTrapMaxBurstIntervalMs / 1000d;
        else if (IceTrapLayouts.TryGetValue(trap, out _)) activeSeconds = 2 * IceTrapRuneInterval;
        else if (FlamethrowerTraps.TryGetValue(trap, out var flames)) activeSeconds = flames.Seconds;
        else if (LightningSpireTraps.TryGetValue(trap, out var strikes)) activeSeconds = strikes.Seconds;
        else if (SeismicTraps.TryGetValue(trap, out var seismic))
            activeSeconds = Math.Max(SeismicFirstWaveSeconds, seismic.Seconds) + SeismicFissureSeconds;
        else if (IsSiphoningTrap(effect)) activeSeconds = trap.EffectDurationSeconds;
        return now + activeSeconds + TrapRearmSeconds;
    }

    static void RefreshPlacedManaReservation(Player player)
    {
        if (player.Placed.All.Count == 0) return;
        long current = MineManaEfficiency(StatSourceValues(player));
        foreach (var placement in player.Placed.All.Values)
            if (placement.Mine && !placement.ReservesLife)
                placement.OwnerMineManaEfficiencyChange = current - placement.OwnerMineManaEfficiencyAtPlacement;
    }

    static void PlacedResourcesLocked(Player player)
    {
        player.Placed.Dirty = false;
        player.Frames.Area?.Life.Changed(player);
    }

    public static void LandPlacedLocked(Player player, PlacedSkills.Placed placed, double now, List<byte> bytes)
    {
        var records = new WorldRecordBuilder(player, null);
        LandPlacedRecordsLocked(player, placed, now, records);
        bytes.AddRange(records.Bytes());
    }

    public static void PlacedGroundsLocked(Player player, double now, List<byte> bytes)
    {
        var records = new WorldRecordBuilder(player, null);
        PlacedGroundRecordsLocked(player, now, records);
        bytes.AddRange(records.Bytes());
    }

    // The wait before a mine of a detonation sequence goes off after the one before it: the mine's detonation time
    // (base_mine_detonation_time_ms, 250 in every 3.29.3c mine row) at 10% more detonation speed for each mine before
    // it in the sequence (Detonate Mines' display_mine_deontation_mechanics_detonation_speed_+%_final_per_sequence_mine).
    static bool IsMineDetonation(string? effect) => effect is "DetonateMines" or "GemDetonateMines" or "TriggeredDetonateMines";

    static readonly string[] MineSequenceDetonationDelayInputs = ["base_ms", "prior", "speed_pct"];

    public static double MineSequenceGap(int milliseconds, int prior) =>
        (milliseconds > 0 ? milliseconds : 250) / 1000d / (1 + .1 * Math.Max(0, prior));

    // Each use starts a sequence at the nearest armed mine. Each detonation selects the next mine in range.
    public static void DetonateMinesLocked(Player player, double now)
        => DetonateMinesLocked(player, now, player.Walk.Position(now));

    static (int X, int Y) PlacedPosition(PlacedSkills.Placed placed, double now)
    {
        if (!placed.Mine || placed.Landed || now >= placed.LandAt
            || !MineFlights.TryGetValue(placed, out var flight))
            return placed.At;
        double duration = placed.LandAt - flight.ThrownAt;
        if (duration <= 0) return placed.At;
        double t = Math.Clamp((now - flight.ThrownAt) / duration, 0, 1);
        return (
            flight.From.X + (int)Math.Round((placed.At.X - flight.From.X) * t),
            flight.From.Y + (int)Math.Round((placed.At.Y - flight.From.Y) * t));
    }

    static bool MineReadyForSequence(PlacedSkills.Placed mine, double now)
        => mine.Mine && mine.Armed <= now && now < mine.Until
            && double.IsPositiveInfinity(mine.DetonateAt);

    static long MineDistanceSquared((int X, int Y) a, (int X, int Y) b)
    {
        long dx = (long)a.X - b.X, dy = (long)a.Y - b.Y;
        return dx * dx + dy * dy;
    }

    static bool EarlierMine(PlacedSkills.Placed candidate, PlacedSkills.Placed current) =>
        candidate.Armed < current.Armed || (candidate.Armed == current.Armed && candidate.Id < current.Id);

    static (int SpeedPct, int RadiusPct) DetonateMinesStats(Player player, ushort skillId)
    {
        if (skillId == 0) return (0, 0);
        var gem = SupportedSkill(player, skillId);
        if (!gem.RequirementsMet) return (0, 0);
        return (GolemStat(gem.Stats, Stat.MineDetonationSpeedPlusPct),
            GolemStat(gem.Stats, Stat.MineDetonationRadiusPlusPct));
    }

    static void DetonateMinesLocked(Player player, double now, (int X, int Y) aim, ushort skillId = 0)
    {
        var playerAt = player.Walk.Position(now);
        PlacedSkills.Placed? first = null;
        long nearest = long.MaxValue;
        Dictionary<int, PlacedSkills.Placed>? nonCascading = null;
        foreach (var mine in player.Placed.All.Values)
        {
            if (!MineReadyForSequence(mine, now) || !MineCanDetonateFrom(mine, playerAt, now)) continue;
            long distance = MineDistanceSquared(PlacedPosition(mine, now), aim);
            if (GolemStat(mine.Own, Stat.DisableMineDetonationCascade) != 0)
            {
                nonCascading ??= new();
                if (nonCascading.TryGetValue(mine.Effect, out var other))
                {
                    long otherDistance = MineDistanceSquared(PlacedPosition(other, now), aim);
                    if (distance > otherDistance || (distance == otherDistance && !EarlierMine(mine, other))) continue;
                }
                nonCascading[mine.Effect] = mine;
            }
            else if (distance < nearest || (distance == nearest && first is not null && EarlierMine(mine, first)))
            {
                first = mine;
                nearest = distance;
            }
        }
        if (nonCascading is not null)
            foreach (var mine in nonCascading.Values) mine.DetonateAt = now;
        if (first is null) return;
        first.DetonateAt = now;
        first.Chain = 0;
        first.Sequence = ++player.Placed.Sequences;
        first.DetonationBonus = DetonateMinesStats(player, skillId);
        player.Placed.Chain = 1;
        player.Placed.TriggeredInChain = 0;
        player.Placed.NextChain = now;
    }

    static PlacedSkills.Placed? ContinueMineSequence(Player player, PlacedSkills.Placed source, double now,
        (int X, int Y) playerAt)
    {
        if (player.Placed.All.Count <= 1) return null;
        var stats = CharacterPlayerStats(player);
        long radiusPct = (long)stats.GetValueOrDefault(Stat.MineDetonationRadiusPlusPct)
            + GolemStat(source.Own, Stat.MineDetonationRadiusPlusPct)
            + source.DetonationBonus.RadiusPct;
        double radius = BaseMineDetonationChainRadius * Math.Max(.1, 1 + radiusPct / 100d);
        double radiusSquared = radius * radius;
        var sourceAt = PlacedPosition(source, now);
        PlacedSkills.Placed? next = null;
        long nearest = long.MaxValue;
        foreach (var mine in player.Placed.All.Values)
        {
            if (!MineReadyForSequence(mine, now)) continue;
            // Tremor Rod: a mine that this sequence set off and that has armed again waits for the next use of Detonate Mines.
            if (mine.ExtraUsesTaken > 0 && mine.Sequence == source.Sequence) continue;
            long distance = MineDistanceSquared(PlacedPosition(mine, now), sourceAt);
            if (distance > nearest || distance > radiusSquared
                || (distance == nearest && next is not null && !EarlierMine(mine, next))) continue;
            if (!MineCanDetonateFrom(mine, playerAt, now) || GolemStat(mine.Own, Stat.DisableMineDetonationCascade) != 0)
                continue;
            next = mine;
            nearest = distance;
        }
        if (next is null) return null;
        next.Chain = source.Chain + 1;
        next.Sequence = source.Sequence;
        next.DetonationBonus = source.DetonationBonus;
        double delay = 0;
        if (GolemStat(next.Own, Stat.MineDetonatesInstantly) == 0)
        {
            int time = GolemStat(next.Own, Stat.BaseMineDetonationTimeMs);
            if (time <= 0) time = GolemStat(next.Own, Stat.SupportRemoteMine2BaseMineDetonationTimeMs);
            long speed = (long)stats.GetValueOrDefault(Stat.MineDetonationSpeedPlusPct)
                + GolemStat(next.Own, Stat.MineDetonationSpeedPlusPct)
                + source.DetonationBonus.SpeedPct;
            delay = MineSequenceGap(time, next.Chain) / Math.Max(.01, 1 + speed / 100d);
            if (Quantities.HasOverrides)
                delay = Math.Max(0, Quantities.OfDouble("mine_sequence_detonation_delay", delay, MineSequenceDetonationDelayInputs,
                    [time, next.Chain, speed], LeagueFor(player)));
        }
        next.DetonateAt = now + delay;
        player.Placed.NextChain = next.DetonateAt;
        player.Placed.Chain = next.Chain + 1;
        return next;
    }

    sealed record MovingMineTrigger(GameArea Area, double ReadyAt);
    static readonly RuleTable<Player, MovingMineTrigger> MovingMineReady = new();

    static void DetonateMinesWhileMovingLocked(Player player, double now, (int X, int Y) at)
    {
        if (player.PlayerLife == 0 || !player.Walk.Moving(now)
            || MovingMineReady.TryGetValue(player, out var prior) && ReferenceEquals(prior.Area, player.Area) && now < prior.ReadyAt)
            return;
        if (!player.Placed.All.Values.Any(mine => mine.Mine && mine.Armed <= now && now < mine.Until
                && double.IsPositiveInfinity(mine.DetonateAt) && MineCanDetonateFrom(mine, at, now))) return;
        var stats = PlayerStatValues(player);
        if (stats.GetValueOrDefault(Stat.TriggerDetonateMinesWhileMoving) == 0) return;
        var skills = SkillsFor(player);
        int effect = skills.EffectRow("TriggeredDetonateMines");
        if (effect < 0) return;
        double rate = Math.Max(.01, 1 + stats.GetValueOrDefault(Stat.VirtualCooldownSpeedPlusPct) / 100d);
        double seconds = skills.CooldownMs(effect, 1) / 1000d / rate;
        DetonateMinesLocked(player, now);
        MovingMineReady.AddOrUpdate(player, new(player.Area, now + seconds));
    }

    static bool MineCanDetonateFrom(PlacedSkills.Placed mine, (int X, int Y) playerAt, double now)
    {
        int minimum = GolemStat(mine.Own, Stat.SupportLocusMineCannotDetonateMinesWithinXUnits);
        return minimum <= 0 || Dist(PlacedPosition(mine, now), playerAt) >= minimum;
    }

    public static bool CanDetonateMines(Player player)
    {
        double now = AreaTime(player);
        var playerAt = player.Walk.Position(now);
        return player.Placed.All.Values.Any(p => p.Mine && p.Armed <= now && now < p.Until && MineCanDetonateFrom(p, playerAt, now));
    }

    internal static bool CanDetonateMineForTrigger(Player player, (int X, int Y) aim, double now)
    {
        var playerAt = player.Walk.Position(now);
        return player.Placed.All.Values.Any(mine => MineReadyForSequence(mine, now)
            && MineCanDetonateFrom(mine, playerAt, now));
    }

    static void LandPlacedRecordsLocked(Player player, PlacedSkills.Placed placed, double now, WorldRecordBuilder bytes)
    {
        if (placed.Landed || now < placed.LandAt) return;
        if (placed.Rearmed || placed.TrapRearmAt > 0)
        {
            double starts = placed.Rearmed ? placed.Armed - PlacedArmSeconds * .5
                : placed.TrapRearmAt - TrapRearmSeconds * .5;
            if (now < starts) return;
            placed.Landed = true;
            if (SkillsFor(player).ActionSkillId("Arm") is ushort arm)
                PlacedActionRecords(bytes, placed.Id, placed.At, placed.At, arm, 0xffff, player.MonsterOrderFlags);
            return;
        }
        // A mine set off in the air arms again after it has landed: its landing is shown now, the arming when that starts.
        if (placed.Mine && placed.ExtraUsesTaken > 0 && now < placed.Armed) placed.Rearmed = true;
        else placed.Landed = true;
        PlacedLandRecords(placed.Id, placed.At, bytes);
        if (placed.Mine) HinderNearbyOnMineLandLocked(player, placed, now);
    }

    const int MineLandHinderRadius = 35;

    static void HinderNearbyOnMineLandLocked(Player player, PlacedSkills.Placed placed, double now)
    {
        var stats = placed.Offense?.Caster ?? CharacterPlayerStats(player);
        int hinderMs = stats.GetValueOrDefault(Stat.MinesHinderNearbyEnemiesForXMsOnArming);
        if (hinderMs <= 0) return;
        double seconds = hinderMs / 1000.0;
        foreach (var (_, monster) in player.Area.MonstersNear(placed.At, MineLandHinderRadius))
        {
            if (!monster.Hostile || monster.Dead || monster.Life == 0 || monster.Invulnerable) continue;
            if (Dist(placed.At, monster.Walk.Position(now)) <= MineLandHinderRadius)
                ApplyHinderLocked(monster, now, regeneration: stats.GetValueOrDefault(Stat.EnemiesYouHinderHaveLifeRegenerationRatePlusPct),
                    seconds: seconds, chaosTaken: stats.GetValueOrDefault(Stat.HinderEnemyChaosDamageTakenPlusPct));
        }
    }

    // Where a trap or mine at a cell fires its projectile skill: at the nearest enemy within 60 cells that does not
    // stand on it, and with none in range 20 cells any way (straight away from the player without a random source), so
    // that it still uses its skill.
    public static (int X, int Y) PlacedProjectileAim((int X, int Y) at, (int X, int Y) player, IEnumerable<(int X, int Y)> enemies,
        Random? random = null)
    {
        var near = enemies.Where(e => Dist(e, at) is >= 1 and <= 60).OrderBy(e => Dist(e, at)).ToArray();
        if (near.Length > 0) return near[0];
        // With no target the official client's mines fire any way (seen 2026-11-19).
        if (random is not null && random.NextDouble() * Math.Tau is var turn)
            return (at.X + (int)Math.Round(Math.Cos(turn) * 20), at.Y + (int)Math.Round(Math.Sin(turn) * 20));
        double away = Dist(at, player);
        return away < 1 ? (at.X + 20, at.Y)
            : (at.X + (int)Math.Round((at.X - player.X) / away * 20), at.Y + (int)Math.Round((at.Y - player.Y) / away * 20));
    }

    static void LeechPlacedMineHitLocked(Player player, SpawnedMonster target, DamagePacket mitigated, bool spell,
        int damage, double now, IReadOnlyDictionary<uint, int> owner, bool critical, uint targetId = 0, HitTakenRules rules = default)
    {
        int coefficient = GolemStat(owner, Stat.MineDamageLeechedAsLifeToYouPermyriad);
        if (coefficient <= 0 || critical && GolemStat(owner, Stat.CannotLeechLifeFromCriticalStrikes) != 0) return;
        var life = DamagePacket.Empty.Select((_, _) => new(coefficient, coefficient));
        LeechOnHitTargetLocked(player, target, MonsterTakenComponents(target, mitigated, spell, now, rules), damage,
            new(life, DamagePacket.Empty, DamagePacket.Empty), targetId);
    }

    static bool LightningTrapEffect(string? effect) => effect is "LightningTrap" or "LightningTrapAltX" or "LightningTrapRoyale" or "VaalLightningTrap";

    sealed class FogOfWarCooldown
    {
        public GameArea? Area;
        public SingleUseCooldownState? State;
    }

    static readonly RuleTable<Player, FogOfWarCooldown> FogOfWarCooldowns = new();

    static void TrapFogOfWarLocked(Player player, (int X, int Y) at, double now, IReadOnlyDictionary<uint, int> ownerStats)
    {
        if (ownerStats.GetValueOrDefault(Stat.LocalDisplayTriggerLevelXSmokeCloudOnTrapTriggered) <= 0) return;
        var equipment = ItemsOf(player).EquipmentSnapshot();
        var grant = AllWornGrantedSkillsOf(player, equipment).FirstOrDefault(g => !g.Support && g.EffectId == "FogOfWar");
        if (grant.Host == 0) return;

        var fog = WornSupportedSkill(player, grant, equipment, null);
        var stats = fog.Stats;
        int effect = fog.Effect;
        double seconds = SkillDurationModifiers.Seconds(stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            ownerStats.GetValueOrDefault, stats.GetValueOrDefault, DurationKinds(player, effect));
        if (!fog.RequirementsMet || seconds <= 0 || !RandomRolls.Chance(
            stats.GetValueOrDefault(Stat.ChanceToCastWhenYourTrapIsTriggeredPct), 100, AreaRng(player))) return;
        if (CooldownPlan(player, fog, ownerStats) is { } plan)
        {
            var cooldown = FogOfWarCooldowns.GetOrCreateValue(player);
            if (cooldown.State is null || !ReferenceEquals(cooldown.Area, player.Area))
            {
                cooldown.Area = player.Area;
                cooldown.State = new(now, plan.RecoveryRate);
            }
            if (!cooldown.State.TryUse(now, plan)) return;
        }
        var kind = FlaskGrounds.Kind.SmokeCloud;
        int radius = SkillRadius(player, stats, spell: true, effect);
        player.FlaskGrounds.Add(new(kind, at.X, at.Y, radius, now + seconds, QueueGroundArtLocked(player, kind, at, radius)));
        PresentNearby(player);
    }

    static PlacedSkills.Placed PrepareInventionRelease(PlacedSkills.Placed placed, double now, WorldRecordBuilder bytes,
        out int areaIncrease, out double damageMore)
    {
        int damageRate = placed.Own.GetValueOrDefault(Stat.SupportInventionTrapAndMineDamagePlusPctFinalPerSecondPlacedUpTo100);
        int areaRate = placed.Own.GetValueOrDefault(Stat.TrapAndMineAreaOfEffectPlusPctPerSecondPlacedUpTo100);
        areaIncrease = 0;
        damageMore = 1;
        if (damageRate == 0 && areaRate == 0) return placed;

        // The native action copies the proxy's elapsed milliseconds, then uses complete seconds for both bonuses.
        int ageMs = (int)Math.Clamp((now - placed.LandAt) * 1000, 0, int.MaxValue);
        bytes.World(placed.Id, InstanceEntities.StatsUpdate(placed.Id, [(Stat.TrapOrMineDurationBeforeTriggeringMs, ageMs)]));
        int seconds = ageMs / 1000;
        damageMore += Math.Clamp((long)damageRate * seconds, 0, 100) / 100d;
        areaIncrease = (int)Math.Clamp((long)areaRate * seconds, 0, 100);
        return areaIncrease == 0 ? placed : WithPlacedDistiller(placed, placed with { Own = WithInventionArea(placed.Own, areaIncrease) });
    }

    static PlacedSkills.Placed WithPlacedDistiller(PlacedSkills.Placed from, PlacedSkills.Placed to)
    {
        if (!ReferenceEquals(from, to) && PlacedDistillers.TryGetValue(from, out var distiller))
            PlacedDistillers.AddOrUpdate(to, distiller);
        return to;
    }

    static IReadOnlyDictionary<uint, int> WithInventionArea(IReadOnlyDictionary<uint, int> own, int increase) =>
        new Dictionary<uint, int>(own)
        {
            [Stat.SkillAreaOfEffectPlusPct] = ActorScale.Saturate((long)own.GetValueOrDefault(Stat.SkillAreaOfEffectPlusPct) + increase),
        };

    static void RelocatePlaced(Player player, PlacedSkills.Placed placed, (int X, int Y) to)
    {
        placed.At = to;
        if (player.Placed.All.TryGetValue(placed.Id, out var live) && !ReferenceEquals(live, placed))
            live.At = to;
    }

    static bool BeginVaalPlacedPayload(Player player, PlacedSkills.Placed placed, bool currentSkill,
        SupportedGem gem, object? lifetime)
    {
        if (!currentSkill || placed.VaalPayloadUsed || placed.Source is not { } source
            || !ReferenceEquals(lifetime, CombatLifetime)
            || !player.GemSourceLifetimes.IsCurrent(source)) return false;
        if (player.Closed || player.LeavingArea || player.RageRetired || player.PlayerLife == 0) return false;
        var live = SupportedSkill(player, placed.Skill);
        var kind = PlacedKind(live);
        // A skill that is both trap and mine is the device placed.Mine names; a mine's nested Lightning Trap is the trap.
        if (live.Effect != placed.Effect || !(placed.Mine ? kind.Mine : kind.Trap)
            || !SameLinkedSkillSource(gem, live)) return false;
        placed.VaalPayloadUsed = true;
        // The throw paid for a copy of the skill. Prevention starts when the device spends that copy.
        if (placed.VaalPreventionSeconds > 0 || placed.VaalTemptationPerMinute > 0)
            StartVaalPrevention(player, placed.Skill, VaalResourceTime(player),
                placed.VaalPreventionSeconds, placed.VaalTemptationPerMinute);
        return true;
    }

    static bool ReleaseMinedTrapLocked(Player player, PlacedSkills.Placed mine, MinedTrapPayload trap,
        double now, WorldRecordBuilder bytes, ref List<PlacedTrapBirth>? births, double outerDamageMore = 1)
    {
        if (!GemSourceLifetimeCurrentLocked(player, mine.Skill, mine.Effect, mine.Source)) return false;
        var gem = SupportedSkill(player, mine.Skill) with { Stats = mine.Own };
        var caster = mine.TrapPayload is null ? CharacterPlayerStats(player) : mine.Offense?.Caster ?? CharacterPlayerStats(player);
        int Get(uint key) => GolemStat(mine.Own, key) + GolemStat(caster, key);
        var random = AreaRng(player);
        int limit = PlacedSkillLimit(player, gem, mine: false);
        int count = PlacedSkillCount(player, gem, mine: false) + AdditionalPlacedCopies(Get, false, random);
        count = Math.Min(count, limit);
        if (count <= 0) return false;

        bool locus = Get(Stat.SupportLocusMineMinesAlwaysTargetYourLocation) != 0;
        var target = locus ? default : PlacedSpellTarget(player, mine.At, PlacedMineTargetRange, now);
        var aim = locus ? player.Walk.Position(now) : target.Value?.Walk.Position(now) ?? mine.At;
        if (ClampPlacedThrowAim(player.Layout, mine.At, aim) is not { } clamped) return false;
        bytes.World(mine.Id, InstanceProtocol.ActionStarted(mine.Id, mine.At.X, mine.At.Y,
            clamped.X, clamped.Y, 0x4000, 0xffff, player.MonsterOrderFlags, targetObjectId: target.Key));

        births ??= [];
        int excess = player.Placed.All.Values.Count(p => !p.Mine) + count - limit;
        while (excess-- > 0 && player.Placed.All.Values.Where(p => !p.Mine).MinBy(p => (p.Armed, p.Id)) is { } oldest)
        {
            // Several mines can detonate in a tick. A replaced trap whose birth is pending has no native object yet.
            if (births.RemoveAll(birth => birth.Id == oldest.Id) > 0) player.Placed.All.Remove(oldest.Id);
            else RemovePlacedLocked(player, oldest, bytes);
        }

        double flight = PlacedFlightSeconds(mine: false, Get);
        double land = now + flight;
        double until = land + PlacedDurationSeconds(mine: false, Get);
        var stats = PlacedObjectStats(mine: false, flight);
        AddPlacedInvulnerableStats(caster, false, stats);
        uint type = InstanceEntities.ObjectTypeHash(PlacedObjectPath(mine: false, Get));
        int circle = Get(Stat.ThrowTrapsInCircleRadius);
        int multiFlags = Get(Stat.MultiTrapAndMineSupportFlags);
        for (int i = 0; i < count; i++)
        {
            var point = PlacedThrowPoint(mine.At, clamped, i, count, circle, multiFlags, locusArc: false, random);
            if (!player.Layout.WalkableFor(point.X, point.Y, 0)) point = clamped;
            uint id = player.TakeObjectId();
            var placement = new PlacedSkills.Placed(id, mine.Skill, mine.Effect, point, false, land, until,
                mine.Damage, mine.Own, 0, 0, false, 0)
            {
                TrapProtectedUntil = TrapProtectionDeadline(now, Get),
                LandAt = land, PlacedAt = now, Landed = false, TriggerRadius = TrapTriggerRadius(Get),
                Offense = mine.Offense, Source = mine.Source, EffectDurationSeconds = mine.EffectDurationSeconds,
                VaalPreventionSeconds = mine.VaalPreventionSeconds, VaalTemptationPerMinute = mine.VaalTemptationPerMinute,
                VaalDamageMore = mine.VaalDamageMore, OuterDeviceDamageMore = outerDamageMore,
                EnemiesCanTrigger = Get(Stat.TrapsCannotBeTriggeredByEnemies) == 0,
                TrapRepeatChance = Get(Stat.TrapPctChanceToTriggerTwice),
            };
            player.Placed.All.Add(id, placement);
            if (trap.Distiller is { } distiller) PlacedDistillers.Add(placement, distiller);
            births.Add(new(id, mine.At, point, land, InstanceEntities.CreateObject(id, type,
                new TrapMineObject(mine.At.X, mine.At.Y, false, [trap.Proxy], stats).Blob())));
        }
        player.RecentEvents.Record(StatConditions.PlacedTrapOrMine, now);
        player.Placed.Dirty = true;
        player.Minions.StatRevision++;
        return true;
    }

    static void PlacedDamageLocked(Player player, PlacedSkills.Placed original, double now,
        KeyValuePair<uint, SpawnedMonster> triggeringEnemy, WorldRecordBuilder bytes, ref double warpDelay,
        ref List<PlacedTrapBirth>? nestedBirths)
    {
        bool vaal = SkillsFor(player).IsVaal(original.Effect);
        if (original.Mine && MinedLightningTraps.TryGetValue(original.Own, out var trap))
        {
            // A Vaal mine spends its paid copy when it throws the trap(s); the trap keeps its factor and prevention.
            if (vaal && original.VaalPayloadUsed) return;
            if (ReleaseMinedTrapLocked(player, original, trap, now, bytes, ref nestedBirths) && vaal)
                original.VaalPayloadUsed = true;
            return;
        }
        bool vaalSkeletons = SkillsFor(player).EffectId(original.Effect) == "VaalSummonSkeletons";
        if (vaal && original.VaalPayloadUsed) return;
        var payload = GemSkillEffects(player).FirstOrDefault(g => g.Id == original.Skill);
        bool currentSkill = payload.Name is not null && payload.Effect == original.Effect;
        var payloadLifetime = CombatLifetime;
        if (vaal && !BeginVaalPlacedPayload(player, original, currentSkill, SupportedSkill(player, original.Skill), payloadLifetime))
            return;
        var placed = PrepareInventionRelease(original, now, bytes, out int inventionArea, out double releaseMore);
        releaseMore *= placed.VaalDamageMore;
        SupportedGem? AreaGem(SupportedGem gem) => inventionArea != 0
            ? gem with { Stats = WithInventionArea(gem.Stats, inventionArea) } : null;
        if (placed.Mine && placed.Chain > 0)
        {
            int morePerMine = GolemStat(placed.Own, Stat.SupportRemoteMineDamagePlusPctFinalPerMineDetonationCascade);
            releaseMore *= Math.Max(0, 1 + (long)morePerMine * placed.Chain / 100d);
        }
        string recent = placed.Mine ? TriggeredTrapEvent : StatConditions.DetonatedMine;
        if (player.RecentEvents.Happened(recent, now))
        {
            uint key = placed.Mine ? Stat.HazardBeltModMineDamagePlusPctFinalIfTrapTriggeredRecently
                : Stat.HazardBeltModTrapDamagePlusPctFinalIfDetonatedMineRecently;
            var caster = placed.Offense?.Caster ?? CharacterPlayerStats(player);
            releaseMore *= Math.Max(0, 1 + (caster.GetValueOrDefault(key) + (long)placed.Own.GetValueOrDefault(key)) / 100d);
        }
        string? effect = SkillsFor(player).EffectId(placed.Effect);
        bool bear = effect is "BearTrap" or "BearTrapAltX" or "BearTrapRoyale";
        bool pyroclast = IsPyroclastMine(effect);
        double radius = SkillRadius(player, placed.Own, spell: true, placed.Effect);
        bool spellDamage = SkillHitPlan.ForSkill(SkillsFor(player), placed.Effect, 1).Kind != SkillHitKind.Secondary;
        bool searingBond = IsSearingBond(player, placed.Effect);
        if (IsSiphoningTrap(effect))
        {
            if (placed.Mine)
            {
                if (placed.TrapPayload is not { } proxy) return;
                PlacedDistillers.TryGetValue(placed, out var distiller);
                ReleaseMinedTrapLocked(player, placed, new(proxy, distiller), now, bytes, ref nestedBirths, releaseMore);
                return;
            }
            PlacedActionRecords(bytes, placed.Id, placed.At, placed.At, 0x4000, ushort.MaxValue, player.MonsterOrderFlags);
            ProjectilesFor(player).StartSiphoningTrap(placed, now, releaseMore * placed.OuterDeviceDamageMore);
            return;
        }
        if (SeismicTraps.TryGetValue(original, out var seismic))
        {
            PlacedActionRecords(bytes, placed.Id, placed.At, placed.At, 0x4000, SeismicSequence, player.MonsterOrderFlags);
            StartSeismicTrap(player, placed, seismic, currentSkill, spellDamage, releaseMore);
            return;
        }
        if (LightningSpireTraps.TryGetValue(original, out var strikes))
        {
            PlacedActionRecords(bytes, placed.Id, placed.At, placed.At, 0x4000, LightningSpireSequence, player.MonsterOrderFlags);
            StartLightningSpireTrap(player, placed, strikes, currentSkill, spellDamage, releaseMore);
            return;
        }
        if (FlamethrowerTraps.TryGetValue(original, out var flames))
        {
            if (inventionArea != 0)
            {
                var area = WithInventionArea(flames.AreaStats, inventionArea);
                int radiusPct = SkillArea.RadiusPercent(area.GetValueOrDefault, spell: true);
                flames = flames with { Reach = FlamethrowerReach(radiusPct) };
                bytes.World(placed.Id, InstanceEntities.StatsUpdate(placed.Id,
                    [(Stat.TotalSkillAreaOfEffectRadiusPlusPctIncludingFinal, radiusPct)]));
            }
            PlacedActionRecords(bytes, placed.Id, placed.At, placed.At, 0x4000, 0xffff, player.MonsterOrderFlags);
            StartFlamethrower(player, placed, flames, currentSkill, spellDamage, releaseMore);
            return;
        }
        if (BladeTrapSpins.TryGetValue(original, out var blades))
        {
            if (inventionArea != 0)
                blades = blades with { Radius = SkillRadius(player, placed.Own, spell: false, placed.Effect) };
            PlacedActionRecords(bytes, placed.Id, placed.At, placed.At, 0x4000, 0xffff, player.MonsterOrderFlags);
            StartBladeTrap(player, placed, blades, currentSkill, releaseMore);
            return;
        }
        if (ExplosiveTrapBursts.TryGetValue(original, out var blast))
        {
            PlacedActionRecords(bytes, placed.Id, placed.At, placed.At, 0x4000, ExplosiveTrapActionSequence, player.MonsterOrderFlags);
            ReleaseExplosiveTrap(player, placed, blast, radius, now, releaseMore, currentSkill, spellDamage);
            return;
        }
        if (IceTrapLayouts.TryGetValue(original, out var runes))
        {
            PlacedActionRecords(bytes, placed.Id, placed.At, placed.At, 0x4000, IceTrapActionSequence, player.MonsterOrderFlags);
            ReleaseIceTrap(player, placed, runes, now, releaseMore, currentSkill, spellDamage);
            return;
        }
        bool rainSkill = !bear && currentSkill && ArrowRain(SkillsFor(player).EffectId(placed.Effect));
        bool projectile = !bear && currentSkill
            && UsesProjectileRuntime(placed.Effect) && ResolveProjectileDefinition(placed.Effect) is not null;
        KeyValuePair<uint, SpawnedMonster> target = default;
        (int X, int Y) aim = placed.At;
        bool locusAim = placed.Mine && GolemStat(placed.Own, Stat.SupportLocusMineMinesAlwaysTargetYourLocation) != 0;
        if (effect is CorpseBodyswapEffect or BodyswapTriggeredEffect)
        {
            if (currentSkill && GemSourceLifetimeCurrentLocked(player, placed.Skill, placed.Effect, placed.Source))
                ReleasePlacedCorpseBodyswap(player, new(placed, releaseMore),
                    locusAim ? player.Walk.Position(now) : triggeringEnemy.Value?.Walk.Position(now) ?? placed.At, now, bytes);
            return;
        }
        if (effect == BodyswapSacrificeEffect)
        {
            if (currentSkill && GemSourceLifetimeCurrentLocked(player, placed.Skill, placed.Effect, placed.Source))
                ReleasePlacedBodyswap(player, new(placed, releaseMore),
                    locusAim ? player.Walk.Position(now) : placed.At, now, bytes);
            return;
        }
        if (effect == VaalReapEffect)
        {
            if (!currentSkill) return;
            var primary = triggeringEnemy.Value is not null ? triggeringEnemy : PlacedSpellTarget(player, placed.At, 60, now);
            aim = locusAim ? player.Walk.Position(now) : primary.Value?.Walk.Position(now) ?? placed.At;
            PlacedActionRecords(bytes, placed.Id, placed.At, aim, 0x4000, 0xffff, player.MonsterOrderFlags,
                targetObjectId: locusAim ? 0 : primary.Key);
            var caster = placed.Offense?.Caster ?? CharacterPlayerStats(player);
            var session = ProjectilesFor(player);
            double more = releaseMore * BloodChargeDamageMore(player, placed.Own.GetValueOrDefault);
            PlaceVaalReapGround(player, session, SupportedSkill(player, placed.Skill) with { Stats = placed.Own },
                placed.Skill, caster, aim, (int)radius, more, now, mine: placed.Mine);
            PlacedAreaDamageLocked(player, placed, aim, radius, now, more, currentSkill, spellDamage);
            return;
        }
        if (IsBloodTendrils(effect))
        {
            if (!currentSkill) return;
            uint preferred = 0;
            if (locusAim) aim = player.Walk.Position(now);
            else if (triggeringEnemy.Value is { } enemy && MeleeArcSight(player, placed.At, enemy.Walk.Position(now)))
            {
                preferred = triggeringEnemy.Key;
                aim = enemy.Walk.Position(now);
            }
            var caster = placed.Offense?.Caster ?? CharacterPlayerStats(player);
            var selected = SelectBloodTendrils(player, placed.At, aim, preferred, now, placed.Own, caster);
            uint animatedTarget = 0;
            if (!locusAim && selected.Count != 0)
            {
                animatedTarget = selected[0].Key;
                if (aim == placed.At) aim = selected[0].Value.Walk.Position(now);
            }
            PlacedActionRecords(bytes, placed.Id, placed.At, aim, 0x4000, 0xffff, player.MonsterOrderFlags,
                targetObjectId: animatedTarget);
            PlacedAreaDamageLocked(player, placed, placed.At, BloodTendrilReach, now, releaseMore, currentSkill,
                spellDamage, selected: selected);
            return;
        }
        if (IsHexblastEffect(effect))
        {
            var origin = locusAim ? player.Walk.Position(now) : placed.At;
            var primary = triggeringEnemy.Value is not null ? triggeringEnemy : PlacedSpellTarget(player, origin, 60, now);
            var hitAt = primary.Value?.Walk.Position(now) ?? origin;
            PlacedActionRecords(bytes, placed.Id, placed.At, hitAt, 0x4000, 0xffff, player.MonsterOrderFlags,
                targetObjectId: primary.Key);
            if (primary.Value is not null)
                PlacedAreaDamageLocked(player, placed, hitAt, radius, now, releaseMore, currentSkill, spellDamage,
                    hexblastTarget: primary);
            return;
        }
        if (projectile)
        {
            var ownerAt = player.Walk.Position(now);
            if (locusAim) aim = ownerAt;
            else if (placed.Mine && effect != ScourgeMenaceEffect
                && GolemStat(placed.Own, Stat.ProjectilesRain) != 0) aim = placed.At;
            else if (!placed.Mine && effect is ("TornadoShot" or "TornadoShotAltX" or "TornadoShotAltY"))
                aim = PlacedSpellTarget(player, placed.At, placed.TriggerRadius, now).Value?.Walk.Position(now) ?? placed.At;
            else if (LightningTrapEffect(effect) && triggeringEnemy.Value is { } enemy)
                aim = PlacedProjectileAim(placed.At, ownerAt, [enemy.Walk.Position(now)], AreaRng(player));
            else
                aim = PlacedProjectileAim(placed.At, ownerAt, player.Area.MonstersNear(placed.At, 60)
                    .Where(m => ArcProxyTarget(player, m.Key, m.Value)).Select(m => m.Value.Walk.Position(now)), AreaRng(player));
        }
        else if (rainSkill)
        {
            aim = locusAim
                ? player.Walk.Position(now)
                : placed.Mine && effect == "RainOfArrows" ? placed.At
                : player.Area.MonstersNear(placed.At, 60)
                    .Where(m => m.Value is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, WorldHidden: false }
                        && !MonsterAsleep(player, m.Key))
                    .Select(m => m.Value.Walk.Position(now)).Where(p => Dist(p, placed.At) <= 60).OrderBy(p => Dist(p, placed.At))
                    .Select(p => ((int X, int Y)?)p).FirstOrDefault() ?? placed.At;
        }
        else if (bear)
        {
            target = player.Area.MonstersNear(placed.At, radius).Where(p => p.Value is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false }
                    && !MonsterAsleep(player, p.Key) && Dist(p.Value.Walk.Position(now), placed.At) <= radius)
                .OrderBy(p => Dist(p.Value.Walk.Position(now), placed.At)).FirstOrDefault();
            aim = target.Value?.Walk.Position(now) ?? placed.At;
        }
        bool forceWall = effect == ForceWallEffect;
        bool frostWall = IsFrostWall(effect);
        bool flameWall = effect == FlameWallEffect;
        bool arc = ArcProxyEffect(effect);
        bool vaalArc = effect == VaalArcEffect;
        bool vaalIceNova = effect == VaalIceNovaEffect;
        bool vaalStormCall = effect == VaalStormCallEffect;
        bool vaalFirestorm = effect == VaalFirestormEffect;
        bool vaalRainOfArrows = effect == VaalRainOfArrowsEffect;
        bool vaalColdSnap = effect == "VaalColdSnap";
        bool lightningWarp = IsLightningWarpEffect(effect);
        bool flameDash = IsFlameDashEffect(effect);
        bool frostblink = IsFrostblinkEffect(effect) || effect == "FrostblinkAltX";
        bool cloneArrow = effect?.StartsWith("BlinkArrow", StringComparison.Ordinal) == true
            || effect?.StartsWith("MirrorArrow", StringComparison.Ordinal) == true;
        bool storm = IsStormCall(effect) || IsFallingStorm(player, placed.Effect);
        bool brand = TriggerBrandSpell(player, placed.Effect);
        bool brandsurge = IsBrandsurgeEffect(effect);
        bool frostBomb = FrostBombEffect(effect);
        bool stormOrb = OrbOfStormsEffect(effect);
        bool voidSphere = VoidSphereEffect(effect);
        bool hydrosphere = HydrosphereEffect(effect);
        bool tornado = TornadoEffect(effect);
        bool staticOrb = effect == "BallLightningAltY";
        bool bladefall = BladefallEffect(effect);
        bool purifyingFlame = IsPurifyingFlame(effect);
        bool conviction = IsWaveOfConviction(effect);
        bool bladeBlast = IsGroundBladeBlast(effect);
        bool unloading = IsBladeBlastOfUnloading(effect);
        bool lance = IsCracklingLance(effect);
        bool manabond = effect == ManabondEffect;
        bool conduit = IsLightningConduit(effect);
        bool shockNova = ShockNovaEffect(effect);
        bool cascade = GlacialCascadeEffect(effect);
        bool ruin = effect == TrarthanBargain;
        bool voltaxicBurst = IsVoltaxicBurst(effect);
        bool zone = effect is FrostShieldEffect or SigilOfPowerEffect;
        bool darkBargain = IsDarkBargain(player, placed.Effect);
        bool cremation = CremationEffect(effect);
        bool affliction = IsAfflictionEffect(effect);
        bool flameSurge = effect is "FlameSurge" or "FlameSurgeAltX";
        uint aimTargetId = 0;
        if (forceWall || frostWall || flameWall || bladefall || purifyingFlame || conviction || bladeBlast || lance || manabond || conduit || tornado
            || cascade || effect == "ShockNovaAltX" || flameSurge || placed.Mine && IsStormCall(effect)
            || IsLightningWarpEffect(effect) || IsFlameDashEffect(effect) || frostblink
            || IsCloneArrowEffectId(effect)
            || (SkillsFor(player).IsNova(placed.Effect) && CharacterPlayerStats(player).GetValueOrDefault(Stat.NovaSpellsCastAtTargetLocation) != 0))
        {
            var enemy = triggeringEnemy.Value is not null ? triggeringEnemy
                : PlacedSpellTarget(player, placed.At, 60, now);
            if (!locusAim && enemy.Value is not null) aimTargetId = enemy.Key;
            aim = locusAim ? player.Walk.Position(now) : enemy.Value?.Walk.Position(now) ?? placed.At;
            if (cascade && aim == placed.At) aim = (placed.At.X + 1, placed.At.Y);
        }
        bool detonateDead = DetonateDeadEffect(effect);
        bool volatileDead = VolatileDeadEffect(effect);
        if (!arc)
            PlacedActionRecords(bytes, placed.Id, placed.At, aim, 0x4000, 0xffff, player.MonsterOrderFlags);
        if (currentSkill && placed.Source is { } source && SupportedSkill(player, placed.Skill) is var gem
            && (searingBond || TriggerSummonSpell(player, gem) || PlacedUtilityPayload(effect) || zone || arc || vaalArc || vaalIceNova || vaalStormCall || vaalFirestorm || vaalRainOfArrows || vaalColdSnap || lightningWarp || flameDash || frostblink || cloneArrow || storm || brand || brandsurge
                || frostBomb || stormOrb || voidSphere || hydrosphere || tornado || staticOrb || bladefall || detonateDead || volatileDead
                || purifyingFlame || conviction || bladeBlast
                || unloading || lance || manabond || conduit || shockNova || cascade || ruin || voltaxicBurst || forceWall || frostWall || flameWall
                || darkBargain || cremation || affliction || flameSurge))
        {
            var session = ProjectilesFor(player);
            var placedGem = gem with { Stats = placed.Own };
            var placedCaster = placed.Offense?.Caster ?? TotemCasterStats(CharacterPlayerStats(player));
            bool Current()
            {
                // PlacedSkillsTick removes dead/closing owners' devices (see the PlayerLife == 0 retire branch), so
                // deferred source-bound payloads use the same liveness gate and never fire after the owner dies.
                if (!ReferenceEquals(payloadLifetime, CombatLifetime) || player.Closed || player.LeavingArea || player.PlayerLife == 0
                    || !player.GemSourceLifetimes.IsCurrent(source)) return false;
                var supported = SupportedSkill(player, placed.Skill);
                var kind = PlacedKind(supported);
                return kind.Mine == placed.Mine && (kind.Mine || kind.Trap) && SameLinkedSkillSource(gem, supported);
            }
            if (vaalSkeletons && Current())
                session.Enqueue(() => ReleaseVaalMinions(player, placed.Skill, placed.At, Current));
            else if (cloneArrow && Current())
            {
                var castAim = aim;
                ReleaseProxyCloneArrow(player, session, placed.Skill, placedGem, effect, placed.At, castAim, Current,
                    placedCaster,
                    to =>
                    {
                        RelocatePlaced(player, placed, to);
                        session.World(placed.Id, InstanceProtocol.Teleport(placed.Id, to.X, to.Y,
                            worldZ: InstanceProtocol.FollowTerrainZ), "Blink Arrow trap landing");
                    });
            }
            else if (searingBond)
            {
                bool CanPlace() => session.Active && Current();
                session.Enqueue(() => CanPlace() && TotemVariety(player, placed.Effect, gem.Stats) is { } variety
                    ? CreateTotem(player, placed.Skill, placed.Effect, payload.Level, variety, placed.At, CanPlace)
                    : Task.CompletedTask);
            }
            else if (TriggerSummonSpell(player, gem))
                session.Enqueue(() => ReleaseTriggeredSummon(player, session, placed.Skill, placed.At, Current,
                    useProxyOrigin: true));
            else if (effect is FrostShieldEffect or SigilOfPowerEffect)
                CreateZoneSpell(player, effect, placed.Skill, placed.At, Current, fromProxy: true);
            else if (darkBargain)
            {
                if (!Current()) return;
                // A placed device pays no life under the one-point device rule (DarkBargain.PlacedDeviceLife); skeleton
                // blasts still use the owner's.
                var (blasts, self, _) = DarkBargainPlacedPrepare(player, placed.Own, placed.At, now);
                double selfMore = self ? DarkBargainSelfMore(placed.Own) : 1;
                var critical = CaptureSkillCriticalRoll(player, placed.Skill);
                for (int i = 0; i < blasts.Count; i++)
                {
                    var darkBlast = blasts[i];
                    void Hit() => PlacedAreaDamageLocked(player, placed, darkBlast.At, radius, ProjectileWorldTime(player),
                        releaseMore * selfMore, currentSkill: true, spellDamage: spellDamage, sharedCritical: critical,
                        spatialSpell: true, baseChaos: darkBlast.Sacrificed);
                    if (i == 0) Hit();
                    else session.ScheduleContact(ProjectileRuntime.Time(now + DarkBargainChainSeconds * i), Current, Hit);
                }
            }
            else if (cremation)
            {
                var placedHit = new PlacedAreaHit(placed, releaseMore);
                session.SchedulePlacedCremation(placed, placedHit, releaseMore, now, Current);
            }
            else if (affliction)
            {
                var afflictionGem = SupportedSkill(player, placed.Skill) with { Stats = placed.Own };
                session.Enqueue(() =>
                {
                    if (Current()) ReleaseAffliction(player, afflictionGem, aim, Current);
                    return Task.CompletedTask;
                });
            }
            else if (flameSurge)
            {
                if (!Current()) return;
                int reach = SkillRadius(player, 30 + placed.Own.GetValueOrDefault(Stat.ActiveSkillBaseAreaLengthPlus),
                    placed.Own, spell: true, placed.Effect);
                var direction = GroundSlamWave.Direction(placed.At, aim);
                if (direction == default) direction = (1, 0);
                PlacedAreaDamageLocked(player, placed, placed.At, reach, now, releaseMore, currentSkill: true,
                    spellDamage: spellDamage, spatialSpell: true,
                    targetFilter: (_, at) => GroundSlamWave.Covers(direction, placed.At, at, 25, reach));
            }
            else if (forceWall)
                session.ScheduleContact(ProjectileRuntime.Time(now), Current,
                    () => session.ReleaseForceWall(placed.Effect, placed.Own, CharacterPlayerStats(player), placed.At, aim));
            else if (flameWall)
                session.ScheduleContact(ProjectileRuntime.Time(now), Current,
                    () => session.ReleaseFlameWall(placed.Id, placed.Effect, placed.Own,
                        TotemCasterStats(CharacterPlayerStats(player)), placed.At, aim, releaseMore));
            else if (frostWall)
                session.ScheduleContact(ProjectileRuntime.Time(now), Current,
                    () => session.ReleaseFrostWall(player.Id, placed.Effect, placed.Own, CharacterPlayerStats(player), placed.At, aim,
                        Current, contact => PlacedAreaDamageLocked(player, placed, contact.At, contact.Radius,
                            ProjectileWorldTime(player), releaseMore * contact.More, currentSkill: true, spellDamage: true,
                            targetFilter: contact.Covers, onHit: contact.Hit, ailmentDamageMore: releaseMore * contact.More)));
            else if (frostBomb)
                session.SchedulePlacedFrostBomb(new(placed, releaseMore), Current);
            else if (voidSphere)
            {
                var placement = new PlacedAreaHit(placed, releaseMore);
                session.ScheduleContact(ProjectileRuntime.Time(now), Current,
                    () => session.ReleaseVoidSphere(player.Id, placed.Effect, placed.Own, placed.At, Current,
                        (centre, radius, time) => placement.Apply(player, centre, radius, time)));
            }
            else if (hydrosphere)
            {
                session.ScheduleContact(ProjectileRuntime.Time(now), Current,
                    () => session.ReleaseHydrosphere(player.Id, placed.Skill, placed.Effect, placed.Own, placed.At, Current, Pulse));
                void Pulse((int X, int Y) centre, int radius, Func<uint, (int X, int Y), bool> drenched, int cold, int lightning)
                {
                    var contact = placed;
                    if (lightning > 0 && placed.Offense is { } saved && PlacedHydrosphereDamage.TryGetValue(saved, out var profiles))
                        contact = placed with { Offense = cold == 0 ? profiles.Lightning : profiles.Mixed };
                    PlacedAreaDamageLocked(player, contact, centre, radius, ProjectileWorldTime(player), releaseMore,
                        currentSkill: true, spellDamage: true, targetFilter: drenched);
                }
            }
            else if (tornado)
            {
                var placement = new PlacedAreaHit(placed, releaseMore);
                var element = placed.Offense is { } saved && PlacedTornadoElements.TryGetValue(saved, out var stored)
                    ? stored.Type : (DamageType?)null;
                session.ScheduleContact(ProjectileRuntime.Time(now), Current,
                    () => session.ReleaseTornado(placed.Effect, gem.Level, gem with { Stats = placed.Own }, element, placed.At,
                        aim, Current, (centre, radius) => placement.Apply(player, centre, radius, ProjectileWorldTime(player))));
            }
            else if (stormOrb)
                session.ScheduleContact(ProjectileRuntime.Time(now), Current,
                    () => session.ReleaseStormOrb(player.Id, placed.Effect, placed.Skill, placed.Own, placed.At, Current,
                        (centre, reach, ids, struck) => PlacedAreaDamageLocked(player, placed, centre, reach,
                            ProjectileWorldTime(player), releaseMore, currentSkill: true, spellDamage: true, onHit: struck,
                            selected: ids.Select(id => KeyValuePair.Create(id, player.Area.Monsters[id])).ToArray()),
                        companion: null, hitHydrosphere: victim => session.HydrosphereSkillHit(victim, placed.Skill,
                            placedGem, spell: true, criticalRoll: null, area: true, more: releaseMore)));
            else if (staticOrb)
                session.SchedulePlacedStaticBall(new(placed, releaseMore), Current);
            else if (bladefall)
                session.SchedulePlacedBladefall(new(placed, releaseMore), aim, Current);
            else if (purifyingFlame)
            {
                var impact = aim;
                bool Casting() => player.PlayerLife > 0 && Current();
                session.ScheduleContact(ProjectileRuntime.Time(now), Casting, () =>
                    SchedulePurifyingFlame(player, session, placed.Effect, placed.Own,
                        placed.Offense?.Caster ?? CharacterPlayerStats(player), placed.At, impact, Casting,
                        (reach, filter, more, onHit) => PlacedAreaDamageLocked(player, placed, impact, reach,
                            ProjectileWorldTime(player), releaseMore * more, currentSkill: true, spellDamage: true, spatialSpell: true,
                            targetFilter: filter, onHit: onHit)));
            }
            else if (conviction)
            {
                var targetAt = aim;
                bool Casting() => player.PlayerLife > 0 && Current();
                session.ScheduleContact(ProjectileRuntime.Time(now), Casting, () =>
                    session.ReleaseConvictionWave(placed.Id, placed.Effect, placed.Own,
                        placed.Offense?.Caster ?? CharacterPlayerStats(player), placed.At, targetAt, Casting,
                        (origin, reach, filter) => PlacedAreaDamageLocked(player, placed, origin, reach,
                            ProjectileWorldTime(player), releaseMore, currentSkill: true, spellDamage: true, spatialSpell: true,
                            targetFilter: filter)));
            }
            else if (manabond)
            {
                var centre = aim;
                bool Casting() => player.PlayerLife > 0 && Current();
                session.ScheduleContact(ProjectileRuntime.Time(now), Casting, () =>
                {
                    var area = ManabondArea(player, placed.Effect, placed.Own, centre,
                        placed.Offense?.Caster ?? CharacterPlayerStats(player));
                    PlacedAreaDamageLocked(player, placed, centre, area.Reach, ProjectileWorldTime(player), releaseMore,
                        currentSkill: true, spellDamage: true, spatialSpell: true, targetFilter: area.Covers);
                });
            }
            else if (conduit)
            {
                double reach = SkillRadius(player, placed.Own, spell: true, placed.Effect);
                var selected = effect == ConduitOfTheHeavens
                    ? HeavensTargets(player, aim, reach, placed.Own.GetValueOrDefault(Stat.LightningConduitMaxNumTargets), now) : null;
                PlacedAreaDamageLocked(player, placed, aim, reach, now, releaseMore, currentSkill, spellDamage,
                    spatialSpell: true, targetFilter: selected is null ? null : (id, _) => selected.Contains(id));
            }
            else if (lance)
            {
                var impact = aim;
                bool Casting() => player.PlayerLife > 0 && Current();
                session.ScheduleContact(ProjectileRuntime.Time(now), Casting, () =>
                    session.ReleaseCracklingLance(placed.Effect, placed.Own,
                        placed.Offense?.Caster ?? CharacterPlayerStats(player), placed.At, impact,
                        (reach, filter, _) => PlacedAreaDamageLocked(player, placed, placed.At, reach,
                            ProjectileWorldTime(player), releaseMore, currentSkill: true, spellDamage: true, spatialSpell: true,
                            targetFilter: filter)));
            }
            else if (bladeBlast || unloading)
            {
                var impact = aim;
                bool Casting() => player.PlayerLife > 0 && Current();
                session.ScheduleContact(ProjectileRuntime.Time(now), Casting, () =>
                {
                    var caster = placed.Offense?.Caster ?? CharacterPlayerStats(player);
                    var critical = new SkillCriticalRoll(CriticalExtraRollsFor(player, caster, placed.Own));
                    void Hit((int X, int Y) centre, int radius, double scale) =>
                        PlacedAreaDamageLocked(player, placed, centre, radius, ProjectileWorldTime(player), releaseMore * scale,
                            currentSkill: true, spellDamage: true, spatialSpell: true, sharedCritical: critical);
                    if (unloading)
                        session.ReleaseBladeBlastOfUnloading(placed.Id, placed.Effect, placed.Own, caster,
                            () => SpellCentre(player, placed.Effect, placed.At, impact), Casting, Hit);
                    else
                        session.ReleaseBladeBlast(placed.Effect, placed.Own, caster, impact, Casting,
                            (centre, radius, _) => Hit(centre, radius, 1));
                });
            }
            else if (shockNova)
                session.ReleasePlacedShockNova(placed, aim, releaseMore, Current);
            else if (cascade)
                session.ReleasePlacedGlacialCascade(effect!, placed, aim, releaseMore, Current);
            else if (ruin && Current())
            {
                // A placed device owns its Ruin. Its one point of life cannot be sacrificed (PlacedDeviceLife).
                GainTrarthanRuin(player, placed.Id, 0x4000, placed.Own, PlacedDeviceLife, PlacedDeviceLife, out _);
                PlacedAreaDamageLocked(player, placed, placed.At, radius, now, releaseMore, currentSkill: true,
                    spellDamage: true, ruinSession: session);
            }
            else if (voltaxicBurst)
                session.SchedulePlacedVoltaxicBurst(new(placed, releaseMore), aim, Current);
            else if (detonateDead)
                session.SchedulePlacedDetonateDead(new(placed, releaseMore), Current);
            else if (volatileDead)
                session.SchedulePlacedVolatileDead(new(placed, releaseMore), Current);
            else if (brandsurge)
            {
                if (Current())
                    ApplyBrandsurgeLocked(player, placed.Skill, AreaGem(gem) ?? gem, placed.At, placed.Id, aim, now,
                        bytes, new(placed, releaseMore));
            }
            else if (brand)
                ResolveCastBrandLocked(player, placed.Skill, payload.Effect, placed.At, recoveryGeneration: null,
                    Current, bytes, new(placed, releaseMore), AreaGem(gem));
            else if (storm)
            {
                var placedHit = new PlacedAreaHit(placed, releaseMore);
                if (IsStormCall(effect))
                    session.SchedulePlacedStormCall(payload, placedHit, aim, Current);
                else
                {
                    var sacrifice = new SacrificeUse(player, placed.Skill, payload.Effect, payload.Gem, triggered: true);
                    session.ScheduleFallingStorm(payload, placed.At, 0, Current, sacrifice, critical: null, placedHit: placedHit,
                        placedArea: inventionArea == 0 ? null : placed.Own);
                }
            }
            else if (arc)
            {
                if (Current()) ReleasePlacedArc(player, session, placed, triggeringEnemy, releaseMore, bytes, Current);
            }
            else if (frostblink && Current())
            {
                var critical = CaptureSkillCriticalRoll(player, placed.Skill);
                var castAim = aim;
                uint? castTarget = aimTargetId == 0 ? null : aimTargetId;
                ReleaseProxyFrostblink(player, session, payload, placedGem, placed.At, castAim, castTarget, Current, placedCaster,
                    releaseMore,
                    (at, radius, more) =>
                    {
                        if (Current())
                            PlacedAreaDamageLocked(player, placed, at, radius, ProjectileWorldTime(player), more,
                                currentSkill: true, spellDamage: true, spatialSpell: true, sharedCritical: critical);
                    },
                    to =>
                    {
                        RelocatePlaced(player, placed, to);
                        session.World(placed.Id, InstanceProtocol.Teleport(placed.Id, to.X, to.Y,
                            worldZ: InstanceProtocol.FollowTerrainZ), "Frostblink trap landing");
                    });
            }
            else if (flameDash && Current())
            {
                var critical = CaptureSkillCriticalRoll(player, placed.Skill);
                var castAim = aim;
                ReleaseProxyFlameDash(player, session, payload, placedGem, placed.At, castAim, Current, placedCaster,
                    releaseMore,
                    (from, to, radius) =>
                    {
                        if (!Current()) return;
                        double outer = Math.Ceiling(Dist(from, to)) + radius;
                        PlacedAreaDamageLocked(player, placed, to, outer, ProjectileWorldTime(player), releaseMore,
                            currentSkill: true, spellDamage: true, spatialSpell: true, sharedCritical: critical,
                            targetFilter: (_, at) => FlameDashPointToSegment(at, from, to) <= radius);
                    },
                    to =>
                    {
                        RelocatePlaced(player, placed, to);
                        session.World(placed.Id, InstanceProtocol.Teleport(placed.Id, to.X, to.Y,
                            worldZ: InstanceProtocol.FollowTerrainZ), "Flame Dash trap landing");
                    },
                    mine: placed.Mine, trap: !placed.Mine);
            }
            else if (lightningWarp && Current())
            {
                var critical = CaptureSkillCriticalRoll(player, placed.Skill);
                var castAim = aim;
                ReleaseProxyLightningWarp(player, session, payload, placedGem, placed.At, castAim, Current, placedCaster,
                    out double delay, (at, reach) =>
                    {
                        if (Current())
                            PlacedAreaDamageLocked(player, placed, at, reach, ProjectileWorldTime(player), releaseMore,
                                currentSkill: true, spellDamage: true, spatialSpell: true);
                    },
                    (at, reach, targets) =>
                    {
                        if (Current())
                            PlacedAreaDamageLocked(player, placed, at, reach, ProjectileWorldTime(player), releaseMore,
                                currentSkill: true, spellDamage: true, spatialSpell: true,
                                targetFilter: (id, _) => targets.ContainsKey(id));
                    },
                    to =>
                    {
                        // A new placement can evict a rearming proxy while its warp is in flight.
                        if (!player.Placed.All.ContainsKey(placed.Id)
                            && !player.Placed.Leaving.Any(l => l.Object == placed.Id)) return;
                        RelocatePlaced(player, placed, to);
                        session.World(placed.Id, InstanceProtocol.Teleport(placed.Id, to.X, to.Y,
                            worldZ: InstanceProtocol.FollowTerrainZ), "Lightning Warp trap landing");
                    });
                // A double detonation can schedule two arrivals for this actor.
                if (effect != VaalLightningWarpEffect) warpDelay = Math.Max(warpDelay, delay);
            }
            else if (vaalColdSnap && Current())
            {
                var centre = SkillsFor(player).IsNova(placed.Effect)
                    ? SpellCentre(player, placed.Effect, placed.At, aim) : placed.At;
                ProjectilesFor(player).PlaceColdSnapPlacedGround(placed, payload.Gem, placedCaster, releaseMore);
                PlacedAreaDamageLocked(player, placed, centre, radius, now, releaseMore, currentSkill: true,
                    spellDamage: spellDamage, spatialSpell: true);
            }
            else if (vaalRainOfArrows && Current())
            {
                var critical = CaptureSkillCriticalRoll(player, placed.Skill);
                var enemy = triggeringEnemy.Value is not null ? triggeringEnemy : PlacedSpellTarget(player, placed.At, 60, now);
                var castAim = locusAim ? player.Walk.Position(now) : enemy.Value?.Walk.Position(now) ?? placed.At;
                session.ReleaseVaalRainOfArrows(payload, castAim, (ushort)placed.Id, Current, placedGem, placedCaster, critical,
                    releaseMore, null, placedMine: placed.Mine, placedFrom: placed.At);
            }
            else if (vaalFirestorm && Current())
            {
                var critical = CaptureSkillCriticalRoll(player, placed.Skill);
                var enemy = triggeringEnemy.Value is not null ? triggeringEnemy : PlacedSpellTarget(player, placed.At, 60, now);
                var castAim = locusAim ? player.Walk.Position(now) : enemy.Value?.Walk.Position(now) ?? placed.At;
                ReleaseVaalFirestorm(player, session, payload, placedGem, placed.At, castAim, Current,
                    placedCaster, releaseMore, (point, radius, more) =>
                        PlacedAreaDamageLocked(player, placed, point, radius, ProjectileWorldTime(player), more,
                            currentSkill: true, spellDamage: true, spatialSpell: true, sharedCritical: critical), proxy: true,
                    mine: placed.Mine, trap: !placed.Mine);
            }
            else if (vaalStormCall && Current())
            {
                var critical = CaptureSkillCriticalRoll(player, placed.Skill);
                var enemy = triggeringEnemy.Value is not null ? triggeringEnemy : PlacedSpellTarget(player, placed.At, 60, now);
                var castAim = locusAim ? player.Walk.Position(now) : enemy.Value?.Walk.Position(now) ?? placed.At;
                ReleaseVaalStormCall(player, session, payload, placedGem, castAim, Current,
                    placedCaster, releaseMore, (at, radius, more) =>
                        PlacedAreaDamageLocked(player, placed, at, radius, ProjectileWorldTime(player), more,
                            currentSkill: true, spellDamage: true, spatialSpell: true, sharedCritical: critical));
            }
            else if (vaalIceNova && Current())
            {
                var critical = CaptureSkillCriticalRoll(player, placed.Skill);
                ReleaseVaalIceNovaCore(player, session, payload, placedGem, placed.At,
                    Current, placedCaster, releaseMore, (victim, at, radius, more, onHit) =>
                        PlacedAreaDamageLocked(player, placed, at, radius, ProjectileWorldTime(player), more,
                            currentSkill: true, spellDamage: true, spatialSpell: true, sharedCritical: critical,
                            targetFilter: (id, _) => id == victim, onHit: onHit));
            }
            else if (vaalArc && Current())
            {
                var critical = CaptureSkillCriticalRoll(player, placed.Skill);
                var arcAim = aim;
                uint preferred = triggeringEnemy.Key;
                ReleaseVaalArcProxy(player, session, placed.Skill, placedGem, placed.At, arcAim, preferred,
                    Current, placedCaster, releaseMore, (victim, more, _) =>
                    {
                        if (!player.Area.Monsters.TryGetValue(victim, out var live)) return;
                        var at = live.Walk.Position(ProjectileWorldTime(player));
                        PlacedAreaDamageLocked(player, placed, at, 1, ProjectileWorldTime(player), more,
                            currentSkill: true, spellDamage: true, spatialSpell: true, sharedCritical: critical,
                            targetFilter: (id, _) => id == victim);
                    });
            }
            else if (Current())
                CommitTriggeredUtilityLocked(player, placed.Skill, AreaGem(gem) ?? gem, payload.Gem, effect!, placed.At, now,
                    fromPlacement: true, damageMore: releaseMore);
            return;
        }
        // These releases require their current linked source; stale placements must not deal generic area damage.
        if (!currentSkill || (placed.Source is { } gemLifetime && !player.GemSourceLifetimes.IsCurrent(gemLifetime))) return;
        if (arc || vaalArc || vaalIceNova || vaalStormCall || vaalFirestorm || vaalRainOfArrows || vaalColdSnap || lightningWarp || flameDash || frostblink || cloneArrow || shockNova || cascade || ruin || voltaxicBurst || purifyingFlame || conviction || bladeBlast || unloading || lance
            || manabond || brandsurge || zone || darkBargain || cremation || affliction || flameSurge)
            return;
        // A rain skill (Rain of Arrows, Blast Rain, Toxic Rain) comes down as the player's own does, around the nearest
        // enemy within 60 cells or on the trap or mine itself, instead of one area hit with nothing drawn.
        if (rainSkill)
        {
            var session = ProjectilesFor(player);
            var lifetime = CombatLifetime;
            var critical = CaptureSkillCriticalRoll(player, placed.Skill);
            var at = placed.At;
            var rain = aim;
            var rainSource = placed.Source;
            session.Runtime.Schedule(session.Runtime.Now, () =>
            {
                if (!session.Active || !ReferenceEquals(lifetime, CombatLifetime) || player.PlayerLife == 0) return;
                if (rainSource is not null && !player.GemSourceLifetimes.IsCurrent(rainSource)) return;
                using var distillerScope = PlacedDistillers.TryGetValue(placed, out var distiller) ? new MasterDistillerScope(distiller) : null;
                var supported = SupportedSkill(player, placed.Skill);
                if (supported.Effect != placed.Effect) return;
                try
                {
                    ReleaseArrowRain(session, placed.Skill, payload, rain, critical, (ushort)placed.Id,
                        transform: releaseMore == 1 ? null : s => s.ScaleDamage(releaseMore),
                        podDamageFactor: releaseMore, from: at, capturedSkill: AreaGem(supported), killerId: placed.Id);
                }
                catch (InvalidOperationException ex)
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} placed rain skill unavailable: {ex.Message}");
                }
            });
            return;
        }
        // The trap or mine emits its own projectile with the supported skill's hit and the device's resolved aim.
        // The server draws it because no local input action predicts it.
        if (projectile)
        {
            var session = ProjectilesFor(player);
            var lifetime = CombatLifetime;
            var critical = CaptureSkillCriticalRoll(player, placed.Skill);
            var at = placed.At;
            var shot = aim;
            AttackHand? trapHand = SpectralTrapHands.TryGetValue(original, out var choice) ? choice.Hand : null;
            ushort sequence = (ushort)placed.Id;
            bool nestedTrap = !placed.Mine && MinedLightningTraps.TryGetValue(original.Own, out _);
            bool RuntimeCurrent() => session.Active && ReferenceEquals(lifetime, CombatLifetime)
                && (!nestedTrap || placed.Source is { } source && player.GemSourceLifetimes.IsCurrent(source));
            ProjectileUse Capture()
            {
                var distillerOwner = nestedTrap ? original : placed;
                using var distillerScope = PlacedDistillers.TryGetValue(distillerOwner, out var distiller) ? new MasterDistillerScope(distiller) : null;
                SupportedGem? captured = null;
                if (nestedTrap)
                {
                    var current = SupportedSkill(player, placed.Skill);
                    // The projectile uses the trap's damage class while retaining the linked support's stats.
                    captured = current with { Stats = placed.Own, Supports = [.. current.Supports.Where(s => !s.Effect.Added.Contains(35))] };
                }
                else if (inventionArea != 0) captured = AreaGem(SupportedSkill(player, placed.Skill));
                var use = CaptureGemProjectile(player, session, placed.Skill, payload, shot, critical, trapHand, sequence,
                    from: at, capturedSkill: captured, placedMine: placed.Mine);
                // A spent placement is retired before its projectile returns. Keep its fixed point as the anchor.
                use = use with { ReturnAnchor = null, ReturnPoint = ProjectileSession.Vector(at) };
                if (!placed.Mine && effect == "SoulrendAltY")
                    use = use with { Profile = use.Profile with { SkipFollowUpLaunchContacts = true } };
                if (placed.Mine && placed.Chain > 0)
                {
                    int group = GolemStat(placed.Own, Stat.DisplayAdditionalProjectilePer2MinesInDetonationSequence) != 0 ? 2
                        : GolemStat(placed.Own, Stat.DisplayAdditionalProjectilePer3MinesInDetonationSequence) != 0 ? 3 : 0;
                    if (group > 0 && placed.Chain >= group
                        && GolemStat(CharacterPlayerStats(player), Stat.MaximumNumberOfProjectilesToFireIs1) == 0)
                        use = use with { Profile = use.Profile with { Count = Math.Min(256, use.Profile.Count + placed.Chain / group) } };
                }
                // The volley's rules are the player's own cast's, some of which start it at the player's cell (Spark's
                // and Twister's wander): it leaves from the trap or mine whatever the skill.
                var origin = use.Origin;
                // Its random spread and wander are seeded by the use's sequence: the object's id, so two do not match.
                use = ClientDrawnVolley(player, session, placed.Skill, payload, use, sequence, 0) with { Origin = origin };
                if (pyroclast) use = PyroclastMortars(player, placed, use);
                // The rig's flight clip is what shows art that has no default animation (Spark's sparks).
                var offense = ((ProjectileOffense)use.Payload!).ScaleDamage(releaseMore);
                use = use with { Payload = offense with { ClientPredicted = false, FromTrapOrMine = true, FromMine = placed.Mine, KillerId = placed.Id,
                    Penetration = WithPlacedPenetration(offense.Penetration,
                        offense.ActualCaster ?? CharacterPlayerStats(player), offense.SkillStats, placed.Mine),
                    Presentation = WithProjectileClips(offense.Presentation, SkillsFor(player).Clips(use.Profile.Id),
                        use.Profile.Range / Math.Max(1, use.Profile.Speed)) } };
                if (!placed.Mine) use = MaybeAttachTrapShockedGround(player, use, placed.Own, placed.Offense?.Caster ?? CharacterPlayerStats(player));
                return use;
            }
            if (IsBarrageGem(effect))
                ScheduleBarrage(player, session, placed.Skill, placed.Effect, now,
                    AttackSecondsForHand(player, placed.Skill, AttackHandFor(player, placed.Skill, sequence), startingPair: false,
                        selfUsed: false), sequence,
                    () => RuntimeCurrent() && player.PlayerLife > 0
                        && (placed.Source is null || player.GemSourceLifetimes.IsCurrent(placed.Source)),
                    _ => Capture());
            else
                session.Schedule(session.Runtime.Now, RuntimeCurrent, Capture);
            if (!pyroclast) return;
        }
        var areaCentre = SkillsFor(player).IsNova(placed.Effect) ? SpellCentre(player, placed.Effect, placed.At, aim) : placed.At;
        if (IsVortex(effect))
            ProjectilesFor(player).PlaceVortexGround(areaCentre, placed.Effect, placed.Own, releaseMore, placed,
                placed.Offense?.Caster ?? TotemCasterStats(CharacterPlayerStats(player)));
        else if (IsColdSnap(effect))
            ProjectilesFor(player).PlaceColdSnapPlacedGround(placed, payload.Gem,
                placed.Offense?.Caster ?? TotemCasterStats(CharacterPlayerStats(player)), releaseMore);
        PlacedAreaDamageLocked(player, placed, areaCentre, radius, now, releaseMore, currentSkill, spellDamage,
            bear ? target.Key : null);
    }

    internal sealed record PlacedAreaHit(PlacedSkills.Placed Device, double DamageMore)
    {
        public void Apply(Player player, (int X, int Y) centre, double radius, double now, double more = 1,
            double? ailmentMore = null) =>
            PlacedAreaDamageLocked(player, Device, centre, radius, now, DamageMore * more, currentSkill: true, spellDamage: true,
                ailmentDamageMore: DamageMore * (ailmentMore ?? more));
    }

    static void PlacedAreaDamageLocked(Player player, PlacedSkills.Placed placed,
        (int X, int Y) centre, double radius, double now, double damageMore, bool currentSkill, bool spellDamage,
        uint? bearTarget = null, KeyValuePair<uint, SpawnedMonster>? hexblastTarget = null, PlacedArcSplit? arcSplit = null,
        PlacedShockNova? shockNova = null, PlacedCascade? cascade = null, ProjectileSession? ruinSession = null,
        Func<uint, (int X, int Y), bool>? targetFilter = null, Action<uint>? onHit = null, SkillCriticalRoll? sharedCritical = null,
        bool spatialSpell = false, IReadOnlyList<KeyValuePair<uint, SpawnedMonster>>? selected = null, double? ailmentDamageMore = null,
        int extraCriticalIncrease = 0, bool spellImpale = false, bool includeTargetSize = false, long baseChaos = 0,
        int extraCriticalMultiplier = 0, long extraDamageIncreased = 0, int targetSizeInset = 0)
    {
        using var statScope = new PlayerStatScope(player, fresh: selected is null);
        using var distillerScope = PlacedDistillers.TryGetValue(placed, out var distiller) ? new MasterDistillerScope(distiller) : null;
        var owner = CharacterPlayerStats(player);
        var offenseSnapshot = placed.Offense;
        if (offenseSnapshot is not null && placed.Mine && RecentMineAreaProfiles.TryGetValue(offenseSnapshot, out var active)
            && player.RecentEvents.Happened(StatConditions.DetonatedMine, now))
            offenseSnapshot = active;
        if (offenseSnapshot is not null)
            offenseSnapshot = WithCurrentDeviceDamage(player, placed.Skill, offenseSnapshot, owner);
        var playerStats = offenseSnapshot?.Caster ?? owner;
        int weaponWither = offenseSnapshot?.WeaponLocal?.GetValueOrDefault(Stat.LocalWitheredOnHitFor2SecondsPctChance) ?? 0;

        int skitterPct = playerStats.GetValueOrDefault(Stat.SkitterbotsTrapMineDamagePlusPctFinal);
        if (placed.Offense is null && skitterPct == 0 && ReservationAura(player, "SummonSkitterbots") is { } skitter)
            skitterPct = ReservationStat(player, skitter, Stat.SkitterbotsTrapMineDamagePlusPctFinal);
        double skitterMore = Math.Max(0, 1 + skitterPct / 100d);
        // PlayerHitDamage already applies Skitterbots' trap/mine more multiplier when placed.Offense was captured;
        // apply it here only for synthetic Offense-less placements, for ailments (AilmentPanelStats omits it),
        // and for Fire Trap's burning ground DoT below.
        double hitMore = (placed.Offense is null ? skitterMore : 1) * damageMore;
        double ailmentMore = skitterMore * (ailmentDamageMore ?? damageMore);
        bool spell = offenseSnapshot?.Spell ?? spellDamage;
        string? effect = SkillsFor(player).EffectId(placed.Effect);
        if (placed.Offense is not null && spell && effect == "FireTrap" && !placed.Mine)
            hitMore *= Math.Max(0, 1 + owner.GetValueOrDefault(Stat.RighteousFireSpellDamagePlusPctFinal) / 100d);
        var hitRolls = HitRollsFor(owner).ForSkill(placed.Own.GetValueOrDefault, spell,
            elementalSkill: IsElementalSkill(player, placed.Effect), effectId: effect,
            area: SkillsFor(player).IsArea(placed.Effect)).ForWeapon(offenseSnapshot?.WeaponLocal);
        bool attack = SkillsFor(player).IsAttack(placed.Effect);
        int burningMorePct = GolemStat(placed.Own, Stat.FlamethrowerTrapDamagePlusPctFinalVsBurningEnemies);
        int morePerCurse = GolemStat(placed.Own, Stat.ActiveSkillHitDamagePlusPctFinalPerCurseOnTarget);
        int killingBlowImpale = placed.Own.GetValueOrDefault(Stat.ApplyEnemyImpaleDamageToNearbyEnemiesOnKillingBlowPctChance);
        var secondaryImpale = killingBlowImpale > 0
            ? WithRingImpaleDuration(ImpaleStats.FromSecondaryHit(playerStats, placed.Own), playerStats) : default;
        bool skillImpale = attack || spellImpale;
        var skillImpaleNormal = skillImpale
            ? WithRingImpaleDuration(ImpaleStats.From(playerStats, Stats, attack, placed.Own, offenseSnapshot?.WeaponLocal), playerStats) : default;
        var skillImpaleCritical = skillImpale
            ? WithRingImpaleDuration(ImpaleStats.From(playerStats, Stats, attack, placed.Own, offenseSnapshot?.WeaponLocal, critical: true), playerStats) : default;
        (int Chance, int? VsBlinded, GroundCritical? VsGround) CriticalChances(int extra) => (
            SupportedCriticalChanceFor(player, placed.Skill, release: true, extra),
            SupportedCriticalChanceVsBlinded(player, placed.Skill, release: true, weaponCritical: null, extraIncrease: extra, extraBaseCrit: 0),
            SupportedCriticalChanceVsGround(player, placed.Skill, release: true, weaponCritical: null, extraIncrease: extra, extraBaseCrit: 0));
        var normalCritical = currentSkill ? CriticalChances(extraCriticalIncrease) : default;
        int multiplier = currentSkill ? ActorScale.Saturate((long)SupportedCriticalMultiplier(player, placed.Skill) + extraCriticalMultiplier) : 100;
        var criticalRoll = currentSkill ? sharedCritical ?? new SkillCriticalRoll(CriticalExtraRollsFor(player, owner, placed.Own)) : null;
        bool Critical(uint id, SpawnedMonster monster, out bool twiceCritical)
        {
            twiceCritical = false;
            if (!currentSkill || !CanCritTarget(monster, owner, now)) return false;
            int chance = TargetStateCriticalChance(player, monster,
                CriticalChanceOn(player, id, normalCritical.Chance, normalCritical.VsBlinded, normalCritical.VsGround,
                    applyTargetStateFactors: false),
                owner, placed.Own, spell, includeFullLifeIncrease: true, at: now, targetId: id,
                melee: !spell && SkillsFor(player).IsMelee(placed.Effect));
            return RollCriticalStrikeCore(player, chance, out twiceCritical, placed.Own, attack, spell,
                criticalRoll, owner, forced: false, random: null);
        }
        bool hexblast = hexblastTarget.HasValue;
        bool shockConduit = ConsumesConduitShock(effect);
        int perChill = GolemStat(placed.Own, Stat.FrostblinkDamagePlusPctFinalPer5PctChillEffectOnTarget);
        bool removeChillOnHit = GolemStat(placed.Own, Stat.RemoveChillOnEnemyWhenYouHit) != 0;
        bool reap = IsReap(effect);
        var bloodDebuff = spell && IsBloodSpell(effect)
            ? CaptureBloodSpell(player, placed.Skill, reap, playerStats, placed.Own,
                reap ? damageMore * BloodChargeDamageMore(player, placed.Own.GetValueOrDefault) : damageMore,
                now, mine: placed.Mine)
            : null;
        int conduitHitPct = shockConduit ? placed.Own.GetValueOrDefault(Stat.EnergyReleaseDamagePlusPctFinalPer5PctIncreasedDamageTakenFromShockOnTarget) : 0;
        bool fireTrap = effect is "FireTrap" or "FireTrapAltX" or "VaalFireTrap";
        int flameSurgeBurningMore = effect == "FlameSurge"
            ? GolemStat(placed.Own, Stat.FlameWhipDamagePlusPctFinalVsBurningEnemies) : 0;
        int flameSurgeExistingIgnite = effect == "FlameSurge"
            ? GolemStat(placed.Own, Stat.FlameSurgeIgniteDamageAsBurningGroundDamagePct) : 0;
        int flameSurgeNewIgnite = effect == "FlameSurgeAltX"
            ? GolemStat(placed.Own, Stat.FlameSurgeBurningGroundOnIgniteDamagePct) : 0;
        bool targetedSpell = spatialSpell || fireTrap || effect is "IceTrap" or "IceTrapAltX" || hexblast || arcSplit is not null || shockNova is not null
            || cascade is not null || ruinSession is not null;
        bool resolveHit = targetedSpell || placed.Own.GetValueOrDefault(Stat.HitsIgnoreAllEnemyMonsterResistances) != 0
            || placed.Own.GetValueOrDefault(Stat.HitsIgnoreEnemyMonsterPhysicalDamageReduction) != 0;
        resolveHit |= attack && offenseSnapshot?.WeaponLocal?.GetValueOrDefault(Stat.LocalTreatTreatEnemyChaosResistancesAsNegatedOnHit) > 0;
        var mods = resolveHit ? HitResistMods(playerStats, placed.Own, offenseSnapshot?.WeaponLocal) : default;
        var penetration = targetedSpell
            ? WithLowManaLightningPenetration(player, playerStats, placed.Own, Penetration.Of(playerStats, Stats, attack, placed.Own))
            : new Penetration.PerType { FireVsBlinded = ActorScale.Saturate((long)owner.GetValueOrDefault(Stat.ReduceEnemyFireResistancePctVsBlindedEnemies)
                + placed.Own.GetValueOrDefault(Stat.ReduceEnemyFireResistancePctVsBlindedEnemies)) };
        penetration = WithPlacedPenetration(penetration, playerStats, placed.Own, placed.Mine);
        int arcRolls = arcSplit is null ? 0 : ArcExtraRolls(player, ArcSurgingEffect, playerStats);
        var skillRolls = hitRolls.WithSkillLuck(arcRolls);
        bool hexblastSplash = false;
        PlacedSkills.DamageProfile? normalProfile = null, blindedProfile = null;
        var placedSpider = offenseSnapshot?.Spider is { } baseSpider
            ? (baseChaos > 0 || extraDamageIncreased != 0
                ? baseSpider with
                {
                    Raw = baseChaos > 0 ? baseSpider.Raw.Add(DamageType.Chaos, new(baseChaos, baseChaos)) : baseSpider.Raw,
                    ExtraIncreased = baseSpider.ExtraIncreased + extraDamageIncreased,
                }
                : baseSpider)
            : null;
        var nearby = selected ?? player.Area.MonstersNear(centre, radius).ToArray();
        var victims = hexblastTarget is { } primary ? nearby.Where(p => p.Key != primary.Key).Prepend(primary) : nearby;
        foreach (var (id, m) in victims)
        {
            if (m is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false }
                || bearTarget is uint bear && bear != id || MonsterAsleep(player, id)
                || Dist(m.Walk.Position(now), centre) > radius + (includeTargetSize ? LivingCollision.Size(m) - targetSizeInset : 0)
                || hexblast && (m.WorldHidden || !hexblastSplash && id != hexblastTarget!.Value.Key)
                || arcSplit is not null && !arcSplit.Targets.Contains(id)
                || shockNova is { } release && (m.WorldHidden || !release.Pulse.OutsideInnerRadius(m.Walk.Position(now)))
                || (cascade is not null || ruinSession is not null) && m.WorldHidden
                || targetFilter is not null && (m.WorldHidden || !targetFilter(id, m.Walk.Position(now)))
                || (spatialSpell || fireTrap) && m.WorldHidden
                || !player.Area.Monsters.TryGetValue(id, out var current) || !ReferenceEquals(current, m)) continue;
            double conduitShock = shockConduit ? m.Ailments.Magnitude(ConduitShock, now) : 0;
            if (shockConduit && (conduitShock <= 0 || !ConduitTarget(player, id, m))) continue;
            bool checksBlock = arcSplit is not null || shockNova is not null || cascade is not null
                || ruinSession is not null || spatialSpell || fireTrap;
            int blockedPct = checksBlock && MonsterBlocks(m, AreaRng(player), spell: true, now, placed.Own, owner, player.Id)
                ? MonsterBlockedDamagePct(m) : -1;
            if (blockedPct == 0) continue;
            bool blinded = Blinded(player, id, now);
            var profile = offenseSnapshot is { } captured
                ? blinded
                    ? (blindedProfile ??= extraDamageIncreased != 0 && captured.RecomputeProfile is { } recomputeBlinded
                        ? recomputeBlinded(true, baseChaos, extraDamageIncreased)
                        : baseChaos > 0 && captured.BlindedWithBaseChaos is { } blindedChaos
                            ? blindedChaos(baseChaos) : captured.Blinded)
                    : (normalProfile ??= extraDamageIncreased != 0 && captured.RecomputeProfile is { } recomputeNormal
                        ? recomputeNormal(false, baseChaos, extraDamageIncreased)
                        : baseChaos > 0 && captured.NormalWithBaseChaos is { } normalChaos
                            ? normalChaos(baseChaos) : captured.Normal)
                : new PlacedSkills.DamageProfile(placed.Damage, MonsterIgnites.Settings.None,
                    MonsterIgnites.Settings.None, MonsterPoisons.Settings.None);
            var addedPhysical = PoachersAddedPhysical(m, now);
            if (placedSpider is { } spider && (spider.HasTargetConditions || !addedPhysical.IsZero))
            {
                var tsSnapshot = TargetStateSnapshotLocked(player, id, m, now, blinded: blinded);
                var tsContext = new TargetStateContext(
                    Spell: !spider.Attack && !spider.Secondary,
                    Secondary: spider.Secondary,
                    Melee: spider.Melee,
                    Projectile: spider.Projectile,
                    Bow: spider.Bow,
                    HasWeapon: spider.Local is not null,
                    EffectId: effect)
                {
                    UsesShield = SkillsFor(player).RequiresShield(placed.Effect),
                };
                var tsEffects = TargetStateModifiers.Evaluate(in tsSnapshot, tsContext, spider.Stats, null, spider.Local);
                // The target-state path rebuilds the hit from the frozen spider source, so it must carry the same
                // extra raw Chaos the ordinary profile adds for Dark Bargain (added before conversion/scaling).
                var effectiveSpider = baseChaos > 0
                    ? spider with { Raw = spider.Raw.Add(DamageType.Chaos, new(baseChaos, baseChaos)) }
                    : spider;
                profile = SpiderDamageProfile(effectiveSpider, m.SpiderWebs.Count(now), blinded,
                    m.Ignites.IgnitedAt(now), m.Bleeds.IgnitedAt(now), EnemyOnLowLife(m), EnemyMaimed(m, now),
                    spider.Melee && TargetAccuracy.InCloseRange(Dist(centre, m.Walk.Position(now))),
                    ContactDamage(player, m, now, spider.Stats) with { AddedPhysical = addedPhysical },
                    evaluatedEffects: tsEffects, random: AreaRng(player));
            }
            double targetMore = burningMorePct != 0 && BurningTarget(player, m, now)
                ? Math.Max(0, 1 + burningMorePct / 100d) : 1;
            var rolled = skillRolls.RollBeforeDamageMultiplier(profile.Hit.Scale(hitMore), AreaRng(player));
            if (fireTrap) rolled = GameEvents.WithOutgoingDamage(player, owner, m, rolled);
            rolled = WithConditionalSupportDamageLocked(player, placed.Own, !spell, m, rolled, now);
            if (flameSurgeBurningMore != 0 && BurningTarget(player, m, now))
                rolled = rolled.Scale(Math.Max(0, 1 + flameSurgeBurningMore / 100d));
            if (targetMore != 1) rolled = rolled.Scale(targetMore);
            if (morePerCurse != 0 && m.HasCurses)
            {
                int curses = TargetStateSnapshot.CountActiveCurses(m, now);
                if (curses > 0) rolled = rolled.Scale(Math.Max(0, 1 + morePerCurse * (long)curses / 100d));
            }
            if (shockConduit) rolled = rolled.Scale(ConduitHitMore(conduitShock, conduitHitPct));
            var hex = hexblast ? HexblastHex(m, now) : null;
            if (hex is not null)
                rolled = rolled.Scale(Math.Max(0, 1 + GolemStat(placed.Own, Stat.HexblastHitDamagePlusPctFinalIfHexed) / 100d));
            DamagePacket mitigated;
            int damage;
            bool critical = Critical(id, m, out bool twiceCritical);
            rolled = hitRolls.Against(m, now).ForCriticalStrike(critical, owner, placed.Own).ApplyDamageMultiplier(rolled, AreaRng(player));
            rolled = HitRollModifiers.ApplyStrikeDamage(rolled, critical, owner);
            HitTakenRules takenRules;
            if (resolveHit)
            {
                (damage, _, mitigated, takenRules) = ResolveMonsterHit(m, rolled, critical, attack, now, mods,
                    PenetrationAgainst(player, id, now, penetration),
                    hitRolls.InvertsResistance(AreaRng(player)), AreaRng(player), trapOrMine: true,
                    overwhelmPhysicalReduction: TargetStateModifiers.OverwhelmPhysicalPct(owner, placed.Own, offenseSnapshot?.WeaponLocal, attack),
                    cannotSuppress: TargetStateModifiers.CannotSuppressSpell(m, now, player.Id, owner, placed.Own),
                    spell: fireTrap ? spell : null);
            }
            else
            {
                mitigated = MitigateMonsterHit(m, rolled, now, PenetrationAgainst(player, id, now, penetration), cannotPenetrateOrIgnore:
                    Math.Max(GolemStat(owner, Stat.CannotPenetrateOrIgnoreElementalResistances),
                        GolemStat(placed.Own, Stat.CannotPenetrateOrIgnoreElementalResistances)),
                    elementalUsesLowestResistance: playerStats.GetValueOrDefault(Stat.ElementalDamageResistedByLowestElementalResistance) != 0,
                    invertElemental: hitRolls.InvertsResistance(AreaRng(player)));
                int overwhelmPhys = TargetStateModifiers.OverwhelmPhysicalPct(owner, placed.Own, offenseSnapshot?.WeaponLocal, attack);
                bool cannotSuppress = TargetStateModifiers.CannotSuppressSpell(m, now, player.Id, owner, placed.Own);
                damage = MonsterTakesMitigatedCore(m, mitigated, spell, now, BearTrapDamageTaken(m, now),
                    ignorePhysicalReduction: false, AreaRng(player), overwhelmPhysicalReduction: overwhelmPhys, cannotSuppress: cannotSuppress);
                takenRules = new(BearTrapDamageTaken(m, now), 0, false, overwhelmPhys);
            }
            int hitMultiplier = critical ? CriticalMultiplierOn(m, multiplier, now, owner, placed.Own, player, offenseSnapshot?.WeaponLocal) : 100;
            int criticalDamageMultiplier = BifurcatedCriticalMultiplier(hitMultiplier, twiceCritical);
            if (critical) damage = DamageModel.CriticalDamage(damage, criticalDamageMultiplier);
            if (perChill > 0)
            {
                double chill = m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now);
                if (chill >= 5) damage = (int)Math.Floor(damage * (1 + Math.Floor(chill / 5d) * perChill / 100d));
            }
            int chaosDamage = MonsterHitChaosDamage(m, mitigated, spell, now, damage, takenRules);
            var cull = (fireTrap ? Cull.Of(null, placed.Own, critical, spell) with { RecoverLifePct = 0 } : default)
                with { OnlyKillsFrozen = owner.GetValueOrDefault(Stat.HitsCanOnlyKillFrozenEnemies) > 0 };
            if (blockedPct > 0)
            {
                ApplyMonsterBlockedDamageLocked(player, m, blockedPct, damage, chaosDamage, now, allyAt: centre,
                    cannotKill: cull.PreventsKill(m, now), byMinion: true, skillStats: placed.Own);
                continue;
            }
            if (placed.Mine && placed.Own.GetValueOrDefault(Stat.DamageCannotBeReflectedOrLeechIfUsedByOtherObject) == 0)
                LeechPlacedMineHitLocked(player, m, mitigated, spell, damage, now, owner, critical, rules: takenRules);
            int directDamage = damage;
            var impale = skillImpale ? (critical ? skillImpaleCritical : skillImpaleNormal) : secondaryImpale;
            if (impale.Chance > 0 || m.Impale.Stacks > 0)
            {
                int physicalMultiplier = spellImpale ? criticalDamageMultiplier : critical ? multiplier : 100;
                double physical = rolled[DamageType.Physical].Min * Math.Max(0, physicalMultiplier) / 100d;
                damage = ApplyPlayerImpaleContact(player, m, damage, physical, now, now, impale, AreaRng(player)).Damage;
            }
            uint lifeBefore = m.Life;
            double igniteMore = fireTrap && m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0
                ? Math.Max(0, 1 + placed.Own.GetValueOrDefault(Stat.SupportHypothermiaDamagePlusPctVsChilledEnemiesFinal) / 100d) : 1;
            double flameSurgeGroundDps = flameSurgeExistingIgnite > 0
                ? m.Ignites.PerSecond(now) * flameSurgeExistingIgnite / 100d : 0;
            if (ApplyTypedMonsterHitLocked(player, m, damage, chaosDamage, allyAt: centre, cull: cull,
                critical: critical, breakdown: mitigated, impaleBonus: damage - directDamage) is not { } hit) continue;
            if (flameSurgeGroundDps > 0)
                ProjectilesFor(player).PlaceFlameSurgeGround(m, placed.Effect, combusting: false, now,
                    flameSurgeGroundDps, placed.Own, playerStats, proxy: true);
            if (bloodDebuff is not null) ApplyBloodSpellLocked(player.Area, id, m, bloodDebuff, now);
            if (ElementalOverloadCritLocked(player, placed.Skill, SkillsFor(player).EffectId(placed.Effect), owner, critical)
                is { } overload)
                ProjectilesFor(player).Packet(overload);
            onHit?.Invoke(id);
            if (hit.Life == 0)
                ReflectKillingBlowImpalesLocked(player, m, killingBlowImpale, now, playerStats, playerKill: false);
            if (hit.StageStarts) { CommitBossStage(player, id, m, now); hit = hit with { StageStarts = false }; }
            OwnedKillLocked(m, hit.Life);
            double targetAilmentMore = ailmentMore * targetMore;
            if (hex is not null)
                targetAilmentMore *= Math.Max(0, 1 + GolemStat(placed.Own, Stat.HexblastAilmentDamagePlusPctFinalIfHexed) / 100d);
            var poison = RepeatAilment(profile.Poison with { PlacedChance = ActorScale.Saturate(
                (long)playerStats.GetValueOrDefault(Stat.TrapsAndMinesPctChanceToPoison)
                + placed.Own.GetValueOrDefault(Stat.TrapsAndMinesPctChanceToPoison)) }, targetAilmentMore);
            AilmentsOnHitLocked(player, id, m, mitigated, spell, critical, hitMultiplier, playerStats, placed.Own, now,
                AreaRng(player), attackGains: default, projectileDamage: false, projectileFreezeChance: 0,
                sourceEffect: placed.Effect, poison: poison, sourceSkill: placed.Skill,
                blind: BlindHitInput.Capture(playerStats, placed.Own, offenseSnapshot?.WeaponLocal),
                playerHit: false, weaponWitherChance: weaponWither,
                hitOrigin: cascade?.Pulse.HitOrigin(m.Walk.Position(now), placed.At),
                attackerSize: cascade is null ? LivingCollision.PlayerSize : 0, attackerHasReversedStat: cascade is null,
                extraShockChance: shockNova?.Pulse.ExtraShockChance ?? 0, cascadeBurst: cascade?.Pulse.Burst ?? CascadeBurst.None,
                decay: new(placed.Mine ? DecayActor.Mine : DecayActor.Trap),
                who: placed.Mine ? CombatActors.Mine : CombatActors.Trap);
            if (removeChillOnHit && m.Ailments.RemoveActive(MonsterElementalAilments.Kind.Chill, now))
                EndGlacialCageChills(m, now);
            if (shockConduit) m.Ailments.RemoveActive(ConduitShock, now);
            if (!m.Dead && profile.Ignite.Max > 0)
            {
                var ignite = RepeatAilment(profile.Ignite, targetAilmentMore * igniteMore);
                if (IgniteOnHitLocked(player, id, m, ignite, critical, now, default, out double igniteDps,
                        playerIgnite: false) is { } ignitePackets)
                {
                    foreach (var packet in ignitePackets)
                        player.Minions.OutputQueue.Add(new(packet, "trap/mine ignite", id, m));
                    if (!m.Dead && flameSurgeNewIgnite > 0)
                        ProjectilesFor(player).PlaceFlameSurgeGround(m, placed.Effect, combusting: true, now,
                            igniteDps * flameSurgeNewIgnite / 100d, placed.Own, playerStats, proxy: true);
                }
            }
            bool physicalBleedHit = rolled[DamageType.Physical].Max > 0;
            if (!m.Dead && !spell && (physicalBleedHit || CanAggravateBleed(profile.Bleed, m, now)))
            {
                var bleed = RepeatAilment(profile.Bleed, targetAilmentMore);
                foreach (var packet in BleedOnHitLocked(player, id, m, bleed, critical, now, reflect: false,
                    playerOwned: false, physicalHit: physicalBleedHit, attackHit: true) ?? [])
                    player.Minions.OutputQueue.Add(new(packet, "trap/mine bleed", id, m));
            }
            if (hex is not null && id == hexblastTarget!.Value.Key)
            {
                hexblastSplash = true;
                TryConsumeHexblastHex(player, id, m, hex, playerStats, placed.Own, now);
            }
            if (arcSplit is not null)
                WriteSpellProxyHit(arcSplit.Session, placed.Id, 0xffff, id, m,
                    id == arcSplit.Primary ? placed.At : centre, now, mitigated, damage, critical, hit.Life);
            else if ((shockNova?.Session ?? cascade?.Session ?? ruinSession) is { } areaSession)
                WriteSpellProxyHit(areaSession, placed.Id, 0xffff, id, m, centre, now, mitigated, damage, critical, hit.Life);
            StunHit? stun = fireTrap ? OwnerStun(player, placed.Effect, m, damage, mitigated, melee: false,
                spell, critical, playerStats, placed.Own, lifeBefore, localStunReduction: 0) with { Owner = null } : null;
            CommitAcceptedHitLocked(player, id, m, hit, damage, now, arcSplit is null ? "trap/mine" : "placed Arc", playerKill: false,
                skill: placed.Own, stun: stun, killerId: placed.Id);
            if (hit.Life == 0 && m.Hostile)
                ReleasePlacedAnnihilationLocked(player, id, m, placed, playerStats, now);
            if (bearTarget is not null)
                BearTrapOnHitLocked(m, damage, now, n => GolemStat(playerStats, n), n => GolemStat(placed.Own, n));
        }
        if (GolemStat(placed.Own, Stat.BaseFireDamageToDealPerMinute) > 0)
        {
            int Get(uint n) => GolemStat(placed.Own, n) + GolemStat(playerStats, n);
            double increased = new[] { Stat.DamagePlusPct, Stat.OnWeaponGlobalDamagePlusPct, Stat.FireDamagePlusPct, Stat.ElementalDamagePlusPct, Stat.DamageOverTimePlusPct,
                Stat.FireDamageOverTimePlusPct, Stat.BurnDamagePlusPct, Stat.AreaDamagePlusPct }.Sum(Get);
            increased += (double)Get(placed.Mine ? Stat.MineDamagePlusPct : Stat.TrapDamagePlusPct) + Get(Stat.TrapOrMineDamagePlusPct);
            bool spellDamageApplies = Get(Stat.SpellDamageModifiersApplyToSkillDot) != 0;
            if (spellDamageApplies) increased += DamageStats.SpellIncrease(Get);
            double groundMore = new[] { "damage_+%_final", "fire_damage_+%_final", "elemental_damage_+%_final",
                "damage_over_time_+%_final", "trap_damage_+%_final", "area_damage_+%_final" }
                .Aggregate(DamageStats.ElementalMore(Get(Stat.CombinedElementalDamagePlusPctFinal)),
                    (factor, n) => factor * Math.Max(0, 1 + Get(Stat.Of(n)) / 100d));
            groundMore *= Math.Max(0, 1 + GolemStat(placed.Own, Stat.UniqueRingSupportEffectDamagePlusPctFinal) / 100d);
            foreach (uint stat in FireGroundMore)
                groundMore *= Math.Max(0, 1 + GolemStat(placed.Own, stat) / 100d);
            groundMore *= Math.Max(0, 1 + Get(Stat.SupportTrapAndMineDamagePlusPctFinal) / 100d);
            if (spellDamageApplies)
            {
                int SpellStat(uint key) => effect == "FireTrap" && !placed.Mine && key == Stat.RighteousFireSpellDamagePlusPctFinal
                    ? owner.GetValueOrDefault(key) : Get(key);
                groundMore *= PlayerHitDamage.SpellDamageMore(SpellStat, DamageTypeHistory.Fire);
            }
            double dps = Get(Stat.BaseFireDamageToDealPerMinute) / 60d * Math.Max(0, 1 + increased / 100d)
                * Math.Max(0, 1 + (Get(Stat.DotMultiplierPlus) + Get(Stat.FireDotMultiplierPlus)) / 100d) * groundMore * skitterMore * damageMore
                * Game.SupportedDotMore(DamageType.Fire, Get, lifetap: false);
            if (fireTrap) dps *= LifetapDamageOverTimeMore(player, now, placed.Own.GetValueOrDefault);
            var damage = new SkillDamageContext(SkillHitKind.Spell, placed.Offense?.Caster ?? TotemCasterStats(playerStats))
                .OverTime(new(DamageType.Fire, dps, 1));
            int baseDuration = Get(Stat.BaseSkillEffectDuration);
            double seconds = SkillDurationModifiers.Seconds(baseDuration > 0 ? baseDuration : 1750,
                n => GolemStat(playerStats, n), n => GolemStat(placed.Own, n), DurationKinds(player, placed.Effect));
            var ground = new PlacedSkills.Ground(placed.Id, placed.Skill, placed.At, radius, damage.DamagePerSecond, now + seconds, now);
            player.Placed.Grounds.Add(ground);
            if (damage.DamagePerSecond > 0 && radius > 0 && seconds > 0)
                ProjectilesFor(player).AddPlacedBurningGround(ground);
        }
    }

    // Charged Traps: a trap an enemy set off may grant a Frenzy and a Power Charge. Charged Mines: so may a mine
    // detonated with an enemy in its target range (the 60 cells its skill aims within).
    static void PlacedChargesLocked(Player player, PlacedSkills.Placed placed, bool enemyTriggered)
    {
        if (!enemyTriggered) return;
        var character = CharacterPlayerStats(player);
        foreach (var (type, stat) in new[] {
            (ChargeType.Frenzy, placed.Mine ? Stat.Of("%_chance_to_gain_frenzy_charge_on_mine_detonated_targeting_an_enemy")
                : Stat.Of("%_chance_to_gain_frenzy_charge_on_trap_triggered_by_an_enemy")),
            (ChargeType.Power, placed.Mine ? Stat.Of("%_chance_to_gain_power_charge_on_mine_detonated_targeting_an_enemy")
                : Stat.Of("%_chance_to_gain_power_charge_on_trap_triggered_by_an_enemy")) })
        {
            long chance = (long)GolemStat(placed.Own, stat) + GolemStat(character, stat);
            if (chance > 0 && AreaRng(player).Next(100) < chance)
                ChargesOf(player).Enqueue(new ChargeEvent.Grant(type, 1, placed.Mine ? "Charged Mines" : "Charged Traps"));
        }
    }

    static void PlacedGroundRecordsLocked(Player player, double now, WorldRecordBuilder bytes)
    {
        var grounds = player.Placed.Grounds;
        for (int i = grounds.Count - 1; i >= 0; i--)
        {
            var ground = grounds[i];
            if (now < ground.Until && player.PlayerLife > 0) continue;
            ground.Cancelled = now < ground.Until;
            grounds.RemoveAt(i);
            if (!player.Placed.All.ContainsKey(ground.Object) && !grounds.Any(g => g.Object == ground.Object))
                bytes.Remove(ground.Object);
        }
    }

    static (int X, int Y)? SkitterApproachCell(Player player, GolemState.Golem bot, (int X, int Y) target, int maxRadius = 8)
    {
        int size = Math.Max(0, LivingCollision.Size(bot.Monster));
        bool Clear(int x, int y) => player.Layout.WalkableFor(x, y, size) && !player.Barrier.Contains((x, y));
        if (Clear(target.X, target.Y)) return target;
        int maxX = player.Layout.GridW - 1, maxY = player.Layout.GridH - 1;
        (int X, int Y)? best = null;
        int bestDistSq = int.MaxValue;
        int maxDistSq = maxRadius * maxRadius;
        for (int r = 1; r <= maxRadius; r++)
        {
            for (int dy = -r; dy <= r; dy++)
            {
                int y = target.Y + dy;
                if (y < 0 || y > maxY) continue;
                for (int dx = -r; dx <= r; dx++)
                {
                    if (Math.Abs(dx) != r && Math.Abs(dy) != r) continue;
                    int x = target.X + dx;
                    if (x < 0 || x > maxX) continue;
                    int d2 = dx * dx + dy * dy;
                    if (d2 > maxDistSq || d2 >= bestDistSq) continue;
                    if (Clear(x, y)) { best = (x, y); bestDistSq = d2; }
                }
            }
            if (best is not null && r * r >= bestDistSq) break;
        }
        return best;
    }

    static async Task PlacedSkillsTick(Player player, double now)
    {
        if (player.Placed.All.Count == 0 && player.Placed.Grounds.Count == 0 && player.Placed.Leaving.Count == 0) return;
        var area = player.Area;
        List<PlacedTrapBirth>? nestedBirths = null;
        await SendWorldBatch(player, [], admission =>
        {
            using (ProjectileMutation(player))
            {
                if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused) return null;
                var bytes = new WorldRecordBuilder(player, admission);
                var playerAt = player.Walk.Position(now);
                DetonateMinesWhileMovingLocked(player, now, playerAt);
                var pending = player.Placed.All.Values.ToArray();
                Queue<PlacedSkills.Placed>? chained = null;
                for (int index = 0; index < pending.Length || chained is { Count: > 0 }; index++)
                {
                    var placed = index < pending.Length ? pending[index] : chained!.Dequeue();
                    // A mine re-armed in this tick keeps its id, but is another object.
                    if (!player.Placed.All.TryGetValue(placed.Id, out var live) || !ReferenceEquals(live, placed)) continue;
                    if (player.Connection.LockstepClient && !player.Connection.WorldOutput.PublishedObject(placed.Id).IsReady) continue;
                    // A trap goes off when its duration ends (seen on the official client 2026-11-19); a mine is removed.
                    // Conversion Trap and the original Bear Trap expire without triggering.
                    bool expired = now >= placed.Until;
                    if (player.PlayerLife == 0 || expired && (placed.Mine
                        || TrapSkipsTimeoutExplosion(placed.Own, SkillsFor(player).EffectId(placed.Effect))))
                    { RemovePlacedLocked(player, placed, bytes); continue; }
                    LandPlacedRecordsLocked(player, placed, now, bytes);
                    if (now < placed.Armed || now < placed.TrapRearmAt) continue;
                    string? effect = SkillsFor(player).EffectId(placed.Effect);
                    if (placed.Mine && (placed.Landed || now >= placed.LandAt) && IsPyroclastMine(effect))
                        KeepEnemyMineAura(player, placed, pyroclast: true);
                    if (placed.Mine && !MineCanDetonateFrom(placed, playerAt, now))
                    {
                        if (now >= placed.DetonateAt) placed.DetonateAt = double.PositiveInfinity;
                        continue;
                    }

                    bool skitter = false;
                    bool chainTriggered = !placed.Mine && now >= placed.DetonateAt;
                    bool mineScheduled = placed.Mine && double.IsFinite(placed.DetonateAt);
                    if (!chainTriggered && !mineScheduled && !placed.SkitterTriggered
                        && (placed.Landed || now >= placed.LandAt) && Dist(placed.At, playerAt) <= 100)
                    {
                        var bot = player.Reservations.Fighters.Values
                            .Where(g => g.Definition.Kind.StartsWith("Skitter", StringComparison.Ordinal)
                                && !g.Monster.Dead && g.Monster.Life > 0 && now >= g.NextOrb)
                            .MinBy(g => Dist(g.Monster.Walk.Position(now), placed.At));
                        if (bot is not null && SkitterPlacedHasTarget(player, placed, now))
                        {
                            if (Dist(bot.Monster.Walk.Position(now), placed.At) > 8)
                            {
                                if (now >= bot.NextMove && SkitterApproachCell(player, bot, placed.At) is { } goal)
                                    GolemMoveLocked(player, bot, goal, now);
                            }
                            else { skitter = true; bot.NextOrb = now + 3; }
                        }
                    }
                    bool conversion = !placed.Mine && effect == "ConversionTrap";
                    bool targetedTrap = !placed.Mine && (ArcProxyEffect(effect) || IsHexblastEffect(effect)
                        || LightningTrapEffect(effect) || effect == "ShockNovaAltX" || GlacialCascadeEffect(effect)
                        || IsPurifyingFlame(effect) || IsWaveOfConviction(effect) || IsGroundBladeBlast(effect)
                        || IsCracklingLance(effect) || effect == ManabondEffect);
                    var trigger = conversion ? ConversionTrapTarget(player, placed, now)
                        : targetedTrap ? PlacedSpellTarget(player, placed.At, placed.TriggerRadius, now) : default;
                    bool nearby = !placed.Mine && placed.EnemiesCanTrigger && (conversion || targetedTrap ? trigger.Value is not null
                        : PlacedHostileNear(player, placed, placed.TriggerRadius, now));
                    if (!skitter && !nearby && !expired && now < placed.DetonateAt) continue;
                    var releasePlaced = placed.Mine && !placed.Landed && now < placed.LandAt
                        ? WithPlacedDistiller(placed, placed with { At = PlacedPosition(placed, now) }) : placed;
                    // PoE treats a trap activated by your Skitterbots as triggered by an enemy for its
                    // "trap triggered by an enemy" effects (Charged Traps, trap masteries, Slavedriver's Hand,
                    // Arcane Pyrotechnics, Vixen's Entrapment, ...). It is still not a player detonation.
                    bool triggeredByEnemy = !placed.Mine && !chainTriggered && !expired && (nearby || skitter);
                    bool enemyForCharges = placed.Mine
                        ? GolemStat(placed.Own, Stat.SupportLocusMineMinesAlwaysTargetYourLocation) == 0
                            && player.Area.MonstersNear(releasePlaced.At, 60).Any(m => ArcProxyTarget(player, m.Key, m.Value)
                                && Dist(m.Value.Walk.Position(now), releasePlaced.At) <= 60)
                        : triggeredByEnemy;
                    // Scheduling, an unarmed mine, a retired placement and a Skitterbot's detonation are not a
                    // player detonation. Record only this accepted player-chain trigger, even without a hit target.
                    bool chainDetonation = placed.Mine && !skitter;
                    if (chainDetonation)
                    {
                        if (GolemStat(placed.Own, Stat.DisableMineDetonationCascade) == 0)
                        {
                            player.Placed.TriggeredInChain = placed.Chain + 1;
                            if (ContinueMineSequence(player, placed, now, playerAt) is { } next && next.DetonateAt <= now)
                                (chained ??= new()).Enqueue(next);
                        }
                        player.RecentEvents.RecordAmount(StatConditions.DetonatedMine, now);
                    }
                    else if (placed.Mine) placed.Chain = 0;
                    else
                    {
                        player.RecentEvents.RecordAmount(TriggeredTrapEvent, now);
                        int chainRadius = PlayerStat(player, Stat.NearbyTrapsWithinXUnitsAlsoTriggerOnTriggeringTrap);
                        if (chainRadius > 0)
                            foreach (var other in player.Placed.All.Values)
                            {
                                if (other.Id == placed.Id || other.Mine || now < other.LandAt || now < other.Armed
                                    || now < other.TrapRearmAt || now >= other.Until || now >= other.DetonateAt
                                    || Dist(placed.At, other.At) > chainRadius)
                                    continue;
                                if (player.Connection.LockstepClient && !player.Connection.WorldOutput.PublishedObject(other.Id).IsReady)
                                    continue;
                                other.DetonateAt = now;
                                (chained ??= new()).Enqueue(other);
                            }
                    }
                    var ownerStats = placed.Mine ? null : PlayerStatValues(player);
                    if (triggeredByEnemy && ownerStats is not null)
                    {
                        if (ownerStats.GetValueOrDefault(Stat.ApplyHexOnEnemyThatTriggersTraps) > 0
                            && (trigger.Value ?? PlacedSpellTarget(player, placed.At, placed.TriggerRadius, now).Value) is { } enemy)
                            ApplyTrapTriggerHexesLocked(player, enemy, now, ownerStats);
                        if (ownerStats.GetValueOrDefault(Stat.PctChanceToGainRandomChargeOnTrapTriggeredByAnEnemy) is > 0 and var chance
                            && ChargeGains.Rolls(chance, AreaRng(player)))
                            ChargesOf(player).Enqueue(new ChargeEvent.Grant((ChargeType)AreaRng(player).Next(3), 1, "Slavedriver's Hand"));
                        if (ownerStats.GetValueOrDefault(Stat.PhasingPctFor3SecondsOnTrapTriggeredByAnEnemy) is > 0 and var phasingChance
                            && RandomRolls.Chance(phasingChance, 100, AreaRng(player)))
                        {
                            int trapMs = ownerStats.GetValueOrDefault(Stat.PhasingOnTrapTriggeredByAnEnemyMs);
                            double phasingSeconds = trapMs > 0 ? trapMs / 1000.0 : 3.0;
                            GainPhasing(player, phasingSeconds);
                        }
                    }
                    double warpDelay = 0;
                    if (placed.Mine && effect == SmokeMineEffect)
                        TriggerSmokeMine(player, PrepareInventionRelease(releasePlaced, now, bytes, out _, out _), now, bytes);
                    else if (conversion) TriggerConversionTrap(player, placed, trigger, now, bytes);
                    else PlacedDamageLocked(player, releasePlaced, now, trigger, bytes, ref warpDelay, ref nestedBirths);
                    PlacedChargesLocked(player, releasePlaced, enemyForCharges);
                    OnPlacedTriggerArcaneSurgeLocked(player, placed.Mine, placed.Mine ? enemyForCharges : triggeredByEnemy, now, ownerStats ?? PlayerStatValues(player));
                    // A repeated mine release keeps the original chain position and does not roll again.
                    // A Vaal proxy has one paid release. Do not award another detonation or rearm an empty device.
                    // A chance to detonate twice adds nothing to a mine that always detonates an additional time (poewiki, Tremor Rod:
                    // Efficient Explosives' chance "has no effect with Tremor Rod").
                    if (chainDetonation && placed.ExtraUses == 0 && !releasePlaced.VaalPayloadUsed
                        && GolemStat(placed.Own, Stat.MineCannotRearm) == 0 && RandomRolls.Chance(
                        PlayerStatValues(player).GetValueOrDefault(Stat.MinePctChanceToDetonateTwice), 100, AreaRng(player)))
                    {
                        player.RecentEvents.RecordAmount(StatConditions.DetonatedMine, now);
                        if (effect == SmokeMineEffect)
                            TriggerSmokeMine(player, PrepareInventionRelease(releasePlaced, now, bytes, out _, out _), now, bytes);
                        else PlacedDamageLocked(player, releasePlaced, now, trigger, bytes, ref warpDelay, ref nestedBirths);
                        PlacedChargesLocked(player, releasePlaced, enemyForCharges);
                    }
                    if (ownerStats is not null)
                    {
                        if (triggeredByEnemy && ownerStats.GetValueOrDefault(Stat.GainXEsOnTrapTriggeredByAnEnemy) is > 0 and var shield
                            && ownerStats.GetValueOrDefault(Stat.CannotRecoverEnergyShield) == 0
                            && ownerStats.GetValueOrDefault(Stat.NoEnergyShieldRecovery) == 0)
                        {
                            player.EnergyShield.Recover((uint)shield, EnergyShieldGainCeiling(player, ownerStats));
                            TrimLeechLocked(player);
                        }
                        if (triggeredByEnemy) MasteryMechanics.RecoverOnTrapTriggeredLocked(player, ownerStats);
                        TrapFogOfWarLocked(player, placed.At, now, ownerStats);
                    }
                    bool extraUse = chainDetonation && placed.ExtraUsesTaken < placed.ExtraUses;
                    // Tremor Rod: the mine uses its skill to the end (its cast time) and only then arms again.
                    double rearmSeconds = PlacedArmSeconds + warpDelay + (extraUse || skitter && placed.Mine ? SpellTimingFor(player, placed.Effect, placed.Skill)?.DurationSeconds ?? 0 : 0);
                    bool rearmMine = (skitter && placed.Mine || extraUse) && !releasePlaced.VaalPayloadUsed
                        && (warpDelay == 0 || now + rearmSeconds < placed.Until)
                        && GolemStat(placed.Own, Stat.MineCannotRearm) == 0;
                    double armedAt = 0;
                    bool rearmTrap = placed.TrapRepeatChance > 0 && !releasePlaced.VaalPayloadUsed
                        && placed.TrapRearmAt == 0 && !expired
                        && (armedAt = TrapRepeatReadyAt(placed, effect, now) + warpDelay) < placed.Until
                        && RandomRolls.Chance(placed.TrapRepeatChance, 100, AreaRng(player));
                    Console.WriteLine($"[gateway] placed skill 0x{placed.Id:x} {(skitter ? "Skitterbot" : nearby ? "proximity" : expired ? "duration" : "chain")} trigger; rearm={rearmMine || rearmTrap}");
                    if (rearmMine)
                    {
                        var rearming = WithPlacedDistiller(placed, placed with
                        {
                            Armed = now + rearmSeconds,
                            SkitterTriggered = placed.SkitterTriggered || skitter,
                            Rearmed = placed.Landed,
                            ExtraUsesTaken = placed.ExtraUsesTaken + (extraUse ? 1 : 0),
                            Chain = 0,
                            DetonateAt = double.PositiveInfinity,
                            Landed = false,
                        });
                        if (!placed.Landed && MineFlights.TryGetValue(placed, out var flight))
                            MineFlights.AddOrUpdate(rearming, flight);
                        player.Placed.All[placed.Id] = rearming;
                        RearmEnemyMineAura(player.Area, rearming);
                    }
                    else if (rearmTrap)
                    {
                        placed.TrapRearmAt = armedAt;
                        placed.Landed = false;
                        placed.DetonateAt = double.PositiveInfinity;
                        if (ServerTrace.Skills)
                            Console.WriteLine($"[gateway] trap 0x{placed.Id:x} rearming at t={armedAt:0.000} "
                                + $"after trigger at t={now:0.000}");
                    }
                    else RetirePlacedLocked(player, placed, now, bytes, warpDelay);
                }
                foreach (var leaving in player.Placed.Leaving.Where(l => now >= l.At || player.PlayerLife == 0).ToArray())
                {
                    bytes.Remove(leaving.Object);
                    player.Placed.Leaving.Remove(leaving);
                }
                if (player.Placed.Dirty) PlacedResourcesLocked(player);
                bool detonation = CanDetonateMines(player);
                if (detonation != player.Placed.DetonationPublished)
                {
                    bytes.World(player.Id, InstanceEntities.PlayerSkillsChange(player.Id, [], [], canDetonateMines: detonation));
                    RecordDetonationPublished(player, detonation);
                }
                PlacedGroundRecordsLocked(player, now, bytes);
                return bytes.Count > 0 ? bytes.Build() : null;
            }
        });
        if (nestedBirths is not { Count: > 0 } births) return;

        // Publish child births separately from mine activation and any old trap removals.
        bool Current(PlacedTrapBirth birth) => CurrentGameWork && !player.Closed && !player.LeavingArea
            && ReferenceEquals(area, player.Area) && player.Placed.All.ContainsKey(birth.Id);
        await SendWorldBatch(player, [], admission =>
        {
            var bytes = new WorldRecordBuilder(player, admission);
            var added = new List<MinionOwnershipChange>(births.Count);
            foreach (var birth in births)
            {
                if (!Current(birth)) continue;
                added.Add(new(birth.Id, player.Placed.All[birth.Id].Skill, TrapMinionType));
                bytes.Create(birth.Id, birth.Create);
                bytes.Presentation(birth.Id, InstanceProtocol.EnterWakeZone(birth.Id));
                if (!player.Connection.LockstepClient)
                    foreach (var record in PlacedThrowRecords(player, birth.Id, birth.From, birth.At,
                        Math.Max(0, birth.Land - AreaTime(player)))) bytes.Presentation(birth.Id, record);
            }
            if (added.Count == 0) return null;
            bool detonation = CanDetonateMines(player);
            bytes.World(player.Id, InstanceEntities.PlayerMinionsChange(player.Id, [.. added], detonation));
            RecordDetonationPublished(player, detonation);
            return bytes.Build();
        });
        if (player.Connection.LockstepClient)
            foreach (var birth in births)
            {
                if (!Current(birth)) continue;
                await SendWorldRecords(player, birth.Id, () => Current(birth)
                    ? [.. PlacedThrowRecords(player, birth.Id, birth.From, birth.At, Math.Max(0, birth.Land - AreaTime(player)))]
                    : null, "throw mine's trap after birth");
            }
    }

    internal static void EndAreaPlacedSkills(Player player)
    {
        GameArea area;
        HashSet<uint> retired;
        using (LevelUpdatesFor(player).Gate.EnterScope())
        {
            var state = player.Placed;
            if (state.All.Count == 0 && state.Leaving.Count == 0 && state.Grounds.Count == 0) return;
            area = player.Area;
            retired = new HashSet<uint>();
            foreach (var placed in state.All.Values)
            {
                RemoveEnemyMineAura(area, placed.Id);
                area.Buffs.Clear(placed.Id, TrarthanRuin, placed.Id);
                BladeTrapSpins.Remove(placed);
                SpectralTrapHands.Remove(placed);
                retired.Add(placed.Id);
            }
            foreach (var leaving in state.Leaving) retired.Add(leaving.Object);
            foreach (var ground in state.Grounds)
            {
                ground.Cancelled = true;
                retired.Add(ground.Object);
            }
            state.All.Clear();
            state.Leaving.Clear();
            state.Grounds.Clear();
            state.Dirty = true;
            RecordDetonationPublished(player, false);
            player.Minions.StatRevision++;
        }

        RetirePlacedObjects(player, area, retired);
    }

    /// <summary>Remove a snapshot of placed object IDs from the area and its join replay when their owner leaves.</summary>
    public static void RetirePlacedObjects(Player player, GameArea area, IReadOnlyCollection<uint> retired)
    {
        if (retired.Count == 0) return;
        static byte[] RemoveBytes(uint id)
        {
            var remove = InstanceProtocol.RemoveObject(id);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(remove.AsSpan(6), uint.MaxValue);
            return remove;
        }

        if (area.Owned)
        {
            foreach (uint id in retired)
                area.Delta.RemoveSharedObject(id, RemoveBytes(id), $"0x02bd area exit removes placed skill object 0x{id:x}");
            return;
        }

        // Purge AreaObjectRecords immediately (thread-safe) so returning/joining players never receive orphan traps or
        // mines whose Parent points at a left player instance.
        foreach (uint id in retired)
            area.Objects.RecordDirect(id, RemoveBytes(id), AreaDelta.Kind.Remove, player);
        if (area.Driven)
            area.Defer(a =>
            {
                foreach (uint id in retired)
                    a.Delta.RemoveSharedObject(id, RemoveBytes(id), $"0x02bd area exit removes placed skill object 0x{id:x}");
            });
    }
}
