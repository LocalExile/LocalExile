using GameServer.Core;

/// <summary>
/// The kill streak that microtransactions show (BuffDefinitions 2104 mtx_killstreak_stack, stat mtx_current_killstreak_stacks): one
/// stack per kill while a worn cosmetic has one of the stats below. It runs on Rampage's clock and its 5 s window (no client table
/// names a window for this one) and grants nothing: the buff and the count are all there is.
/// </summary>
public static partial class Game
{
    public const ushort KillstreakBuffRow = 2104;

    // The cosmetics' own stats that make the streak count.
    static readonly uint[] KillstreakTrackStats =
    [
        Stat.MtxKnightlordCloakTrackKillstreaks, Stat.MtxKillstreakHelmetTrackKillstreaks, Stat.MtxClockworkHeartTrackKillstreaks,
        Stat.MtxAnnihilationWandTrackKillstreaks, Stat.MtxMapDeviceTrackKillstreaks, Stat.MtxCorruptionBackAttachmentTrackKillstreaks,
        Stat.MtxCorruptionWeaponEffectTrackKillstreak,
    ];

    static bool KillstreakTracked(Player player) =>
        CosmeticStats(player).Any(s => s.Value > 0 && KillstreakTrackStats.Contains(s.Stat));

    // One stack for a kill, with the rest of what a lethal hit records (CaptureLethalStateLocked).
    static void KillstreakOnKillLocked(Player player, SpawnedMonster target)
    {
        if (!target.Hostile || player.PlayerLife == 0 || !CurrentGameWork || player.Closed || player.LeavingArea
            || !KillstreakTracked(player)) return;
        player.Killstreak.GainQualified(ProjectileWorldTime(player));
        PresentStats(player);
    }

    /// <summary>The streak's buff and count, where they differ from what the client has: after a kill, at the streak's end, at death
    /// and when the cosmetic comes off.</summary>
    public static byte[]? KillstreakPresentation(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.RageRetired) return null;
        double now = ProjectileWorldTime(player);
        player.Killstreak.Advance(now);
        if (player.Killstreak.Current.Stacks == 0 && player.SentKillstreak == 0) return null;
        if (player.PlayerLife == 0 || !KillstreakTracked(player)) player.Killstreak.Clear();
        var value = player.Killstreak.Current;
        if (value.Active)
        {
            double left = value.RemainingSeconds(now);
            player.Area.Buffs.Set(player.Id, new(KillstreakBuffRow, player.Id, U68: Buff.Seconds(left), Stacks: (ushort)value.Stacks,
                KeepInstance: true));
            PresentIn(player, left);
        }
        else player.Area.Buffs.Clear(player.Id, KillstreakBuffRow, player.Id);
        if (value.Stacks != player.SentKillstreak)
            SetStats(player, player.Id, [(Stat.MtxCurrentKillstreakStacks, value.Stacks)]);
        player.SentKillstreak = value.Stacks;
        return null;
    }

    static Task SendKillstreak(Player player) =>
        Send(player, [], null, atGate: () => KillstreakPresentation(player));
}
