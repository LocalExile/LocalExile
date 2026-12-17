using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

internal sealed class FlameTouchedState
{
    public WornGrantedSkills.Grant? Source { get; private set; }
    public bool RemoveAdrenaline { get; private set; }
    double at, rate;
    internal readonly SelfFireExposure Exposure = new();

    public void Start(WornGrantedSkills.Grant source, double now, int fireDamage, bool removeAdrenaline, Player player)
    {
        Settle(now, player);
        Source = source;
        rate = Math.Max(0, fireDamage);
        RemoveAdrenaline = removeAdrenaline;
    }

    public void End(double now, Player player)
    {
        Settle(now, player);
        Source = null;
        rate = 0;
    }

    public void Settle(double now, Player player)
    {
        if (now <= at) return;
        Exposure.Accrue(player, at, now, rate);
        at = now;
    }
}

public static partial class Game
{
    const string ApproachingFlamesEffect = "ApproachingFlames";
    const ushort FlameTouchedBuffRow = 2088;

    static FlameTouchedState? FlameTouchedOf(Player player) =>
        (player.ResourceEffectsState as ResourceEffectsState)?.FlameTouched;

    static bool FlameSourceCurrent(Player player, WornGrantedSkills.Grant source,
        IReadOnlyList<(byte Row, InventoryItem Item)>? equipment = null, IReadOnlySet<uint>? inactive = null) =>
        !(inactive?.Contains(source.Host) ?? IsInactive(player, source.Host))
        && AllWornGrantedSkillsOf(player, equipment).Contains(source);

    static bool FlameTouchedActive(Player player,
        IReadOnlyList<(byte Row, InventoryItem Item)>? equipment = null, IReadOnlySet<uint>? inactive = null) =>
        player.PlayerLife > 0 && FlameTouchedOf(player)?.Source is { } source
        && FlameSourceCurrent(player, source, equipment, inactive);

    static void ReconcileFlameTouched(Player player, double now)
    {
        if (FlameTouchedOf(player)?.Source is { } source && !FlameSourceCurrent(player, source))
            EndFlameTouched(player, now);
    }

    static void EndFlameTouched(Player player, double now)
    {
        if (FlameTouchedOf(player) is not { Source: not null } flame) return;
        flame.End(now, player);
        player.WardBreak.EndSustainedAdrenaline(flame.RemoveAdrenaline);
        player.Area.Buffs.Clear(player.Id, FlameTouchedBuffRow, player.Id);
        SkillDynamic.MarkChanged(player, SkillDynamicKey.PlayerBurning);
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    internal static void RetireFlameTouched(Player player, ResourceEffectsState owner)
    {
        if (owner.FlameTouched is { Source: not null } flame)
        {
            player.WardBreak.EndSustainedAdrenaline(flame.RemoveAdrenaline);
            player.Area.Buffs.Clear(player.Id, FlameTouchedBuffRow, player.Id);
            SkillDynamic.MarkChanged(player, SkillDynamicKey.PlayerBurning);
            MarkPlayerStats(player, PlayerStatStep.Sources);
        }
        owner.FlameTouched = null;
    }

    static async Task<(bool Accepted, bool Activated)> ToggleApproachingFlames(Player player, ushort skillId, Func<bool> current)
    {
        bool toggled = false, activated = false;
        await SendWorldRecord(player, player.Id, [], "Approaching Flames toggled", atGate: () =>
        {
            if (!current() || InTown(player) || SupportedSkill(player, skillId).WornGrant is not { EffectId: ApproachingFlamesEffect } source
                || !FlameSourceCurrent(player, source)) return null;
            var resources = ResourceEffectsOf(player);
            if (!ResourceEffectsCurrent(player, resources)) return null;

            double now = AreaTime(player);
            ReconcileFlameTouched(player, now);
            var flame = resources.FlameTouched ??= new();
            if (flame.Source is not null) EndFlameTouched(player, now);
            else
            {
                activated = true;
                var stats = CharacterPlayerStats(player);
                flame.Start(source, now, stats.GetValueOrDefault(Stat.FireDamageTakenPerSecondWhileFlameTouched),
                    stats.GetValueOrDefault(Stat.LoseAdrenalineOnLosingFlameTouched) != 0, player);
                if (stats.GetValueOrDefault(Stat.GainAdrenalineOnGainingFlameTouched) != 0
                    && !AlreadyHasAdrenaline(player, now, stats))
                {
                    player.WardBreak.SustainAdrenaline(now);
                    OnAdrenalineGainedLocked(player, now, stats);
                }
                player.Area.Buffs.Set(player.Id, new(FlameTouchedBuffRow, player.Id));
                SkillDynamic.MarkChanged(player, SkillDynamicKey.PlayerBurning);
                MarkPlayerStats(player, PlayerStatStep.Sources);
            }

            RecomputePoolsAndSpeed(player);
            toggled = true;
            return [];
        });
        if (toggled) await SendWardBreak(player);
        return (toggled, activated);
    }

    static void AdvanceFlameTouchedDamage(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        if (FlameTouchedOf(player) is not { } flame) return;
        ReconcileFlameTouched(player, now);
        flame.Settle(now, player);
        TakeSelfFireDamage(player, now, stats, flame.Exposure);
    }
}
