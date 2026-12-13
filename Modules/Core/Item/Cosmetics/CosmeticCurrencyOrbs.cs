namespace GameServer.Modules.CosmeticsAndPets;

// The Currency Orb Charge Effect offers an orb only for a currency the account has used (Game.UsedCurrencies.cs keeps
// them): on entering an area the player gets the account's used-currency bits.
public static class CosmeticCurrencyOrbs
{
    internal static Task Send(Player player) => SendUsedCurrencies(player);
}
