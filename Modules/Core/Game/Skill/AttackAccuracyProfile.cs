using GameServer.Core.World;


/// <summary>Attacker inputs, captured at bow release or sampled at melee contact. Target evasion, rarity and
/// distance are supplied at actual contact. Final hand aliases are outputs, not raw sources.</summary>
public readonly record struct AttackAccuracyProfile(int Rating, int MoreVsUnique = 0, int MoreInCloseRange = 0,
    bool CannotBeEvaded = false)
{
    public bool AlwaysHitsBurningEnemies { get; init; }
    public int MoreVsMarked { get; init; }
    public bool CannotBeEvadedVsBlinded { get; init; }

    /// <summary>Single source of truth for whether an attack always hits / cannot be evaded across global, skill,
    /// weapon-local, and Resolute Technique sources.</summary>
    public static bool AlwaysHits(IReadOnlyDictionary<uint, int>? player,
        IReadOnlyDictionary<uint, int>? own = null,
        IReadOnlyDictionary<uint, int>? local = null) =>
        (player?.GetValueOrDefault(Stat.GlobalAlwaysHit) ?? 0) != 0
        || (own?.GetValueOrDefault(Stat.GlobalAlwaysHit) ?? 0) != 0
        || (local?.GetValueOrDefault(Stat.LocalAlwaysHit) ?? 0) != 0
        || (player?.GetValueOrDefault(Stat.ResoluteTechnique) ?? 0) != 0
        || (own?.GetValueOrDefault(Stat.ResoluteTechnique) ?? 0) != 0;

    /// <inheritdoc cref="AlwaysHits(IReadOnlyDictionary{uint, int}?, IReadOnlyDictionary{uint, int}?, IReadOnlyDictionary{uint, int}?)"/>
    public static bool AlwaysHits(Func<uint, int> player,
        Func<uint, int>? own = null,
        IReadOnlyDictionary<uint, int>? local = null) =>
        player(Stat.GlobalAlwaysHit) != 0
        || (own?.Invoke(Stat.GlobalAlwaysHit) ?? 0) != 0
        || (local?.GetValueOrDefault(Stat.LocalAlwaysHit) ?? 0) != 0
        || player(Stat.ResoluteTechnique) != 0
        || (own?.Invoke(Stat.ResoluteTechnique) ?? 0) != 0;

    public static AttackAccuracyProfile From(CharacterStats.Pools pools, IReadOnlyDictionary<uint, int> player,
        StatCatalog catalog, IReadOnlyDictionary<uint, int>? own = null,
        IReadOnlyDictionary<uint, int>? local = null)
    {
        bool Flag(uint key) => (player.GetValueOrDefault(key) != 0 || (own?.GetValueOrDefault(key) ?? 0) != 0);
        return new AttackAccuracyProfile(pools.Accuracy, pools.AccuracyMoreVsUniquePct, pools.AccuracyMoreInCloseRangePct,
            AlwaysHits(player, own, local))
        {
            AlwaysHitsBurningEnemies = (local?.GetValueOrDefault(Stat.LocalAlwaysHitBurningEnemies) ?? 0) != 0,
            MoreVsMarked = TargetStateModifiers.MarkedAccuracyMorePct(player, own),
            CannotBeEvadedVsBlinded = Flag(Stat.HitsCannotBeEvadedVsBlindedEnemies),
        };
    }

    public int Chance(int evasion, bool unique, bool close) => Chance(evasion, unique, close, marked: false, blinded: false);

    public int Chance(int evasion, bool unique, bool close, bool marked, bool blinded = false) =>
        CannotBeEvaded || (CannotBeEvadedVsBlinded && blinded) ? 100
        : DamageModel.AccuracyHitChance(evasion,
            TargetAccuracy.AgainstTarget(Rating, MoreVsUnique, MoreInCloseRange, unique, close, marked ? MoreVsMarked : 0));
}
