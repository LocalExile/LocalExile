using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.CosmeticsAndPets;

/// <summary>Microtransaction lists, picking cosmetics, and pets.</summary>
public sealed class CosmeticsModule : IModule
{
    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        LocalShopFeature.LoadData();
        GameEvents.PlayerEntered.Add(module.Manifest.Id, async player =>
        {
            await CosmeticsFeature.SpawnPets(player);
            await CosmeticsFeature.RefreshApparition(player); // [APPARITION-FIX] re-create the worn apparition on entry
        });
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, async (player, _) =>
        {
            // A transfer request can fail. Remove the old area's pets once the connection actually closes.
            if (player.Closed) CosmeticsFeature.RemoveDepartedPets(player);
            await CosmeticsFeature.RemoveApparition(player); // [APPARITION-FIX]
        });
        GameEvents.LocalGateUsed.Add(module.Manifest.Id, CosmeticsFeature.FollowThroughGate);
        // A worn finisher's art where the rare or unique monster died (CosmeticFinishers.cs).
        GameEvents.MonsterKilled.Add(module.Manifest.Id, CosmeticFinishers.Killed);
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.Always((player, _) => CosmeticsFeature.StepPetFollow(player)));
        GameEvents.Packet(InstanceMicrotransactions.RequestId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            var asked = InstanceMicrotransactions.ReadRequest(bytes);
            module.Log($"{PlayerOf(player).Character}: microtransaction lists asked: {asked}");
            await CosmeticsFeature.AnswerMtxRequest(player, asked);
            return true;
        });
        GameEvents.Packet(InstanceMicrotransactions.SlotId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await CosmeticsFeature.PickCosmetic(player, InstanceMicrotransactions.ReadSlot(bytes));
            return true;
        });
        GameEvents.Packet(InstanceMicrotransactions.SkillPickId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await CosmeticsFeature.PickSkillCosmetic(player, InstanceMicrotransactions.ReadSkillPick(bytes));
            return true;
        });
        GameEvents.Packet(InstanceMicrotransactions.DisplayFlag1Id).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await CosmeticsFeature.SetDisplayFlag(player, 0x02, InstanceMicrotransactions.ReadDisplayFlag(bytes));
            return true;
        });
        GameEvents.Packet(InstanceMicrotransactions.DisplayFlag2Id).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await CosmeticsFeature.SetDisplayFlag(player, 0x04, InstanceMicrotransactions.ReadDisplayFlag(bytes));
            return true;
        });
        GameEvents.Packet(InstanceMicrotransactions.ExtraEquipId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await CosmeticsFeature.EquipExtraCosmetic(player, InstanceMicrotransactions.ReadExtraEquip(bytes));
            return true;
        });
        GameEvents.Packet(InstanceMicrotransactions.ExtraUnequipId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await CosmeticsFeature.UnequipExtraCosmetic(player, InstanceMicrotransactions.ReadExtraUnequip(bytes));
            return true;
        });
        GameEvents.Packet(InstanceMicrotransactions.SlotTierId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await CosmeticsFeature.SetSlotTier(player, InstanceMicrotransactions.ReadSlotTier(bytes));
            return true;
        });
        GameEvents.Packet(InstanceMicrotransactions.ExtraTierId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await CosmeticsFeature.SetExtraTier(player, InstanceMicrotransactions.ReadExtraTier(bytes));
            return true;
        });
        GameEvents.Packet(InstanceMicrotransactions.ReclaimQueryId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await CosmeticsFeature.QueryReclaim(player, InstanceMicrotransactions.ReadRecordIdU32(bytes, InstanceMicrotransactions.ReclaimQueryId));
            return true;
        });
        GameEvents.Packet(InstanceMicrotransactions.ResetAllStatsId).Add(module.Manifest.Id, async (player, _) =>
        {
            await CosmeticsFeature.ResetAllStats(player);
            return true;
        });
        GameEvents.Packet(InstanceMicrotransactions.ResetRecordStatsId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await CosmeticsFeature.ResetRecordStats(player, InstanceMicrotransactions.ReadRecordIdU32(bytes, InstanceMicrotransactions.ResetRecordStatsId));
            return true;
        });
        GameEvents.ObjectUse.Add(module.Manifest.Id, CosmeticsFeature.UseMannequin);
        GameEvents.Packet(InstanceMicrotransactions.TargetSlotId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await CosmeticsFeature.PickTargetCosmetic(player, InstanceMicrotransactions.ReadTargetSlot(bytes));
            return true;
        });
        GameEvents.Packet(InstanceMicrotransactions.TargetExtraEquipId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await CosmeticsFeature.EquipTargetExtra(player, InstanceMicrotransactions.ReadTargetExtraEquip(bytes));
            return true;
        });
        GameEvents.Packet(InstanceMicrotransactions.TargetExtraUnequipId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await CosmeticsFeature.UnequipTargetExtra(player, InstanceMicrotransactions.ReadTargetExtraUnequip(bytes));
            return true;
        });
        GameEvents.Packet(InstanceMicrotransactions.TargetSlotTierId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await CosmeticsFeature.SetTargetSlotTier(player, InstanceMicrotransactions.ReadTargetSlotTier(bytes));
            return true;
        });
        GameEvents.Packet(InstanceMicrotransactions.TargetExtraTierId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await CosmeticsFeature.SetTargetExtraTier(player, InstanceMicrotransactions.ReadTargetExtraTier(bytes));
            return true;
        });
        GameEvents.Packet(InstanceMicrotransactions.TargetWeaponClassId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await CosmeticsFeature.SetTargetWeaponClass(player, InstanceMicrotransactions.ReadTargetWeaponClass(bytes));
            return true;
        });
        GameEvents.Packet(InstanceMicrotransactions.TargetDisplayFlagId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await CosmeticsFeature.SetTargetDisplayFlag(player, InstanceMicrotransactions.ReadTargetDisplayFlag(bytes));
            return true;
        });
        GameEvents.Packet(InstanceMicrotransactions.TargetSwapId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await CosmeticsFeature.SwapTargetWithCharacter(player, InstanceMicrotransactions.ReadTargetSwap(bytes));
            return true;
        });
        GameEvents.Packet(InstanceShop.BuyId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await LocalShopFeature.HandleBuy(player, InstanceShop.ReadBuy(bytes));
            return true;
        });
        GameEvents.Packet(InstanceShop.ReloadId).Add(module.Manifest.Id, async (player, _) =>
        {
            await LocalShopFeature.HandleReload(player);
            return true;
        });
        GameEvents.Packet(InstanceShop.ShippingQuoteRequestId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await LocalShopFeature.HandleShippingQuote(player, InstanceShop.ReadFourStrings(bytes));
            return true;
        });
        GameEvents.Packet(InstanceShop.PlaceOrderId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await LocalShopFeature.HandlePlaceOrder(player, InstanceShop.ReadFourStrings(bytes));
            return true;
        });
        GameEvents.Packet(InstanceShop.OpenMysteryBoxId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await LocalShopFeature.HandleOpenMysteryBox(player, InstanceShop.ReadOpenMysteryBox(bytes));
            return true;
        });
        GameEvents.Packet(InstanceShop.OpenSalvageBoxId).Add(module.Manifest.Id, async (player, bytes) =>
        {
            await LocalShopFeature.HandleOpenSalvageBox(player, InstanceShop.ReadOpenSalvageBox(bytes));
            return true;
        });
    }
}

public static class CosmeticsFeature
{
    // The Microtransactions panel, the store and the hideout picker ask for their lists with C→S 0x1f2 and show "Loading…"
    // until each one arrives (23-microtransactions.md). Every account owns every microtransaction; the hideout and guild
    // personal hideout list includes all exported templates; the guild list stays empty.
    internal static async Task AnswerMtxRequest(Player player, InstanceMicrotransactions.Lists asked)
    {
        var owned = WithEquippedFlags(player, LocalShopFeature.CombinedOwned(player));
        if (asked.HasFlag(InstanceMicrotransactions.Lists.Records))
            await Send(player, InstanceMicrotransactions.Added(owned, InstanceMicrotransactions.Records),
                $"0x01f4 microtransactions: {owned.Count} owned (the panel's records)");
        if (asked.HasFlag(InstanceMicrotransactions.Lists.StoreOwned))
            await Send(player, InstanceMicrotransactions.Added(owned, InstanceMicrotransactions.StoreOwned),
                $"0x01f4 microtransactions: {owned.Count} owned (the store's list)");
        if (asked.HasFlag(InstanceMicrotransactions.Lists.GuildStore))
            await Send(player, InstanceMicrotransactions.Added([], InstanceMicrotransactions.StoreSecond),
                "0x01f4 microtransactions: the guild's list, empty");
        if (asked.HasFlag(InstanceMicrotransactions.Lists.Hideouts))
        {
            byte[] personalRows = GameEvents.HideoutsOwnedBy(player, global::Game.AccountSelectableHideoutRows(player));
            await Send(player, InstanceMicrotransactions.Hideouts(personalRows),
                $"0x01f5 owned hideouts: {personalRows.Length} unlocked template(s)");
        }
        if (asked.HasFlag(InstanceMicrotransactions.Lists.GuildHideouts))
        {
            byte[] guildRows = GameEvents.ResolveGuildStorageKey(player) is not null
                ? GameEvents.HideoutsOwnedBy(player, global::Game.AccountSelectableHideoutRows(player)) : [];
            await Send(player, InstanceMicrotransactions.Hideouts(guildRows, guild: true),
                guildRows.Length > 0
                    ? $"0x01f5 guild hideouts: {guildRows.Length} template(s)"
                    : "0x01f5 guild hideouts: none");
        }
    }

    // C→S 0x1fa: a pick in one of the Cosmetics tab's skill slots (record 0 empties it). Saved for the slot's gem type and
    // effect slot type, then the skill slots again (what the client shows worn) and the skill list, so the gem's skill
    // carries the effect's stats (skill_art_variation: the art the client draws from the skill, and Righteous Fire's
    // server-made art the next time it is cast).
    internal static async Task PickSkillCosmetic(Player player, (uint Key, uint RecordId) pick)
    {
        InstanceMicrotransactions.SkillSlot slot;
        InstanceMicrotransactions.Record? record;
        RighteousFireState? expectedRelight;
        using (ProjectileMutation(player, advance: false, phase: "skill cosmetic pick"))
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea)
                return;
            record = pick.RecordId == 0 ? null : LocalShopFeature.FindRecord(player, pick.RecordId);
            if (!player.Character.SkillSlots.TryGetValue(pick.Key, out var current))
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x01fa skill cosmetic pick: key {pick.Key}, record {pick.RecordId}: stale target or incompatible record, ignored");
                return;
            }
            slot = current!;
            if (!SkillCosmeticPlaces(player).Contains((slot.Inventory, slot.Socket, slot.GemHash, slot.SlotType))
                || (pick.RecordId != 0 && (record is null || ItemsFor(player).ByHash(slot.GemHash) is not { } gem
                    || !MtxEffects.FitsSkill(record.MtxTypeHash, gem, slot.SlotType))))
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x01fa skill cosmetic pick: key {pick.Key}, record {pick.RecordId}: stale target or incompatible record, ignored");
                return;
            }
            expectedRelight = player.RighteousFire;
        }
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x01fa skill cosmetic pick: key {pick.Key} (gem 0x{slot.GemHash:x8}, slot type {slot.SlotType}), " +
            $"record {pick.RecordId} (hash 0x{record?.MtxTypeHash ?? 0:x8}, stats {string.Join(", ", (record is null ? null : MtxEffects.Of(record.MtxTypeHash))?.Stats.Select(st => $"{Stats.Name(st.Stat)} {st.Value}") ?? [])})");
        var previousRecord = slot.RecordId == 0 ? null : LocalShopFeature.FindRecord(player, slot.RecordId);
        CharacterSaves.SetSkillCosmetic(CharacterName(player), slot.GemHash, slot.SlotType, record is null ? null : new CharacterSaves.SavedCosmetic(record.Id, 0, record.MtxTypeHash));
        var updatedSkill = slot with { RecordId = record?.Id ?? 0, MtxTypeHash = record?.MtxTypeHash ?? 0 };
        player.Character.SkillSlots[slot.Key] = updatedSkill;
        await SyncCosmeticRecordUse(player, previousRecord, record);
        await Send(player, InstanceMicrotransactions.SkillSlotUpdate(updatedSkill),
            $"0x0200 skill cosmetic slot key {updatedSkill.Key} = record {updatedSkill.RecordId}");
        await SendSkills(player);
        // A Righteous Fire already burning from this gem takes the new art at once: casting again while it burns does
        // nothing, so it is lit again with the new ring and buff visuals only while the exact pick-time owner still exists.
        await RelightRighteousFire(player, "restyled by the skill pick", expectedRelight, slot.GemHash);
        // Active reservation skills (Tempest Shield, auras, heralds, Arctic Armour) re-emit their buffs with the new
        // art variation / hide flag so the pick applies immediately; summoned minions and spectres refresh via CosmeticChanged.
        await RefreshReservationCosmetics(player, slot.GemHash);
        await GameEvents.RunCosmeticChanged(new(player, slot.SlotType, pick.RecordId, record?.MtxTypeHash ?? 0, GemHash: slot.GemHash));
    }

    // C→S 0x1f9: a pick in the Cosmetics tab's slot flyout (record 0 empties the slot). Saved per character, then the
    // changed slot goes back incrementally via S→C 0x1ff. The Portal slot also sets the portals' own variation
    // (the same one /cosmetic portal sets), so the map device's portals show the picked effect.
    internal static async Task PickCosmetic(Player player, (byte Slot, uint RecordId, byte Option) pick)
    {
        var record = pick.RecordId == 0 ? null : LocalShopFeature.FindRecord(player, pick.RecordId);
        if (pick.Slot == 0 || pick.Slot >= InstanceMicrotransactions.SlotCount || (pick.RecordId != 0 && record is null))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x01f9 cosmetic pick: slot {pick.Slot}, record {pick.RecordId}: not a slot or not a record, ignored");
            return;
        }
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x01f9 cosmetic pick: slot {pick.Slot}, record {pick.RecordId} (hash 0x{record?.MtxTypeHash ?? 0:x8}), option {pick.Option}");
        string character = CharacterName(player);
        var savedBefore = CharacterSaves.Cosmetics(character);
        var previousRecord = savedBefore.TryGetValue(pick.Slot, out var prevSaved)
            ? LocalShopFeature.ResolveSaved(player, prevSaved) : null;
        var morph = WornMorph(player);
        // The Portal slot's two choices that are no cosmetic (Game.PortalVariation): record 0 with option 1 or 2.
        bool randomPortals = record is null && pick.Slot == InstanceMicrotransactions.PortalSlot && pick.Option is 1 or 2;
        CharacterSaves.SetCosmetic(character, pick.Slot, randomPortals ? new CharacterSaves.SavedCosmetic(0, pick.Option)
            : record is null ? null : new CharacterSaves.SavedCosmetic(record.Id, pick.Option, record.MtxTypeHash));
        player.Character.WornCosmetics = null;
        if (pick.Slot == InstanceMicrotransactions.PortalSlot)
        {
            ushort variation = record is not null && Cosmetics.Portals.FirstOrDefault(p => p.Hash == record.MtxTypeHash) is { } portal ? (ushort)portal.Index : (ushort)0;
            player.Character.CosmeticPortalVariation = variation;
            CharacterSaves.SetPortalCosmetic(character, variation);
            player.Character.WornCosmetics = null;
            await ResendMapPortals(player);
        }
        await SyncCosmeticRecordUse(player, previousRecord, record);
        var slotUpdate = record is not null
            ? new InstanceMicrotransactions.Equipped(pick.Slot, record.Id, record.MtxTypeHash, record.Qword, pick.Option)
            : new InstanceMicrotransactions.Equipped(pick.Slot, 0, 0, 0, randomPortals ? pick.Option : (byte)0);
        await Send(player, InstanceMicrotransactions.WornSlotUpdate(slotUpdate),
            $"0x01ff worn cosmetic slot {slotUpdate.Slot} = record {slotUpdate.Id} (option {slotUpdate.Option})");
        // The model and the stats: skins, attachments, character effects, footprints, apparitions.
        await SendEquipment(player, ItemsOf(player), refreshCosmetics: false);
        // A skin that turns the character into another creature in towns and hideouts (the Goblin Shaman Skin).
        await SendMorph(player, morph);
        RefreshFlaskEffectCosmetic(player, pick.Slot);
        if (pick.Slot is 18 or 19) await SpawnPets(player);
        await RefreshApparition(player); // [APPARITION-FIX] refresh stat + effect after any pick
        if (pick.Slot == PortraitSlot)
        {
            ushort portrait = WornPortrait(player);
            await global::Game.SendWorldRecord(player, player.Id, InstanceEntities.PlayerPortraitUpdate(player.Id, portrait), $"0x02bc player portrait {portrait}");
            // The character screen's list comes from Auth's account store.
            var told = await InstanceControl.CallAsync(new ControlRequest { Op = "set_portrait", Ticket = player.Ticket, Portrait = portrait });
            if (!told.Ok) Console.WriteLine($"[gateway] {player.Connection.Remote} set_portrait {portrait}: {told.Error}");
        }
        if (pick.Slot == SocialFrameSlot)
        {
            // Unlike the portrait this is not sent to the client now: the frame applies at the next login, as the line the
            // client prints for the pick says (0x140cdd510).
            ushort frame = WornFrame(player);
            var told = await InstanceControl.CallAsync(new ControlRequest { Op = "set_portrait_frame", Ticket = player.Ticket, PortraitFrame = frame });
            if (!told.Ok) Console.WriteLine($"[gateway] {player.Connection.Remote} set_portrait_frame {frame}: {told.Error}");
        }
        await GameEvents.RunCosmeticChanged(new(player, pick.Slot, pick.RecordId, record?.MtxTypeHash ?? 0, pick.Option));
    }

    internal static Task SetDisplayFlag(Player player, byte bitMask, bool enabled)
    {
        if (player.Closed || player.LeavingArea) return Task.CompletedTask;
        byte flags = global::Game.SetCosmeticDisplayFlag(player, bitMask, enabled);
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= cosmetic display flag 0x{bitMask:x2}={enabled} (flags=0x{flags:x2})");
        return Task.CompletedTask;
    }

    internal static async Task EquipExtraCosmetic(Player player, (uint RecordId, byte Option) equip)
    {
        if (player.Closed || player.LeavingArea) return;
        var record = LocalShopFeature.FindRecord(player, equip.RecordId);
        if (record is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x01fb extra cosmetic equip: record {equip.RecordId} unknown, ignored");
            return;
        }
        uint key = global::Game.UpdateExtraCosmetics(player, extras =>
        {
            if (extras.Count >= byte.MaxValue) return 0u;
            uint next = extras.Count == 0 ? 1u : extras.Max(e => e.Key) + 1u;
            extras.Add(new global::Game.SavedExtraCosmetic(next, record.Id, equip.Option, record.MtxTypeHash));
            return next;
        });
        if (key == 0) return;
        await SyncCosmeticRecordUse(player, previous: null, current: record);
        await Send(player, InstanceMicrotransactions.ExtraSlotUpdate(new(key, record.Id, record.MtxTypeHash, record.Qword, equip.Option)),
            $"0x0202 extra cosmetic slot key {key} = record {record.Id} (option {equip.Option})");
        await GameEvents.RunCosmeticChanged(new(player, 0, record.Id, record.MtxTypeHash, equip.Option));
    }

    internal static async Task UnequipExtraCosmetic(Player player, uint key)
    {
        if (player.Closed || player.LeavingArea) return;
        uint removedRecordId = 0;
        bool removed = global::Game.UpdateExtraCosmetics(player, extras =>
        {
            int idx = extras.FindIndex(e => e.Key == key);
            if (idx < 0) return false;
            removedRecordId = extras[idx].Record;
            extras.RemoveAt(idx);
            return true;
        });
        if (!removed) return;
        var previousRecord = removedRecordId == 0 ? null : LocalShopFeature.FindRecord(player, removedRecordId);
        await SyncCosmeticRecordUse(player, previousRecord, current: null);
        await Send(player, InstanceMicrotransactions.ExtraSlotRemove(key),
            $"0x0203 remove extra cosmetic slot key {key}");
        await GameEvents.RunCosmeticChanged(new(player, 0, 0, 0));
    }

    // Retail sends S→C 0x0204 RecordUpsert (justReceived = false) before 0x01ff/0x0200/0x0202/0x0203 whenever a
    // cosmetic is equipped (Flags8 = 1) or unequipped (Flags8 = 0), keeping the MTX panel's in-use badge in sync.
    static async Task SyncCosmeticRecordUse(Player player, InstanceMicrotransactions.Record? previous, InstanceMicrotransactions.Record? current)
    {
        if (previous is not null && previous.Id != (current?.Id ?? 0) && !RecordStillEquipped(player, previous.Id))
            await Send(player, InstanceMicrotransactions.RecordUpsert(previous with { Flags8 = 0 },
                    isStore: false, isGuild: false, justReceived: false),
                $"0x0204 cosmetic record {previous.Id} unequipped");
        if (current is not null)
            await Send(player, InstanceMicrotransactions.RecordUpsert(current with { Flags8 = InstanceMicrotransactions.RecordFlagInUse },
                    isStore: false, isGuild: false, justReceived: false),
                $"0x0204 cosmetic record {current.Id} equipped");
    }

    static bool RecordStillEquipped(Player player, uint recordId) =>
        WornCosmetics(player).Any(w => w.Id == recordId)
        || player.Character.SkillSlots.Values.Any(s => s.RecordId == recordId)
        || ExtraCosmetics(player).Any(e => e.Id == recordId);

    internal static IReadOnlyList<InstanceMicrotransactions.Record> WithEquippedFlags(Player player,
        IReadOnlyList<InstanceMicrotransactions.Record> records)
    {
        if (records.Count == 0) return records;
        HashSet<uint>? equipped = null;
        foreach (var w in WornCosmetics(player)) if (w.Id != 0) (equipped ??= []).Add(w.Id);
        foreach (var s in player.Character.SkillSlots.Values) if (s.RecordId != 0) (equipped ??= []).Add(s.RecordId);
        foreach (var e in ExtraCosmetics(player)) if (e.Id != 0) (equipped ??= []).Add(e.Id);
        if (equipped is null) return records;
        var stamped = new InstanceMicrotransactions.Record[records.Count];
        for (int i = 0; i < records.Count; i++)
        {
            var r = records[i];
            stamped[i] = equipped.Contains(r.Id)
                ? r with { Flags8 = (byte)(r.Flags8 | InstanceMicrotransactions.RecordFlagInUse) }
                : r;
        }
        return stamped;
    }

    internal static async Task SetSlotTier(Player player, (byte Slot, byte Tier) change)
    {
        if (player.Closed || player.LeavingArea) return;
        if (change.Slot == 0 || change.Slot >= InstanceMicrotransactions.SlotCount) return;
        var saved = CharacterSaves.Cosmetics(CharacterName(player));
        if (!saved.TryGetValue(change.Slot, out var current) || LocalShopFeature.ResolveSaved(player, current) is not { } record) return;
        byte tier = MtxEffects.Of(record.MtxTypeHash) is { TierCount: > 0 } fx
            ? (byte)Math.Clamp(change.Tier == 0 ? 1 : change.Tier, 1, fx.TierCount)
            : change.Tier;
        CharacterSaves.SetCosmetic(CharacterName(player), change.Slot, current with { Option = tier });
        player.Character.WornCosmetics = null;
        await Send(player, InstanceMicrotransactions.WornSlotUpdate(new(change.Slot, record.Id, record.MtxTypeHash, record.Qword, tier)),
            $"0x01ff cosmetic slot {change.Slot} tier set to {tier}");
        await SendEquipment(player, ItemsOf(player), refreshCosmetics: false);
        await GameEvents.RunCosmeticChanged(new(player, change.Slot, record.Id, record.MtxTypeHash, tier));
    }

    internal static async Task SetExtraTier(Player player, (uint Key, byte Tier) change)
    {
        if (player.Closed || player.LeavingArea) return;
        var updated = global::Game.UpdateExtraCosmetics(player, extras =>
        {
            int idx = extras.FindIndex(e => e.Key == change.Key);
            if (idx < 0) return (InstanceMicrotransactions.ExtraSlot?)null;
            var current = extras[idx];
            if (LocalShopFeature.ResolveSaved(player, new CharacterSaves.SavedCosmetic(current.Record, current.Option, current.Hash)) is not { } record)
                return null;
            byte tier = MtxEffects.Of(record.MtxTypeHash) is { TierCount: > 0 } fx
                ? (byte)Math.Clamp(change.Tier == 0 ? 1 : change.Tier, 1, fx.TierCount)
                : change.Tier;
            extras[idx] = current with { Option = tier };
            return new InstanceMicrotransactions.ExtraSlot(change.Key, record.Id, record.MtxTypeHash, record.Qword, tier);
        });
        if (updated is null) return;
        await Send(player, InstanceMicrotransactions.ExtraSlotUpdate(updated),
            $"0x0202 extra cosmetic slot key {change.Key} tier set to {updated.Option}");
        await GameEvents.RunCosmeticChanged(new(player, 0, updated.Id, updated.MtxTypeHash, updated.Option));
    }

    internal static async Task QueryReclaim(Player player, uint recordId)
    {
        if (player.Closed || player.LeavingArea) return;
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x020b reclaim query for record {recordId}");
        await Send(player, InstanceMicrotransactions.ReclaimQueryEmpty(),
            $"0x020c reclaim query empty for record {recordId}");
    }

    internal static async Task ResetAllStats(Player player)
    {
        if (player.Closed || player.LeavingArea) return;
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x020e reset all MTX stat counters");
        foreach (var worn in WornCosmetics(player))
            if (worn.Id != 0)
                await Send(player, InstanceMicrotransactions.RecordStatReset(worn.Id),
                    $"0x0211 reset MTX stat counter for record {worn.Id}");
    }

    internal static async Task ResetRecordStats(Player player, uint recordId)
    {
        if (player.Closed || player.LeavingArea) return;
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x020f reset MTX stat counter for record {recordId}");
        if (LocalShopFeature.FindRecord(player, recordId) is not { } record) return;
        await Send(player, InstanceMicrotransactions.RecordStatReset(record.Id),
            $"0x0211 reset MTX stat counter for record {record.Id}");
        byte flags8 = RecordStillEquipped(player, record.Id) ? InstanceMicrotransactions.RecordFlagInUse : (byte)0;
        await Send(player, InstanceMicrotransactions.RecordUpsert(record with { Qword = 0, Flags8 = flags8 },
                isStore: false, isGuild: false, justReceived: false),
            $"0x0204 upsert MTX record {record.Id} after stat reset");
    }

    static bool IsPlacedMannequin(Player player, uint targetId, out HideoutCatalog.Doodad? doodad)
    {
        lock (player.HideoutDoodads) doodad = player.HideoutDoodads.GetValueOrDefault(targetId);
        return targetId != 0 && HideoutCatalog.IsMannequin(doodad?.Type);
    }

    static bool CanEditMannequin(Player player, uint targetId) =>
        !player.Closed && !player.LeavingArea && targetId != 0 && OwnHideout(player) && IsPlacedMannequin(player, targetId, out _);

    /// <summary>Object click on a hideout Armour Mannequin: walks up, syncs S→C 0x006a/0x006f, and opens S→C 0x7b kind 0x47.</summary>
    internal static async Task<bool> UseMannequin(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (!IsPlacedMannequin(player, use.TargetId, out var doodad) || doodad is null) return false;
        if (!OwnHideout(player) || player.Closed || player.LeavingArea) return true;
        if (!TryBeginObjectWalk(player, requestedAt, doodad.X, doodad.Y, player.StationaryInteractionSize(use.TargetId), out var walk))
            return true;
        var (action, now, _, stop, arrive) = walk;
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (player.Closed || player.LeavingArea || !OwnHideout(player) || !PlayerActionCurrent(player, action)
            || !PlayerWalk.InWalkUpRange(stop, (doodad.X, doodad.Y), player.StationaryInteractionSize(use.TargetId)))
            return true;
        await OpenMannequinTarget(player, use.TargetId, () => PlayerActionCurrent(player, action));
        return true;
    }

    internal static async Task OpenMannequinTarget(Player player, uint targetId, Func<bool>? still = null)
    {
        if (targetId == 0 || !OwnHideout(player) || player.Closed || player.LeavingArea) return;
        var saved = global::Game.LoadMannequin(player, targetId);
        var (worn, extras) = global::Game.ResolveMannequinSlots(saved, s => LocalShopFeature.ResolveSaved(player, s));
        byte flags = (byte)(saved.DisplayFlags | InstanceMicrotransactions.DefaultFlags);
        await Send(player, InstanceMicrotransactions.TargetSnapshot(targetId, [], worn, extras, flags),
            $"0x006a mannequin 0x{targetId:x} snapshot ({worn.Count} worn, {extras.Count} extra, flags=0x{flags:x2})", still: still);
        await Send(player, InstanceMicrotransactions.TargetWeaponClasses(targetId, saved.MainWeaponClass, saved.OffWeaponClass),
            $"0x006f mannequin 0x{targetId:x} weapon classes ({saved.MainWeaponClass}, {saved.OffWeaponClass})", still: still);
        await Send(player, InstanceWaypoints.OpenUi(InstanceMicrotransactions.CosmeticsEquipScreenUi, targetId),
            $"0x007b open mannequin CosmeticsEquipScreen 0x{targetId:x} (kind 0x{InstanceMicrotransactions.CosmeticsEquipScreenUi:x2})", still: still);
    }

    internal static async Task PickTargetCosmetic(Player player, (uint TargetId, byte Slot, uint RecordId, byte Option) pick)
    {
        if (!CanEditMannequin(player, pick.TargetId)) return;
        var record = pick.RecordId == 0 ? null : LocalShopFeature.FindRecord(player, pick.RecordId);
        if (pick.Slot == 0 || pick.Slot >= InstanceMicrotransactions.SlotCount || (pick.RecordId != 0 && record is null)) return;
        global::Game.UpdateMannequin(player, pick.TargetId, m =>
        {
            var worn = m.Worn is null ? new Dictionary<byte, CharacterSaves.SavedCosmetic>() : new Dictionary<byte, CharacterSaves.SavedCosmetic>(m.Worn);
            if (record is null) worn.Remove(pick.Slot);
            else worn[pick.Slot] = new CharacterSaves.SavedCosmetic(record.Id, pick.Option, record.MtxTypeHash);
            return m with { Worn = worn };
        });
        var entry = record is not null
            ? new InstanceMicrotransactions.Equipped(pick.Slot, record.Id, record.MtxTypeHash, record.Qword, pick.Option)
            : new InstanceMicrotransactions.Equipped(pick.Slot, 0, 0, 0, 0);
        await Send(player, InstanceMicrotransactions.TargetWornSlotUpdate(pick.TargetId, entry),
            $"0x006b mannequin 0x{pick.TargetId:x} slot {pick.Slot} = record {entry.Id}");
    }

    internal static async Task EquipTargetExtra(Player player, (uint TargetId, uint RecordId, byte Option) equip)
    {
        if (!CanEditMannequin(player, equip.TargetId) || LocalShopFeature.FindRecord(player, equip.RecordId) is not { } record) return;
        uint key = 0;
        global::Game.UpdateMannequin(player, equip.TargetId, m =>
        {
            var extras = m.Extras is null ? new List<global::Game.SavedExtraCosmetic>() : [.. m.Extras];
            if (extras.Count >= byte.MaxValue) return m;
            key = extras.Count == 0 ? 1u : extras.Max(e => e.Key) + 1u;
            extras.Add(new global::Game.SavedExtraCosmetic(key, record.Id, equip.Option, record.MtxTypeHash));
            return m with { Extras = extras };
        });
        if (key == 0) return;
        await Send(player, InstanceMicrotransactions.TargetExtraSlotUpdate(equip.TargetId,
            new(key, record.Id, record.MtxTypeHash, record.Qword, equip.Option)),
            $"0x006c mannequin 0x{equip.TargetId:x} extra key {key} = record {record.Id}");
    }

    internal static async Task UnequipTargetExtra(Player player, (uint TargetId, uint Key) unequip)
    {
        if (!CanEditMannequin(player, unequip.TargetId)) return;
        bool removed = false;
        global::Game.UpdateMannequin(player, unequip.TargetId, m =>
        {
            if (m.Extras is not { Count: > 0 }) return m;
            var extras = m.Extras.Where(e => e.Key != unequip.Key).ToList();
            if (extras.Count == m.Extras.Count) return m;
            removed = true;
            return m with { Extras = extras };
        });
        if (!removed) return;
        await Send(player, InstanceMicrotransactions.TargetExtraSlotRemove(unequip.TargetId, unequip.Key),
            $"0x006d mannequin 0x{unequip.TargetId:x} remove extra key {unequip.Key}");
    }

    internal static async Task SetTargetSlotTier(Player player, (uint TargetId, byte Slot, byte Tier) change)
    {
        if (!CanEditMannequin(player, change.TargetId) || change.Slot == 0 || change.Slot >= InstanceMicrotransactions.SlotCount) return;
        InstanceMicrotransactions.Equipped? updated = null;
        global::Game.UpdateMannequin(player, change.TargetId, m =>
        {
            if (m.Worn is null || !m.Worn.TryGetValue(change.Slot, out var cur) || LocalShopFeature.ResolveSaved(player, cur) is not { } record) return m;
            byte tier = MtxEffects.Of(record.MtxTypeHash) is { TierCount: > 0 } fx
                ? (byte)Math.Clamp(change.Tier == 0 ? 1 : change.Tier, 1, fx.TierCount)
                : change.Tier;
            var worn = new Dictionary<byte, CharacterSaves.SavedCosmetic>(m.Worn) { [change.Slot] = cur with { Option = tier } };
            updated = new InstanceMicrotransactions.Equipped(change.Slot, record.Id, record.MtxTypeHash, record.Qword, tier);
            return m with { Worn = worn };
        });
        if (updated is null) return;
        await Send(player, InstanceMicrotransactions.TargetWornSlotUpdate(change.TargetId, updated),
            $"0x006b mannequin 0x{change.TargetId:x} slot {change.Slot} tier={updated.Option}");
    }

    internal static async Task SetTargetExtraTier(Player player, (uint TargetId, uint Key, byte Tier) change)
    {
        if (!CanEditMannequin(player, change.TargetId)) return;
        InstanceMicrotransactions.ExtraSlot? updated = null;
        global::Game.UpdateMannequin(player, change.TargetId, m =>
        {
            if (m.Extras is null) return m;
            int idx = m.Extras.FindIndex(e => e.Key == change.Key);
            if (idx < 0) return m;
            var cur = m.Extras[idx];
            if (LocalShopFeature.ResolveSaved(player, new CharacterSaves.SavedCosmetic(cur.Record, cur.Option, cur.Hash)) is not { } record) return m;
            byte tier = MtxEffects.Of(record.MtxTypeHash) is { TierCount: > 0 } fx
                ? (byte)Math.Clamp(change.Tier == 0 ? 1 : change.Tier, 1, fx.TierCount)
                : change.Tier;
            var extras = new List<global::Game.SavedExtraCosmetic>(m.Extras) { [idx] = cur with { Option = tier } };
            updated = new InstanceMicrotransactions.ExtraSlot(change.Key, record.Id, record.MtxTypeHash, record.Qword, tier);
            return m with { Extras = extras };
        });
        if (updated is null) return;
        await Send(player, InstanceMicrotransactions.TargetExtraSlotUpdate(change.TargetId, updated),
            $"0x006c mannequin 0x{change.TargetId:x} extra key {change.Key} tier={updated.Option}");
    }

    internal static async Task SetTargetWeaponClass(Player player, (uint TargetId, uint WeaponClass, byte Hand) change)
    {
        if (!CanEditMannequin(player, change.TargetId)) return;
        var updated = global::Game.UpdateMannequin(player, change.TargetId, m =>
            change.Hand == 0 ? m with { MainWeaponClass = change.WeaponClass } : m with { OffWeaponClass = change.WeaponClass });
        await Send(player, InstanceMicrotransactions.TargetWeaponClasses(change.TargetId, updated.MainWeaponClass, updated.OffWeaponClass),
            $"0x006f mannequin 0x{change.TargetId:x} weapon classes ({updated.MainWeaponClass}, {updated.OffWeaponClass})");
    }

    internal static async Task SetTargetDisplayFlag(Player player, (uint TargetId, bool Flag) change)
    {
        if (!CanEditMannequin(player, change.TargetId)) return;
        var updated = global::Game.UpdateMannequin(player, change.TargetId, m =>
        {
            byte flags = (byte)(m.DisplayFlags | InstanceMicrotransactions.DefaultFlags);
            flags = change.Flag ? (byte)(flags | 0x02) : (byte)(flags & ~0x02);
            return m with { DisplayFlags = flags };
        });
        await Send(player, InstanceMicrotransactions.TargetDisplayFlags(change.TargetId, updated.DisplayFlags),
            $"0x006e mannequin 0x{change.TargetId:x} display flags=0x{updated.DisplayFlags:x2}");
    }

    internal static async Task SwapTargetWithCharacter(Player player, uint targetId)
    {
        if (!CanEditMannequin(player, targetId)) return;
        string character = CharacterName(player);
        var morph = WornMorph(player);
        global::Game.SavedMannequin updated = new();
        HashSet<byte> changedSlots = [];
        List<(byte Slot, CharacterSaves.SavedCosmetic? After)> slotChanges = [];
        ushort newPortalVariation = player.Character.CosmeticPortalVariation;
        Saves.Atomically(() =>
        {
            changedSlots.Clear();
            slotChanges.Clear();
            var charWorn = new Dictionary<byte, CharacterSaves.SavedCosmetic>(CharacterSaves.Cosmetics(character));
            var mannequin = global::Game.LoadMannequin(player, targetId);
            var manWorn = mannequin.Worn is null ? new Dictionary<byte, CharacterSaves.SavedCosmetic>() : new Dictionary<byte, CharacterSaves.SavedCosmetic>(mannequin.Worn);
            updated = global::Game.UpdateMannequin(player, targetId, m => m with { Worn = charWorn });
            foreach (byte slot in charWorn.Keys.Union(manWorn.Keys).Order())
            {
                var before = charWorn.GetValueOrDefault(slot);
                var after = manWorn.GetValueOrDefault(slot);
                CharacterSaves.SetCosmetic(character, slot, after);
                changedSlots.Add(slot);
                if (!Equals(before, after))
                    slotChanges.Add((slot, after));
            }
            if (changedSlots.Contains(InstanceMicrotransactions.PortalSlot))
            {
                var portalRecord = manWorn.TryGetValue(InstanceMicrotransactions.PortalSlot, out var ps) ? LocalShopFeature.ResolveSaved(player, ps) : null;
                newPortalVariation = portalRecord is not null && Cosmetics.Portals.FirstOrDefault(p => p.Hash == portalRecord.MtxTypeHash) is { } portal
                    ? (ushort)portal.Index : (ushort)0;
                CharacterSaves.SetPortalCosmetic(character, newPortalVariation);
            }
        });
        player.Character.CosmeticPortalVariation = newPortalVariation;
        player.Character.WornCosmetics = null;
        var (worn, extras) = global::Game.ResolveMannequinSlots(updated, s => LocalShopFeature.ResolveSaved(player, s));
        byte flags = (byte)(updated.DisplayFlags | InstanceMicrotransactions.DefaultFlags);
        await Send(player, InstanceMicrotransactions.TargetSnapshot(targetId, [], worn, extras, flags),
            $"0x006a mannequin 0x{targetId:x} swapped with {character} ({worn.Count} worn)");
        await SendWornCosmetics(player, "mannequin swap");
        await SendEquipment(player, ItemsOf(player), refreshCosmetics: false);
        if (changedSlots.Contains(InstanceMicrotransactions.PortalSlot)) await ResendMapPortals(player);
        await SendMorph(player, morph);
        foreach (byte slot in changedSlots) RefreshFlaskEffectCosmetic(player, slot);
        if (changedSlots.Contains(18) || changedSlots.Contains(19)) await SpawnPets(player);
        if (changedSlots.Contains(PortraitSlot))
        {
            ushort portrait = WornPortrait(player);
            await global::Game.SendWorldRecord(player, player.Id, InstanceEntities.PlayerPortraitUpdate(player.Id, portrait), $"0x02bc player portrait {portrait}");
            var told = await InstanceControl.CallAsync(new ControlRequest { Op = "set_portrait", Ticket = player.Ticket, Portrait = portrait });
            if (!told.Ok) Console.WriteLine($"[gateway] {player.Connection.Remote} set_portrait {portrait}: {told.Error}");
        }
        if (changedSlots.Contains(SocialFrameSlot))
        {
            ushort frame = WornFrame(player);
            var told = await InstanceControl.CallAsync(new ControlRequest { Op = "set_portrait_frame", Ticket = player.Ticket, PortraitFrame = frame });
            if (!told.Ok) Console.WriteLine($"[gateway] {player.Connection.Remote} set_portrait_frame {frame}: {told.Error}");
        }
        foreach (var (slot, after) in slotChanges)
        {
            if (after is null)
            {
                await GameEvents.RunCosmeticChanged(new(player, slot, 0, 0, 0));
            }
            else
            {
                var resolved = LocalShopFeature.ResolveSaved(player, after);
                uint recordId = resolved?.Id ?? after.Record;
                uint hash = resolved?.MtxTypeHash ?? after.Hash ?? 0;
                await GameEvents.RunCosmeticChanged(new(player, slot, recordId, hash, after.Option));
            }
        }
    }

    // [APPARITION-FIX] A cosmetic apparition sets imp_variation (stat 321). The client normally draws the variation's
    // periodic character effect on the player's own model: it turns with the bone, rises, fades, then comes back. A bare
    // stat spawns nothing here (the same as pets), so we create the effect ourselves — attached to the player's root
    // bone with the bone's rotation (kind 0 / flags 3, exactly how Izaro's goddess and the Arrow Nova arrow ride their
    // owner; the previous kind 4 dropped the turn and left it frozen facing one way). Crucially we create it with the
    // cosmetic's own object type from MiscObjects.EffectVirtualPath (e.g. EmpyreanDemonApparition), not the generic
    // PermanentServerEffect: that .ot's client Animated handlers apply fadein.epk / fadeout.epk on the AO's 0.7 / 2.4 /
    // 6.15 s events, which is what makes the model dissolve into particles rather than freeze on its last frame.
    // Force the stat out too, on pick and on area entry.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, System.Runtime.CompilerServices.StrongBox<uint>> ApparitionEntities = new();
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, System.Runtime.CompilerServices.StrongBox<long>> ApparitionEpochs = new();

    // Seconds the apparition stays before it is removed, and the gap before it rises again. The AO's own events add
    // fadein at 0.7 s (removed at 2.4 s) and fadeout at 6.15 s; with the cosmetic's real object type the client plays
    // those EPKs, so the model dissolves gradually. Removing at 8 s happens after that fadeout, then a fresh create
    // replays the rise animation.
    const double ApparitionVisibleSeconds = 8.25, ApparitionHiddenSeconds = 3.75;

    static int WornApparition(Player player) =>
        global::Game.CosmeticStats(player).FirstOrDefault(s => s.Stat == Stat.ImpVariation).Value;

    // EffectObject.Blob writes only object flags, zero base-data entries, Positioned and Animated. An object type whose
    // read component list contains anything that deserializes extra bytes (StateMachine, Stats, Actor, ...) makes the
    // client read past the blob -> 0x02fc "Buffer Underflow" and a hard crash on entry. Only the EmpyreanDemon-style
    // components that consume no extra bytes are safe; everything else must fall back to PermanentServerEffect.
    static bool ApparitionTypeIsSafe(string typePath)
    {
        var row = global::GameServer.Core.ClientTables.TableOrEmpty("object_types")
            .FirstOrDefault(r => r.TextOrNull("type") == typePath);
        if (row.Table is null) return false;
        int read = row.IntOrNull("read") ?? int.MaxValue;
        var components = row.Texts("components").Take(read).ToArray();
        return components.Length > 0 && components.All(c =>
            c is "Positioned" or "BaseEvents" or "Animated" or "LimitedLifespan" or "Functions");
    }

    static long NextApparitionEpoch(Player player)
    {
        if (!ApparitionEpochs.TryGetValue(player, out var box))
            ApparitionEpochs.Add(player, box = new System.Runtime.CompilerServices.StrongBox<long>(0));
        return ++box.Value;
    }

    static bool ApparitionStopped(Player player, long epoch, object layout) =>
        player.Closed || player.LeavingArea || !ReferenceEquals(player.Layout, layout)
        || !ApparitionEpochs.TryGetValue(player, out var box) || box.Value != epoch;

    internal static async Task RemoveApparition(Player player)
    {
        if (!ApparitionEntities.TryGetValue(player, out var box)) return;
        ApparitionEntities.Remove(player);
        // A crashed/disconnected client has already released its WorldOutput; a removal packet then throws
        // ObjectDisposedException. Nothing to remove for a closed player anyway.
        if (player.Closed) return;
        await global::Game.SendWorldRemoval(player, box.Value, $"0x02bd remove apparition 0x{box.Value:x}");
    }

    internal static async Task RefreshApparition(Player player)
    {
        long epoch = NextApparitionEpoch(player); // any rise/fade cycle from an earlier pick now stops
        await RemoveApparition(player);
        int variation = WornApparition(player);
        if (variation == 0 || player.Closed || player.LeavingArea) return;
        await global::Game.ForceCosmeticStatSnapshot(player);
        await SpawnApparition(player, epoch, variation);
    }

    static async Task SpawnApparition(Player player, long epoch, int variation)
    {
        object layout = player.Layout;
        if (ApparitionEntities.TryGetValue(player, out _)) await RemoveApparition(player);
        var artRow = global::GameServer.Core.ClientTables.TableOrEmpty("MicrotransactionPeriodicCharacterEffectVariations")
            .FirstOrDefault(r => r.LongOrNull("__col3") == variation);
        string? ao = artRow.Table is not null ? artRow.TextOrNull("AOFile") : null;
        if (ao is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} apparition variation {variation}: no AO row, stat only");
            return;
        }
        // Use the cosmetic's own object type, not the generic PermanentServerEffect. The real .ot extends ServerEffect
        // and its client Animated handlers apply fadein.epk / fadeout.epk on the AO's events (6.15 s fadeout here),
        // which is what dissolves the model instead of freezing it on the last animation frame.
        string typePath = EffectObject.TypePath;
        if (artRow.LongOrNull("MiscObject") is { } objectRow
            && objectRow >= 0 && objectRow < global::GameServer.Core.ClientTables.TableOrEmpty("MiscObjects").Count)
        {
            var miscRow = global::GameServer.Core.ClientTables.TableOrEmpty("MiscObjects")[(int)objectRow];
            string candidate = miscRow.TextOrNull("EffectVirtualPath") ?? typePath;
            // [APPARITION-FIX] Only use the cosmetic's own type if its blob shape matches what EffectObject writes.
            // Types adding StateMachine/Functions (e.g. ScourgeApparition / "Lysia's Shadow", variation 200) make the
            // client read past the blob -> 0x02fc "Buffer Underflow" and a hard crash, locking the player out on every
            // login. Those fall back to the safe PermanentServerEffect type.
            if (ApparitionTypeIsSafe(candidate)) typePath = candidate;
            else Console.WriteLine($"[gateway] apparition variation {variation}: type {candidate} has unsupported components, using {EffectObject.TypePath}");
        }
        var (x, y) = player.Walk.Position(AreaTime(player));
        uint id = player.TakeObjectId();
        var fx = new EffectObject(x, y, ao)
        {
            Parent = player.Id, AttachKind = 0, AttachFlags = 3, Awake = true
        };
        if (!await global::Game.SendWorldCreate(player, id,
            InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(typePath), fx.Blob()),
            $"0x02bb create apparition 0x{id:x} variation {variation} {typePath} {ao}")) return;
        if (player.Closed) { await RemoveApparition(player); return; }
        ApparitionEntities.Add(player, new System.Runtime.CompilerServices.StrongBox<uint>(id));
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= apparition 0x{id:x} variation {variation} {typePath} {ao}");
        _ = CycleApparition(player, epoch, variation, layout);
    }

    // Rise, fade, wait, rise again. Removing the entity makes it disappear; re-creating it replays the rise. The epoch
    // and layout checks make an older cycle bow out after a pick, an area change or a departure.
    static async Task CycleApparition(Player player, long epoch, int variation, object layout)
    {
        await global::Game.AreaDelay(player, ApparitionVisibleSeconds);
        if (ApparitionStopped(player, epoch, layout)) return;
        await RemoveApparition(player);
        await global::Game.AreaDelay(player, ApparitionHiddenSeconds);
        if (ApparitionStopped(player, epoch, layout)) return;
        if (WornApparition(player) != variation) return;
        await SpawnApparition(player, epoch, variation); // re-creating chains the next cycle
    }
    // [/APPARITION-FIX]

    // The worn pets (Pet slots 18 and 19): one PetObject each beside the player, owned by it (PetAi). A pick removes the
    // old ones first. StepPetFollow walks them after the player.
    internal static async Task SpawnPets(Player player)
    {
        foreach (uint id in TakePetIds(player))
            await global::Game.SendWorldRemoval(player, id, $"0x{InstanceProtocol.RemoveObjectId:x4} remove pet 0x{id:x}");
        double now = AreaTime(player);
        var (px, py) = player.Walk.Position(now);
        foreach (var worn in WornCosmetics(player).Where(w => w.Slot is 18 or 19))
        {
            if (player.Closed) break;
            if (MtxEffects.Of(worn.MtxTypeHash) is not { PetType: { Length: > 0 } type } fx) continue;
            if (!PetObject.CanSerialize(fx.PetComponents, fx.PetStates is not null))
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} pet {type}: components {string.Join(", ", fx.PetComponents ?? [])} not supported, not spawned");
                continue;
            }
            var (x, y) = PetSpot(player, (px, py), worn.Slot == 18 ? 1 : -1);
            uint id = player.TakeObjectId();
            var pet = new PetObject(x, y, player.Id, fx.PetComponents, fx.PetStates);
            if (!await global::Game.SendWorldCreate(player, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), pet.Blob()),
                $"0x02bb create pet 0x{id:x} {type} at ({x}, {y})")) continue;
            if (player.Closed) { RemoveDepartedPet(player, id); break; }
            lock (player.Pets) player.Pets[id] = new SpawnedPet(player.NewWalk(x, y, player.Walk.Speed), worn.Slot == 18 ? 1 : -1);
            await global::Game.SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id), $"0x01a9 pet 0x{id:x} enters wake zone");
        }
    }

    static uint[] TakePetIds(Player player)
    {
        lock (player.Pets)
        {
            uint[] ids = [.. player.Pets.Keys];
            player.Pets.Clear();
            return ids;
        }
    }

    static void RemoveDepartedPet(Player player, uint id)
    {
        var remove = InstanceProtocol.RemoveObject(id);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(remove.AsSpan(6), uint.MaxValue);
        player.Area.Delta.RemoveSharedObject(id, remove, $"0x02bd remove pet 0x{id:x} (owner left the area)");
    }

    internal static void RemoveDepartedPets(Player player)
    {
        foreach (uint id in TakePetIds(player)) RemoveDepartedPet(player, id);
    }

    // Where a pet stands by the player: PetDistance cells to the player's side (side +1 or −1, the two Pet slots), on the
    // walk map; the player's own cell if that side is blocked.
    internal static (int X, int Y) PetSpot(Player player, (int X, int Y) playerAt, int side)
    {
        (int X, int Y) spot = (playerAt.X + side * PetDistance, playerAt.Y + PetDistance / 2);
        return player.Layout.Walkable is { } w && !w(spot.X, spot.Y) ? playerAt : spot;
    }

    internal static async Task FollowThroughGate(Player player)
    {
        uint[] ids;
        lock (player.Pets) ids = [.. player.Pets.Keys];
        foreach (var id in ids)
            await global::Game.SendWorldRecord(player, id, () =>
            {
                lock (player.Pets)
                {
                    if (player.Closed || player.LeavingArea || !player.Pets.TryGetValue(id, out var pet)) return null;
                    double now = AreaTime(player);
                    var to = PetSpot(player, player.Walk.Position(now), pet.Side);
                    pet.Walk.Teleport(to.X, to.Y, now);
                    pet.Target = to;
                    return InstanceProtocol.Teleport(id, to.X, to.Y, worldZ: InstanceProtocol.FollowTerrainZ);
                }
            }, "pet follows owner through local gate");
    }

    // One finite walk. Ordinary following resumes after arrival, including when the caller has gone away.
    public static Task<bool> WalkPetTo(Player player, uint id, (int X, int Y) to, Func<bool>? still = null) =>
        global::Game.SendWorldRecord(player, id, () =>
        {
            lock (player.Pets)
            {
                if (player.Closed || player.LeavingArea || player.Paused || !player.Pets.TryGetValue(id, out var pet)) return null;
                pet.Target = null; // No owner-follow destination while this walk is running.
                return PetMove(player, id, pet, to, AreaTime(player));
            }
        }, still: still);

    internal static byte[] PetMove(Player player, uint id, SpawnedPet pet, (int X, int Y) to, double now, bool following = false)
    {
        int percent = ApplyPetSpeed(player, id, pet, now);
        var from = pet.Walk.Order(to.X, to.Y, now);
        // Local gates can put the owner in a separate walkable component. A finite loot walk must stop
        // where its path ends, but a following pet rejoins its owner when that path falls short.
        if (following && Dist(pet.Walk.Destination, to) > PetFollowRange)
        {
            pet.Walk.Teleport(to.X, to.Y, now);
            global::Game.SetStats(player, id, [(Stat.MovementVelocityPlusPct, percent)]);
            return InstanceProtocol.Teleport(id, to.X, to.Y, worldZ: InstanceProtocol.FollowTerrainZ);
        }
        global::Game.SetStats(player, id, [(Stat.MovementVelocityPlusPct, percent)]);
        return [.. InstanceProtocol.ActionStarted(id, from.X, from.Y, to.X, to.Y, 0x2909, 0xffff, 0x0408)];
    }

    static int ApplyPetSpeed(Player player, uint id, SpawnedPet pet, double now)
    {
        double speed = GameEvents.ResolveMovementSpeed(player, id, Math.Max(player.Walk.Speed, 1));
        // Metadata/Pet/Pet.ot has Pathfinding base_speed 37. The native final stat is an integer percent;
        // quantize the estimate to that same speed rather than letting pickup run ahead of the visible pet.
        int percent = (int)Math.Round(Math.Clamp((speed / 37 - 1) * 100, -99, int.MaxValue - 100d));
        double resolved = 37 * (1 + percent / 100d);
        if (pet.Walk.Speed != resolved) pet.Walk.SetSpeed(resolved, now);
        return percent;
    }

    internal static void PetSpeedUpdate(Player player, uint id, SpawnedPet pet, double now)
    {
        double previous = pet.Walk.Speed;
        int percent = ApplyPetSpeed(player, id, pet, now);
        if (previous != pet.Walk.Speed) global::Game.SetStats(player, id, [(Stat.MovementVelocityPlusPct, percent)]);
    }

    // Pets follow the player, every frame (GameEvents.AreaTick): when one is farther than PetFollowRange from the player
    // it walks (0x1ab Move, as monsters do) to its spot beside the player, which keeps it near but never on top of the
    // player. On the tick rather than a loop of the module's own, so a reload's new module walks them and the old one stops.
    internal static async Task StepPetFollow(Player player)
    {
        try
        {
            lock (player.Pets)
                if (!player.Closed && !player.LeavingArea)
                    foreach (var (id, pet) in player.Pets) PetSpeedUpdate(player, id, pet, AreaTime(player));
            double now = AreaTime(player);
            var playerAt = player.Walk.Position(now);
            var orders = new List<(uint Id, (int X, int Y) To, byte[] Move)>();
            lock (player.Pets)
                foreach (var (id, pet) in player.Pets)
                {
                    if (pet.Target is null && now <= pet.Walk.ArrivesAt + PlayerTickMs / 1000d) continue;
                    var here = pet.Walk.Position(now);
                    if (Dist(here, playerAt) <= PetFollowRange) continue;
                    var to = PetSpot(player, playerAt, pet.Side);
                    if (pet.Target is { } last && Dist(last, to) < 3) continue;   // already on its way there
                    pet.Target = to;
                    orders.Add((id, to, PetMove(player, id, pet, to, now, following: true)));
                }
            foreach (var (id, to, move) in orders)
                await global::Game.SendWorldRecord(player, id, [], null, atGate: () =>
                {
                    lock (player.Pets) return player.Pets.TryGetValue(id, out var pet) && pet.Target == to ? move : null;
                });
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The connection closed while sending.
        }
    }
}
