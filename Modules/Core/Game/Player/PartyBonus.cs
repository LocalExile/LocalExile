using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    sealed class PartyMembersRegistration(Func<Player, IReadOnlyList<Player>> provider) : IDisposable
    {
        public void Dispose() => Interlocked.CompareExchange(ref partyMembersProvider, null, provider);
    }

    static volatile Func<Player, IReadOnlyList<Player>>? partyMembersProvider;

    public static IDisposable RegisterPartyMembers(Func<Player, IReadOnlyList<Player>> provider)
    {
        partyMembersProvider = provider;
        return new PartyMembersRegistration(provider);
    }

    internal static IReadOnlyList<Player>? HumanPartyMembers(Player player) => partyMembersProvider?.Invoke(player);

    // Party scaling:
    // - Monster life per additional player: +50% normal, +60% magic, +80% rare, +100% unique (client.db GameConstants,
    //   the party panel 0x14023bbc0).
    // - Item quantity per additional player: +23% (PartyQuantityBonusPerAdditionalPlayer), +53% in HardMode
    //   (PartyQuantityBonusPerAdditionalPlayerHardMode); no item rarity (PartyRarityBonusPerAdditionalPlayer 0).
    // - Currency and gold: +100% more per additional player (3.26.0 patch notes). Divination cards are not named there; they
    //   drop at the solo rate (not an item class of the party panel).
    // - Uniques: the poewiki Partying table (27%/17% quantity/rarity equivalent for 2 players up to 112%/65% for 6)
    //   multiplies out to about +50% uniques per additional player.
    // - A mercenary is not a party member (3.29.0 patch notes): it adds no monster life, quantity or rarity.
    // - Loot: only living party members in the same instance (and within 220 cells of a kill) count; party members AFK in
    //   another instance or a hideout add nothing.
    // - Monster life: the declared party counts (human members, no mercenary), with no alive / in-instance / proximity
    //   filter, because monsters spawn before the other members arrive.
    // The quantity bonus applies to monster drops and to strongboxes other than Cartographer's and Diviner's; never to
    // map drops or fixed league reward chests.
    const double PartyLootProximityCells = 220.0;
    const double PartyLootProximitySq = PartyLootProximityCells * PartyLootProximityCells;
    const double PartyUniquePerPlayer = 0.5;

    /// <summary>The items a party drops more of: armour, jewellery, gems and unique items (ClientStrings
    /// PartyModifierInfoHoverLootNoArgs, 3.29.3 client: "Armour, Jewellery, Currency, Gold, Gems and Unique Items";
    /// currency and gold have their own factor). Weapons, flasks, jewels, cards and the rest drop at the solo rate.</summary>
    public static bool IsPartyScaled(ItemDrops.Drop drop) =>
        drop.Item.Rarity == ItemRarity.Unique
        || drop.Type.Class is "StackableCurrency" or "Body Armour" or "Helmet" or "Gloves" or "Boots" or "Shield" or "Quiver"
            or "Ring" or "Amulet" or "Belt" or "Active Skill Gem" or "Support Skill Gem";

    /// <summary>Cached delegate of <see cref="IsPartyScaled"/> for <see cref="DropCategoryMultipliers.PartyScaled"/>.</summary>
    public static readonly Func<ItemDrops.Drop, bool> PartyScaledRule = IsPartyScaled;

    static readonly (int NormalLife, int MagicLife, int RareLife, int UniqueLife, double QtyNormal, double QtyHardMode) PartyConstants = LoadPartyConstants();

    static (int, int, int, int, double, double) LoadPartyConstants()
    {
        int normal = 50, magic = 60, rare = 80, unique = 100;
        double qtyNormal = 0.23, qtyHard = 0.53;
        if (ClientTables.Has("GameConstants"))
        {
            foreach (var row in ClientTables.Table("GameConstants"))
            {
                string id = row.Text("Id") ?? "";
                int val = row.Int("Value");
                switch (id)
                {
                    case "PartyNormalMonsterLifePerAdditionalPlayer": normal = val; break;
                    case "PartyMagicMonsterLifePerAdditionalPlayer": magic = val; break;
                    case "PartyRareMonsterLifePerAdditionalPlayer": rare = val; break;
                    case "PartyUniqueMonsterLifePerAdditionalPlayer": unique = val; break;
                    case "PartyQuantityBonusPerAdditionalPlayer": qtyNormal = val / 100.0; break;
                    case "PartyQuantityBonusPerAdditionalPlayerHardMode": qtyHard = val / 100.0; break;
                }
            }
        }
        return (normal, magic, rare, unique, qtyNormal, qtyHard);
    }

    /// <summary>The party's item multipliers for one kill: <see cref="Quantity"/> for armour, jewellery and gems,
    /// <see cref="Currency"/> for currency and gold, <see cref="Unique"/> for the unique chance.</summary>
    public readonly record struct PartyFactors(double Quantity, double Currency, double Unique)
    {
        public static PartyFactors Solo { get; } = new(1.0, 1.0, 1.0);
    }

    /// <summary>The additional players that count for party scaling: living members of the player's party in the same
    /// instance (within 220 cells of <paramref name="killAt"/> when given). Party members elsewhere (AFK in a hideout, or
    /// gone through a portal) count for nothing. Only a party size set without a party id (headless checks) counts as set.</summary>
    public static int EffectiveExtraPartyPlayers(Player player, (int X, int Y)? killAt = null)
    {
        int declaredExtra = player.PartySize - 1;
        if (declaredExtra <= 0) return 0;
        uint party = player.PartyId;
        var inst = player.Instance;
        if (party == 0 || inst is null) return declaredExtra;
        double now = killAt is not null ? AreaTime(player) : 0;
        int nearbyLiving = 0;
        foreach (var peer in inst.PlayersExcept(player.Id))
        {
            if (peer.PartyId != party || peer.Closed || peer.LeavingArea || peer.PlayerLife == 0) continue;
            if (killAt is { } at)
            {
                var pos = peer.Walk.Position(now);
                double dx = pos.X - at.X, dy = pos.Y - at.Y;
                if (dx * dx + dy * dy > PartyLootProximitySq) continue;
            }
            nearbyLiving++;
        }
        return Math.Min(declaredExtra, nearbyLiving);
    }

    static readonly string[] PartyMonsterLifeInputs = ["players", "rarity", "per_player"];
    static readonly string[] PartyItemQuantityInputs = ["extra_players", "per_player"];

    // The leader's option applies in campaign combat at area level 67 or below. Use the lowest
    // active human in the same instance, so a party member in town cannot downscale this fight.
    internal static int EffectivePartyLevel(Player player)
    {
        int level = player.Pools.Level;
        uint party = player.PartyId;
        if (party == 0 || !player.PartyLevelDownscaling || player.Instance is not { } instance
            || !IsCampaignCombatArea(player.Layout.Id) || ServerLevels.AreaLevel(player.Layout.Id) > 67)
            return level;
        foreach (var peer in instance.Presence.PlayersSnapshot)
            if (peer.Id != player.Id && peer.PartyId == party && ReferenceEquals(peer.Instance, instance)
                && InstancePresence.IsInGame(peer) && peer.PendingTransfer is null && !peer.Paused && peer.PlayerLife > 0)
                level = Math.Min(level, peer.Pools.Level);
        return level;
    }

    internal static Task UpdatePartyDownscaledLevel(Player player)
    {
        if (!player.Connection.PlayerSent || player.Closed || player.LeavingArea) return Task.CompletedTask;
        int effective = EffectivePartyLevel(player);
        byte send = effective < player.Pools.Level ? (byte)effective : (byte)0;
        return send != player.PartyDownscaledLevelSent ? Program.SendPartyModifiers(player, send) : Task.CompletedTask;
    }

    static double PartyOutgoingDamageFactor(Player player)
    {
        if (player.PartyId == 0 || !player.PartyLevelDownscaling || player.Instance is null
            || !IsCampaignCombatArea(player.Layout.Id) || ServerLevels.AreaLevel(player.Layout.Id) > 67) return 1;
        int actual = player.Pools.Level, effective = EffectivePartyLevel(player);
        if (effective >= actual) return 1;
        // shortcut: use the native level damage curve until retail downscaled damage is measured.
        return Monsters.BaseDamage(effective) is > 0 and var low && Monsters.BaseDamage(actual) is > 0 and var high
            ? Math.Min(1, (double)low / high) : 1;
    }

    public static int PartyMonsterLife(Player player, MonsterRarity rarity)
    {
        int players = player.PartySize;
        int extra = players - 1;
        if (extra <= 0) return 0;
        int perPlayer = rarity switch
        {
            MonsterRarity.Magic => PartyConstants.MagicLife,
            MonsterRarity.Rare => PartyConstants.RareLife,
            MonsterRarity.Unique => PartyConstants.UniqueLife,
            _ => PartyConstants.NormalLife,
        };
        int code = extra * perPlayer;
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("party_monster_life_+%", code, PartyMonsterLifeInputs,
                [players, (int)rarity, perPlayer], LeagueFor(player)), 0, int.MaxValue);
    }

    /// <summary>The party's item multipliers (<see cref="PartyFactors"/>) for a kill at <paramref name="killAt"/>, with the
    /// counted players found once.</summary>
    public static PartyFactors PartyFactorsOf(Player player, (int X, int Y)? killAt = null)
    {
        int extra = EffectiveExtraPartyPlayers(player, killAt);
        if (extra <= 0) return PartyFactors.Solo;
        var league = LeagueFor(player);
        double perPlayer = league.HardMode ? PartyConstants.QtyHardMode : PartyConstants.QtyNormal;
        double qtyFactor = 1.0 + extra * Math.Max(0.0, perPlayer);
        if (Quantities.HasOverrides)
            qtyFactor = Math.Max(0, Quantities.OfDouble("party_item_quantity_factor", qtyFactor, PartyItemQuantityInputs,
                [extra, perPlayer], league));
        return new(qtyFactor, 1.0 + extra, 1.0 + extra * PartyUniquePerPlayer);
    }
}
