public static partial class Game
{
    // Recovery and linked skills settle at different points of the area frame. Keep exact completed waiver intervals
    // until the link payment that needs them; a subsequent link starts with a new payment clock.
    static readonly RuleTable<Player, Dictionary<Flasks.Effect, double>> LinkedManaWaiverEnds = new();

    static IEnumerable<Flasks.Effect> RecoveryManaWaiverEffects(Player player) =>
        player.RecoveryFlaskStats.EffectsWithStat(Stat.LocalUniqueFlaskNoManaCostWhileHealing);

    static Dictionary<Flasks.Effect, double>? ActiveRecoveryManaWaivers(Player player, double through, bool predictDeadline = false)
    {
        Dictionary<Flasks.Effect, double>? intervals = null;
        foreach (var effect in RecoveryManaWaiverEffects(player))
        {
            double? end = predictDeadline ? player.FlaskEffects.ExpectedEnd(effect, through)
                : player.FlaskEffects.Remaining(effect) > 0 ? through : null;
            if (end is double at) (intervals ??= new(ReferenceEqualityComparer.Instance))[effect] = at;
        }
        return intervals;
    }

    static void RememberLinkedManaWaiverEnd(Player player, Flasks.Effect effect, double at)
    {
        if (player.Links.Count == 0 || at <= player.Links.PaidAt) return;
        LinkedManaWaiverEnds.GetOrCreateValue(player).TryAdd(effect, at);
    }

    static double LinkedManaWaiverSeconds(Player player, double from, double to)
    {
        var windows = ActiveRecoveryManaWaivers(player, to, predictDeadline: true);
        if (LinkedManaWaiverEnds.TryGetValue(player, out var ended))
        {
            LinkedManaWaiverEnds.Remove(player);
            if (windows is null) windows = ended;
            else foreach (var (effect, at) in ended) windows[effect] = at;
        }
        return ManaWaiverSeconds(windows, from, to);
    }

    static double ManaWaiverSeconds(Dictionary<Flasks.Effect, double>? windows, double from, double to)
    {
        if (windows is null || to <= from) return 0;
        double waived = 0, coveredThrough = from;
        foreach (var (effect, until) in windows.OrderBy(interval => interval.Key.Started))
        {
            double start = Math.Max(coveredThrough, effect.Started);
            double end = Math.Min(to, until);
            if (end <= start) continue;
            waived += end - start;
            coveredThrough = end;
        }
        return waived;
    }

    public static bool ManaFlaskCopiesLife(FlaskRecovery.Use recovery, IReadOnlyDictionary<uint, int> player) =>
        recovery.Mana > 0 && (recovery.ManaSeconds ?? recovery.Seconds) > 0
        && Stat.NonInstantManaRecoveryFromFlasksAlsoRecoversLife is var key && player.GetValueOrDefault(key) != 0;

    public static void StartRecoveryEffectsLocked(Player player, IEnumerable<Flasks.Effect> effects, bool copy)
    {
        foreach (var effect in effects)
        {
            effect.CopyManaToLife = copy && effect.ManaPerSecond > 0;
            player.FlaskEffects.Start(effect);
        }
    }
    public static (double Life, double Mana, List<Flasks.Effect> Ended) AdvanceFlaskRecovery(Player player, double from, double to) =>
        AdvanceFlaskRecovery(player, from, to, false, out _, out _, PlayerStatValues(player).GetValueOrDefault);

    static (double Life, double Mana, List<Flasks.Effect> Ended) AdvanceFlaskRecovery(Player player, double from, double to,
        bool trackManaWaiver, out double waivedSeconds, out double flaskLife, Func<uint, int> get, UtilityFlasks.Effects? manaRestrictions = null, int flaskChaosPerMinute = 0)
    {
        var owner = ResourceEffectsOf(player);
        double copy = 0;
        var waiver = trackManaWaiver || player.Links.Count > 0 ? ActiveRecoveryManaWaivers(player, to) : null;
        int manaRate = get(Stat.ManaRecoveryRatePlusPct);
        double manaAtEnd = 0;
        Action<double, double>? cover = null;
        if (flaskChaosPerMinute > 0 && player.PlayerLife > 0)
        {
            var damage = player.UtilityFlaskEffects.SelfDamage;
            bool magebloodActive = false;
            if (get(Stat.DisableUtilityFlasks) == 0)
            {
                var (left, right) = MagebloodBounds(player, get);
                if (left > 0 || right > 0)
                {
                    var items = ItemsFor(player);
                    foreach (var flask in ItemsOf(player).Items(PlayerInventories.Flask))
                        if (IsMagicUtilityFlask(flask.Item, items)) { magebloodActive = true; break; }
                }
            }
            if (magebloodActive)
                damage.CoverFlaskInterval(from, to);
            else if (player.FlaskEffects.Any)
                cover = damage.CoverFlaskInterval;
        }
        // A synchronous observer; the queue retains no rule delegate. Only continuous earned Mana is eligible.
        var result = player.FlaskEffects.Advance(from, to, (effect, seconds) =>
        {
            if (ResourceEffectsCurrent(player, owner) && effect.CopyManaToLife) copy += effect.ManaPerSecond * effect.LifeShare * seconds;
        }, waiver is null && manaRate == 0 ? null : (effect, at) =>
        {
            if (effect.ManaAtEnd > 0 && manaRestrictions?.ManaRecoveryAllowedAt(at) != false) manaAtEnd += effect.ManaAtEnd;
            if (waiver?.ContainsKey(effect) != true) return;
            waiver[effect] = at;
            RememberLinkedManaWaiverEnd(player, effect, at);
        }, manaRestrictions, cover);
        waivedSeconds = trackManaWaiver ? ManaWaiverSeconds(waiver, from, to) : 0;
        double lifeRate = Math.Max(0, 1 + get(Stat.LifeRecoveryRatePlusPct) / 100d);
        double lifeSpeed = PanelStats.FinalRecoverySpeedMultiplier(get, Stat.LifeRecoverySpeedPlusPctFinalFromMap);
        // Blood of the Karui's end-of-effect recovery is applied to the user, not to nearby Allies (poewiki, The
        // Druggery Interactions), so the share is not applied to it.
        double lifeAtEnd = result.Ended.Sum(effect => effect.RecoverLifeAtEndPct * (double)player.PlayerMaxLife / 100);
        flaskLife = result.Life * lifeRate * lifeSpeed + lifeAtEnd;
        double continuousMana = Math.Max(0, result.Mana - manaAtEnd);
        if (continuousMana > 0 && manaRate != 0)
            continuousMana *= Math.Max(0, 1 + manaRate / 100d);
        double mana = (continuousMana + manaAtEnd) * PanelStats.FinalRecoverySpeedMultiplier(get, Stat.ManaRecoverySpeedPlusPctFinalFromMap);
        return (flaskLife + copy * lifeRate * lifeSpeed, mana, result.Ended);
    }
}
