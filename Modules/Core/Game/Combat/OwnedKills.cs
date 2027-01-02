using GameServer.Core.Protocol.Instance;

// Kills by what the player owns. A kill by the player's own totem, trap or mine, or by their minion, reaches
// GameEvents.Kill with PlayerKill false, and the effects that read PlayerKill are not changed here. Those kill sites
// mark the monster before its kill is committed, so an on-kill rule whose own reference counts such kills as its
// owner's can ask KilledByPlayerOrOwned. kill.Conn is the owner.
public static partial class Game
{
    static readonly RuleTable<SpawnedMonster, object> OwnedKills = new();
    static readonly RuleTable<SpawnedMonster, object> TotemKills = new();
    static readonly object Owned = new();

    /// <summary>Marks that the player's own totem, trap, mine or minion dealt the killing hit (<paramref name="life"/>
    /// 0). Under the Monsters lock, before the kill is committed.</summary>
    public static void OwnedKillLocked(SpawnedMonster m, uint life)
    {
        if (life == 0) OwnedKills.AddOrUpdate(m, Owned);
        else if (life == 1) MapFinalGasp.MarkOwned(m);   // a lethal hit left a Final Gasp ghost at 1 life
    }

    /// <summary>A kill by what the player owns counts as the player's own when a mod says so
    /// (<see cref="GameEvents.OwnedKillCountsAsYours"/>): their on-kill effects, charges and kill events then run for it too.</summary>
    static bool CountsAsPlayerKill(Player player, SpawnedMonster m, bool playerKill) =>
        playerKill || (GameEvents.OwnedKillCountsAsYours.Any && OwnedKills.TryGetValue(m, out _)
            && GameEvents.RunOwnedKillCountsAsYours(player, m));

    /// <summary>Marks that the player's own totem dealt the killing hit (<paramref name="life"/> 0).</summary>
    public static void TotemKillLocked(SpawnedMonster m, uint life)
    {
        if (life == 1) MapFinalGasp.MarkOwned(m);
        if (life != 0) return;
        OwnedKills.AddOrUpdate(m, Owned);
        TotemKills.AddOrUpdate(m, Owned);
    }

    /// <summary>Whether the monster was killed by the player's totem.</summary>
    public static bool IsTotemKill(SpawnedMonster m) => TotemKills.TryGetValue(m, out _);

    /// <summary>The player's own kill, or their totem's, trap's, mine's or minion's.</summary>
    public static bool KilledByPlayerOrOwned(KillContext kill) =>
        kill.PlayerKill || OwnedKills.TryGetValue(kill.Monster, out _);

    public const int GravebindRadius = 40;
    const int PassiveGravebindRadius = 60;
    static readonly RuleTable<SpawnedMonster, object> GravebindPartyClaims = new();

    readonly record struct EquipmentKillSource(uint Host, int Chance);
    sealed record EquippedLocalKillFlags(PlayerInventories Items, long Changes, long GemContent, HashSet<uint>? Inactive, long ModsRevision,
        object? EnergyBlade, bool HasGravebind, bool HasCreateFungalGroundOnKill, EquipmentKillSource[] SocketedSpells,
        EquipmentKillSource[] ShockedKillSpells, EquipmentKillSource[] BloodRage, EquipmentKillSource? AnimateWeapon,
        bool HasTentacleSmash, bool HasStalkingPustule);
    static readonly RuleTable<Player, EquippedLocalKillFlags> EquippedLocalKillFlagsByPlayer = new();

    static EquippedLocalKillFlags ReadEquippedLocalKillFlags(Player player)
    {
        var items = ItemsOf(player);
        // Ordinary gem XP and flask charges replace immutable records without changing these flags.
        // GemContent also catches unsaved equipment and socket edits.
        long changes = items.Changes, layout = items.GemContent;
        var inactive = InactiveItems.GetValueOrDefault(CharacterName(player));
        var mods = ItemsFor(player).Mods;
        long revision = mods.Revision;
        // Energy Blade replaces the weapons: their kill mods do not apply while it lasts.
        var blade = CurrentEnergyBlade(player);
        if (EquippedLocalKillFlagsByPlayer.TryGetValue(player, out var cached)
            && ReferenceEquals(cached.Items, items)
            && cached.Changes == changes && cached.GemContent == layout
            && SameInactiveItems(cached.Inactive, inactive)
            && cached.ModsRevision == revision && ReferenceEquals(cached.EnergyBlade, blade))
            return cached;

        bool gravebind = false;
        bool fungalOnKill = false;
        EquipmentKillSource? animateWeapon = null;
        List<EquipmentKillSource>? socketedSpells = null, shockedKillSpells = null, bloodRage = null;
        foreach (var (row, equipped) in EnergyBladeEquipment(player, items.EquipmentSnapshot()))
        {
            if (inactive?.Contains(equipped.Id) == true) continue;
            if (!gravebind && ItemModStats.LocalValue(equipped.Item, mods, Stat.LocalDisplayEnemiesKilledNearbyCountAsBeingKilledByYou) != 0)
                gravebind = true;
            if (!fungalOnKill && ItemModStats.LocalValue(equipped.Item, mods, Stat.LocalDisplayTriggerLevelXCreateFungalGroundOnKill) > 0)
                fungalOnKill = true;
            if (row is PlayerInventories.Ring1 or PlayerInventories.Ring2 or PlayerInventories.Ring3
                && equipped.Item.Sockets.Any(socket => socket.Gem is not null)
                && ItemModStats.LocalValue(equipped.Item, mods, Stat.LocalDisplayChanceToTriggerSocketedSpellOnKillPct)
                    is > 0 and var chance)
                (socketedSpells ??= []).Add(new(equipped.Id, chance));
            if (equipped.Item.Sockets.Any(socket => socket.Gem is not null)
                && PlainItemSum(equipped.Item, mods).GetValueOrDefault(Stat.CastLinkedSpellsOnShockedEnemyKillPct)
                    is > 0 and var shockedChance)
                (shockedKillSpells ??= []).Add(new(equipped.Id, shockedChance));
            if (row is PlayerInventories.Weapon1 or PlayerInventories.Offhand1
                && ItemModStats.LocalValue(equipped.Item, mods, Stat.LocalDisplayTriggerLevel1BloodRageOnKillChancePct)
                    is > 0 and var bloodRageChance)
                (bloodRage ??= []).Add(new(equipped.Id, bloodRageChance));
            // Jorrhast's chance is a global stat despite its name. Its grant is on the active two-handed weapon.
            if (row == PlayerInventories.Weapon1 && equipped.Item.Rarity == ItemRarity.Unique
                && PlainItemSum(equipped.Item, mods).GetValueOrDefault(Stat.LocalDisplayCastAnimateWeaponOnKillPctChance)
                    is > 0 and var animateChance)
                animateWeapon = new(equipped.Id, animateChance);
        }
        bool hasTentacleSmash = false, hasStalkingPustule = false;
        foreach (var grant in WornGrantedSkillsOf(player))
        {
            if (inactive?.Contains(grant.Host) == true) continue;
            if (grant.EffectId == TentacleSmashEffect) hasTentacleSmash = true;
            else if (grant.EffectId == StalkingPustuleEffect) hasStalkingPustule = true;
        }
        var computed = new EquippedLocalKillFlags(items, changes, layout, inactive, revision, blade, gravebind, fungalOnKill,
            socketedSpells?.ToArray() ?? [], shockedKillSpells?.ToArray() ?? [], bloodRage?.ToArray() ?? [], animateWeapon,
            hasTentacleSmash, hasStalkingPustule);
        if (items.Changes == changes && items.GemContent == layout)
            EquippedLocalKillFlagsByPlayer.AddOrUpdate(player, computed);
        return computed;
    }

    /// <summary>Whether the player wears an active item or has an allocated passive (e.g. Boon of the First Ones) granting Gravebind's nearby-kill attribution.</summary>
    public static bool HasGravebind(Player player) => GravebindReach(player) > 0;

    // Gravebind's item attribution reaches 4 m (40 cells); Boon of the First Ones' BuffTemplates 675 aura reaches 60.
    static int GravebindReach(Player player)
    {
        lock (LevelUpdatesFor(player).Gate)
        {
            bool passive = StatSourceValues(player).GetValueOrDefault(
                Stat.LocalDisplayEnemiesKilledNearbyCountAsBeingKilledByYou) != 0;
            if (passive) return PassiveGravebindRadius;
            return ReadEquippedLocalKillFlags(player).HasGravebind ? GravebindRadius : 0;
        }
    }

    /// <summary>Gravebind credits owned (minion/totem/trap/mine) kills within its reach (40 cells, or 60 for Boon of the First Ones) to a living owner.</summary>
    public static bool GravebindCreditsKill(Player owner, (int X, int Y) deathAt, double now)
    {
        if (owner.PlayerLife == 0 || owner.Closed || owner.LeavingArea) return false;
        int reach = GravebindReach(owner);
        return reach > 0 && Dist(owner.Walk.Position(now), deathAt) <= reach;
    }

    static Player? GravebindPartyRecipient(Player source, uint id, (int X, int Y) at, double now) =>
        GravebindCreditsKill(source, at, now)
            ? null : GravebindRecipientInArea(source, id, at, now, excludePlayerId: source.Id);

    static Player? GravebindRecipientInArea(Player anchor, uint id, (int X, int Y) at, double now, uint excludePlayerId)
    {
        if (anchor.Instance is not { } instance || !instance.World.MonsterOrigins.ContainsKey(id)) return null;
        var candidates = instance.Presence.PlayersExcept(excludePlayerId);
        if (candidates.Length == 0) return null;
        Player? recipient = null;
        double closest = double.PositiveInfinity;
        foreach (var other in candidates)
        {
            if (other is not
                {
                    Closed: false, LeavingArea: false, Connection.PlayerSent: true,
                    Connection.WorldOutput.Closed: false, PlayerLife: > 0,
                }
                || !ReferenceEquals(anchor.Area, other.Area) || HardcoreProgressBlocked(other)) continue;
            double distance = Dist(other.Walk.Position(now), at);
            if (distance > PassiveGravebindRadius) continue;
            int reach = GravebindReach(other);
            if (reach == 0 || distance > reach || distance > closest
                || distance == closest && recipient is not null && recipient.Id < other.Id) continue;
            recipient = other;
            closest = distance;
        }
        return recipient;
    }

    static bool ClaimGravebindPartyKill(SpawnedMonster monster)
    {
        lock (GravebindPartyClaims)
        {
            if (GravebindPartyClaims.TryGetValue(monster, out _)) return false;
            GravebindPartyClaims.AddOrUpdate(monster, Owned);
            return true;
        }
    }
}
