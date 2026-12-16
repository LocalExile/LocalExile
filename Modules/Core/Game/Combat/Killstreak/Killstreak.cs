using GameServer.Core;

/// <summary>
/// The kill streak that microtransactions show (BuffDefinitions 2104 mtx_killstreak_stack, stat mtx_current_killstreak_stacks): one
/// stack per kill while a worn cosmetic has one of the stats below. It runs on Rampage's clock and its 5 s window (no client table
/// names a window for this one) and grants nothing: the buff and the count are all there is.
/// </summary>
public static partial class Game
{
    public const ushort KillstreakBuffRow = 2104;
    // Weak per-victim dedup matching RampageSession.creditedKills: prevents double-counting without pinning corpses.
    static readonly RuleTable<Player, System.Runtime.CompilerServices.ConditionalWeakTable<object, object>> KillstreakKills = new();

    // The cosmetics' own stats that make the streak count (Client/Game.exe virtual_player_gain_mtx_killstreak_stacks).
    static bool IsKillstreakTrackStat(uint stat) => stat is
        Stat.MtxKnightlordCloakTrackKillstreaks or Stat.MtxKillstreakHelmetTrackKillstreaks
        or Stat.MtxClockworkHeartTrackKillstreaks or Stat.MtxAnnihilationWandTrackKillstreaks
        or Stat.MtxMapDeviceTrackKillstreaks or Stat.MtxCorruptionBackAttachmentTrackKillstreaks
        or Stat.MtxCorruptionWeaponEffectTrackKillstreak;

    static bool KillstreakTracked(Player player)
    {
        var equipped = WornCosmetics(player);
        for (int i = 0; i < equipped.Count; i++)
        {
            var worn = equipped[i];
            if (worn.Slot == 49 || MtxEffects.Of(worn.MtxTypeHash) is not { } fx) continue;
            var stats = fx.Stats;
            for (int j = 0; j < stats.Count; j++)
                if (stats[j].Value > 0 && IsKillstreakTrackStat(stats[j].Stat)) return true;
            if (fx.TierCount > 0)
            {
                var tierStats = fx.StatsAtTier(fx.ResolveTier(worn.Option));
                for (int j = 0; j < tierStats.Count; j++)
                    if (tierStats[j].Value > 0 && IsKillstreakTrackStat(tierStats[j].Stat)) return true;
            }
        }
        return false;
    }

    static double KillstreakNow(Player player) =>
        Math.Max(ProjectileWorldTime(player), AreaTime(player));

    // One stack for a kill, with the rest of what a lethal hit records (CaptureLethalStateLocked), and for a party member's
    // kill that Gravebind credits (ShareKill).
    static void KillstreakOnKillLocked(Player player, SpawnedMonster target)
    {
        if (!target.Hostile || player.PlayerLife == 0 || !CurrentGameWork || player.Closed || player.LeavingArea
            || player.RageRetired || player.Paused || !KillstreakTracked(player)
            || !KillstreakKills.GetOrCreateValue(player).TryAdd(target, target)) return;
        player.Killstreak.GainQualified(KillstreakNow(player));
        PresentStats(player);
    }

    /// <summary>The streak's buff and count, where they differ from what the client has: after a kill, at the streak's end, at death
    /// and when the cosmetic comes off.</summary>
    public static byte[]? KillstreakPresentation(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.RageRetired) return null;
        if (player.Killstreak.Current == default && player.SentKillstreak == default) return null;
        double now = KillstreakNow(player);
        player.Killstreak.Advance(now);
        if (player.PlayerLife == 0 || !KillstreakTracked(player)) player.Killstreak.Clear();
        var value = player.Killstreak.Current;
        if (value.Active)
        {
            double wakeIn = value.ExpiresAt is double until ? Math.Max(0, until - AreaTime(player)) + 1e-6
                : value.RemainingSeconds(now) + 1e-6;
            PresentIn(player, wakeIn);
        }
        if (value == player.SentKillstreak) return null;
        if (value.Active)
        {
            double left = value.RemainingSeconds(now);
            player.Area.Buffs.Set(player.Id, new(KillstreakBuffRow, player.Id, U68: Buff.Seconds(left), Stacks: (ushort)value.Stacks,
                KeepInstance: true));
        }
        else player.Area.Buffs.Clear(player.Id, KillstreakBuffRow, player.Id);
        if (value.Stacks != player.SentKillstreak.Stacks)
            SetStats(player, player.Id, [(Stat.MtxCurrentKillstreakStacks, value.Stacks)]);
        player.SentKillstreak = value;
        return null;
    }

    static Task SendKillstreak(Player player) =>
        Send(player, [], null, atGate: () => KillstreakPresentation(player));
}
