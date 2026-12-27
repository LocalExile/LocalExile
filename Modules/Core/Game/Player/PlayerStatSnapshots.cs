using System.Net.Sockets;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    // The player's stats as its client gets them. Under a trap's degeneration the pools only fall: the client steps them
    // up by these rates between updates, so they go as 0.
    // Whether the client is sent its life and energy shield recovery as 0 (ClientStats): then it predicts no rise.
    public static bool ClientLifeRecoveryZeroed(Player player) =>
        player.TrapDegenPerSecond > 0 || SiphoningDegenerationActive(player) || ChargeDegenerationActive(player)
        || HerEmbraceOf(player).Until > ResourceEffectsTime(player) || FlameTouchedActive(player)
        || player.UtilityFlaskEffects.HasSelfDamage;

    // Whether the client must suppress positive mana recovery: Soul Catcher's effect or a Mana Siphoner's ring, which block
    // mana recovery on the server (ManaRecoveryBlocked) but are no stat the client reads.
    public static bool ClientManaRecoveryZeroed(Player player) => NonStatManaRecoveryBlocked(player, AreaTime(player));

    // The mana recovery block the client was last sent, per player: its pools go out again once when it changes.
    static readonly RuleTable<Player, StrongBox<bool>> ManaRecoveryZeroSent = new();

    public static List<(uint, int)> ClientStats(Player player, List<(uint Key, int Value)> stats)
    {
        bool zeroed = ClientLifeRecoveryZeroed(player);
        var (extraLife, extraMana) = PredictedRecovery(player);
        // A recovery ceiling below the maximum (Ghost Dance, Divine Shield): a stat republish sends the same 0 as
        // SendPlayerEnergyShield, or the client would predict past the ceiling until the next recovery tick.
        for (int i = 0; i < stats.Count; i++)
        {
            var (key, value) = stats[i];
            if (key == Stat.LifeRecoveryPerMinute)
            {
                if (player.PetrifiedBlood.SentRecoveryBlocked == true) value = 0;
                stats[i] = (key, zeroed ? 0 : ActorScale.Saturate((long)value + extraLife));
            }
            else if (key == Stat.EnergyShieldRecoveryPerMinute)
            {
                if (zeroed) stats[i] = (key, 0);
                else if (value > 0) stats[i] = (key, EnergyShieldRecoveryRateToSend(player, CharacterPlayerStats(player), value));
            }
        }
        int manaRate = stats.FindIndex(s => s.Key == Stat.ManaRecoveryPerMinute);
        if (manaRate >= 0)
        {
            bool manaZeroed = ClientManaRecoveryZeroed(player);
            if (manaZeroed)
            {
                // A partial update may omit the loss stat. Only recovery stops, so predict the full ongoing drain.
                double loss = PanelStats.ManaLossPerMinute(CharacterPlayerStats(player).GetValueOrDefault, player.Pools.Mana);
                stats[manaRate] = (Stat.ManaRecoveryPerMinute, (int)Math.Max(int.MinValue, -Math.Round(loss)));
            }
            else if (extraMana > 0)
                stats[manaRate] = (Stat.ManaRecoveryPerMinute, ActorScale.Saturate((long)stats[manaRate].Value + extraMana));
            // The client's globe ran ahead on the old rate until this publish: the server's mana goes out again once.
            var sent = ManaRecoveryZeroSent.GetValue(player, static _ => new());
            if (sent.Value != manaZeroed) { sent.Value = manaZeroed; player.Frames.Area?.Life.ResendPools(player); }
        }
        int? count = null, chance = null;
        foreach (var (key, value) in stats)
        {
            if (key == RecentEnemyHits.Counter) count = value;
            if (key == RecentEnemyHits.VirtualChance) chance = value;
        }
        if (count is int c && chance is int h) player.PresentedRecentEnemyHits = (c, h);
        var client = stats.Where(s => StatCatalog.IsClientId(s.Key)).Select(s => (s.Key, s.Value)).ToList();
        ApplyActiveChannelClientStats(player, client);
        return client;
    }

    /// <summary>Some of the player's stats now (the Stats component writes the changed ones at the frame's start).</summary>
    public static byte[] PlayerStatsUpdateAtGate(Player player, IReadOnlyList<(uint Key, int Value)> stats)
    {
        foreach (var (key, value) in ClientStats(player, [.. stats])) player.Area.Stats.SetForPlayer(player, key, value);
        return [];
    }

    // A stats message (S→C 0x1b3) written for an area's entity (AreaStats.Written). The client sets each stat it lists
    // and tells the stat's listeners whether the value changed or not; for a movement stat (0x141ea3840 / 0x141e827a0:
    // movement_velocity_+%, virtual_action_speed_+%, movement_velocity_cap and 0x7b5) the Actor runs its active MoveTo's
    // piece again from the cell the actor stands on at the newly published speed.
    static void RelayWalkForStats(GameArea area, uint id, IReadOnlyList<(uint Key, int Value)> stats)
    {
        bool hasWalkStat = false;
        for (int i = 0; i < stats.Count; i++)
        {
            uint key = stats[i].Key;
            if (key is Stat.MovementVelocityPlusPct or Stat.VirtualActionSpeedPlusPct or Stat.MovementVelocityCap or 0x7b5)
            {
                hasWalkStat = true;
                break;
            }
        }
        if (!hasWalkStat) return;
        if (area.Monsters.TryGetValue(id, out var monster))
        {
            double frameStart = area.Time;
            foreach (var player in InGame.Keys)
            {
                if (!ReferenceEquals(player.Frames.Area, area)) continue;
                if (player.Connection.LockstepClient && player.Connection.LockstepFrame is { } frame)
                {
                    frameStart = frame.Start;
                    StepWalkers(player, frameStart);
                    break;
                }
            }
            if (monster.Walk.Moving(frameStart))
                monster.Walk.Relay(frameStart);
            return;
        }
        foreach (var player in InGame.Keys)
        {
            if (player.Id != id || !ReferenceEquals(player.Frames.Area, area)) continue;
            if (!player.Connection.LockstepClient)
            {
                player.ApplyMovementSpeedAt(AreaTime(player));
                continue;
            }
            if (player.Connection.LockstepFrame is not { } frame) continue;
            StepWalkers(player, frame.Start);
            if (ChargeSessions.TryGetValue(player, out var charges)) charges.SettleDegeneration(frame.Start);
            player.ApplyMovementSpeedAt(frame.Start, forceRelay: true);
            RefreshShieldChargeArrival(player);
        }
    }

    // InstanceProtocol.CompactUInt, read back.
    static uint ReadCompactUInt(byte[] bytes, ref int at)
    {
        byte first = bytes[at];
        int length = first switch { < 0x80 => 1, < 0xc0 => 2, < 0xe0 => 3, < 0xf0 => 4, _ => 5 };
        if (at + length > bytes.Length) { at = bytes.Length; return 0; }
        uint value;
        if (length == 5) value = (uint)(bytes[at + 1] << 24 | bytes[at + 2] << 16 | bytes[at + 3] << 8 | bytes[at + 4]);
        else
        {
            value = (uint)(first & (0x7f >> (length - 1)));
            for (int i = 1; i < length; i++) value = value << 8 | bytes[at + i];
        }
        at += length;
        return value;
    }

    // Every full player stat/Actor refresh shares this gate, including refreshes caused by other mechanics.
    // Otherwise a packet prepared before expiry could overwrite a newer Fortification expiry update.
    public static Task SendPlayerStatSnapshot(Player player,
        Func<byte[]> packet, string? label) => SendPlayerStatSnapshot(player, () =>
        {
            byte[] bytes = packet();
            return bytes.Length == 0 ? [] : [bytes];
        }, label);

    public static Task SendPlayerStatSnapshot(Player player,
        Func<byte[][]> packets, string? label) => SendWorldRecords(player, player.Id, () =>
        {
            if (!CurrentGameRules || player.Closed || player.LeavingArea || player.RageRetired) return null;
            return WithOwnAuraRecords(player, packets);
        }, label);

    // Both skill publishers use the gate's membership diff for subsequent gameplay work. An unframed
    // predictive tick normally leaves that callback queued until the entire tick has returned.
    static async Task SendSkillSnapshot(Player player, Func<byte[][]> packets, string label)
    {
        await SendPlayerStatSnapshot(player, packets, label);
        if (!player.Connection.LockstepClient && QuestKillCommitOutput is null && !InAreaFrame(player))
            await Program.FlushSendBatch(player);
    }

    // InstanceProtocol.CompactInt, read back: 7, 14, 21 or 28 bits with their sign, or 0xf0 and a u32.
    static int ReadCompactInt(byte[] bytes, ref int at)
    {
        byte first = bytes[at];
        int length = first switch { < 0x80 => 1, < 0xc0 => 2, < 0xe0 => 3, < 0xf0 => 4, _ => 5 };
        if (at + length > bytes.Length) { at = bytes.Length; return 0; }
        int value;
        if (length == 5) value = bytes[at + 1] << 24 | bytes[at + 2] << 16 | bytes[at + 3] << 8 | bytes[at + 4];
        else
        {
            int bits = 7 * length;
            value = first & (0x7f >> (length - 1));
            for (int i = 1; i < length; i++) value = value << 8 | bytes[at + i];
            if ((value & 1 << (bits - 1)) != 0) value -= 1 << bits;
        }
        at += length;
        return value;
    }
}
