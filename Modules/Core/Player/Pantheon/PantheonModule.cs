using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Modding;
using GameServer.Storage;
using static Program;

namespace GameServer.Modules.Pantheon;

/// <summary>
/// The Pantheon (Agents/docs/game/campaign/pantheon.md §4–7): C→S 0x1ee chooses a major or a minor god of the
/// PantheonPanelLayout row it names, once the god's boss is dead (its unlock flag) and where the client allows it; the
/// choice is saved by the row's Id (CharacterSaves.SetPantheon), shown by the Player component's two bytes (the creation
/// blob and the 0x0080 update), and the god's power, with the upgrades the character's PantheonSouls flags unlock after An
/// End to Hunger, joins the character's stat sources. Also <c>/pantheon</c> (dev) and /state's <c>pantheon</c> field for
/// the campaign driver. The gods unlock by the act tables' kills (QuestObjects), and Sin's god rows open the panel and set
/// <c>CanChangePantheon</c> (NPCTalk scripts).
/// </summary>
public sealed class PantheonModule : IModule
{
    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        GameEvents.Packet(InstancePantheon.ChooseGodId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await PantheonRules.ChooseGod(player, InstancePantheon.ReadChooseGod(bytes.AsSpan()));
            return true;
        });
        GameEvents.NpcOptionPicked.Add(module.Manifest.Id, PantheonRules.UnlockSoulFromItem);
        GameEvents.ItemUse.Add(module.Manifest.Id, PantheonRules.UseCapturedSoul);
        GameEvents.AreaQuestFlags.Add(module.Manifest.Id, PantheonRules.SharedSoulFlags);
        GameEvents.PlayerEntered.Add(module.Manifest.Id, async player =>
        {
            await PantheonRules.RestoreSharedSouls(player);
            await PantheonRules.SyncPanelLeagueFlags(player);
        });
        GameEvents.PlayerStatSources.Add(module.Manifest.Id, PantheonRules.WithGods);
        GameEvents.StateBuilding.Add(module.Manifest.Id, (player, state) => state["pantheon"] = PantheonRules.Json(player));
        GameEvents.CommandsBuilding.Add(module.Manifest.Id, (commands, player) => commands
            .Add("pantheon", "/pantheon [<god> ...] (dev: list the Pantheon gods, or choose them as C→S 0x1ee does: an Id, name or panel row, e.g. /pantheon TheBrineKing Tukohama)", async args =>
            {
                var catalog = PantheonCatalog.Default;
                foreach (string arg in args)
                {
                    var god = int.TryParse(arg, out int row) && row >= 0 && row < catalog.Gods.Count ? catalog.Gods[row]
                        : catalog.Gods.FirstOrDefault(g => g.Id.Equals(arg, StringComparison.OrdinalIgnoreCase))
                        ?? catalog.Gods.FirstOrDefault(g => g.Name.Contains(arg, StringComparison.OrdinalIgnoreCase));
                    if (god is null) { await player.Commands!.Reply($"No Pantheon god {arg}."); continue; }
                    await PantheonRules.ChooseGod(player, god.Wire);
                }
                await player.Commands!.Reply($"Pantheon: {PantheonRules.Json(player).ToJsonString()}");
            }));
    }
}

/// <summary>The Pantheon's rules (<see cref="PantheonModule"/>).</summary>
static class PantheonRules
{
    const string SoulsSaveKey = "pantheon.souls";
    sealed class SoulProjection(Player player)
    {
        public readonly AccountStash Stash = global::Game.PersonalStashOf(player);
        public string? Saved;
        public string[] Flags = [];
    }
    static readonly ConditionalWeakTable<Player, SoulProjection> Projections = new();

    internal static IReadOnlyList<string> SharedSoulFlags(Player player)
    {
        if (!player.Character.EarnedQuestFlag(Quests.EndGameAvailable)) return [];
        var projection = Projections.GetValue(player, static p => new(p));
        lock (projection)
        {
            string? saved = projection.Stash.ModuleData(SoulsSaveKey);
            if (projection.Saved != saved)
            {
                projection.Saved = saved;
                projection.Flags = saved?.Split(',', StringSplitOptions.RemoveEmptyEntries) ?? [];
            }
            return projection.Flags;
        }
    }

    internal static async Task RestoreSharedSouls(Player player)
    {
        if (!player.Character.EarnedQuestFlag(Quests.EndGameAvailable) || PantheonCatalog.Default.Souls.Count == 0) return;
        EnsureSharedSoulData(player);
        if (SharedSoulFlags(player).Count > 0)
        {
            await global::Game.SendPlayerQuestFlags(player);
            await RefreshSoulStats(player);
        }
    }

    /// <summary>Grants the panel's league quest flags only for Divine Vessel soul upgrades the character has actually
    /// earned (after An End to Hunger, matching <see cref="RestoreSharedSouls"/>). Act 6–10 base god kills never grant
    /// Divine Vessel upgrade league flags.</summary>
    internal static async Task SyncPanelLeagueFlags(Player player)
    {
        if (!player.Character.EarnedQuestFlag(Quests.EndGameAvailable) || PantheonCatalog.Default.Souls.Count == 0) return;
        List<int> missing = [];
        foreach (var soul in PantheonCatalog.Default.Souls)
            if (soul.LeagueQuestFlag > 1 && soul.LeagueQuestFlag <= Quests.League.Count
                && ClientHasQuestFlag(player, soul.UpgradeFlag)
                && !player.Character.LeagueQuestFlags.Contains(soul.LeagueQuestFlag))
                missing.Add(soul.LeagueQuestFlag);
        if (missing.Count == 0) return;
        await global::Game.SetLeagueQuestFlags(player, missing.Distinct());
    }

    static void EnsureSharedSoulData(Player player)
    {
        var stash = global::Game.PersonalStashOf(player);
        if (stash.ModuleData(SoulsSaveKey) is not null) return;
        Saves.Atomically(() =>
        {
            if (stash.ModuleData(SoulsSaveKey) is not null) return;
            var flags = player.Character.QuestFlagsSnapshot();
            if (player.Character.Account is { } name && player.Character.League is { } league)
            {
                var accounts = new SqliteAccountStore(Saves.Db);
                if (accounts.FindAccount(name) is { } owner)
                    foreach (var character in accounts.CharactersOf(owner.Id))
                        if (string.Equals(character.League, league, StringComparison.OrdinalIgnoreCase)
                            && CharacterSaves.Load(character.Name)?.QuestFlags is { } earned)
                            flags.UnionWith(earned);
            }
            stash.ChangeModuleData(SoulsSaveKey, _ =>
                string.Join(',', PantheonCatalog.Default.Souls.Select(soul => soul.UpgradeFlag).Where(flags.Contains)));
        });
    }

    static async Task RefreshSoulStats(Player player)
    {
        global::Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        player.Pools = PoolsFor(player, player.Pools.Level);
        player.ApplyMovementSpeed();
        if (player.Connection.PlayerSent) await SendCharacterStats(player, PlayerStatChange.Build);
    }

    /// <summary>QuestFlags row 1409, a session flag: Sin's god rows set it (NPCTalk 993 …) so a god can be chosen there,
    /// outside a town.</summary>
    public const string CanChangePantheon = "CanChangePantheon";

    // The Rogue Harbour's areas (WorldAreas HASH16 of HeistHub, HeistHubEndless), where the client lets the player choose too.
    static readonly HashSet<ushort> Hubs = [0xb5be, 0x3064];

    /// <summary>Where a god may be chosen: a town, a hideout, the Rogue Harbour, or with CanChangePantheon set (the
    /// client's own gate before it sends 0x1ee, 0x14097fb60).</summary>
    internal static bool CanChoose(Player player) =>
        InTown(player) || HideoutCatalog.ByArea(player.Layout.Hash) is not null || Hubs.Contains(player.Layout.Hash)
        || ClientHasQuestFlag(player, CanChangePantheon);

    /// <summary>C→S 0x1ee: the god of a PantheonPanelLayout row (+1) replaces the major or the minor one, when it is unlocked
    /// and the place allows it; the client hears the choice back either way (a refusal shows the gods it had).</summary>
    internal static async Task ChooseGod(Player player, byte wire)
    {
        if (global::Game.HardcoreProgressBlocked(player))
        {
            await SendGods(player, "refused (dead hardcore)");
            return;
        }
        // The god's panel league flags, when the kill that unlocked it happened in this area (no entry since).
        await SyncPanelLeagueFlags(player);
        if (player.Closed || player.LeavingArea) return;
        if (global::Game.HardcoreProgressBlocked(player))
        {
            await SendGods(player, "refused (dead hardcore)");
            return;
        }
        var god = PantheonCatalog.Default.ByWire(wire);
        if (god is null || !PantheonCatalog.Unlocked(god, f => ClientHasQuestFlag(player, f)))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x01ee pantheon {wire}: {(god is null ? "no such row" : $"{god.Id} is not unlocked ({god.UnlockFlag})")}");
            await SendGods(player, "refused");
            return;
        }
        if (!CanChoose(player))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x01ee pantheon {god.Id}: not in a town or hideout, and no {CanChangePantheon}");
            await SendGods(player, "refused");
            return;
        }
        if (god.Major) player.Character.PantheonMajor = god.Id; else player.Character.PantheonMinor = god.Id;
        CharacterSaves.SetPantheon(CharacterName(player), player.Character.PantheonMajor, player.Character.PantheonMinor);
        global::Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        player.Pools = PoolsFor(player, player.Pools.Level);
        player.ApplyMovementSpeed();
        Console.WriteLine($"[gateway] {player.Connection.Remote} {CharacterName(player)}: {(god.Major ? "major" : "minor")} Pantheon god {god.Name} ({god.Id})");
        await SendGods(player, god.Name);
        await Send(player, InstanceProtocol.PlaySoundEffect(0, (ushort)(god.Major ? 346 : 347)),
            $"0x01c9 sound {(god.Major ? "PantheonMajor" : "PantheonMinor")}");
        await SendCharacterStats(player, PlayerStatChange.Build);
    }

    static async Task SendGods(Player player, string why)
    {
        var catalog = PantheonCatalog.Default;
        byte major, minor;
        (major, minor) = (catalog.Wire(player.Character.PantheonMajor), catalog.Wire(player.Character.PantheonMinor));
        await global::Game.SendWorldRecord(player, player.Id, InstanceEntities.PlayerPantheonUpdate(player.Id, major, minor),
            $"0x02bc player Pantheon: major {major}, minor {minor} ({why})");
    }

    /// <summary>Sin's <c>UnlockPantheonPowerFromItem()</c> NPCTalk rows: require and consume the matching filled
    /// <c>CapturedVessel</c> from the player's main inventory, grant the upgrade flag, and refresh Pantheon stats before
    /// Sin's audio plays and <c>SendOpenScreen(PantheonScreen)</c> opens the panel.</summary>
    internal static async Task<bool> UnlockSoulFromItem(Player player, NpcCatalog.Talk talk)
    {
        if (!talk.Script.Contains("UnlockPantheonPowerFromItem", StringComparison.Ordinal)) return true;
        var soul = PantheonCatalog.Default?.SoulByUpgradeFlag(talk.StartFlag);
        if (soul is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} NPCTalk {talk.Row}: UnlockPantheonPowerFromItem has no PantheonSouls row for {talk.StartFlag}");
            await AbortSoulUnlock(player, "You do not have the required captured soul vessel.");
            return false;
        }
        uint vesselHash = InstanceEntities.ObjectTypeHash(soul.VesselItemId);
        var vessel = ItemsOf(player).Items(PlayerInventories.MainInventory).FirstOrDefault(i => i.Item.TypeHash == vesselHash);
        if (vessel is null)
        {
            await AbortSoulUnlock(player, "You do not have the required captured Divine Vessel in your inventory.");
            return false;
        }
        return await ApplyCapturedSoul(player, PlayerInventories.MainInventory, vessel, soul, direct: false);
    }

    static async Task AbortSoulUnlock(Player player, string message)
    {
        var dialogue = NpcDialogue.ForOption(player);
        lock (player.Npcs)
        {
            if (!dialogue.Current()) return;
            player.InNpcTalk = false;
            player.NpcTalkScript = null;
            player.NpcFinishFlag = null;
            player.NpcFinishLeagueFlag = null;
        }
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        await Send(player, InstanceChat.ChatLine(message), "0x0017 Pantheon vessel missing", still: dialogue.Current);
        await Send(player, InstanceNpcs.Talk(dialogue.Id), "0x0084 refresh Sin dialogue",
            still: () => !player.Closed && !player.LeavingArea && player.Connection.PlayerSent && dialogue.CanList());
    }

    internal static Task<bool> UseCapturedSoul(Player player, byte row, InventoryItem item, ItemCatalog.BaseType type) =>
        row == PlayerInventories.MainInventory && PantheonCatalog.Default.SoulByVessel(type.Id) is { } soul
            ? ApplyCapturedSoul(player, row, item, soul, direct: true) : Task.FromResult(false);

    static async Task<bool> ApplyCapturedSoul(Player player, byte row, InventoryItem vessel, PantheonCatalog.Soul soul, bool direct)
    {
        var items = ItemsOf(player);
        await player.Character.QuestGate.WaitAsync();
        try
        {
            PlayerInventories.Consumption? taken = null;
            global::Game.QuestFlagCommit? commit = null;
            bool on = true;
            bool alreadyUnlocked = false;
            // No EndGameAvailable check: a soul unlocks its upgrade before An End to Hunger, whose effects only apply
            // after it (ClientStrings PantheonUpgradeUnavailableTillEndgame; PantheonCatalog.ChosenStats).
            Saves.Atomically(() =>
            {
                if (player.Closed || player.LeavingArea || global::Game.HardcoreProgressBlocked(player)
                    || items.Items(row).FirstOrDefault(i => i.Id == vessel.Id)?.Item != vessel.Item) return;
                EnsureSharedSoulData(player);
                bool upgraded = ClientHasQuestFlag(player, soul.UpgradeFlag);
                string? flag = upgraded ? soul.DowngradeFlag : soul.UpgradeFlag;
                if (upgraded && !direct) { alreadyUnlocked = true; return; }
                if (flag is null) return;
                taken = items.ConsumeOne(row, vessel.Id);
                if (taken is null) return;
                on = !upgraded || !player.Character.HasQuestFlag(flag);
                commit = global::Game.CommitQuestFlags(player, [flag], on);
                if (commit is null) throw new InvalidOperationException("Unable to commit the Pantheon upgrade.");
                if (!upgraded)
                    global::Game.PersonalStashOf(player).ChangeModuleData(SoulsSaveKey, saved =>
                        string.IsNullOrEmpty(saved) ? soul.UpgradeFlag
                        : saved.Split(',', StringSplitOptions.RemoveEmptyEntries).Contains(soul.UpgradeFlag, StringComparer.Ordinal) ? null
                        : $"{saved},{soul.UpgradeFlag}");
            });
            if (commit is null || taken is null)
            {
                await Send(player, InstanceChat.ChatLine(alreadyUnlocked
                    ? "You have already unlocked that Pantheon soul power."
                    : "You do not have the required captured Divine Vessel in your inventory."),
                    "0x0017 Pantheon soul refusal");
                if (player.TalkingTo != 0)
                    await Send(player, InstanceNpcs.Talk(player.TalkingTo), "0x0084 refresh Sin dialogue");
                return false;
            }
            uint inventoryId = PlayerInventories.InventoryId(row);
            await Send(player, InstanceItems.InventoryChange(inventoryId, items.NextRevision(row),
                [vessel.Id], taken.Left is { } left ? [left] : []), $"0x00bf consumed {soul.VesselItemId}");
            await global::Game.PublishQuestFlags(player, commit, on);
        }
        finally { player.Character.QuestGate.Release(); }
        if (soul.LeagueQuestFlag > 1 && soul.LeagueQuestFlag <= Quests.League.Count
            && ClientHasQuestFlag(player, soul.UpgradeFlag)
            && !player.Character.LeagueQuestFlags.Contains(soul.LeagueQuestFlag))
            await global::Game.SetLeagueQuestFlags(player, [soul.LeagueQuestFlag]);
        await RefreshSoulStats(player);
        return true;
    }

    /// <summary>The chosen gods' stats on top of the character's other sources (PantheonCatalog.ChosenStats): a god whose
    /// unlock flag the character lost grants nothing, the souls' upgrades count once EndGameAvailable is earned.</summary>
    internal static Dictionary<uint, int> WithGods(Player player, Dictionary<uint, int> sources)
    {
        var catalog = PantheonCatalog.Default;
        bool Has(string flag) => ClientHasQuestFlag(player, flag)
            && !(catalog.SoulByUpgradeFlag(flag)?.DowngradeFlag is { } blocked && player.Character.HasQuestFlag(blocked));
        foreach (var (key, value) in catalog.ChosenStats(player, Has))
            sources[key] = (int)Math.Clamp((long)sources.GetValueOrDefault(key) + value, int.MinValue, int.MaxValue);
        if (player.OnBurningGround && sources.GetValueOrDefault(Stat.MovementSpeedPlusPctWhileOnBurningGround) is int burnMove and not 0)
            sources[Stat.BaseMovementVelocityPlusPct] = (int)Math.Clamp((long)sources.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct) + burnMove, int.MinValue, int.MaxValue);
        return sources;
    }

    /// <summary>/state's "pantheon": the chosen gods (Ids, null = none), the unlocked ones (majors first) and whether a god
    /// may be chosen here.</summary>
    internal static JsonObject Json(Player player)
    {
        bool Has(string f) => ClientHasQuestFlag(player, f);
        var unlocked = PantheonCatalog.Default.Gods.Where(g => PantheonCatalog.Unlocked(g, Has)).OrderBy(g => !g.Major).ThenBy(g => g.Row);
        return new()
        {
            ["major"] = player.Character.PantheonMajor,
            ["minor"] = player.Character.PantheonMinor,
            ["unlocked"] = new JsonArray([.. unlocked.Select(g => (JsonNode?)new JsonObject
                { ["id"] = g.Id, ["name"] = g.Name, ["major"] = g.Major, ["row"] = g.Row })]),
            ["canChoose"] = CanChoose(player),
        };
    }
}
