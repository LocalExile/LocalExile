using GameServer.Core.Protocol.Instance;

/// <summary>
/// The currencies an account has used, for the Currency Orb Charge Effect (MtxTypes 4079: "You are able to pick from a
/// number of different currency types, as long as you have used the currency before"). The Cosmetics tab offers a tier
/// (an orb) only when the Player component's 9 raw bytes at +0x1e8 have the bit its <c>TieredMicrotransactionsVisuals</c>
/// row names (0x140cdbf20: byte n &gt;&gt; 3, mask 1 &lt;&lt; (n &amp; 7); tier 1, Transmutation, is always offered). The
/// creation blob sends them zero; S→C 0x2bc to the Player component with only flag bit 9 (0x200) carries them (update
/// reader 0x141e85520). A use is recorded account-wide when it is committed, and the bits go out on entering an area and
/// when a use adds one.
/// </summary>
public static partial class Game
{
    const string UsedCurrenciesKey = "game.used-currencies.v1";
    const ushort PlayerUsedCurrencyFlag = 0x200;

    static Func<Player, byte[], byte[]>? _usedCurrencyBitsHook;

    /// <summary>A mod's used-currency bits: receives the player and the account's bits (9 bytes) and returns the bits to
    /// use, both for the Cosmetics tab's offer and for the picks the server keeps. A mod sets it when it loads and puts
    /// null back when it unloads.</summary>
    public static Func<Player, byte[], byte[]>? UsedCurrencyBitsHook
    {
        get => Volatile.Read(ref _usedCurrencyBitsHook);
        set => Volatile.Write(ref _usedCurrencyBitsHook, value);
    }

    /// <summary>The account's used-currency bits (+0x1e8), all clear for none or no account, as
    /// <see cref="UsedCurrencyBitsHook"/> changes them.</summary>
    public static byte[] UsedCurrencyBits(Player player)
    {
        var bits = new byte[9];
        if (Saves.IsOpen && player.Character.Account is { } account)
            foreach (int bit in ParseUsedCurrencies(AccountStash.For(account, Items ?? ItemsFor(player)).ModuleData(UsedCurrenciesKey)))
                bits[bit >> 3] |= (byte)(1 << (bit & 7));
        if (Volatile.Read(ref _usedCurrencyBitsHook) is { } hook)
        {
            try
            {
                if (hook(player, (byte[])bits.Clone()) is { Length: 9 } changed) return changed;
            }
            catch (Exception ex) { Console.WriteLine($"[events] Game.UsedCurrencyBitsHook failed: {ex.Message}"); }
        }
        return bits;
    }

    /// <summary>S→C 0x2bc of the player's merged +0x1e8 bitset (hideout unlocks + used currencies); nothing when no
    /// used-currency bit is set (the creation blob already carries the hideout unlocks).</summary>
    public static Task SendUsedCurrencies(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return Task.CompletedTask;
        var used = UsedCurrencyBits(player);
        if (used.All(b => b == 0)) return Task.CompletedTask;
        var merged = ComputePlayerRaw9(player, usedCurrencies: used);
        return SendOwnWorldRecord(player, PlayerUsedCurrencyUpdate(player.Id, merged), "0x02bc player +0x1e8 (used currencies + hideout unlocks)");
    }

    /// <summary>Runs in the same save transaction as consumption. Only a new unlock needs a private update.</summary>
    internal static bool RecordCurrencyUse(Player player, uint currencyTypeHash)
    {
        if (player.Character.Account is not { } account || ItemsFor(player).ByHash(currencyTypeHash)?.Name is not { } name
            || CosmeticEffects.CurrencyUseBit(name) is not int bit) return false;
        return AccountStash.For(account, Items ?? ItemsFor(player)).ChangeModuleData(UsedCurrenciesKey, text =>
        {
            var used = ParseUsedCurrencies(text);
            return used.Add(bit) ? string.Join(",", used) : null;
        });
    }

    // Validate picks and old saves before caching the worn list. No stash reads on the per-hit stat path.
    public static byte AllowedCosmeticOption(Player player, uint hash, byte option) =>
        option <= 1 || MtxEffects.Of(hash) is not { ActiveTierStat: > 0 }
            || CosmeticEffects.CurrencyTierUnlocked(option, UsedCurrencyBits(player)) ? option : (byte)1;

    static SortedSet<int> ParseUsedCurrencies(string? text) =>
        [.. (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => int.TryParse(s, out int b) ? b : -1).Where(b => b is >= 0 and < 72)];

    /// <summary>0x2bc to the Player component: flag bit 9 and the 9 bytes for +0x1e8.</summary>
    public static byte[] PlayerUsedCurrencyUpdate(uint playerId, byte[] bits) =>
        bits.Length != 9 ? throw new ArgumentException("the Player component's +0x1e8 is 9 bytes", nameof(bits))
            : InstanceEntities.ComponentUpdate(playerId, PlayerObject.PlayerComponentIndex,
                new BlobWriter().U16(PlayerUsedCurrencyFlag).Bytes(bits).ToArray());
}
