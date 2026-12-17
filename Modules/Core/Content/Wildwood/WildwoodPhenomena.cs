using System.Collections.Concurrent;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using PlayerWalk = GameServer.Core.World.PlayerWalk;

namespace GameServer.Modules.Wildwood;

/// <summary>
/// Core 3.29 Viridian Wildwood clearing phenomena: Funerary Altars (10 Procession buffs), Nameless Shrines
/// (5-minute player buffs), Omen Cairns, Forest Caches / Eggs / Trophies / Tubers, Wells, Wisp Conversion Trees
/// (<c>C→S 0x02ca</c>), themed combat clearings, and Wildwood-native unique drops.
/// </summary>
public sealed class WildwoodPhenomena
{
    public const double NamelessShrineDurationSeconds = 300.0;
    const int InteractReach = 5;

    public enum Kind { Altar, Effigy, Well, Converter, Chest }

    public sealed class Interactable(uint id, Kind kind, string typePath, int x, int y, int variantIndex = 0)
    {
        public uint Id { get; } = id;
        public Kind Kind { get; } = kind;
        public string TypePath { get; } = typePath;
        public int X { get; } = x;
        public int Y { get; } = y;
        public int VariantIndex { get; } = variantIndex;
        public bool Used { get; set; }
    }

    public sealed class PlayerBuffState
    {
        public WildwoodTables.BuffSpec? Procession { get; set; }
        public WildwoodTables.BuffSpec? Effigy { get; set; }
        public double EffigyExpiresAt { get; set; }
    }

    readonly Store<Player, PlayerBuffState> _playerBuffs = new();

    public void Clear()
    {
        foreach (var (player, state) in _playerBuffs)
        {
            if (player.Frames.Area is { } area)
            {
                if (state.Procession is { } proc) area.Buffs.Clear(player.Id, proc.BuffRow, player.Id);
                if (state.Effigy is { } eff) area.Buffs.Clear(player.Id, eff.BuffRow, player.Id);
            }
            InvalidatePlayerStatSources(player);
        }
        _playerBuffs.Clear();
    }

    PlayerBuffState BuffStateOf(Player player) => _playerBuffs.GetOrCreateValue(player);

    /// <summary>Populates a single clearing room based on its <c>AzmeriFeatureRooms</c> entry, giving Phase 2 mods first right of refusal.</summary>
    public async Task PopulateClearingAsync(
        Player player,
        WildwoodEncounter.Live live,
        WildwoodTables.FeatureRoom room,
        (int X, int Y) center,
        int areaLevel,
        Random rng)
    {
        // Give external mods (e.g. Phase 2 3.23 Affliction NPCs/Seer/King) first opportunity to populate this clearing.
        var ctx = new WildwoodEvents.ClearingContext(player, room.Row, room.ArmPath, room.DustColor, center, areaLevel, rng);
        foreach (var (owner, run) in WildwoodEvents.ClearingPopulated.Subscribers(player))
        {
            await GameEventOwners.Guard(owner, nameof(WildwoodEvents.ClearingPopulated), () => run(ctx));
            if (ctx.Handled) return;
        }

        string file = Path.GetFileNameWithoutExtension(room.ArmPath).ToLowerInvariant();
        var spot = live.NearWalkable(player.Layout, center);

        if (file.StartsWith("shrine_", StringComparison.Ordinal))
        {
            await SpawnAltarAsync(player, live, spot, rng);
            await live.SpawnClearingPackAsync(player, spot, room.DustColor, areaLevel, 5, rng);
            return;
        }

        if (file.StartsWith("clearing_domination", StringComparison.Ordinal))
        {
            await SpawnEffigyAsync(player, live, spot, rng);
            await live.SpawnClearingPackAsync(player, spot, room.DustColor, areaLevel, 5, rng);
            return;
        }

        if (file.StartsWith("clearing_portal", StringComparison.Ordinal))
        {
            await SpawnConverterAsync(player, live, spot);
            await SpawnWellAsync(player, live, live.NearWalkable(player.Layout, (spot.X + 14, spot.Y - 10)));
            await live.SpawnClearingPackAsync(player, spot, room.DustColor, areaLevel, 4, rng);
            return;
        }

        if (file.StartsWith("clearing_dustpile", StringComparison.Ordinal))
        {
            int dustType = DustTypeFromRoomColor(room.DustColor, rng);
            await live.SpawnWispClusterAsync(player, spot, dustType, 8, tierBias: 2, rng);
            await live.SpawnLightPickupAsync(player, live.NearWalkable(player.Layout, (spot.X - 10, spot.Y + 8)), fuel: true);
            await live.SpawnLightPickupAsync(player, live.NearWalkable(player.Layout, (spot.X + 10, spot.Y + 8)), fuel: false);
            await SpawnChestAsync(player, live, live.NearWalkable(player.Layout, (spot.X, spot.Y - 12)),
                rng.Next(2) == 0 ? WildwoodWire.OmenChestType : WildwoodWire.GenericChestType);
            await live.SpawnClearingPackAsync(player, spot, room.DustColor, areaLevel, 4, rng);
            return;
        }

        if (file.StartsWith("clearing_crow", StringComparison.Ordinal))
        {
            if (WildwoodTables.BlackMorrigan is { } morrigan)
                await live.SpawnClearingBossAsync(player, spot, morrigan, areaLevel);
            await SpawnChestAsync(player, live, live.NearWalkable(player.Layout, (spot.X + 12, spot.Y + 6)), WildwoodWire.OmenChestType);
            await live.SpawnClearingPackAsync(player, spot, room.DustColor, areaLevel, 5, rng);
            return;
        }

        if (file.StartsWith("clearing_saplings", StringComparison.Ordinal))
        {
            if (WildwoodTables.SaplingBosses.Count > 0)
                await live.SpawnClearingBossAsync(player, spot, WildwoodTables.SaplingBosses[rng.Next(WildwoodTables.SaplingBosses.Count)], areaLevel);
            await SpawnChestAsync(player, live, live.NearWalkable(player.Layout, (spot.X - 10, spot.Y - 8)), WildwoodWire.TuberChestType);
            await live.SpawnClearingPackAsync(player, spot, 2, areaLevel, 6, rng);
            return;
        }

        if (file.StartsWith("clearing_spidernest", StringComparison.Ordinal))
        {
            await SpawnChestAsync(player, live, spot, WildwoodWire.SpiderChestType);
            await live.SpawnLightPickupAsync(player, live.NearWalkable(player.Layout, (spot.X + 12, spot.Y)), fuel: false);
            await live.SpawnClearingPackAsync(player, spot, 0, areaLevel, 7, rng);
            return;
        }

        if (file.StartsWith("clearing_wolves", StringComparison.Ordinal))
        {
            await SpawnChestAsync(player, live, spot, WildwoodWire.GenericChestType);
            await live.SpawnLightPickupAsync(player, live.NearWalkable(player.Layout, (spot.X - 12, spot.Y)), fuel: true);
            await live.SpawnClearingPackAsync(player, spot, 0, areaLevel, 7, rng);
            return;
        }

        if (file.StartsWith("clearing_beyond", StringComparison.Ordinal))
        {
            await SpawnChestAsync(player, live, live.NearWalkable(player.Layout, (spot.X - 8, spot.Y)), WildwoodWire.CorpseChestType);
            await SpawnChestAsync(player, live, live.NearWalkable(player.Layout, (spot.X + 10, spot.Y)), WildwoodWire.OmenChestType);
            await live.SpawnClearingPackAsync(player, spot, room.DustColor, areaLevel, 7, rng);
            return;
        }

        if (file.StartsWith("clearing_harvest", StringComparison.Ordinal))
        {
            int dustType = DustTypeFromRoomColor(room.DustColor, rng);
            await live.SpawnWispClusterAsync(player, spot, dustType, 6, tierBias: 1, rng);
            await SpawnChestAsync(player, live, live.NearWalkable(player.Layout, (spot.X + 10, spot.Y - 8)), WildwoodWire.TuberChestType);
            await live.SpawnClearingPackAsync(player, spot, room.DustColor, areaLevel, 6, rng);
            return;
        }

        if (file.StartsWith("clearing_ambush", StringComparison.Ordinal))
        {
            await SpawnChestAsync(player, live, spot, rng.Next(2) == 0 ? WildwoodWire.OmenChestType : WildwoodWire.TuberChestType);
            await SpawnWellAsync(player, live, live.NearWalkable(player.Layout, (spot.X + 14, spot.Y + 6)));
            await live.SpawnClearingPackAsync(player, spot, room.DustColor, areaLevel, 7, rng);
            return;
        }

        // Huts, Treant Henge, Gruthkul Blood, and other thematic clearings: roll a core 3.29 phenomenon + themed pack.
        int roll = rng.Next(6);
        switch (roll)
        {
            case 0: await SpawnAltarAsync(player, live, spot, rng); break;
            case 1: await SpawnEffigyAsync(player, live, spot, rng); break;
            case 2: await SpawnConverterAsync(player, live, spot); break;
            case 3: await SpawnChestAsync(player, live, spot, WildwoodWire.OmenChestType); break;
            case 4: await SpawnWellAsync(player, live, spot); break;
            default:
                string chest = room.DustColor switch
                {
                    1 => WildwoodWire.CorpseChestType,
                    2 => WildwoodWire.TuberChestType,
                    _ => WildwoodWire.GenericChestType,
                };
                await SpawnChestAsync(player, live, spot, chest);
                break;
        }

        if (WildwoodTables.ClearingMinibosses.Count > 0 && rng.Next(3) == 0)
            await live.SpawnClearingBossAsync(player, live.NearWalkable(player.Layout, (spot.X - 14, spot.Y + 10)),
                WildwoodTables.ClearingMinibosses[rng.Next(WildwoodTables.ClearingMinibosses.Count)], areaLevel);

        await live.SpawnClearingPackAsync(player, spot, room.DustColor, areaLevel, 6, rng);
    }

    static int DustTypeFromRoomColor(int roomColor, Random rng) => roomColor switch
    {
        1 => AzmeriRuleset.DustWild,
        2 => AzmeriRuleset.DustVivid,
        3 => AzmeriRuleset.DustPrimal,
        _ => rng.Next(AzmeriRuleset.DustTypeCount),
    };

    async Task SpawnAltarAsync(Player player, WildwoodEncounter.Live live, (int X, int Y) at, Random rng)
    {
        if (WildwoodTables.ProcessionBuffs.Count == 0) return;
        int idx = rng.Next(WildwoodTables.ProcessionBuffs.Count);
        string type = WildwoodTables.ProcessionBuffs[idx].AltarType!;
        uint id = player.TakeObjectId();
        await SendWorldCreate(player, id,
            () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), WildwoodWire.AltarBlob(type, at.X, at.Y)),
            $"Wildwood Funerary Altar 0x{id:x} ({WildwoodTables.ProcessionBuffs[idx].Name}) at ({at.X}, {at.Y})", awaitBirth: false);
        live.Interactables[id] = new Interactable(id, Kind.Altar, type, at.X, at.Y, idx);
    }

    async Task SpawnEffigyAsync(Player player, WildwoodEncounter.Live live, (int X, int Y) at, Random rng)
    {
        if (WildwoodTables.EffigyBuffs.Count == 0) return;
        int idx = rng.Next(WildwoodTables.EffigyBuffs.Count);
        string type = WildwoodWire.EffigyTypes[Math.Clamp(idx, 0, WildwoodWire.EffigyTypes.Length - 1)];
        uint id = player.TakeObjectId();
        await SendWorldCreate(player, id,
            () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), WildwoodWire.EffigyOrWellBlob(type, at.X, at.Y)),
            $"Wildwood Nameless Shrine 0x{id:x} ({WildwoodTables.EffigyBuffs[idx].Name}) at ({at.X}, {at.Y})", awaitBirth: false);
        live.Interactables[id] = new Interactable(id, Kind.Effigy, type, at.X, at.Y, idx);
    }

    async Task SpawnWellAsync(Player player, WildwoodEncounter.Live live, (int X, int Y) at)
    {
        uint id = player.TakeObjectId();
        await SendWorldCreate(player, id,
            () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(WildwoodWire.FlaskRefillType),
                WildwoodWire.EffigyOrWellBlob(WildwoodWire.FlaskRefillType, at.X, at.Y)),
            $"Wildwood Well 0x{id:x} at ({at.X}, {at.Y})", awaitBirth: false);
        live.Interactables[id] = new Interactable(id, Kind.Well, WildwoodWire.FlaskRefillType, at.X, at.Y);
    }

    async Task SpawnConverterAsync(Player player, WildwoodEncounter.Live live, (int X, int Y) at)
    {
        uint id = player.TakeObjectId();
        await SendWorldCreate(player, id,
            () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(WildwoodWire.DustConverterType),
                WildwoodWire.DustConverterBlob(at.X, at.Y)),
            $"Wildwood Wisp Conversion Tree 0x{id:x} at ({at.X}, {at.Y})", awaitBirth: false);
        live.Interactables[id] = new Interactable(id, Kind.Converter, WildwoodWire.DustConverterType, at.X, at.Y);
    }

    async Task SpawnChestAsync(Player player, WildwoodEncounter.Live live, (int X, int Y) at, string chestType)
    {
        uint id = player.TakeObjectId();
        await SendWorldCreate(player, id,
            () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(chestType), WildwoodWire.AzmeriChestBlob(chestType, at.X, at.Y)),
            $"Wildwood chest 0x{id:x} ({chestType}) at ({at.X}, {at.Y})", awaitBirth: false);
        live.Interactables[id] = new Interactable(id, Kind.Chest, chestType, at.X, at.Y);
    }

    /// <summary>Handles clicking any Wildwood interactable phenomenon inside the Viridian Wildwood.</summary>
    public async Task<bool> TryUseInteractableAsync(
        Player player,
        WildwoodEncounter.Live live,
        InstanceTransfer.UseSkillOnObject use,
        double requestedAt)
    {
        if (!live.Interactables.TryGetValue(use.TargetId, out var obj) || obj.Used) return false;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;
        if (!TryBeginObjectWalk(player, requestedAt, obj.X, obj.Y, InteractReach, out var walk)) return true;
        var (action, now, _, stop, arrive) = walk;
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action) || player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;
        if (!PlayerWalk.InWalkUpRange(stop, (obj.X, obj.Y), InteractReach)) return true;

        await live.Gate.WaitAsync();
        try
        {
            if (obj.Used) return true;
            switch (obj.Kind)
            {
                case Kind.Altar:
                    obj.Used = true;
                    await MarkActivatedAsync(player, obj, new StateMachineData([1, 1], 0, ["activated", "altar_size"]).Set("activated", 1).Set("altar_size", 1));
                    await GrantProcessionAsync(player, live, obj.VariantIndex);
                    break;

                case Kind.Effigy:
                    obj.Used = true;
                    await MarkActivatedAsync(player, obj, new StateMachineData([1], 0, ["activated"]).Set("activated", 1));
                    await GrantEffigyAsync(player, obj.VariantIndex);
                    break;

                case Kind.Well:
                    obj.Used = true;
                    await MarkActivatedAsync(player, obj, new StateMachineData([1], 0, ["activated"]).Set("activated", 1));
                    await RefillPlayerAsync(player);
                    break;

                case Kind.Converter:
                    // Clicking opens the native client Wisp Conversion UI; C→S 0x02ca performs the actual conversion.
                    return true;

                case Kind.Chest:
                    obj.Used = true;
                    await OpenChestAsync(player, live, obj);
                    break;
            }
        }
        finally { live.Gate.Release(); }
        return true;
    }

    /// <summary>Handles <c>C→S 0x02ca</c> for <c>AzmeriDustConverter</c>: converts half of the other two wisp colors into <paramref name="targetDustType"/> with a 25% bonus.</summary>
    public async Task<bool> HandleConvertDustAsync(Player player, WildwoodEncounter.Live live, uint converterEntityId, byte targetDustType)
    {
        if (targetDustType >= AzmeriRuleset.DustTypeCount) return false;
        if (!live.Interactables.TryGetValue(converterEntityId, out var obj) || obj.Kind != Kind.Converter) return false;
        lock (live.Inside)
            if (!live.Inside.Contains(player)) return false;
        if (!PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (obj.X, obj.Y), InteractReach)) return false;

        await live.Gate.WaitAsync();
        try
        {
            if (obj.Used) return true;
            lock (live.Inside)
                if (!live.Inside.Contains(player)) return true;
            if (!PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (obj.X, obj.Y), InteractReach)) return true;
            int converted = 0;
            for (int i = 0; i < AzmeriRuleset.DustTypeCount; i++)
            {
                if (i == targetDustType) continue;
                int take = live.Wisps[i] / 2;
                if (take <= 0) continue;
                live.Wisps[i] -= take;
                converted += take;
            }
            if (converted > 0)
            {
                int gained = Math.Max(1, converted * 5 / 4);
                live.Wisps[targetDustType] = Math.Min(ushort.MaxValue, live.Wisps[targetDustType] + gained);
            }
            obj.Used = true;
            var sm = new StateMachineData([1, targetDustType], 0, ["activated", "dust_colour"])
                .Set("activated", 1).Set("dust_colour", targetDustType);
            await MarkActivatedAsync(player, obj, sm);
            await live.BroadcastWalletAsync(player);
        }
        finally { live.Gate.Release(); }
        return true;
    }

    static async Task MarkActivatedAsync(Player player, Interactable obj, StateMachineData sm)
    {
        int smIdx = WildwoodWire.ComponentIndex(obj.TypePath, "StateMachine", ["Positioned", "BaseEvents", "InteractionAction", "StateMachine", "Transitionable", "Animated"]);
        int trIdx = WildwoodWire.ComponentIndex(obj.TypePath, "Transitionable", ["Positioned", "BaseEvents", "InteractionAction", "StateMachine", "Transitionable", "Animated"]);
        int iaIdx = WildwoodWire.ComponentIndex(obj.TypePath, "InteractionAction", ["Positioned", "BaseEvents", "InteractionAction", "StateMachine", "Transitionable", "Animated"]);
        if (smIdx >= 0) await SendWorldRecord(player, obj.Id, InstanceEntities.StateMachineUpdate(obj.Id, (byte)smIdx, sm), $"Wildwood {obj.Kind} activated");
        if (trIdx >= 0) await SendWorldRecord(player, obj.Id, InstanceEntities.TransitionableUpdate(obj.Id, (byte)trIdx, 2), $"Wildwood {obj.Kind} transition 2");
        if (iaIdx >= 0) await SendWorldRecord(player, obj.Id, InstanceEntities.ComponentUpdate(obj.Id, (byte)iaIdx, [0]), $"Wildwood {obj.Kind} disable interaction");
    }

    async Task GrantProcessionAsync(Player player, WildwoodEncounter.Live live, int index)
    {
        if ((uint)index >= (uint)WildwoodTables.ProcessionBuffs.Count) return;
        var spec = WildwoodTables.ProcessionBuffs[index];
        foreach (var member in WildwoodEncounter.ClientsOf(player))
        {
            if (member.PlayerLife == 0) continue;
            var st = BuffStateOf(member);
            if (st.Procession is { } old) member.Area.Buffs.Clear(member.Id, old.BuffRow, member.Id);
            st.Procession = spec;
            member.Area.Buffs.Set(member.Id, new(spec.BuffRow, member.Id, Visual: spec.VisualRow));
            await RefreshStatsAsync(member);
        }
    }

    async Task GrantEffigyAsync(Player player, int index)
    {
        if ((uint)index >= (uint)WildwoodTables.EffigyBuffs.Count) return;
        var spec = WildwoodTables.EffigyBuffs[index];
        var st = BuffStateOf(player);
        if (st.Effigy is { } old) player.Area.Buffs.Clear(player.Id, old.BuffRow, player.Id);
        st.Effigy = spec;
        st.EffigyExpiresAt = AreaTime(player) + NamelessShrineDurationSeconds;
        player.Area.Buffs.Set(player.Id, new(spec.BuffRow, player.Id, U68: Buff.Seconds(NamelessShrineDurationSeconds), Visual: spec.VisualRow));
        await RefreshStatsAsync(player);
    }

    static async Task RefillPlayerAsync(Player player)
    {
        if (player.PlayerLife == 0) return;
        player.PlayerLife = Math.Max(player.PlayerLife, LifeCap(player));
        RefillPlayerEnergyShield(player);
        player.PlayerMana = Math.Max(player.PlayerMana, (uint)UnreservedMana(player));
        await SendWorldRecord(player, player.Id, PlayerLifeUpdate(player), $"Wildwood Well: life {player.PlayerLife}");
        await SendPlayerMana(player, $"Wildwood Well: mana {player.PlayerMana}");
        await SendWorldRecord(player, player.Id, InstanceProtocol.LifeUpdate(player.Id, player.EnergyShield.Current, pool: 2),
            $"Wildwood Well: energy shield {player.EnergyShield.Current}");
        await GainFlaskCharges(player, int.MaxValue, "Wildwood Well");
    }

    static async Task OpenChestAsync(Player player, WildwoodEncounter.Live live, Interactable obj)
    {
        await SendWorldRecord(player, obj.Id, InstanceProtocol.ChestUpdate(obj.Id, opened: true, openerId: player.Id),
            $"Wildwood chest 0x{obj.Id:x} opened");
        var rng = AreaRng(player);
        var placed = new List<(uint Id, WorldItemObject Item, string Log)>();
        var instance = player.Instance;
        if (instance is null) return;

        void AddDrop(Item item, string label)
        {
            var cell = player.Layout.Near((obj.X + rng.Next(-6, 7), obj.Y + rng.Next(-6, 7)));
            var world = new WorldItemObject(cell.X, cell.Y, item);
            placed.Add((instance.Ground.Add(world, player), world, label));
        }

        if (obj.TypePath == WildwoodWire.OmenChestType)
        {
            int count = rng.Next(100) < 35 ? 2 : 1;
            if (WildwoodTables.OmenTypes.Count > 0)
            {
                for (int i = 0; i < count; i++)
                {
                    var omen = WildwoodTables.OmenTypes[rng.Next(WildwoodTables.OmenTypes.Count)];
                    AddDrop(ItemCatalog.Create(omen) with { ItemLevel = (byte)Math.Clamp(live.AreaLevel, 1, 100) }, $"Wildwood Omen ({omen.Name})");
                }
            }
        }
        else
        {
            var drops = DropsFor(player);
            int currencies = 2 + rng.Next(3);
            for (int i = 0; i < currencies; i++)
                if (drops.CurrencyDrop(live.AreaLevel, rng) is { } cur) AddDrop(cur.Item, "Wildwood cache currency");
            if (rng.Next(100) < 25 && WildwoodTables.OmenTypes.Count > 0)
            {
                var omen = WildwoodTables.OmenTypes[rng.Next(WildwoodTables.OmenTypes.Count)];
                AddDrop(ItemCatalog.Create(omen) with { ItemLevel = (byte)Math.Clamp(live.AreaLevel, 1, 100) }, $"Wildwood cache Omen ({omen.Name})");
            }
            if (!LeagueFor(player).HardMode && rng.Next(100) < 12 && drops.UniqueDrop(live.AreaLevel, rng) is { } u)
                AddDrop(u.Item with { ItemLevel = (byte)Math.Clamp(live.AreaLevel, 1, 100), Identified = false }, "Wildwood cache unique");
        }

        if (placed.Count > 0)
            await PresentDrops(player, placed, ChestAnimations.ChestDropDelaySeconds);
    }

    static async Task RefreshStatsAsync(Player player)
    {
        InvalidatePlayerStatSources(player);
        var bytes = PlayerStatsOffFrames(player);
        if (bytes.Length > 0) await Send(player, bytes, "Wildwood buff stat refresh");
    }

    /// <summary>Expires timed Nameless Shrine buffs on the area tick.</summary>
    public async Task TickPlayerBuffsAsync(Player player)
    {
        if (!_playerBuffs.TryGetValue(player, out var st) || st.Effigy is null) return;
        if (AreaTime(player) < st.EffigyExpiresAt) return;
        var expired = st.Effigy;
        st.Effigy = null;
        st.EffigyExpiresAt = 0;
        player.Area.Buffs.Clear(player.Id, expired.BuffRow, player.Id);
        await RefreshStatsAsync(player);
    }

    /// <summary>Clears Procession and CancelOnDeath Nameless Shrine buffs when the player dies (strict PoE parity).</summary>
    public async Task OnPlayerDeathAsync(Player player)
    {
        if (!_playerBuffs.TryGetValue(player, out var st)) return;
        bool changed = false;
        if (st.Procession is { } proc)
        {
            st.Procession = null;
            player.Area.Buffs.Clear(player.Id, proc.BuffRow, player.Id);
            changed = true;
        }
        if (st.Effigy is { } eff)
        {
            st.Effigy = null;
            st.EffigyExpiresAt = 0;
            player.Area.Buffs.Clear(player.Id, eff.BuffRow, player.Id);
            changed = true;
        }
        if (changed) await RefreshStatsAsync(player);
    }

    /// <summary>Clears instance-scoped Procession buffs when leaving the map; Nameless Shrine buffs expire cleanly on area exit too.</summary>
    public void OnPlayerLeaving(Player player)
    {
        if (!_playerBuffs.TryGetValue(player, out var st)) return;
        st.Procession = null;
        st.Effigy = null;
        st.EffigyExpiresAt = 0;
    }

    /// <summary><see cref="GameEvents.PlayerStatSources"/>: contributes active Procession and Nameless Shrine stats.</summary>
    public Dictionary<uint, int> AddPlayerStats(Player player, Dictionary<uint, int> stats)
    {
        if (!_playerBuffs.TryGetValue(player, out var st)) return stats;
        bool hasProc = st.Procession is not null;
        bool hasEff = st.Effigy is not null && AreaTime(player) < st.EffigyExpiresAt;
        if (!hasProc && !hasEff) return stats;
        var merged = new Dictionary<uint, int>(stats);
        bool hardMode = LeagueFor(player).HardMode;
        // Experience modifiers are applied once by ApplyExperience (which also enforces Leporine's no-XP rule);
        // folding the same BuffTemplate stats into the character sheet would stack them twice (Rat ×16, Effigy ×6).
        static bool IsExperienceStat(uint key) => key is Stat.ExperienceGainPlusPct or Stat.NoExperienceGain;
        if (st.Procession is { } proc)
            foreach (var (k, v) in hardMode ? proc.HardmodeStats : proc.Stats)
                if (!IsExperienceStat(k)) merged[k] = merged.GetValueOrDefault(k) + v;
        if (hasEff && st.Effigy is { } eff)
            foreach (var (k, v) in eff.Stats)
                if (!IsExperienceStat(k)) merged[k] = merged.GetValueOrDefault(k) + v;
        return merged;
    }

    /// <summary><see cref="GameEvents.Experience"/>: enforces Leporine (0 XP), Murine (+300% XP), and Ancient Wisdom (+200% XP).</summary>
    public void ApplyExperience(ExperienceGain gain)
    {
        if (!_playerBuffs.TryGetValue(gain.Player, out var st)) return;
        if (st.Procession?.TemplateId == "AzmeriAltarRabbit")
        {
            gain.Experience = 0;
            return;
        }
        int bonusPct = 0;
        if (st.Procession?.TemplateId == "AzmeriAltarRat") bonusPct += 300;
        if (st.Effigy?.TemplateId == "AzmeriEffigyBuffExperience" && AreaTime(gain.Player) < st.EffigyExpiresAt)
            bonusPct += 200;
        if (bonusPct > 0 && gain.Experience > 0)
            gain.Experience = (uint)Math.Min(uint.MaxValue, gain.Experience * (100UL + (ulong)bonusPct) / 100UL);
    }

    /// <summary><see cref="GameEvents.Drops"/>: enforces Murine (no drops), Procession duplications, and Wildwood-native exclusive uniques.</summary>
    public void ApplyDrops(DropRoll roll, Func<Player, bool> isInsideWildwood)
    {
        if (_playerBuffs.TryGetValue(roll.Player, out var st) && st.Procession is { } proc)
        {
            if (proc.TemplateId == "AzmeriAltarRat")
            {
                roll.Cancel = true;
                return;
            }
            if (!LeagueFor(roll.Player).HardMode)
            {
                int dupChance = proc.TemplateId switch
                {
                    "AzmeriAltarBear" => 30,
                    "AzmeriAltarDeer" => 25,
                    "AzmeriAltarLemur" => 25,
                    "AzmeriAltarRaccoon" => 50,
                    _ => 0,
                };
                if (dupChance > 0)
                {
                    string template = proc.TemplateId;
                    roll.Changes.Add((drop, rng) => DuplicateForProcession(drop, template, dupChance, rng));
                }
            }
        }

        // PoE 3.25-3.29 parity: native Wildwood monsters can drop The Trickster's Smile, The Flawed Refuge, and Nametaker.
        if (WildwoodTables.IsWildwoodMonster(roll.Monster.VarietyId) && isInsideWildwood(roll.Player))
        {
            int chanceBp = roll.Monster.Rarity switch
            {
                MonsterRarity.Unique => 800, // 8%
                MonsterRarity.Rare => 180,   // 1.8%
                MonsterRarity.Magic => 25,   // 0.25%
                _ => 5,                      // 0.05%
            };
            var rng = AreaRng(roll.Player);
            if (rng.Next(10000) < chanceBp && RollNativeWildwoodUnique(roll.Player, roll.Monster.Level, rng) is { } unique)
                roll.Made.Add(unique);
        }
    }

    static IEnumerable<ItemDrops.Drop> DuplicateForProcession(ItemDrops.Drop drop, string template, int chancePct, Random rng)
    {
        yield return drop;
        bool matches = template switch
        {
            "AzmeriAltarBear" => drop.Item.Rarity == ItemRarity.Unique,
            "AzmeriAltarDeer" => drop.Type.Class == "StackableCurrency" && drop.Type.Class != ItemDrops.GoldClass,
            "AzmeriAltarLemur" => drop.Type.Class == "Map",
            "AzmeriAltarRaccoon" => drop.Type.Class == "DivinationCard",
            _ => false,
        };
        if (matches && rng.Next(100) < chancePct) yield return drop;
    }

    static Item? RollNativeWildwoodUnique(Player player, int level, Random rng)
    {
        var uniques = UniquesFor(player);
        var catalog = ItemsFor(player);
        string name = WildwoodTables.NativeUniqueNames[rng.Next(WildwoodTables.NativeUniqueNames.Length)];
        var def = uniques.All.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));
        if (def is null || catalog.Find(def.BaseTypeId) is not { Supported: true } baseType) return null;
        if (uniques.Create(def, rng) is not { } created) return null;
        var item = created with { ItemLevel = (byte)Math.Clamp(level, 1, 100), Identified = false };
        return UniqueCatalog.WithUniqueSockets(item, baseType, catalog, rng, naturalDropSockets: true);
    }
}
