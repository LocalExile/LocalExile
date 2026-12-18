using System.Text.Json;
using GameServer.Core;

/// <summary>
/// Ground effects the player creates. Utility flasks leave them on use, from their implicit mods (Agents/docs/
/// protocol/13-items.md §8a): Stibnite Flask's smoke cloud (local_smoke_ground_on_flask_use_radius 16), which blinds the
/// enemies standing in it; Sulphur Flask's consecrated ground (local_consecrate_ground_on_flask_use_radius 18), on which
/// the player regenerates life; Basalt Flask's taunt (local_flask_taunt_enemies_on_use_radius 30, 3 s); Aquamarine
/// Flask's chilled ground (local_flask_chilled_ground_on_flask_use_radius), which chills the enemies standing in it. Rational
/// Doctrine adds the stationary consecrated ground and the profane ground created on a critical strike. Radii are in
/// cells. A flask ground lasts as long as the flask's effect: the tables do not give its own duration.
/// </summary>
public static class FlaskGrounds
{
    public enum Kind { SmokeCloud, ConsecratedGround, ProfaneGround, Taunt, ChilledGround,
        /// <summary>Shocked ground from an item's skill (Ylfeban's Trickery): enemies on it are Shocked.</summary>
        ShockedGround, Slipstream, FungalGround }

    /// <summary>What shocked ground makes an enemy on it take, in percent, when nothing states another number (poewiki,
    /// Shocked ground: "Its default value is 15%").</summary>
    public const int ShockedGroundPct = 15;

    /// <summary>The flask's implicit stats that make something on use, by kind.</summary>
    static readonly (uint Stat, Kind Kind)[] OnUseStats =
    [
        (Stat.LocalSmokeGroundOnFlaskUseRadius, Kind.SmokeCloud),
        (Stat.LocalConsecrateGroundOnFlaskUseRadius, Kind.ConsecratedGround),
        (Stat.LocalFlaskTauntEnemiesOnUseRadius, Kind.Taunt),
        (Stat.LocalFlaskChilledGroundOnFlaskUseRadius, Kind.ChilledGround),
    ];

    static readonly string[] ConsecratedRadiusInputs = ["radius", "area_pct"],
        BlindedValueInputs = ["value", "less_pct"],
        ConsecratedStatInputs = ["base_value", "effect_pct"];

    /// <summary>What a use of a flask with these local stats makes, and its radius.</summary>
    public static IEnumerable<(Kind Kind, int Radius)> OnUse(IReadOnlyDictionary<uint, int> local) =>
        OnUseStats.Where(s => local.GetValueOrDefault(s.Stat) > 0).Select(s =>
        {
            int raw = local[s.Stat];
            if (s.Kind != Kind.ConsecratedGround) return (s.Kind, raw);
            int areaPct = local.GetValueOrDefault(ConsecratedAreaStat);
            int code = (int)((long)raw * Math.Max(0, 100 + areaPct) / 100);
            int radius = !Quantities.HasOverrides ? code
                : (int)Math.Clamp(Quantities.Of("flask_ground_consecrated_radius", code, ConsecratedRadiusInputs, [raw, areaPct]), 0, int.MaxValue);
            return (s.Kind, radius);
        });

    /// <summary>Bottled Faith: "Consecrated Ground created by this Flask has Tripled Radius" (200: the radius times 1 +
    /// 200%).</summary>
    public const uint ConsecratedAreaStat = Stat.LocalFlaskAreaOfConsecratedGroundPlusPct;

    /// <summary>Increased critical strike chance against enemies on the player's consecrated ground (Bottled Faith during
    /// its effect: Game.CriticalChanceOn).</summary>
    public const uint VsConsecratedCriticalStat = Stat.CriticalStrikeChancePlusPctVsEnemiesOnConsecratedGround;

    /// <summary>"Consecrated Ground you create applies X% increased Damage taken to Enemies" (Bottled Faith: ground created
    /// during its effect). The ground keeps the value it was created with (Ground.EnemyDamageTakenPct).</summary>
    public const uint EnemyDamageTakenStat = Stat.ConsecratedGroundEnemyDamageTakenPlusPct;

    /// <summary>Taunt lasts 3 s (the stat's reminder text: "Taunt lasts for 3 seconds"; wiki Taunt), before
    /// taunt_duration_+% (Program.TauntSeconds).</summary>
    public const double TauntSeconds = 3;

    /// <summary>Blind: 20% less accuracy and evasion (Path of Building CalcPerform "Blind"; BuffDefinitions blinded,
    /// accuracy_rating_+%_final_from_blinded and evasion_rating_+%_final_from_blinded, has no default value in the tables).</summary>
    public const int BlindLessPct = 20;

    /// <summary>A value under Blind.</summary>
    public static int Blinded(int value)
    {
        int code = (int)Math.Floor(value * (100 - BlindLessPct) / 100.0);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("flask_ground_blinded_value", code, BlindedValueInputs, [value, BlindLessPct]), int.MinValue, int.MaxValue);
    }

    /// <summary>What the player gets standing on consecrated ground: 5% of maximum life regenerated per second (Path of
    /// Building CalcPerform: LifeRegenPercent 5, as life_regeneration_rate_per_minute_% 300) and curses 50% less effective
    /// (the stat's reminder text and PoB).</summary>
    public const int DefaultConsecratedRegenPerMinutePct = 300;
    public static readonly IReadOnlyList<(uint Stat, int Value)> ConsecratedStats =
        [(Stat.LifeRegenerationRatePerMinutePct, DefaultConsecratedRegenPerMinutePct), (Stat.CurseEffectOnSelfPlusPct, -50)];

    /// <summary>Consecrated ground's stats raised by consecrated_ground_effect_+% (Anointed Champion's 50%: 450 and -75).
    /// Every ground the engine makes is the player's own, so "Consecrated Ground you create" is all of them (PoB CalcPerform
    /// multiplies the 5% regeneration and the -50% curse effect by 1 + the increase).</summary>
    public static IReadOnlyList<(uint Stat, int Value)> Consecrated(int effectPct) => effectPct == 0 ? ConsecratedStats
        : [.. ConsecratedStats.Select(s =>
        {
            int code = (int)((long)s.Value * (100 + effectPct) / 100);
            int scaled = !Quantities.HasOverrides ? code
                : (int)Math.Clamp(Quantities.Of("flask_ground_consecrated_stat", code, ConsecratedStatInputs, [s.Value, effectPct]), int.MinValue, int.MaxValue);
            return (s.Stat, scaled);
        })];

    /// <summary>The radius of the consecrated ground around a stationary player, as the client derives
    /// virtual_consecrated_ground_while_stationary_radius (0x1428db1d0): the plain stat, the Strength variant while Strength
    /// is the highest attribute (ties count), the Crusader variant with 2 or more Crusader items; the largest wins.</summary>
    public static int StationaryRadius(Func<uint, int> get)
    {
        int strength = get(Stat.Strength);
        int radius = get(Stat.ConsecratedGroundWhileStationaryRadius);
        if (strength >= get(Stat.Dexterity) && strength >= get(Stat.Intelligence))
            radius = Math.Max(radius, get(Stat.ConsecratedGroundWhileStationaryRadiusIfHighestAttributeIsStrength));
        if (get(Stat.NumberOfEquippedCrusaderItems) > 1)
            radius = Math.Max(radius, get(Stat.ConsecratedGroundWhileStationaryRadiusIf2CrusaderItems));
        return radius;
    }

    /// <summary>Rational Doctrine's profane-ground chance on a critical strike: the stat applies only while Intelligence
    /// is the highest attribute (ties count, as the client's Strength condition above).</summary>
    public static int ProfaneChance(Func<uint, int> get)
    {
        int intelligence = get(Stat.Intelligence);
        return intelligence >= get(Stat.Strength) && intelligence >= get(Stat.Dexterity)
            ? Math.Max(0, get(ProfaneChanceStat)) : 0;
    }

    /// <summary>How long the effects of the player's consecrated ground stay after he stops being covered by any.</summary>
    public const uint LingerStat = Stat.YourConsecratedGroundEffectLingersForMsAfterLeavingTheArea;

    /// <summary>Rational Doctrine's chance to create profane ground on a critical strike, when Intelligence is highest.</summary>
    public const uint ProfaneChanceStat = Stat.ProfaneGroundOnCritChancePctIfHighestAttributeIsIntelligence;

    /// <summary>How long profane ground's effects stay on a monster after it leaves the ground (Rational Doctrine).</summary>
    public const uint ProfaneLingerStat = Stat.YourProfaneGroundEffectLingersForMsAfterLeavingTheArea;

    /// <summary>PoB's SelfCritChance INC from profane ground: hits against enemies on it have 100% increased crit chance.</summary>
    public const int ProfaneCritIncrease = 100;

    /// <summary>How long a profane ground created on a critical strike stays (Rational Doctrine's ground).</summary>
    public const double ProfaneSeconds = 4;

    /// <summary>The radius in cells of a profane ground created on a critical strike (GroundEffectTypes Profane __col1).</summary>
    public const int ProfaneRadius = 10;

    /// <summary>BuffDefinitions rows: blinded (on monsters in smoke), ground_consecration (on the player on it),
    /// ground_profane_enemy (on monsters in profane ground), taunted.</summary>
    public const ushort BlindedBuffRow = 179, ConsecratedBuffRow = 208, ProfaneBuffRow = 1569, TauntedBuffRow = 408;

    /// <summary>The ground's art: GroundEffects' animated object for the GroundEffectTypes Id (variation 0, the current
    /// art) and its size (GroundEffects __col4, taken as the radius it is drawn for in world units; not verified).</summary>
    public static Dictionary<Kind, (string Ao, int ArtRadius)> LoadArt(string folder)
    {
        var art = new Dictionary<Kind, (string, int)>();
        if (!ClientTables.Has("GroundEffectTypes") || !ClientTables.Has("GroundEffects")) return art;
        var ids = ClientTables.Table("GroundEffectTypes").Select(r => r.Text("Id")).ToList();
        var e = ClientTables.Table("GroundEffects");
        foreach (var (kind, id) in new[] { (Kind.SmokeCloud, "Smoke"), (Kind.ConsecratedGround, "Consecration"),
            (Kind.ProfaneGround, "Profane"), (Kind.ChilledGround, "Ice"), (Kind.ShockedGround, "Lightning"),
            (Kind.Slipstream, "Haste"), (Kind.FungalGround, "Fungal") })
            foreach (var r in e)
                if (r.IntOrNull("GroundEffectTypesKey") is int k && ids.ElementAtOrDefault(k) == id
                    && r.Int("__col1") == 0 && r.Int("__col2") == 2
                    && r.Texts("AOFile").FirstOrDefault() is { Length: > 0 } ao)
                {
                    art[kind] = (ao, r.Int("__col4"));
                    break;
                }
        return art;
    }

    /// <summary>One ground a flask made: where, how far it reaches, when it ends (connection clock seconds) and its effect
    /// object (the art). A taunt makes none: it is the monsters' (Program.TauntLocked).</summary>
    public sealed record Ground(Kind Kind, int X, int Y, int Radius, double Ends, uint? Object = null,
        int EnemyDamageTakenPct = 0)
    {
        public bool ChillIncreasesColdDamageTaken { get; init; }
        static uint lastId;
        /// <summary>The ground's own id (its zone's key); a copy made with <c>with</c> is the same ground.</summary>
        public uint Id { get; init; } = Interlocked.Increment(ref lastId);
        public Func<double, bool>? SourceAlive { get; init; }
        public int ActionSpeedPct { get; init; }
        public bool GrantsCurseImmunity { get; init; }
        public int LifeRegenerationPerMinutePct { get; init; } = DefaultConsecratedRegenPerMinutePct;
        public int AdditionalLingerMs { get; init; }
        public int MaximumChaosResistance { get; init; }
        public bool GrantsShieldRegeneration { get; init; }
        /// <summary>The creator's <see cref="LingerStat"/> (Pious Path): its own State lingers by it already
        /// (<see cref="State.Configure"/>); allies and the shield regeneration take it from the ground.</summary>
        public int OwnerLingerMs { get; init; }
        public bool InflictsMalediction { get; init; }
        public bool GrantsChaoticMight { get; init; }
        public int ManaRegenerationIncrease { get; init; }
        public int AccuracyRatingPct { get; init; }
        public bool Covers((int X, int Y) at) => (at.X - X) * (at.X - X) + (at.Y - Y) * (at.Y - Y) <= Radius * Radius;
    }

    /// <summary>Rational Doctrine's profane ground at a critically struck monster's cell.</summary>
    public static Ground ProfaneGround((int X, int Y) at, double now, uint? obj = null) =>
        new(Kind.ProfaneGround, at.X, at.Y, ProfaneRadius, now + ProfaneSeconds, obj);

    /// <summary>Coverage and timing values for an effect. The rules resolve the source and the extra linger deadline.</summary>
    public readonly record struct Coverage(bool Inside, int LingerMs = 0, double SourceEnds = 0, double? LingersUntil = null);

    /// <summary>One connection's flask grounds, the monsters blinded by smoke (with their buff ids), whether the player
    /// stands on consecrated ground (its buff id), and the consecrated ground around him while stationary.</summary>
    public sealed class State
    {
        readonly List<Ground> _grounds = [];
        readonly Dictionary<uint, ushort> _blinded = [];
        readonly Dictionary<uint, (ushort Buff, double LastCovered, bool Malediction)> _profane = [];
        volatile bool _hasProfane;
        readonly Lock _lock = new();
        ushort? _consecrated;
        volatile bool _hasConsecrated;
        bool _ticking;
        int _stationaryRadius, _lingerMs;
        double _lingerSeconds, _profaneLingerSeconds, _lastCovered = double.NegativeInfinity, _lastChaoticMight = double.NegativeInfinity,
            _chaoticMightSourceEnds = double.NegativeInfinity;
        Ground? _stationary;
        double _lastCurseImmune = double.NegativeInfinity, _lastEnhancedRegen = double.NegativeInfinity;
        Coverage _coverage, _curseCoverage, _enhancedRegenCoverage, _shieldRegenCoverage;
        Dictionary<int, Coverage>? _chaosLingers;
        int _maximumChaosResistance;
        int _enhancedRegen, _lastEnhancedRegenValue;
        Coverage _accuracyCoverage;
        int _accuracy, _lastAccuracyValue;
        double _lastManaGround = double.NegativeInfinity;
        Coverage _manaGroundCoverage;
        int _manaRegenerationIncrease, _lastManaRegenerationIncrease;
        bool _curseImmune, _chaoticMight, _shieldRegeneration;

        public bool Any
        {
            get { lock (_lock) return !Idle; }
        }

        public bool HasFungalGround
        {
            get
            {
                lock (_lock)
                    return _stationary?.Kind == Kind.FungalGround || _grounds.Any(g => g.Kind == Kind.FungalGround);
            }
        }

        public bool NeedsMonsterUpdates
        {
            get
            {
                lock (_lock) return _blinded.Count > 0 || _profane.Count > 0
                    || _grounds.Any(g => g.Kind is Kind.SmokeCloud or Kind.ProfaneGround or Kind.ChilledGround or Kind.ShockedGround);
            }
        }

        bool Idle => _grounds.Count == 0 && _blinded.Count == 0 && _profane.Count == 0 && _consecrated is null
            && !_chaoticMight && !_shieldRegeneration && _maximumChaosResistance == 0 && _accuracy == 0
            && _stationaryRadius == 0 && _stationary is null;

        /// <summary>The player's own <see cref="LingerStat"/> configured via <see cref="Configure"/>.</summary>
        public int LingerMs { get { lock (_lock) return _lingerMs; } }

        /// <summary>The stationary radius and the lingers, from the stats last sent to the client
        /// (Program.PlayerStatsWithCleared).</summary>
        public void Configure(int stationaryRadius, int lingerMs, int profaneLingerMs = 0)
        {
            lock (_lock)
            {
                _stationaryRadius = Math.Max(0, stationaryRadius);
                _lingerMs = Math.Max(0, lingerMs);
                _lingerSeconds = _lingerMs / 1000.0;
                _profaneLingerSeconds = Math.Max(0, profaneLingerMs) / 1000.0;
            }
        }

        /// <summary>True once when a stationary radius needs the ticker and none runs.</summary>
        public bool StartTickerIfConfigured()
        {
            lock (_lock)
            {
                if (_ticking || _stationaryRadius == 0) return false;
                return _ticking = true;
            }
        }

        /// <summary>The ground around the player while he is <paramref name="still"/>: the old one to take away (he moved,
        /// died, or the radius changed) and the radius of one to make where he stands (0: none).</summary>
        public (Ground? Gone, int Make) Stationary(bool still, (int X, int Y) at)
        {
            lock (_lock)
            {
                if (still && _stationaryRadius > 0 && _stationary is { } kept && (kept.X, kept.Y) == at && kept.Radius == _stationaryRadius)
                    return (null, 0);
                var gone = _stationary;
                _stationary = null;
                return (gone, still ? _stationaryRadius : 0);
            }
        }

        /// <summary>The stationary ground made after <see cref="Stationary"/> asked for one.</summary>
        public void PlaceStationary(Ground ground)
        {
            lock (_lock) _stationary = ground;
        }

        /// <summary>Whether the player counts as on consecrated ground: covered by one of his grounds now, or within the
        /// linger after the last moment one covered him (the wiki: the effects linger after they would normally be removed,
        /// by leaving or by the ground ending). A death ends the linger.</summary>
        public bool OnConsecrated(bool alive, (int X, int Y) at, double now)
        {
            var covering = Grounds.Where(g => g.Kind == Kind.ConsecratedGround && g.Covers(at));
            return OnConsecrated(alive, covering.Any(), now, covering.Any(g => g.GrantsCurseImmunity));
        }

        /// <summary>The same, when whether a consecrated ground covers the player is known (the grounds' zones).</summary>
        public bool OnConsecrated(bool alive, bool covered, double now, bool curseImmune = false) =>
            OnConsecrated(alive, now, new(covered), new(curseImmune));

        /// <summary>Records effect coverage. An optional rule resolves extra linger from the previous and current values.
        /// Keeping the values here lets the current rule resume after a module reload.</summary>
        public bool OnConsecrated(bool alive, double now, Coverage coverage, Coverage curseCoverage,
            Func<Coverage, Coverage, double, Coverage>? resolveLinger = null) =>
            OnConsecrated(alive, now, coverage, curseCoverage, default, 0, resolveLinger);

        public bool OnConsecrated(bool alive, double now, Coverage coverage, Coverage curseCoverage,
            Coverage enhancedRegenCoverage, int enhancedRegen, Func<Coverage, Coverage, double, Coverage>? resolveLinger) =>
            OnConsecrated(alive, now, coverage, curseCoverage, enhancedRegenCoverage, enhancedRegen, resolveLinger, default);

        public bool OnConsecrated(bool alive, double now, Coverage coverage, Coverage curseCoverage,
            Coverage enhancedRegenCoverage, int enhancedRegen, Func<Coverage, Coverage, double, Coverage>? resolveLinger,
            Coverage shieldRegenCoverage) =>
            OnConsecrated(alive, now, coverage, curseCoverage, enhancedRegenCoverage, enhancedRegen, resolveLinger,
                shieldRegenCoverage, default);

        public bool OnConsecrated(bool alive, double now, Coverage coverage, Coverage curseCoverage,
            Coverage enhancedRegenCoverage, int enhancedRegen, Func<Coverage, Coverage, double, Coverage>? resolveLinger,
            Coverage shieldRegenCoverage, (int Value, Dictionary<int, Coverage>? Lingers) chaos,
            Coverage manaGroundCoverage = default, int manaRegenerationIncrease = 0)
        {
            lock (_lock)
            {
                if (!alive)
                {
                    _lastCovered = _lastCurseImmune = _lastEnhancedRegen = double.NegativeInfinity;
                    _coverage = _curseCoverage = _enhancedRegenCoverage = _shieldRegenCoverage = default;
                    _chaosLingers = null;
                    _maximumChaosResistance = 0;
                    _enhancedRegen = _lastEnhancedRegenValue = 0;
                    _accuracy = _lastAccuracyValue = 0;
                    _accuracyCoverage = default;
                    _lastManaGround = double.NegativeInfinity;
                    _manaGroundCoverage = default;
                    _manaRegenerationIncrease = _lastManaRegenerationIncrease = 0;
                    _curseImmune = _shieldRegeneration = false;
                    return false;
                }
                if (coverage.Inside) _lastCovered = now;
                if (curseCoverage.Inside) _lastCurseImmune = now;
                if (enhancedRegenCoverage.Inside)
                {
                    _lastEnhancedRegen = now;
                    _lastEnhancedRegenValue = enhancedRegen;
                }
                _coverage = resolveLinger?.Invoke(_coverage, coverage, now) ?? coverage;
                _curseCoverage = resolveLinger?.Invoke(_curseCoverage, curseCoverage, now) ?? curseCoverage;
                _curseImmune = curseCoverage.Inside || now < CurseLingerEnd;
                _enhancedRegenCoverage = resolveLinger?.Invoke(_enhancedRegenCoverage, enhancedRegenCoverage, now)
                    ?? enhancedRegenCoverage;
                _enhancedRegen = enhancedRegenCoverage.Inside || now < EnhancedRegenLingerEnd
                    ? _lastEnhancedRegenValue : 0;
                if (manaGroundCoverage.Inside)
                {
                    _lastManaGround = now;
                    _lastManaRegenerationIncrease = manaRegenerationIncrease;
                }
                _manaGroundCoverage = resolveLinger?.Invoke(_manaGroundCoverage, manaGroundCoverage, now) ?? manaGroundCoverage;
                _manaRegenerationIncrease = manaGroundCoverage.Inside || now < ManaGroundLingerEnd
                    ? _lastManaRegenerationIncrease : 0;
                _shieldRegenCoverage = resolveLinger?.Invoke(_shieldRegenCoverage, shieldRegenCoverage, now) ?? shieldRegenCoverage;
                // Each strength keeps its own deadline. A weaker patch must neither cancel a stronger
                // lingering bonus nor inherit its duration when the player leaves both.
                _maximumChaosResistance = chaos.Value;
                if (_chaosLingers is not null && resolveLinger is not null)
                    foreach (var (bonus, previous) in _chaosLingers)
                    {
                        var current = resolveLinger(previous, chaos.Lingers?.GetValueOrDefault(bonus) ?? default, now);
                        if (!(now < current.LingersUntil)) continue;
                        (chaos.Lingers ??= [])[bonus] = current;
                        _maximumChaosResistance = Math.Max(_maximumChaosResistance, bonus);
                    }
                _chaosLingers = chaos.Lingers;
                _shieldRegeneration = shieldRegenCoverage.Inside || now < _shieldRegenCoverage.LingersUntil;
                return coverage.Inside || now < ConsecratedLingerEnd || _shieldRegeneration || _maximumChaosResistance != 0;
            }
        }

        public void SetAccuracyCoverage(double now, Coverage coverage, int accuracy,
            Func<Coverage, Coverage, double, Coverage> resolveLinger)
        {
            lock (_lock)
            {
                if (coverage.Inside)
                {
                    System.Diagnostics.Debug.Assert(accuracy > 0);
                    _lastAccuracyValue = accuracy;
                }
                _accuracyCoverage = resolveLinger(_accuracyCoverage, coverage, now);
                _accuracy = coverage.Inside || now < AccuracyLingerEnd ? _lastAccuracyValue : 0;
            }
        }

        double AccuracyLingerEnd => _accuracyCoverage.LingersUntil ?? double.NegativeInfinity;
        public int AccuracyRatingPct { get { lock (_lock) return _accuracy; } }

        double ConsecratedLingerEnd => Math.Max(_lastCovered, _coverage.LingersUntil ?? double.NegativeInfinity) + _lingerSeconds;
        double CurseLingerEnd => Math.Max(_lastCurseImmune, _curseCoverage.LingersUntil ?? double.NegativeInfinity) + _lingerSeconds;
        double EnhancedRegenLingerEnd => Math.Max(_lastEnhancedRegen, _enhancedRegenCoverage.LingersUntil ?? double.NegativeInfinity) + _lingerSeconds;
        double ManaGroundLingerEnd => Math.Max(_lastManaGround, _manaGroundCoverage.LingersUntil ?? double.NegativeInfinity) + _lingerSeconds;
        double ChaoticMightLingerEnd => _lastChaoticMight + _profaneLingerSeconds;

        /// <summary>Adds a ground; returns whether the legacy ticker flag was idle. Game's current area owner advances it.</summary>
        public bool Add(Ground ground)
        {
            lock (_lock)
            {
                _grounds.Add(ground);
                if (_ticking) return false;
                return _ticking = true;
            }
        }

        /// <summary>Whether the ticker stops: nothing is left to look after (it stops then, and the next ground starts
        /// another).</summary>
        public bool StopTickerIfIdle()
        {
            lock (_lock)
            {
                if (!Idle) return false;
                _ticking = false;
                return true;
            }
        }

        /// <summary>The ticker exited for another reason (a closed connection, an error): the next ground starts another.</summary>
        public void TickerExited()
        {
            lock (_lock) _ticking = false;
        }

        /// <summary>When a ground next ends, or a linger after leaving one (consecrated, a monster's profane) runs out;
        /// null without any.</summary>
        public double? NextChangeAt(double now)
        {
            lock (_lock)
            {
                double next = double.PositiveInfinity;
                void Next(double at) { if (at > now && at < next) next = at; }
                foreach (var g in _grounds) Next(g.Ends);
                if (_consecrated is not null) Next(ConsecratedLingerEnd);
                if (_curseImmune) Next(CurseLingerEnd);
                if (_enhancedRegen != 0) Next(EnhancedRegenLingerEnd);
                if (_accuracy != 0) Next(AccuracyLingerEnd);
                if (_chaosLingers is not null)
                    foreach (var value in _chaosLingers.Values)
                        if (value.LingersUntil is double chaosUntil) Next(chaosUntil);
                if (_shieldRegeneration && _shieldRegenCoverage.LingersUntil is double shieldUntil) Next(shieldUntil);
                if (_chaoticMight)
                {
                    Next(_chaoticMightSourceEnds);
                    Next(ChaoticMightLingerEnd);
                }
                if (_manaRegenerationIncrease != 0) Next(ManaGroundLingerEnd);
                foreach (var (_, profane) in _profane) Next(profane.LastCovered + _profaneLingerSeconds);
                return double.IsFinite(next) ? next : null;
            }
        }

        /// <summary>The grounds whose time is up by <paramref name="now"/> (removed).</summary>
        public List<Ground> Expire(double now)
        {
            lock (_lock)
            {
                List<Ground> ended = [.. _grounds.Where(g => g.Ends <= now || g.SourceAlive?.Invoke(now) == false)];
                foreach (var g in ended) _grounds.Remove(g);
                return ended;
            }
        }

        /// <summary>The grounds now, the stationary one included.</summary>
        public Ground[] Grounds
        {
            get
            {
                lock (_lock)
                {
                    int n = _grounds.Count + (_stationary is not null ? 1 : 0);
                    if (n == 0) return [];
                    var result = new Ground[n];
                    _grounds.CopyTo(result);
                    if (_stationary is not null) result[_grounds.Count] = _stationary;
                    return result;
                }
            }
        }

        /// <summary>Removes and returns every ground of <paramref name="kind"/>.</summary>
        public List<Ground> Remove(Kind kind)
        {
            lock (_lock)
            {
                List<Ground> removed = [.. _grounds.Where(ground => ground.Kind == kind)];
                _grounds.RemoveAll(ground => ground.Kind == kind);
                return removed;
            }
        }

        public int SlipstreamAt((int X, int Y) at, double now)
        {
            lock (_lock)
            {
                int strongest = 0;
                foreach (var ground in _grounds)
                    if (ground.Kind == Kind.Slipstream && ground.Ends > now && ground.Covers(at))
                        strongest = Math.Max(strongest, ground.ActionSpeedPct);
                return strongest;
            }
        }

        /// <summary>Whether a ground of the kind covers the cell.</summary>
        public bool Covers(Kind kind, (int X, int Y) at) => Covers(kind, at, null);

        /// <summary>With a time, exclude ended sources even before the next expiry pass.</summary>
        public bool Covers(Kind kind, (int X, int Y) at, double? now)
        {
            bool Matches(Ground g) => g.Kind == kind && g.Covers(at)
                && (now is not double time || time < g.Ends && g.SourceAlive?.Invoke(time) != false);
            lock (_lock)
            {
                if (_stationary is { } s && Matches(s)) return true;
                for (int i = 0; i < _grounds.Count; i++)
                    if (Matches(_grounds[i])) return true;
                return false;
            }
        }

        /// <summary>The increased damage taken an enemy at <paramref name="at"/> gets from the consecrated grounds covering
        /// it: the strongest one (the same effect from two grounds does not stack).</summary>
        public int ConsecratedEnemyDamageTaken((int X, int Y) at)
        {
            lock (_lock) return _grounds.Append(_stationary)
                .Where(g => g is { Kind: Kind.ConsecratedGround, EnemyDamageTakenPct: > 0 } && g.Covers(at))
                .Select(g => g!.EnemyDamageTakenPct).DefaultIfEmpty(0).Max();
        }

        /// <summary>Marks a monster blinded (with the buff id that shows it) or not: the buff id to add (newly blinded),
        /// or to remove (no longer), or null when nothing changes. <paramref name="nextBuff"/> runs outside this lock (it
        /// takes the connection's Monsters lock, under which <see cref="Blinded(uint)"/> is read).</summary>
        public (ushort Buff, bool Added)? SetBlinded(uint monster, bool blinded, Func<ushort> nextBuff)
        {
            lock (_lock)
            {
                if (blinded == _blinded.ContainsKey(monster)) return null;
                if (!blinded)
                {
                    _blinded.Remove(monster, out ushort old);
                    return (old, false);
                }
            }
            ushort buff = nextBuff();
            lock (_lock) return _blinded.TryAdd(monster, buff) ? (buff, true) : null;
        }

        /// <summary>True when at least one monster currently stands blinded in smoke.</summary>
        public bool HasBlindedMonsters
        {
            get { lock (_lock) return _blinded.Count > 0; }
        }

        /// <summary>The monsters blinded now.</summary>
        public IReadOnlyList<uint> BlindedMonsters()
        {
            lock (_lock) return _blinded.Count == 0 ? [] : [.. _blinded.Keys];
        }

        /// <summary>Whether the monster stands blinded in smoke (Game.Blinded: one source of the player's Blind).</summary>
        public bool Blinded(uint monster)
        {
            lock (_lock) return _blinded.Count > 0 && _blinded.ContainsKey(monster);
        }

        /// <summary>Marks a monster on profane ground (or within the linger after leaving it): the buff id to add or
        /// remove, or null. A dead monster loses the effect at once.</summary>
        public (ushort Buff, bool Added)? SetProfane(uint monster, bool inside, bool alive, double now, Func<ushort> nextBuff) =>
            SetProfane(monster, inside, alive, now, nextBuff, malediction: false);

        /// <summary>Marks a monster on profane ground (or within the linger after leaving it): the buff id to add or
        /// remove, or null. A dead monster loses the effect at once.</summary>
        public (ushort Buff, bool Added)? SetProfane(uint monster, bool inside, bool alive, double now, Func<ushort> nextBuff,
            bool malediction)
        {
            lock (_lock)
            {
                if (!alive)
                {
                    bool removed = _profane.Remove(monster, out var gone);
                    _hasProfane = _profane.Count > 0;
                    return removed ? (gone.Buff, false) : null;
                }
                if (inside)
                {
                    if (_profane.TryGetValue(monster, out var kept))
                    {
                        _profane[monster] = (kept.Buff, now, malediction);
                        return null;
                    }
                }
                else if (_profane.TryGetValue(monster, out var lingering))
                {
                    if (now < lingering.LastCovered + _profaneLingerSeconds) return null;
                    _profane.Remove(monster);
                    _hasProfane = _profane.Count > 0;
                    return (lingering.Buff, false);
                }
                else return null;
            }
            ushort buff = nextBuff();
            lock (_lock)
            {
                if (_profane.ContainsKey(monster)) return null;
                _profane[monster] = (buff, now, malediction);
                _hasProfane = true;
                return (buff, true);
            }
        }

        /// <summary>Whether any monster currently has a profane ground entry (fast unlocked check).</summary>
        public bool HasProfane => _hasProfane;

        /// <summary>Whether the monster is on the player's profane ground, or still within its linger.</summary>
        public bool Profane(uint monster)
        {
            lock (_lock) return _profane.ContainsKey(monster);
        }

        /// <summary>Whether the monster carries Malediction from standing on this player's profane ground.</summary>
        public bool ProfaneMalediction(uint monster)
        {
            lock (_lock) return _profane.TryGetValue(monster, out var profane) && profane.Malediction;
        }

        public bool ChaoticMight { get { lock (_lock) return _chaoticMight; } }

        public bool OnChaoticMightProfane(bool alive, bool covered, double now) =>
            OnChaoticMightProfane(alive, covered, now, double.NegativeInfinity);

        public bool OnChaoticMightProfane(bool alive, bool covered, double now, double sourceEnds)
        {
            lock (_lock)
            {
                if (!alive)
                {
                    _lastChaoticMight = double.NegativeInfinity;
                    _chaoticMightSourceEnds = double.NegativeInfinity;
                    return _chaoticMight = false;
                }
                if (covered)
                {
                    _lastChaoticMight = now;
                    _chaoticMightSourceEnds = sourceEnds;
                }
                else if (_chaoticMightSourceEnds > double.NegativeInfinity)
                {
                    // A naturally expired ground stopped covering the player at its deadline even if processed later.
                    _lastChaoticMight = Math.Max(_lastChaoticMight, Math.Min(now, _chaoticMightSourceEnds));
                    _chaoticMightSourceEnds = double.NegativeInfinity;
                }
                return _chaoticMight = covered || now < ChaoticMightLingerEnd;
            }
        }

        /// <summary>The monsters carrying the profane-ground effect now.</summary>
        public IReadOnlyList<uint> ProfaneMonsters()
        {
            lock (_lock) return [.. _profane.Keys];
        }

        /// <summary>Marks the player on consecrated ground or not: the buff id to add or to remove, or null.</summary>
        public (ushort Buff, bool Added)? SetConsecrated(bool on, Func<ushort> nextBuff)
        {
            lock (_lock)
            {
                if (on == _consecrated is not null) return null;
                if (!on)
                {
                    ushort old = _consecrated!.Value;
                    _consecrated = null;
                    _hasConsecrated = false;
                    return (old, false);
                }
            }
            ushort buff = nextBuff();
            lock (_lock)
            {
                if (_consecrated is not null) return null;
                _consecrated = buff;
                _hasConsecrated = true;
                return (buff, true);
            }
        }

        /// <summary>What the grounds give the player now: consecrated ground's stats while on it, raised by the player's
        /// consecrated_ground_effect_+%.</summary>
        public IReadOnlyList<(uint Stat, int Value)> PlayerStats(int effectPct = 0)
        {
            lock (_lock)
            {
                if (_consecrated is null) return [];
                var stats = Consecrated(effectPct);
                if (_enhancedRegen != 0)
                {
                    int regen = (int)((long)_enhancedRegen * (100 + effectPct) / 100);
                    stats = [(Stat.LifeRegenerationRatePerMinutePct, regen), stats[1]];
                }
                if (_manaRegenerationIncrease != 0)
                    stats = [.. stats, (Stat.ManaRegenerationRatePlusPct, _manaRegenerationIncrease)];
                if (_maximumChaosResistance != 0)
                    stats = [.. stats, (Stat.BaseMaximumChaosDamageResistancePct, _maximumChaosResistance)];
                return _curseImmune ? [.. stats, (Stat.ImmuneToCurses, 1)] : stats;
            }
        }

        public int ManaRegenerationIncrease { get { lock (_lock) return _manaRegenerationIncrease; } }
        public int MaximumChaosResistance { get { lock (_lock) return _maximumChaosResistance; } }
        public bool ShieldRegeneration { get { lock (_lock) return _shieldRegeneration; } }

        public bool CurseImmune { get { lock (_lock) return _curseImmune; } }
        public int EnhancedLifeRegenerationPerMinutePct { get { lock (_lock) return _enhancedRegen; } }

        /// <summary>Whether the player currently carries the ground_consecration effect maintained by the ticker.</summary>
        public bool Consecrated
        {
            get => _hasConsecrated;
        }
    }
}
