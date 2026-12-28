using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    public static SummonCatalog SummonData = null!;
    const string SummonSaveKey = "Game.SummonedMinions";
    const string GuardianSaveKey = "Game.AnimatedGuardianEquipment";
    const double SpectreRecoveryOnAreaChange = double.MaxValue;
    static Dictionary<int, int> SpectreOverrides = [];

    internal static void LoadOwnedSummonsData()
    {
        SpectreOverrides = ClientTables.TableOrEmpty("SpectreOverrides")
            .ToDictionary(row => row.Int("Monster"), row => row.Int("Spectre"));
        LoadItemisedCorpseData();
        LoadDivineSentinelAuraData();
        LoadGuardianItemAuraRadii();
        LoadAnimatedGuardianPanelSlots();
        LoadSpectreConstructs();
        LoadAbyssalVarieties();
        LoadSpectrePassiveAuras();
        LoadVaalAnimatedWeaponPool();
    }

    const string SpectreBankSaveKey = "Game.SpectreBank";
    const int MaxSpectreBankCount = 16;

    // BuffDefinitions "spectre_buff": BuffVisuals raise_specter_02/monster.epk (translucent spectral model) + is_raised_spectre.
    static ushort SpectreBuffRow = 61;
    static IReadOnlyDictionary<string, ushort> SpectreVisualRows = new Dictionary<string, ushort>(StringComparer.Ordinal);

    internal static void LoadSummonsData()
    {
        ushort buffRow = 61;
        if (GameServer.Core.ClientTables.Has("BuffDefinitions"))
            foreach (var row in GameServer.Core.ClientTables.Table("BuffDefinitions"))
                if (row.Text("Id") == "spectre_buff") { buffRow = (ushort)row.Index; break; }
        SpectreBuffRow = buffRow;

        var map = new Dictionary<string, ushort>(StringComparer.Ordinal);
        if (GameServer.Core.ClientTables.Has("BuffVisuals"))
            foreach (var row in GameServer.Core.ClientTables.Table("BuffVisuals"))
            {
                string? rowId = row.Text("Id");
                if (rowId is "spectre_alternate" or "black_spectres" or "cultist_spectres" or "celestial_spectres"
                    or "arcane_spectres" or "stygian_spectres" or "darkwood_spectres" or "oblivion_spectres"
                    or "onyx_oblivion_spectres")
                    map[rowId] = (ushort)row.Index;
            }
        SpectreVisualRows = map;
    }

    static ushort SpectreBuffRowValue() => SpectreBuffRow;

    const uint AlternateRaiseSpectreMtxHash = 3158447165u;
    static ushort? SpectreVisualRowById(string id) =>
        SpectreVisualRows.TryGetValue(id, out ushort v) ? v : null;

    static (bool HasCosmetic, ushort? Visual) SpectreBuffVisual(Player player, ushort source)
    {
        uint gemHash = GemSkillEffects(player).FirstOrDefault(g => g.Id == source).Gem;
        if (gemHash == 0) return (false, null);
        string character = CharacterName(player);
        var wornMap = CharacterSaves.SkillCosmetics(string.IsNullOrEmpty(character) ? "Exile" : character);
        foreach (var (key, worn) in wornMap)
        {
            if (CharacterSaves.SkillCosmeticGem(key) != gemHash || Mtx.Resolve(worn) is not { } record
                || SavedSkillEffect(player, gemHash, key, record.MtxTypeHash) is not { } fx) continue;
            if (record.MtxTypeHash == AlternateRaiseSpectreMtxHash)
                return (true, SpectreVisualRowById("spectre_alternate"));
            int art = fx.Stats.LastOrDefault(s => s.Stat == Stat.SkillArtVariation).Value;
            string? visualId = art switch
            {
                1 => "black_spectres",
                2 => "cultist_spectres",
                4 => "celestial_spectres",
                5 => "arcane_spectres",
                6 => "stygian_spectres",
                7 => "darkwood_spectres",
                8 => "oblivion_spectres",
                9 => "onyx_oblivion_spectres",
                _ => null,
            };
            return (true, visualId is null ? null : SpectreVisualRowById(visualId));
        }
        return (false, null);
    }

    static void ApplySpectreBuffVisualLocked(Player player, uint id, GolemState.Golem live,
        (bool HasCosmetic, ushort? Visual)? precomputed = null)
    {
        var (hasCosmetic, visual) = precomputed ?? SpectreBuffVisual(player, live.Source);
        if (!hasCosmetic || visual is not null)
        {
            live.SpectreBuff = 1;
            player.Area.Buffs.Set(id, new(SpectreBuffRowValue(), id, Visual: visual));
        }
        else
        {
            if (live.SpectreBuff != 0)
            {
                player.Area.Buffs.Clear(id, SpectreBuffRowValue(), id);
                live.SpectreBuff = 0;
            }
        }
    }

    internal static long SpectreCosmeticRefreshCount;

    public static void RefreshSpectreCosmetics(Player player, uint gemHash)
    {
        var matchingSources = GemSkillEffects(player).Where(g => g.Gem == gemHash).Select(g => g.Id).ToHashSet();
        if (matchingSources.Count == 0) return;
        Interlocked.Increment(ref SpectreCosmeticRefreshCount);
        using (ProjectileMutation(player, advance: false, phase: "spectre cosmetic refresh"))
        {
            foreach (var (id, live) in player.Summons.Fighters)
            {
                if (live.Monster.Dead || live.Monster.Life == 0 || !matchingSources.Contains(live.Source)) continue;
                if (player.Summons.Definitions.GetValueOrDefault(id)?.Family != "Spectre") continue;
                ApplySpectreBuffVisualLocked(player, id, live);
            }
        }
    }

    sealed record SummonArtCatalog(
        IReadOnlyDictionary<string, string> ArtIdByEffectId,
        IReadOnlyDictionary<(string ArtId, int Variation), string> VarietiesByArtAndVariation);

    static readonly Lock SummonArtCatalogGate = new();
    static object? SummonArtCatalogRevision;
    static SummonArtCatalog CachedSummonArtCatalog = new(
        new Dictionary<string, string>(StringComparer.Ordinal),
        new Dictionary<(string, int), string>());

    static SummonArtCatalog GetSummonArtCatalog()
    {
        var current = ClientTables.CacheKey;
        if (ReferenceEquals(SummonArtCatalogRevision, current)) return CachedSummonArtCatalog;
        lock (SummonArtCatalogGate)
        {
            if (ReferenceEquals(SummonArtCatalogRevision, current)) return CachedSummonArtCatalog;
            if (!ClientTables.Has("SkillArtVariations") || !ClientTables.Has("MonsterVarietiesArtVariations")
                || !ClientTables.Has("GrantedEffects") || !ClientTables.Has("MonsterVarieties"))
            {
                CachedSummonArtCatalog = new(
                    new Dictionary<string, string>(StringComparer.Ordinal),
                    new Dictionary<(string, int), string>());
                SummonArtCatalogRevision = current;
                return CachedSummonArtCatalog;
            }
            var mvArtRows = ClientTables.Table("MonsterVarietiesArtVariations");
            var monsterVarieties = ClientTables.Table("MonsterVarieties");
            var mvArtIdByRow = new Dictionary<int, string>();
            var varietiesByArt = new Dictionary<(string, int), string>();
            foreach (var row in mvArtRows)
            {
                string? artId = row.TextOrNull("Id");
                if (string.IsNullOrEmpty(artId)) continue;
                mvArtIdByRow[row.Index] = artId;
                if (row.IntOrNull("__col1") is int variation
                    && row.Ints("MonsterVarietiesKeys") is [int mvKey, ..]
                    && monsterVarieties.Row(mvKey)?.TextOrNull("Id") is { Length: > 0 } varietyPath)
                {
                    varietiesByArt.TryAdd((artId, variation), varietyPath);
                }
            }
            var artIdByActiveSkill = new Dictionary<int, string>();
            var artIdByGrantedEffect = new Dictionary<int, string>();
            foreach (var row in ClientTables.Table("SkillArtVariations"))
            {
                if (SkillCatalog.ReadSkillArtLinks(row, "MonsterVarieties") is not [int mvArtRow, ..]
                    || !mvArtIdByRow.TryGetValue(mvArtRow, out string? artId))
                    continue;
                foreach (int activeSkill in SkillCatalog.ReadSkillArtLinks(row, "ActiveSkill"))
                    artIdByActiveSkill.TryAdd(activeSkill, artId);
                foreach (int grantedEffect in SkillCatalog.ReadSkillArtLinks(row, "GrantedEffect"))
                    artIdByGrantedEffect.TryAdd(grantedEffect, artId);
            }
            var artIdByEffectId = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var row in ClientTables.Table("GrantedEffects"))
            {
                string? effectId = row.TextOrNull("Id");
                if (string.IsNullOrEmpty(effectId)) continue;
                if (artIdByGrantedEffect.TryGetValue(row.Index, out string? artId)
                    || row.IntOrNull("ActiveSkill") is int activeSkill && artIdByActiveSkill.TryGetValue(activeSkill, out artId))
                {
                    artIdByEffectId.TryAdd(effectId, artId);
                }
            }
            CachedSummonArtCatalog = new(artIdByEffectId, varietiesByArt);
            SummonArtCatalogRevision = current;
            return CachedSummonArtCatalog;
        }
    }

    internal static string? CosmeticSummonVarietyPath(SummonCatalog.Definition definition, int artVariation, int spellcasterVariant = 1)
    {
        if (artVariation == 0) return null;
        if (definition.Family == "Zombie")
            return artVariation switch
            {
                1 => "Metadata/Monsters/RaisedZombies/RaisedZombieMummy",
                3 => "Metadata/Monsters/RaisedZombies/RaisedZombieCelestial",
                5 => "Metadata/Monsters/RaisedZombies/RaisedZombieProject",
                6 => "Metadata/Monsters/RaisedZombies/RaisedZombieOblivion",
                7 => "Metadata/Monsters/RaisedZombies/RaisedZombieOnyxOblivion",
                8 => "Metadata/Monsters/RaisedZombies/RaisedZombieDemonic",
                _ => null,
            };
        if (definition.Family == "RagingSpirit")
        {
            var artCatalog = GetSummonArtCatalog();
            return artCatalog.ArtIdByEffectId.TryGetValue(definition.Id, out string? artId)
                && artCatalog.VarietiesByArtAndVariation.TryGetValue((artId, artVariation), out string? varietyPath)
                ? varietyPath : null;
        }
        if (definition.Family == "Skeleton" && definition.Id == "SummonSkeletons")
            return artVariation switch
            {
                1 => "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonStatue",
                2 => "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonStatueMale",
                3 => "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonStatueGold",
                4 => "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonStatueGoldMale",
                5 => "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonMannequin",
                6 => "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonCelestial",
                7 => "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonOblivion",
                8 => "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonOnyxOblivion",
                9 => "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonDemonic",
                _ => null,
            };
        if (definition.Family == "VaalSkeleton" && definition.Id == "VaalSummonSkeletons")
            return artVariation switch
            {
                1 or 2 or 3 or 4 => "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonStatueMelee1Army",
                5 => "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonMannequinMelee1Army_",
                6 => "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonCelestialMelee1Army",
                7 => "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonOblivionMelee1Army",
                8 => "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonOnyxOblivionMelee1Army",
                9 => "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonDemonicMelee1Army________",
                _ => null,
            };
        if (definition.Family == "Skeleton" && definition.Id == "SummonSkeletonsAltX")
            return artVariation switch
            {
                1 or 2 or 3 or 4 => "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonStatueRanged1Quality",
                5 => "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonMannequinRanged1Quality",
                6 => "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonCelestialRanged1Quality_",
                7 => "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonOblivionRanged1Quality",
                8 => "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonOnyxOblivionRanged1Quality",
                9 => "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonDemonicRanged1Quality",
                _ => null,
            };
        if (definition.Family == "Skeleton" && definition.Id == "SummonSkeletonsAltY")
        {
            int variant = Math.Clamp(spellcasterVariant, 1, 3);
            return artVariation switch
            {
                1 or 2 or 3 or 4 => $"Metadata/Monsters/RaisedSkeletons/RaisedSkeletonStatueSpellcaster{variant}Jewel",
                5 => variant == 3
                    ? "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonMannequinSpellcaster3Jewel_"
                    : $"Metadata/Monsters/RaisedSkeletons/RaisedSkeletonMannequinSpellcaster{variant}Jewel",
                6 => $"Metadata/Monsters/RaisedSkeletons/RaisedSkeletonCelestialSpellcaster{variant}Jewel",
                7 => $"Metadata/Monsters/RaisedSkeletons/RaisedSkeletonOblivionSpellcaster{variant}Jewel",
                8 => variant == 3
                    ? "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonOnyxOblivionSpellcaster3Jewel_"
                    : $"Metadata/Monsters/RaisedSkeletons/RaisedSkeletonOnyxOblivionSpellcaster{variant}Jewel",
                9 => variant == 3
                    ? "Metadata/Monsters/RaisedSkeletons/RaisedSkeletonDemonicSpellcaster3Jewel______"
                    : $"Metadata/Monsters/RaisedSkeletons/RaisedSkeletonDemonicSpellcaster{variant}Jewel",
                _ => null,
            };
        }
        string? mvId = definition.Family switch
        {
            "Absolution" => "absolution_blast",
            "Spider" => "triggered_summon_spider",
            _ => null,
        };
        if (mvId is not null && Art.MonsterVariety(mvId, artVariation) is { } mvPath)
            return mvPath;
        return null;
    }

    static string? ResolveSummonCosmeticVariety(Player player, ushort source, SummonCatalog.Definition definition, int spellcasterVariant = 1)
    {
        // Support-triggered summons (Phantasm, LivingLightning) inherit their source skill's Id (e.g.
        // SummonSkeletons) while using their own fixed body. Never resolve the source gem's skin for them.
        if (definition.Family is "Phantasm" or LivingLightningFamily) return null;
        uint gemHash = GemSkillEffects(player).FirstOrDefault(g => g.Id == source).Gem;
        if (gemHash == 0) return null;
        int variation = SkillArtVariation(player, gemHash);
        if (variation == 0) return null;
        string? candidate = CosmeticSummonVarietyPath(definition, variation, spellcasterVariant);
        return candidate is not null && Monsters.Find(candidate) is { Supported: true } ? candidate : null;
    }

    internal static string? ResolveGolemCosmeticVariety(Player player, ushort source, GolemCatalog.Definition definition)
    {
        uint gemHash = GemSkillEffects(player).FirstOrDefault(g => g.Id == source).Gem;
        if (gemHash == 0) return null;
        int variation = SkillArtVariation(player, gemHash);
        if (variation == 0) return null;
        string? artId = definition.Kind switch
        {
            "Flame" => "flame_golem",
            "Ice" => "ice_golem",
            "Lightning" => "lightning_golem",
            "Stone" => "stone_golem",
            "Chaos" => "chaos_golem",
            "Carrion" => "bone_golem",
            _ => null,
        };
        string? candidate = artId is not null ? Art.MonsterVariety(artId, variation) : null;
        return candidate is not null && Monsters.Find(candidate) is { Supported: true } ? candidate : null;
    }

    internal static string? ResolveReservationMinionCosmeticVariety(Player player, ushort source, string kind)
    {
        uint gemHash = GemSkillEffects(player).FirstOrDefault(g => g.Id == source).Gem;
        if (gemHash == 0) return null;
        int variation = SkillArtVariation(player, gemHash);
        if (variation == 0) return null;
        string? artId = kind switch
        {
            "Agony" => "agony_crawler",
            "Purity" => "purity_champion",
            _ => null,
        };
        string? candidate = artId is not null ? Art.MonsterVariety(artId, variation) : null;
        return candidate is not null && Monsters.Find(candidate) is { Supported: true } ? candidate : null;
    }

    internal static string? ResolveVaalSkeletonArmyCosmeticVariety(Player player, ushort source, string body, int variant)
    {
        uint gemHash = GemSkillEffects(player).FirstOrDefault(g => g.Id == source).Gem;
        if (gemHash == 0) return null;
        string? theme = SkillArtVariation(player, gemHash) switch
        {
            1 or 2 or 3 or 4 => "Statue",
            5 => "Mannequin",
            6 => "Celestial",
            7 => "Oblivion",
            8 => "OnyxOblivion",
            9 => "Demonic",
            _ => null,
        };
        if (theme is null) return null;
        string basePath = $"Metadata/Monsters/RaisedSkeletons/RaisedSkeleton{theme}{body}{variant}Army";
        foreach (string candidate in (string[])[basePath, basePath + "_", basePath + "________"])
            if (Monsters.Find(candidate) is { Supported: true })
                return candidate;
        return null;
    }

    public static async Task RefreshSummonCosmetics(Player player, uint gemHash)
    {
        CurrentActiveSkills(player)?.ArtVariations.Remove(gemHash);
        RefreshSpectreCosmetics(player, gemHash);
        var matchingSources = GemSkillEffects(player).Where(g => g.Gem == gemHash).Select(g => g.Id).ToHashSet();
        if (matchingSources.Count == 0) return;

        var replacements = new List<(GolemState.Golem Old, SummonCatalog.Definition Definition, string Variety, (int X, int Y) Aim)>();
        var golemReplacements = new List<(GolemState.Golem Old, GolemCatalog.Definition Definition, string Variety, (int X, int Y) Aim)>();
        var reservationRefreshes = new Dictionary<(ushort SkillId, string Kind), (AuraCatalog.Aura Aura, int Count)>();
        using (ProjectileMutation(player, advance: false, phase: "summon cosmetic refresh"))
        {
            double now = AreaTime(player);
            foreach (var (id, live) in player.Summons.Fighters)
            {
                if (live.Monster.Dead || live.Monster.Life == 0 || !matchingSources.Contains(live.Source)) continue;
                if (!player.Summons.Definitions.TryGetValue(id, out var definition) || !definition.Persistent) continue;
                if (definition.Family is not ("Zombie" or "Skeleton")) continue;
                string desired = ResolveSummonCosmeticVariety(player, live.Source, definition) ?? definition.Variety;
                if (string.IsNullOrEmpty(desired) || live.Monster.Variety?.Id == desired) continue;
                replacements.Add((live, definition, desired, live.Monster.Walk.Position(now)));
            }
            foreach (var live in player.Golems.All.Values)
            {
                if (live.Monster.Dead || live.Monster.Life == 0 || !matchingSources.Contains(live.Source)) continue;
                string desired = ResolveGolemCosmeticVariety(player, live.Source, live.Definition) ?? live.Definition.Variety;
                if (string.IsNullOrEmpty(desired) || live.Monster.Variety?.Id == desired) continue;
                golemReplacements.Add((live, live.Definition, desired, live.Monster.Walk.Position(now)));
            }
            foreach (var live in player.Reservations.Fighters.Values.ToArray())
            {
                if (live.Monster.Dead || live.Monster.Life == 0 || !matchingSources.Contains(live.Source)) continue;
                if (live.Definition.Kind is not ("Agony" or "Purity")) continue;
                string desired = ResolveReservationMinionCosmeticVariety(player, live.Source, live.Definition.Kind) ?? live.Definition.Variety;
                if (string.IsNullOrEmpty(desired) || live.Monster.Variety?.Id == desired) continue;
                if (!player.Auras.TryGetValue(live.Source, out var aura)) continue;
                RemoveReservationFighterLocked(player, live, now);
                var key = (aura.SkillId, live.Definition.Kind);
                reservationRefreshes[key] = reservationRefreshes.TryGetValue(key, out var existing)
                    ? (aura, existing.Count + 1)
                    : (aura, 1);
            }
        }
        foreach (var (old, _, variety, _) in replacements)
            if (Monsters.Find(variety) is { Supported: true } preVariety)
                await EnsureMonsterTypeSent(player, preVariety, old.Monster.Level);
        bool replaced = false;
        foreach (var (old, definition, variety, aim) in replacements)
            if (await SummonFighterCore(player, old.Source, definition, aim, restoredVariety: variety, replacingOld: old) != 0)
                replaced = true;
        if (replaced) SaveSummons(player);
        bool golemReplaced = false;
        foreach (var (old, definition, _, aim) in golemReplacements)
            if (await SpawnGolem(player, old.Source, definition, aim, replacingOld: old) != 0)
                golemReplaced = true;
        if (golemReplaced) SaveGolems(player);
        if (reservationRefreshes.Count > 0)
            await PublishMinionOutcomes(player);
        foreach (var ((_, kind), (aura, count)) in reservationRefreshes)
            if (ReservationAura(player, aura.EffectId)?.SkillId == aura.SkillId
                && (kind != "Agony" || player.Reservations.Virulence > 0))
                for (int i = 0; i < count; i++)
                    await SummonReservationFighter(player, aura, kind);
    }

    public static void SaveSummons(Player player)
    {
        lock (MinionSaveLocks.GetOrCreateValue(player))
        {
            string text, guardian, character;
            if (!player.Summons.Restored || player.Summons.LostPersistentOnDeath || InTown(player)) return;
            double now = AreaTime(player);
            text = JsonSerializer.Serialize(player.Summons.Fighters.Values.Where(g =>
                    (!g.Monster.Dead && g.Monster.Life > 0 || PendingSpectreRecovery(g)) && !MinionHeld(player, g)
                    && player.Summons.Definitions.GetValueOrDefault(g.Id)?.Persistent == true
                    && player.Summons.Until.TryGetValue(g.Id, out double until) && double.IsPositiveInfinity(until))
                .Select(g => SavedSummon(player, g, now)).ToArray());
            guardian = JsonSerializer.Serialize(player.Summons.GuardianEquipment);
            character = CharacterName(player);
            Saves.Atomically(() =>
            {
                CharacterSaves.ChangeModuleData(character, SummonSaveKey, _ => text);
                CharacterSaves.ChangeModuleData(character, GuardianSaveKey, _ => guardian);
            });
        }
    }

    static SummonedMinions.Saved SavedSummon(Player player, GolemState.Golem fighter, double now)
    {
        var gem = SupportedSkill(player, fighter.Source);
        object? sourceId = gem.SourceGem is not null ? PlayerInventories.GemIdentity(gem.SourceGem) : null;
        var place = sourceId is null ? default : ItemsOf(player).SocketedGemPlaces().FirstOrDefault(p =>
            ReferenceEquals(PlayerInventories.GemIdentity(p.Gem), sourceId));
        bool recover = PendingSpectreRecovery(fighter);
        return new(fighter.Definition.Id, fighter.Source, fighter.Monster.Variety!.Id,
            recover ? 1 : SavedLifeFraction(fighter.Monster),
            fighter.Equipment.Count > 0 ? fighter.Equipment : null,
            recover ? null : CaptureResources(fighter, now),
            Host: place.ItemId == 0 ? null : place.ItemId, Socket: place.ItemId == 0 ? null : place.Socket)
        { RecoverOnArrival = recover };
    }

    internal static ushort RestoredSummonSource(Player player, SummonedMinions.Saved saved) =>
        RestoredMinionSource(player, saved.Effect, saved.Source, saved.Host, saved.Socket);

    static ushort RestoredMinionSource(Player player, string effect, ushort source, uint? host, int? socket)
    {
        var candidates = GemSkillEffects(player).Where(g => SkillsFor(player).EffectId(g.Effect) == effect).ToArray();
        if (host is uint item && socket is int index)
        {
            if (index < 0)
                return candidates.FirstOrDefault(g => SupportedSkill(player, g.Id).WornGrant is { } grant
                    && grant.Host == item && grant.Socket == index).Id;
            var place = ItemsOf(player).SocketedGemPlaces().FirstOrDefault(p => p.ItemId == item && p.Socket == index);
            if (place.Gem is null) return 0;
            object placeId = PlayerInventories.GemIdentity(place.Gem);
            return candidates.FirstOrDefault(g => SupportedSkill(player, g.Id).SourceGem is { } sg
                && ReferenceEquals(PlayerInventories.GemIdentity(sg), placeId)).Id;
        }
        var exact = candidates.FirstOrDefault(g => g.Id == source);
        return exact.Name is not null ? exact.Id : candidates.FirstOrDefault().Id;
    }

    /// <summary>How many minions one use brings: Summon Skeletons / Vaal Summon Skeletons its leader, melee, archer and
    /// mage counts together (at least one), every other summon one.</summary>
    public static int SummonCount(SummonCatalog.Definition definition, Func<uint, int> stat) =>
        definition.Family is "Skeleton" or "VaalSkeleton" ? Math.Max(1, new[] { Stat.NumberOfLeaderSkeletonsToSummon,
            Stat.NumberOfMeleeSkeletonsToSummon, Stat.NumberOfArcherSkeletonsToSummon,
            Stat.NumberOfMageSkeletonsToSummon }.Sum(stat)) : 1;

    internal static string? DarkMonarchMinionFamily(int value) => value switch
    {
        1 => "AnimatedWeapon",
        2 => "Golem",
        3 => "RagingSpirit",
        4 => "Spectre",
        5 => "Spider",
        6 => "Zombie",
        7 => "Reaper",
        8 => "Absolution",
        9 => "Dominating",
        10 => "Purity",
        11 => "HolyRelic",
        12 => "Phantasm",
        13 => "Skeleton",
        14 => "SpectralWolf",
        15 => "LivingLightning",
        16 => "HolyArmament",
        _ => null,
    };

    /// <summary>The summon families whose official create (MinionType row, as in SentinelOwnership.MinionNativeType) is flag 0x02
    /// with Owner, [Source], Self exactly: zombie (7), Herald of Agony spiders (39), raging spirit (20), animated guardian (18),
    /// Vaal Domination sentinel (4). Spectres (0), animated weapons (19), Raise Spiders and the rest are not written that way.</summary>
    internal static bool OfficialOwnedCreate(string family, string id) => family switch
    {
        "Zombie" => id != "RaiseZombieAltY",
        "Agony" or "RagingSpirit" or "AnimatedGuardian" or "VaalDomination" => true,
        _ => false,
    };

    static string CanonicalMinionFamily(string family) => family switch
    {
        "VaalAbsolution" => "Absolution",
        "VaalDomination" => "Dominating",
        "VaalSkeleton" => "Skeleton",
        "VaalAnimatedWeapon" => "AnimatedWeapon",
        "SpectreSkeleton" or "SpectreConstruct" or "SpectreEnfeebleGround" or "SpectreVulnerabilityGround"
            or "SpectreTemporalChainsGround" => "Spectre",
        _ when family.StartsWith("Dominating", StringComparison.Ordinal) => "Dominating",
        _ => family,
    };

    public static bool MinionFamilyAllowed(Func<uint, int> playerStat, string family)
    {
        if (family is ItemHarbingerFamily or "DoedresEffigy" or MistyReflectionEffect) return true;
        string canon = CanonicalMinionFamily(family);
        if (playerStat(Stat.YouCannotHaveNonSpectreMinions) != 0 && canon != "Spectre") return false;
        if (playerStat(Stat.YouCannotHaveNonAnimatedMinions) != 0 && canon is not ("AnimatedWeapon" or "AnimatedGuardian")) return false;
        if (playerStat(Stat.YouCannotHaveNonGolemMinions) != 0 && canon != "Golem") return false;
        int monarch = playerStat(Stat.MaximumNumberOfXMinionTypeDoubled);
        return monarch == 0 || DarkMonarchMinionFamily(monarch) == canon;
    }

    public static int ApplyDarkMonarchLimit(int limit, Func<uint, int> playerStat, string family) =>
        !MinionFamilyAllowed(playerStat, family) ? 0
        : playerStat(Stat.MaximumNumberOfXMinionTypeDoubled) is int monarch and > 0
            && DarkMonarchMinionFamily(monarch) == CanonicalMinionFamily(family)
            ? Math.Clamp(limit * 2, 0, 200)
            : limit;

    static (string Family, uint Variant) SummonLimitPool(SummonCatalog.Definition definition) =>
        (definition.Family, definition.Family == "Clone" ? definition.LimitStat : 0);

    public static int SummonLimit(Player player, SummonCatalog.Definition definition, SupportedGem gem)
        => SummonLimit(definition, gem.Stats, CharacterPlayerStats(player));

    static int AnimatedWeaponCopies(Player player, int limit, int guaranteed, int chance)
    {
        int maximum = Math.Max(1, limit) - 1;
        int copies = Math.Clamp(guaranteed, 0, maximum);
        return copies < maximum && chance > 0 && RandomRolls.Chance(chance, 100, AreaRng(player))
            ? copies + 1 : copies;
    }

    static int SummonLimit(SummonCatalog.Definition definition, IReadOnlyDictionary<uint, int> skillStats,
        IReadOnlyDictionary<uint, int> playerStats)
    {
        if (!MinionFamilyAllowed(key => GolemStat(playerStats, key), definition.Family)) return 0;
        if (definition.LimitStat == 0) return definition.LimitWithoutStat;
        if (definition.Family == "Phantasm" && GolemStat(playerStats, Stat.NumberOfSupportGhostsIsLimitedTo3) != 0)
            return 3;
        uint final = definition.FinalLimitStat;
        long value = (long)GolemStat(skillStats, definition.LimitStat) + GolemStat(playerStats, definition.LimitStat)
            + GolemStat(playerStats, final) + ExtraDominatedLimit(definition, playerStats);
        if (CanonicalMinionFamily(definition.Family) == "AnimatedWeapon" && GolemStat(playerStats, Stat.DoubleAnimateWeaponsLimit) != 0)
            value *= 2;
        if (definition.Family == "Zombie")
        {
            int PerAttribute(uint attribute, uint threshold) => GolemStat(playerStats, threshold) is int step and > 0
                ? Math.Max(0, GolemStat(playerStats, attribute)) / step : 0;
            value += (long)PerAttribute(Stat.Strength, Stat.NumberOfZombiesAllowedPlus1PerXStrength)
                + PerAttribute(Stat.Intelligence, Stat.NumberOfZombiesAllowedPlus1PerXIntelligenceFromFoulbornBaron);
            value = (long)Math.Clamp(value * Math.Max(0, 100L + GolemStat(playerStats, Stat.NumberOfZombiesAllowedPlusPct)) / 100, 0, 200);
        }
        if (definition.Family == "Skeleton")
            value += GolemStat(playerStats, Stat.NumberOfSkeletonsAllowedPer2Old) / 2;
        if (definition.Family == "RagingSpirit")
        {
            if (GolemStat(playerStats, Stat.NumberOfRagingSpiritsIsLimitedTo3) != 0) return 3;
            value = (long)Math.Clamp(value * (1 + GolemStat(playerStats, Stat.PctNumberOfRagingSpiritsAllowed) / 100d), 0, 200);
        }
        // The Loyal Few (Destructive Aspiration keystone): "Maximum number of raised Spectres, Skeletons and Zombies is 1".
        if (GolemStat(playerStats, Stat.KeystoneAbyssGhastly) != 0
            && definition.Family is "Spectre" or "Skeleton" or "VaalSkeleton" or "Zombie")
            return 1;
        // Farrul's Bloodline sets the spectre cap outright ("Maximum number of Raised Spectres is 1"): no gem, item or
        // support adds to it.
        if (definition.Family == "Spectre" && GolemStat(playerStats, Stat.MaximumNumberOfRaisedSpectresIsX) is var fixedCap and > 0)
            return fixedCap;
        // Clones have no ordinary cap; duration is their lifetime constraint.
        if (value == 0 && definition.Family == "Clone") return 100;
        return SupportedMinionLimit(DarkMonarchLimit(definition.Family, value, playerStats), skillStats);
    }

    static int SupportedMinionLimit(long limit, IReadOnlyDictionary<uint, int> skillStats) =>
        (int)Math.Clamp(limit * (100L + GolemStat(skillStats, Stat.SupportUndeadArmyMinionMaximumCountPlusPctFinal)) / 100, 0, 200);

    static void ApplySocketedGhastlyEyeBonuses(IEnumerable<Item> active, ItemCatalog catalog, Dictionary<uint, int> sources)
    {
        long spectres = 0, impale = 0;
        foreach (var item in active)
        {
            int socketed = item.Sockets.Count(socket => socket is { Colour: SocketColour.Abyss, Gem: { } jewel }
                && catalog.ByHash(jewel.TypeHash)?.Id == "Metadata/Items/Jewels/JewelAbyssSummoner");
            if (socketed == 0) continue;
            var itemStats = PlainItemSum(item, catalog.Mods);
            spectres += (long)socketed * GolemStat(itemStats, Stat.AdditionalSpectresPerGhastlyEyeJewel);
            impale += (long)socketed * GolemStat(itemStats, Stat.MinionChanceToImpaleOnAttackHitPctPerSocketedGhastlyJewel);
        }
        if (spectres != 0)
            sources[Stat.BaseNumberOfSpectresAllowed] = ActorScale.Saturate(
                (long)sources.GetValueOrDefault(Stat.BaseNumberOfSpectresAllowed) + spectres);
        if (impale != 0)
            sources[Stat.MinionChanceToImpaleOnAttackHitPct] = ActorScale.Saturate(
                (long)sources.GetValueOrDefault(Stat.MinionChanceToImpaleOnAttackHitPct) + impale);
    }

    static bool PermanentSkeletonWarriors(SummonCatalog.Definition definition, IReadOnlyDictionary<uint, int> owner) =>
        definition.Family == "Skeleton" && definition.Id == "SummonSkeletons"
        && GolemStat(owner, Stat.SkeletonsArePermanentMinions) != 0;

    internal static void EnsureSpectreBankLoaded(Player player)
    {
        if (player.Summons.SpectreBankLoaded) return;
        player.Summons.SpectreBankLoaded = true;
        var saved = CharacterSaves.Load(CharacterName(player))?.ModuleData?.GetValueOrDefault(SpectreBankSaveKey);
        if (saved is null) return;
        try
        {
            foreach (string id in JsonSerializer.Deserialize<string[]>(saved) ?? [])
                if (!string.IsNullOrWhiteSpace(id) && !player.Summons.SpectreBank.Contains(id, StringComparer.Ordinal))
                    player.Summons.SpectreBank.Add(id);
        }
        catch (JsonException) { }
    }

    internal static void RememberSpectreVariety(Player player, string varietyId)
    {
        if (string.IsNullOrWhiteSpace(varietyId)) return;
        EnsureSpectreBankLoaded(player);
        var bank = player.Summons.SpectreBank;
        int idx = bank.FindIndex(id => id.Equals(varietyId, StringComparison.Ordinal));
        if (idx == 0) return;
        if (idx > 0) bank.RemoveAt(idx);
        bank.Insert(0, varietyId);
        while (bank.Count > MaxSpectreBankCount) bank.RemoveAt(bank.Count - 1);
        string text = JsonSerializer.Serialize(bank);
        string character = CharacterName(player);
        Saves.Atomically(() => CharacterSaves.ChangeModuleData(character, SpectreBankSaveKey, _ => text));
    }

    static double SummonDuration(Player player, SummonCatalog.Definition definition, SupportedGem gem)
    {
        IReadOnlyDictionary<uint, int>? playerStats = null;
        int spectreDuration = 0;
        if (definition.Family == "Spectre")
        {
            playerStats = CharacterPlayerStats(player);
            spectreDuration = Math.Max(GolemStat(playerStats, Stat.SpectresHaveBaseDurationMs),
                GolemStat(gem.Stats, Stat.SpectresHaveBaseDurationMs));
        }
        if (spectreDuration <= 0 && (definition.Persistent || definition.Family == ItemHarbingerFamily
            || GolemStat(gem.Stats, Stat.InfiniteMinionDuration) != 0)) return double.PositiveInfinity;
        bool secondary = definition.Family == "Absolution" || definition.Family.StartsWith("Dominating", StringComparison.Ordinal);
        int ms = definition.Family == "Spectre" ? spectreDuration
            : GolemStat(gem.Stats, secondary ? Stat.BaseSecondarySkillEffectDuration : Stat.BaseSkillEffectDuration);
        playerStats ??= CharacterPlayerStats(player);
        if (definition.Family == "Phantasm" && GolemStat(playerStats, Stat.SummonedPhantasmsHaveNoDuration) != 0)
            return double.PositiveInfinity;
        uint familyDuration = definition.Family switch
        {
            "Skeleton" or "VaalSkeleton" => Stat.SkeletonDurationPlusPct,
            "RagingSpirit" => Stat.SummonedRagingSpiritDurationPlusPct,
            _ => 0,
        };
        int Read(uint key) => key == SkillDurationModifiers.IncreasedDuration && familyDuration != 0
            ? ActorScale.Saturate((long)GolemStat(playerStats, key) + GolemStat(playerStats, familyDuration))
            : GolemStat(playerStats, key);
        double seconds = SkillDurationModifiers.Seconds(ms, Read, n => GolemStat(gem.Stats, n),
            DurationKinds(player, gem.Effect) | SkillDurationModifiers.Kinds.Minion | (secondary ? SkillDurationModifiers.Kinds.Secondary : 0));
        if (definition.Family is "AnimatedWeapon" or "VaalAnimatedWeapon")
            seconds *= Math.Max(0, 100d + GolemStat(playerStats, Stat.JorrhastsBlacksteelAnimateWeaponDurationPlusPctFinal)) / 100d;
        return seconds;
    }

    static void RefreshSummonDurationOnHit(Player player, GolemState.Golem minion, SpawnedMonster target,
        IReadOnlyDictionary<uint, int> ownerStats, double now, Random random)
    {
        if (target.Rarity is not (MonsterRarity.Rare or MonsterRarity.Unique)
            || !player.Summons.Definitions.TryGetValue(minion.Id, out var definition))
            return;

        int chance = definition.Family switch
        {
            "RagingSpirit" => GolemStat(ownerStats, Stat.RagingSpiritsRefreshDurationOnHitVsRareOrUniquePctChance),
            "Phantasm" => GolemStat(ownerStats, Stat.PhantasmRefreshDurationOnHitVsRareOrUniquePctChance),
            _ => 0,
        };
        if (RandomRolls.Chance(chance, 100, random)) RefreshSummonDuration(player, minion, definition, now);
    }

    static void RefreshSummonDuration(Player player, GolemState.Golem minion, SummonCatalog.Definition definition, double now)
    {
        if (!player.Summons.Until.TryGetValue(minion.Id, out double previousExpiry)
            || !double.IsFinite(previousExpiry) || previousExpiry <= now) return;
        var gem = SupportedSkill(player, minion.Source) with { Stats = minion.Own };
        double expiry = now + SummonDuration(player, definition, gem);
        if (!double.IsFinite(expiry) || expiry <= previousExpiry) return;
        foreach (var living in player.Minions.All)
        {
            if (living.Id != minion.Id || !ReferenceEquals(living.Monster, minion.Monster)) continue;
            if (living.Until <= now || living.Until >= expiry || living.Monster.Dead || living.Monster.Life == 0) return;
            player.Summons.Until[minion.Id] = expiry;
            living.Until = expiry;
            SkillDynamic.MarkChanged(player, (1UL << (int)SkillDynamicKey.LivingSpectres) | (1UL << (int)SkillDynamicKey.VaalMinionRoster));
            break;
        }
    }

    static bool SummonNeedsCorpse(SummonCatalog.Definition definition, IReadOnlyDictionary<uint, int> playerStats) =>
        definition.Corpse && (definition.Family != "Zombie" || GolemStat(playerStats, Stat.RaiseZombieDoesNotUseCorpses) == 0);

    static bool SummonCorpsePresent(Player player, SpawnedMonster corpse) =>
        corpse.ObjectId != 0
            ? ReferenceEquals(player.Area.Monsters.GetValueOrDefault(corpse.ObjectId), corpse)
            : player.Area.Monsters.Values.Any(m => ReferenceEquals(m, corpse));

    public static SpawnedMonster? SummonCorpse(Player player, (int X, int Y) aim, uint target, double radius = 15,
        bool cannotUseSpectreCorpses = false, SpawnedMonster? preferred = null, string? family = null, bool raisingSpectre = false)
    {
        bool hooked = family is not null && GameEvents.CorpseRaisable.Any;
        bool isSpectre = raisingSpectre || family == "Spectre";
        bool Allowed(SpawnedMonster m) => m.Hostile && m.Dead && !m.CorpseConsumed && !m.Ailments.Shattered
            && ((hooked ? GameEvents.RunCorpseRaisable(player, m, family!) : null)
                ?? ((!isSpectre || m.Effects[Stat.CannotBeUsedAsMinion] == 0)
                    && CorpseTypeAllowsUse(m, minionSkill: true, cannotUseSpectreCorpses) && m.Rarity != MonsterRarity.Unique));
        bool explicitTarget = target != 0 && target != player.Id;
        if (preferred is not null)
        {
            if (Allowed(preferred) && SummonCorpsePresent(player, preferred)) return preferred;
            if (explicitTarget) return null;
        }
        if (explicitTarget)
            return player.Area.Monsters.GetValueOrDefault(target) is { } selected && Allowed(selected) ? selected : null;
        // A ground click on a large itemised corpse can land beyond the centre-only search radius.
        // Include its footprint for Raise Spectre, keeping nearest-centre priority and totem range unchanged.
        double now = AreaTime(player);
        bool InReach(SpawnedMonster m)
        {
            int extent = raisingSpectre && m.CreatedAsCorpse && IsSpectreCorpse(m)
                && m.Variety is { } body && IsItemisedCorpseBody(body)
                ? Math.Clamp(body.ObjectSize - 1, 0, 127) : 0;
            return Dist(m.Walk.Position(now), aim) <= radius + extent;
        }
        return player.Area.Monsters.Values.Where(Allowed).Where(InReach).MinBy(m => Dist(m.Walk.Position(now), aim));
    }

    // A raise that needs a corpse (Raise Zombie, Raise Spectre) with none in reach is refused when the cast is planned,
    // before any cost is paid. It asks what SummonFighterCore asks, so the two cannot disagree.
    // False when the raise is refused. The corpse it found is handed on to the release, which prefers it.
    static bool TryPlanSummonCorpse(Player player, ushort skillId, int effect, (int X, int Y) aim, uint target,
        out SpawnedMonster? corpse)
    {
        corpse = null;
        if (SummonData.Find(SkillsFor(player).EffectId(effect)) is not { Corpse: true } definition
            || IsTotemSkill(player, skillId)) return true;
        using var scope = new PlayerStatScope(player, fresh: true);
        var gem = SupportedSkill(player, skillId);
        if (!SummonNeedsCorpse(definition, new Dictionary<uint, int>(CharacterPlayerStats(player)))) return true;
        corpse = SummonCorpse(player, aim, target, cannotUseSpectreCorpses: GolemStat(gem.Stats, Stat.CannotUseSpectreCorpses) != 0,
            family: definition.Family, raisingSpectre: definition.Family == "Spectre");
        return corpse is not null;
    }

    // The living actor uses the raised body's row, including the old saves that recorded the ordinary monster's row.
    public static MonsterCatalog.Variety RaisedSpectreVariety(MonsterCatalog.Variety corpse)
    {
        int row = SpectreOverrides.GetValueOrDefault(corpse.Row, corpse.Row);
        return (uint)row < (uint)Monsters.All.Count ? Monsters.All[row] : corpse;
    }

    internal static int SummonCount(SummonCatalog.Definition definition, SupportedGem gem, Random random)
    {
        if (definition.Family == "Skeleton")
            return Math.Max(1, new[] { Stat.NumberOfMeleeSkeletonsToSummon, Stat.NumberOfArcherSkeletonsToSummon,
                Stat.NumberOfMageSkeletonsToSummon }.Sum(n => GolemStat(gem.Stats, n)));
        if (definition.Family == "RagingSpirit")
            return random.Next(100) < Math.Clamp(GolemStat(gem.Stats, Stat.SummonedRagingSpiritChanceToSpawnAdditionalMinionPct), 0, 100) ? 2 : 1;
        if (definition.Family == "Hiveborn")
            return Math.Max(1, GolemStat(gem.Stats, Stat.GraftSkillTulSummonNumberOfDemonsToSummon));
        return Math.Max(1, GolemStat(gem.Stats, Stat.NumberOfMonstersToSummon));
    }

    // Old signature without walkTo, kept so compiled modules still find it; forwards with no walk.
    internal static Task<bool> CastSummon(Player player,
        ushort source, SummonCatalog.Definition definition, (int X, int Y) aim,
        uint target, int recovery, Func<bool> current,
        bool triggered = false, bool playerConsumesCorpse = true, SpawnedMonster? plannedCorpse = null,
        Func<bool>? payForAnimatedSource = null) =>
        CastSummon(player, source, definition, aim, target, recovery, current, null, triggered, playerConsumesCorpse,
            plannedCorpse, payForAnimatedSource);

    internal static Task<bool> CastSummon(Player player,
        ushort source, SummonCatalog.Definition definition, (int X, int Y) aim,
        uint target, int recovery, Func<bool> current,
        (int X, int Y)? walkTo,
        bool triggered = false, bool playerConsumesCorpse = true, SpawnedMonster? plannedCorpse = null,
        Func<bool>? payForAnimatedSource = null, (int X, int Y)? walkTo = null)
    {
        bool repeated = false;
        // Area of the original cast: Spell Echo / RepeatSummonCast repeats must not walk into a newer area.
        var castArea = player.Area;
        var lifetime = CombatLifetime;
        return RepeatSummonCast(player, source, recovery, current, triggered, async () =>
        {
            var gem = SupportedSkill(player, source);
            int count = SummonCount(definition, gem, AreaRng(player));
            if (definition.Family == "Skeleton" && GolemStat(gem.Stats, Stat.NumberOfMeleeSkeletonsToSummon) > 0)
            {
                var owner = CharacterPlayerStats(player);
                if (PermanentSkeletonWarriors(definition, owner))
                    count = 1;
                else
                {
                    int extra = GolemStat(owner, Stat.SummonSkeletonsNumAdditionalWarriorSkeletons);
                    long pctChance = Math.Max(0L, GolemStat(gem.Stats, Stat.SummonSkeletonsAdditionalWarriorSkeletonPctChance))
                        + Math.Clamp(GolemStat(gem.Stats, Stat.SummonSkeletonsAdditionalWarriorSkeletonOneTwentiethChance), 0, 5) * 20L;
                    if (pctChance > 0)
                    {
                        extra = ActorScale.Saturate(extra + pctChance / 100);
                        if (RandomRolls.Chance((int)(pctChance % 100), 100, AreaRng(player)))
                            extra = ActorScale.Saturate((long)extra + 1);
                    }
                    if (extra != 0)
                        count = Math.Min(Math.Max(1, ActorScale.Add(Stat.NumberOfMeleeSkeletonsToSummon, count, extra)), SummonLimit(player, definition, gem));
                }
            }
            bool released = false;
            for (int i = 0; i < count && current(); i++)
            {
                if (definition.Family == "Reaper" && definition.Id != "SummonReaperAltX")
                    if (player.Summons.Fighters.Values.FirstOrDefault(g => g.Source == source && g.Definition.Id == definition.Id && !g.Monster.Dead) is { } reaper
                        && reaper.Abilities.FirstOrDefault(a => a.Effect == 10584) is { } ultimate)
                    {
                        GolemReserveLocked(player, reaper, ultimate, target, player.Area.Monsters.GetValueOrDefault(target), aim, AreaTime(player));
                        return true;
                    }
                if (definition.Id is "BlinkArrow" or "BlinkArrowAltX" or "BlinkArrowAltY" or "BlinkArrowRoyale")
                {
                    var origin = player.Walk.Position(AreaTime(player));
                    var landing = MovementLanding(player, gem.Effect, origin, aim);
                    bool AllowClone()
                    {
                        var stats = StatSourceValues(player);
                        return MinionFamilyAllowed(stats.GetValueOrDefault, definition.Family);
                    }
                    uint clone = 0;
                    if (AllowClone())
                    {
                        clone = await SummonFighterCore(player, source, definition,
                            origin, target, current: current, triggered: triggered, playerConsumesCorpse: playerConsumesCorpse);
                        if (clone == 0 && AllowClone()) return false;
                    }
                    if (await CommitTravelLanding(player, landing,
                            () => current() && (clone == 0 || player.Summons.Fighters.ContainsKey(clone))) is null) return false;
                    released = true;
                }
                else
                {
                    uint selected = repeated && (definition.Corpse || AnimatedCastDefinition(player, gem.Effect) is not null) ? 0 : target;
                    uint summoned = await SummonFighterCore(player, source, definition, aim, selected,
                        current: current, triggered: triggered, playerConsumesCorpse: playerConsumesCorpse,
                        plannedCorpse: selected == target && !repeated ? plannedCorpse : null,
                        payForAnimatedSource: payForAnimatedSource);
                    if (summoned == 0) continue;
                    released = true;
                    if (!triggered && walkTo is { } dest && definition.Family == "RagingSpirit"
                        && CurrentGameWork && ReferenceEquals(lifetime, CombatLifetime) && current()
                        && player.Area == castArea && player.PendingTransfer is null
                        && !player.Closed && !player.LeavingArea
                        && player.PlayerLife > 0 && !player.Paused)
                    {
                        double now = AreaTime(player);
                        using (ProjectileMutation(player, advance: false))
                        {
                            using var planning = player.BeginPlanningBlockers(now);
                            if (CurrentGameWork && ReferenceEquals(lifetime, CombatLifetime) && current()
                                && player.Area == castArea && player.PendingTransfer is null
                                && !player.Closed && !player.LeavingArea
                                && player.PlayerLife > 0 && !player.Paused
                                && player.Summons.Fighters.TryGetValue(summoned, out var fighter)
                                && ReferenceEquals(castArea.Monsters.GetValueOrDefault(summoned), fighter.Monster)
                                && !fighter.Monster.Dead && fighter.Monster.Life > 0
                                // An attack the spirit already reserved during an await must not be cancelled.
                                && fighter.Pending is null && now >= fighter.Monster.BusyUntil
                                && now >= fighter.Monster.FlinchUntil)
                            {
                                GolemMoveLocked(player, fighter, dest, now);
                            }
                        }
                    }
                    if (definition.Family == "AnimatedWeapon" && current()
                        && player.Summons.Fighters.TryGetValue(summoned, out var original) && original.Equipment.Count > 0)
                    {
                        int copies = AnimatedWeaponCopies(player, SummonLimit(player, definition, gem),
                            PlayerStat(player, Stat.AnimateWeaponNumberOfAdditionalCopies),
                            PlayerStat(player, Stat.AnimateWeaponChanceToCreateAdditionalCopyPct));
                        if (copies == 0) continue;
                        var copiedWeapon = new AnimatedSource(0, null, new(original.Equipment));
                        for (int copy = 0; copy < copies && current(); copy++)
                            if (await SummonFighterCore(player, source, definition, aim,
                                current: current, triggered: triggered, playerConsumesCorpse: false, preparedEquipment: copiedWeapon) == 0)
                                break;
                    }
                }
            }
            if (released) SaveSummons(player);
            repeated = true;
            return released;
        }, firstReleaseDelay: !triggered && definition.Family == "Clone" ? CloneArrowLandingDelay(player, source) : null);
    }

    public static Task<uint> SummonFighter(Player player,
        ushort source, SummonCatalog.Definition definition, (int X, int Y) aim, uint target = 0,
        string? restoredVariety = null, double life = 1, Func<bool>? current = null,
        Dictionary<byte, Item>? restoredEquipment = null, double? remaining = null,
        GolemState.MinionResourceSnapshot? resources = null, bool legacyArrival = false,
        GolemState.Golem? replacingOld = null, bool triggered = false, MonsterModSet? inheritedMods = null,
        MonsterRarity rarity = MonsterRarity.Normal, bool arrival = false) =>
        SummonFighterCore(player, source, definition, aim, target, restoredVariety, life,
            current, restoredEquipment, remaining, resources, legacyArrival, replacingOld, triggered, inheritedMods: inheritedMods, rarity: rarity, arrival: arrival);

    static async Task<uint> SummonFighterCore(Player player,
        ushort source, SummonCatalog.Definition definition, (int X, int Y) aim, uint target = 0,
        string? restoredVariety = null, double life = 1, Func<bool>? current = null,
        Dictionary<byte, Item>? restoredEquipment = null, double? remaining = null,
        GolemState.MinionResourceSnapshot? resources = null, bool legacyArrival = false,
        GolemState.Golem? replacingOld = null, bool triggered = false, SpawnedMonster? consumedCorpse = null, bool playerConsumesCorpse = true, MonsterModSet? inheritedMods = null,
        MonsterRarity rarity = MonsterRarity.Normal, IReadOnlyDictionary<uint, int>? retainedStats = null,
        AnimatedSource? preparedEquipment = null, GolemState.Golem? reformingSpectre = null,
        SpectreChildSummon? spectreChild = null, bool arrival = false, SpawnedMonster? plannedCorpse = null,
        Func<bool>? payForAnimatedSource = null)
    {
        // Legacy Dead Reckoning changes the variety, keeping the warrior gem's source, duration and shared limit.
        bool mage = definition.Family == "Skeleton" && (definition.Id == "SummonSkeletonsAltY"
            || definition.Id == "SummonSkeletons" && restoredVariety is null
                && PlayerStat(player, Stat.NumberOfMeleeSkeletonsToSummonAsMageSkeletons) is int mages and > 0
                && player.Summons.Fighters.Values.Count(g => g != replacingOld
                    && g.Definition.Kind == "Skeleton" && g.Definition.Id == definition.Id
                    && !g.Monster.Dead && g.Monster.Variety?.Id.Contains("Spellcaster", StringComparison.Ordinal) == true) < mages);
        int mageVariant = mage ? AreaRng(player).Next(1, 4) : 1;
        var visual = mage ? definition with { Id = "SummonSkeletonsAltY" } : definition;
        if (replacingOld is null)
        {
            string? prePath = restoredVariety ?? (definition.Variety.Length > 0
                && !(definition.Family == "HolyRelic" && definition.Id == "SummonHolyRelicAltX")
                && definition.Family != "Clone"
                    ? ResolveSummonCosmeticVariety(player, source, visual, mageVariant)
                        ?? (!mage ? definition.Variety : null)
                    : null);
            if (prePath is not null && Monsters.Find(prePath) is { Supported: true } preVariety)
            {
                var preGem = SupportedSkill(player, source);
                if (preGem.RequirementsMet && SkillsFor(player).EffectId(preGem.Effect) == definition.Id)
                {
                    if (definition.Family == "Phantasm") preGem = PhantasmGem(player, preGem);
                    if (definition.Family == LivingLightningFamily && LivingLightningDefinition(player, preGem) is not null)
                        preGem = LivingLightningGem(player, preGem);
                    if (retainedStats is not null) preGem = preGem with { Stats = MergeSummonStats(preGem.Stats, retainedStats) };
                    int preActorLevel = GolemStat(preGem.Stats, definition.Family == "Spectre" ? Stat.RaisedSpectreLevel : Stat.BaseDisplayMinionActorLevel);
                    if (preActorLevel <= 0 && (definition.Family.StartsWith("Dominating", StringComparison.Ordinal) || definition.Family == "VaalDomination"))
                        preActorLevel = SkillsFor(player).PlayerLevelReq(preGem.Effect, preGem.Level);
                    byte preLevel = spectreChild?.Parent.Monster.Level ?? (byte)Math.Clamp(preActorLevel, 1, 100);
                    await EnsureMonsterTypeSent(player, preVariety, preLevel);
                    if (!CurrentGameWork || player.Closed || player.LeavingArea) return 0;
                }
            }
        }
        SupportedGem gem;
        Dictionary<uint, int> playerStats;
        FreshSummonAdmission? fresh;
        SummonReplacementAdmission? replacement;
        GemSourceLifetimes.SourceLifetime? gemSource;
        using (ProjectileMutation(player, advance: false, phase: "summon replacement preparation"))
        using (new PlayerStatScope(player, fresh: true))
        {
            gem = SupportedSkill(player, source);
            playerStats = new Dictionary<uint, int>(CharacterPlayerStats(player));
            gemSource = gem.RequirementsMet
                ? CaptureGemSourceLifetimeLocked(player, source, gem.Effect) : null;
            fresh = replacingOld is null
                ? PrepareFreshSummonLocked(player, source, gem, playerStats, gemSource) : null;
            replacement = replacingOld is null ? null
                : PrepareReplacementLocked(player, SummonReplacementFamily.Summon, replacingOld, source,
                    gem.Effect, gem, playerStats, AreaTime(player));
            if (replacingOld is not null && replacement is null) return 0;
        }
        if (!gem.RequirementsMet || gemSource is null || replacingOld is null && fresh is null
            || SkillsFor(player).EffectId(gem.Effect) != definition.Id
            || !CanHaveMinion(playerStats, SummonFamily(definition.Family)) || !DarkMonarchAllows(definition.Family, playerStats)) return 0;
        if (PermanentSkeletonWarriors(definition, playerStats))
            definition = definition with { Persistent = true, Follows = true };
        if (definition.Family == "Phantasm") gem = PhantasmGem(player, gem);
        if (definition.Family == LivingLightningFamily)
        {
            if (LivingLightningDefinition(player, gem) is null) return 0;
            gem = LivingLightningGem(player, gem);
        }
        inheritedMods ??= replacingOld?.InheritedMods;
        if (replacingOld is not null) rarity = replacingOld.Monster.Rarity;
        // A replacement keeps the stats its body was given at summon (a Vaal ascension's upgrade).
        retainedStats ??= replacingOld?.RetainedSkillStats;
        if (retainedStats is not null) gem = gem with { Stats = MergeSummonStats(gem.Stats, retainedStats) };
        int limit = spectreChild?.Plan.Limit ?? SummonLimit(definition, gem.Stats, playerStats);
        if (limit < 1) return 0;
        if (resources is { Life: 0 } || legacyArrival && (!double.IsFinite(life) || life <= 0)) return 0;
        SpawnedMonster? corpse = consumedCorpse;
        MonsterCatalog.Variety? corpseVariety = null;
        AnimatedSource? animated = null;
        string path = restoredVariety ?? ResolveSummonCosmeticVariety(player, source, visual, mageVariant) ?? definition.Variety;
        if (restoredVariety is null && SummonNeedsCorpse(definition, playerStats))
        {
            corpse = SummonCorpse(player, aim, target, cannotUseSpectreCorpses: GolemStat(gem.Stats, Stat.CannotUseSpectreCorpses) != 0,
                preferred: plannedCorpse, family: definition.Family, raisingSpectre: definition.Family == "Spectre");
            if (corpse is null) return 0;
            if (definition.Family == "Spectre") corpseVariety = corpse.Variety;
            aim = corpse.Walk.Position(AreaTime(player));
        }
        if (definition.Family is "AnimatedWeapon" or "VaalAnimatedWeapon" or "AnimatedGuardian" or "Clone" or "HolyArmament")
        {
            animated = preparedEquipment ?? AnimatedItems(player, definition, gem, aim, target, restoredEquipment);
            if (animated is null) return 0;
            if (animated.Ground is { } item) aim = (item.GridX, item.GridY);
            else if (animated.BladeAt is { } bladeAt) aim = bladeAt;
        }
        if (mage && restoredVariety is null)
            path = ResolveSummonCosmeticVariety(player, source, visual, mageVariant)
                ?? $"Metadata/Monsters/RaisedSkeletons/RaisedSkeletonSpellcaster{mageVariant}Jewel";
        if (definition.Family == "HolyRelic" && definition.Id == "SummonHolyRelicAltX")
            path = "Metadata/Monsters/Relic/HolyRelicSkull";
        if ((definition.Family == "Clone" || definition.Family == MistyReflectionEffect) && restoredVariety is null)
        {
            string variant = definition.Id.EndsWith("AltX", StringComparison.Ordinal) ? "RainOfArrows"
                : definition.Id.EndsWith("AltY", StringComparison.Ordinal) ? "ElementalShot" : "";
            // The Duelist base row is DuelistCloneImmobile_ (MonsterVarieties 3964, trailing DAT disambiguation
            // underscore); the other classes' base rows have no suffix.
            int visualClassRow = VisualClassRow(player);
            string className = visualClassRow switch
            {
                0 => "Marauder",
                1 => "Witch",
                2 => "Scion",
                3 => "Ranger",
                4 => "Duelist",
                5 => "Shadow",
                _ => "Templar",
            };
            string suffix = visualClassRow switch
            {
                2 when variant.Length > 0 => "__",
                4 when variant.Length == 0 => "_",
                _ => "",
            };
            path = $"Metadata/Monsters/Clone/{className}CloneImmobile{variant}{suffix}";
        }
        var variety = corpseVariety ?? Monsters.Find(path);
        if (definition.Family == "Spectre" && variety is not null)
        {
            variety = RaisedSpectreVariety(variety);
            path = variety.Id;
        }
        if (variety is not { Supported: true }) return 0;
        int actorLevel = GolemStat(gem.Stats, definition.Family == "Spectre" ? Stat.RaisedSpectreLevel : Stat.BaseDisplayMinionActorLevel);
        if (actorLevel <= 0 && (definition.Family.StartsWith("Dominating", StringComparison.Ordinal)
            || definition.Family is "VaalDomination" or "HolyArmament" or "Spider" or SpectralSpiritFamily || definition.Id == GuardianWeaponEffect))
            actorLevel = SkillsFor(player).PlayerLevelReq(gem.Effect, gem.Level);
        byte level = spectreChild?.Parent.Monster.Level ?? (byte)Math.Clamp(actorLevel, 1, 100);
        if (inheritedMods is null && (definition.Family is "RagingSpirit" or "Spider"
            || definition.Family == "Spectre" && IsItemisedCorpseBody(variety) || spectreChild is not null))
            inheritedMods = MonsterModRolls.Create(MonsterModRolls.Species(variety.SpeciesModsOrEmpty, AreaRng(player)),
                [], MonsterRarity.Normal, level);
        FarrulSpectreModState? farrulModState = null;
        if (definition.Family == "Spectre" && spectreChild is null)
            inheritedMods = ApplyFarrulBeastSpectreMods(player, variety, level, playerStats, inheritedMods,
                reformingSpectre ?? replacingOld, out farrulModState);
        var native = new GolemCatalog.Definition(gem.Effect, definition.Id, definition.Family, path, 0, [], false, false, false);
        bool newlySummoned = remaining is null && replacement is null && restoredVariety is null && resources is null && !legacyArrival;
        int raisedAdrenaline = newlySummoned && reformingSpectre is null && spectreChild is null
            && definition.Family is "Zombie" or "Spectre"
            ? GolemStat(playerStats, Stat.SpectresAndZombiesGainAdrenalineForXSecondsWhenRaised) : 0;
        double freshMeat = newlySummoned
            && GolemStat(gem.Stats, FreshMeatDurationPercent) > 0
            ? FreshMeatSeconds(gem.Stats, SummonDuration(player, definition, gem)) : 0;
        var fighter = new GolemState.Golem(0, null!, native, source,
            definition.Family == "Spectre" ? gemSource : null)
        { GemLevel = gem.Level, Quality = gem.Quality, Own = SummonOwnStats(player, definition.Family, gem), Player = new(playerStats), Limit = limit,
            SummonedAt = replacement?.SummonedAt ?? reformingSpectre?.SummonedAt ?? AreaTime(player),
            RestoredInArea = replacement?.Old.RestoredInArea ?? reformingSpectre?.RestoredInArea ?? arrival,
            FreshMeatUntil = replacingOld?.FreshMeatUntil ?? (freshMeat > 0 ? AreaTime(player) + freshMeat : 0),
            RaisedAdrenalineUntil = replacingOld?.RaisedAdrenalineUntil ?? reformingSpectre?.RaisedAdrenalineUntil
                ?? (raisedAdrenaline > 0 ? AreaTime(player) + raisedAdrenaline : 0),
            InheritedMods = inheritedMods ?? MonsterModSet.None, RetainedSkillStats = retainedStats is null ? [] : new(retainedStats),
            SourceIdentity = gem.SourceGem is null ? null : PlayerInventories.GemIdentity(gem.SourceGem),
            BaseLifeOverride = definition.Family == MistyReflectionEffect ? MistyReflectionBaseLife(player, gem) : null };
        if (farrulModState is not null) FarrulSpectreMods.AddOrUpdate(fighter, farrulModState);
        IEnumerable<KeyValuePair<byte, Item>> visibleGear = fighter.Equipment;
        int bodySize = Math.Clamp(variety.ObjectSize - 1, 0, 127);
        if (!player.Layout.WalkableFor(aim.X, aim.Y, bodySize) || player.Barrier.Contains(aim)) aim = NextToPlayer(player, bodySize);
        if (animated is not null)
        {
            fighter.Equipment = new(animated.Equipment);
            fighter.AnimatedLingeringBlade = animated.BladeSource is not null || replacement?.Old.AnimatedLingeringBlade == true;
            var catalog = ItemsFor(player);
            if (definition.Family == "AnimatedGuardian"
                && fighter.Equipment.GetValueOrDefault(PlayerInventories.Weapon1) is { } hand
                && GuardianWeaponUsesBothHands(hand, catalog))
                fighter.Equipment.Remove(PlayerInventories.Offhand1);
            visibleGear = fighter.Equipment;
            RefreshAnimatedGear(player, fighter, aim, AreaTime(player), areaLocked: false);
            if (fighter.Equipment.GetValueOrDefault((byte)2) is { } item) fighter.Weapon = WeaponIn(player, (item, ItemsFor(player).ByHash(item.TypeHash)));
        }
        bool spiritGuards = SpiritGuardsAnimatedWeapon(fighter);
        if (spiritGuards)
        {
            fighter.Limit = limit = RangedAnimatedWeaponLimit(playerStats);
            if (limit == 0) return 0;
        }
        CopySkeletonWeapon(player, fighter, variety);
        fighter.Utility = MinionOfferingStats(player, AreaTime(player));
        ApplyMinionRadiantFaith(player, fighter, AreaTime(player));
        var mods = GolemModifiers(player, fighter, playerStats, spawnLevel: level);
        var pools = GolemPools.Calculate(Monsters, variety, level, fighter, playerStats, mods.Effects);
        uint transportMaximum = pools.Fatal ? 1 : pools.MaximumLife;
        uint maximumEnergyShield = NativeEnergyShield(pools.MaximumEnergyShield);
        uint wireLife = pools.Fatal ? 1 : replacement is { } liveReplacement
            ? Math.Min(liveReplacement.Resources.Life, pools.MaximumLife)
            : resources is { } saved
            ? Math.Min(saved.Life, pools.MaximumLife)
            : (uint)Math.Clamp(pools.MaximumLife *
                (double.IsFinite(life) ? Math.Clamp(life, 0, 1) : 0), 0, pools.MaximumLife);
        uint energyShield = replacement is { } liveShield
            ? Math.Min(liveShield.Resources.EnergyShield, maximumEnergyShield)
            : resources is { } savedShield
            ? Math.Min(savedShield.EnergyShield.Current, maximumEnergyShield)
            : legacyArrival ? 0 : maximumEnergyShield;
        if (!pools.Fatal)
        {
            fighter.ShieldPool.SetMaximum(maximumEnergyShield);
            fighter.ShieldPool.Recover(energyShield);
            fighter.Abilities = GolemAbilities(player, variety, level, fighter, playerStats);
            fighter.Skills = GolemNativeSkills(player, level, fighter.Abilities);
        }
        var consumed = corpse;
        var limitPool = SummonLimitPool(definition);
        bool sharedSkeletonCap = GolemStat(playerStats, Stat.KeystoneAbyssGhastly) != 0
            && definition.Family is "Skeleton" or "VaalSkeleton";
        bool SameLimit(GolemState.Golem g) => (sharedSkeletonCap
                ? g.Definition.Kind is "Skeleton" or "VaalSkeleton"
                : g.Definition.Kind == definition.Family && SummonLimitPool(player.Summons.Definitions[g.Id]) == limitPool)
            && SpiritGuardsAnimatedWeapon(g) == spiritGuards
            && (!g.Monster.Dead || double.IsFinite(g.ReviveAt))
            && (spectreChild is null || g.Monster.SummonerId == spectreChild.Parent.Id);
        bool AdmitAnimatedSource()
        {
            if (spiritGuards)
            {
                fighter.Limit = limit = RangedAnimatedWeaponLimit(PlayerStatValues(player));
                if (limit == 0) return false;
            }
            return ConsumeAnimatedSourceLocked(player, animated, payForAnimatedSource);
        }
        bool damageImmune = definition.Family is "HolyArmament" or "Spider" or LivingLightningFamily or SpectralSpiritFamily;
        // Official creates of these families carry flag 0x02 and base data: owner, the corpse it rose from (if any), itself.
        // The others (spectres, animated weapons, ...) are sent differently and keep the plain create.
        Func<uint, IReadOnlyList<(uint Key, byte Kind, uint Value)>>? baseData = !OfficialOwnedCreate(definition.Family, definition.Id) ? null
            : self => consumed is { ObjectId: not 0 }
                ? [(MonsterObject.OwnerKey, 0, player.Id), (MonsterObject.SourceKey, 0, consumed.ObjectId), (MonsterObject.SelfKey, 1, self)]
                : [(MonsterObject.OwnerKey, 0, player.Id), (MonsterObject.SelfKey, 1, self)];
        bool reflection = definition.Family == MistyReflectionEffect;
        var facing = reflection ? player.Walk.Facing(AreaTime(player)) : default;
        uint id = await SpawnMonster(player, variety, level, rarity, aim.X, aim.Y,
            friendly: true, mods: mods, unrisen: false, rotation: reflection ? (float)Math.Atan2(facing.X, -facing.Y) : 0,
            extraStats: damageImmune ? [.. MinionStats, (Stat.BaseCannotBeDamaged, 1)]
                : LivingZombieCorpse(fighter, playerStats) ? [.. MinionStats, (Stat.IsUsableAsCorpseWhenAlive, 1)] : MinionStats,
            ownedSkills: fighter.Skills, ownedMaximumLife: transportMaximum, ownedMaximumEnergyShield: maximumEnergyShield,
            ownedEnergyShield: energyShield,
            damagedLife: wireLife,
            ownedInitialDeath: pools.Fatal,
            ownedLooks: reflection ? Looks(player, ItemsOf(player)) : SummonLooks(player, visibleGear),
            ownedBaseData: baseData,
            ownedAdmission: () => (replacement is null || SummonReplacementCurrentLocked(player, replacement))
                && (animated?.GuardianGear is not { } guardian || AnimatedGuardianGearCurrentLocked(player, guardian))
                && AdmitAnimatedSource(),
            ownedCurrent: () => player.PlayerLife > 0 && (current?.Invoke() ?? true)
                && (consumed is null || !consumed.CorpseConsumed
                    && (!definition.Corpse || SummonCorpsePresent(player, consumed) && !consumed.Ailments.Shattered))
                && (reformingSpectre is null || CanReformSpectreLocked(player, reformingSpectre, AreaTime(player)))
                && (replacement is { } admission
                    ? SummonReplacementCurrentLocked(player, admission)
                    : fresh is { } captured && FreshSummonCurrentLocked(player, captured, arrival: arrival)
                        && GemSkillInstanceDisabled(player, gem.Effect, source, triggered: triggered || restoredVariety is not null) is null),
            owned: (id, monster) =>
            {
                if (consumed is not null)
                {
                    ConsumeSummonCorpseLocked(player, consumed, playerConsumesCorpse);
                    if (definition == ItemSpider)
                        player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(consumed.ObjectId),
                            "Raise Spiders consumes a corpse", WorldId: consumed.ObjectId, RemovesObject: true));
                    // Official: any other raised corpse leaves in the create's frame, after the create. Desecrate/created
                    // corpses also require 0x02bd because AreaDelta does not poll-remove consumed corpses automatically.
                    else if (consumed.ObjectId != 0)
                        player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(consumed.ObjectId),
                            $"0x02bd raised corpse 0x{consumed.ObjectId:x} removed", WorldId: consumed.ObjectId, RemovesObject: true));
                }
                if (animated?.Ground is not null)
                    player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(animated.Id), "animated item consumed", WorldId: animated.Id, RemovesObject: true));
                if (animated?.BladeSource is not null)
                {
                    bool projectileBlade = player.UntrackProjectileObject(animated.Id);
                    player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(animated.Id), "lingering blade animated",
                        WorldId: projectileBlade ? animated.Id : null, RemovesObject: projectileBlade));
                }
                if (definition.Family == "AnimatedGuardian") player.Summons.GuardianEquipment = new(fighter.Equipment);
                double committed = AreaTime(player);
                double? reformUntil = null;
                if (reformingSpectre is not null)
                {
                    reformUntil = player.Summons.Until[reformingSpectre.Id];
                    RemoveSummonLocked(player, reformingSpectre, committed, reconcileBlessing: false);
                }
                while (replacement is null && reformingSpectre is null && player.Summons.Fighters.Values.Count(SameLimit) >= limit)
                {
                    var oldest = player.Summons.Fighters.Values.Where(SameLimit).MinBy(g => g.SummonedAt)!;
                    if (!oldest.Monster.Dead && oldest.Monster.Life > 0) OwnedMinionDeathEffectsLocked(player, oldest, committed);
                    RemoveSummonLocked(player, oldest, committed, reconcileBlessing: false, dies: true);
                }
                SummonReplacementResources? committedResources = replacement is null
                    ? null : CaptureReplacementResources(replacement.Old, committed);
                var retainedAura = replacement is null ? null
                    : player.Minions.All.FirstOrDefault(minion => minion.Id == replacement.Old.Id)?.OwnerAura;
                fighter.Id = id; fighter.Monster = monster;
                if (definition.Family == "RagingSpirit")
                    monster.Walk = NewOwnedMinionWalk(player, fighter, monster.Walk.Position(committed), monster.Walk.Speed);
                monster.DamageImmune = damageImmune;
                if (replacement is not null)
                    TransferIncomingReplacementStateLocked(player, replacement.Old, fighter, committed);
                if (replacement is not null) RetireReplacementLocked(player, replacement, committed);
                fighter.SummonedAt = replacement?.SummonedAt ?? reformingSpectre?.SummonedAt ?? committed;
                if (reformingSpectre is not null)
                {
                    MinionHoldCarry(player, reformingSpectre, fighter);
                    MinionAliveCarry(reformingSpectre, fighter, committed);
                }
                if (freshMeat > 0) fighter.FreshMeatUntil = committed + freshMeat;
                if (raisedAdrenaline > 0) fighter.RaisedAdrenalineUntil = committed + raisedAdrenaline;
                fighter.LastStep = replacement?.LastStep ?? committed;
                fighter.ShieldPool.SetMaximum(maximumEnergyShield,
                    refill: committedResources is null && resources is null && !legacyArrival);
                if (committedResources is { } liveResources)
                {
                    fighter.Regeneration = SavedLifeRegeneration(liveResources.LifeRegeneration);
                    fighter.ShieldPool.Restore(liveResources.EnergyShieldCapture, committed);
                }
                else if (resources is { } savedResources)
                {
                    fighter.Regeneration = SavedLifeRegeneration(savedResources.LifeRegeneration);
                    fighter.ShieldPool.Restore(savedResources.EnergyShield, committed);
                }
                else if (legacyArrival) fighter.ShieldPool.Interrupt(committed);
                monster.Mods = mods;
                if (spectreChild is not null)
                {
                    monster.SummonerId = spectreChild.Parent.Id;
                    SpectreChildParents.AddOrUpdate(fighter, spectreChild.Parent);
                }
                player.Summons.Fighters.Add(id, fighter); player.Summons.Definitions[id] = definition;
                player.Summons.Until[id] = remaining is double duration ? committed + duration
                    : replacement?.Until ?? reformUntil ?? committed + SummonDuration(player, definition, gem);
                player.Minions.Add(new(id, monster, definition.Id, definition.Family)
                { Until = player.Summons.Until[id], OwnerAura = RollDivineSentinelAura(player, fighter, retainedAura) });
                PresentPhantasmalMightLocked(player, fighter, playerStats, committed);
                monster.NoRewards = true; monster.Aggro = true;
                if (definition.Family == MistyReflectionEffect) MistyReflectionAppeared(player, fighter, gem, committed);
                if (definition.Family == ItemHarbingerFamily || SpectreGroundHex(definition.Family) is not null)
                    monster.DamageImmune = true;
                if (definition.Id == "RaiseZombieAltY" && fighter.Abilities.FirstOrDefault(a => a.Effect == 7133) is { } fall)
                    GolemReserveLocked(player, fighter, fall, 0, null, aim, AreaTime(player));
                bool ascendedEmerge = !pools.Fatal && replacement is { Old.Definition.Kind: "Absolution" }
                    && definition.Family == "VaalAbsolution";
                if (ascendedEmerge)
                    BeginAscendedAbsolutionEmergeLocked(player, fighter, committed);
                if (newlySummoned && !arrival && !pools.Fatal && !ascendedEmerge
                    && definition.Id != "RaiseZombieAltY"
                    && definition.Family is not ("Clone" or MistyReflectionEffect or "RagingSpirit" or "HolyRelic"
                        or "DoedresEffigy" or "AnimatedWeapon" or "VaalAnimatedWeapon" or "AnimatedGuardian"
                        or "HolyArmament" or "ItemHarbinger")
                    && Emerges.SkillId is ushort emerge && Emerges.ClipIndex(variety) is not null)
                {
                    var at = monster.Walk.Position(committed);
                    double seconds = Emerges.Seconds(variety);
                    monster.BusyUntil = Math.Max(monster.BusyUntil, committed + seconds);
                    EmergeStartsLocked(player, monster, seconds);
                    player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionStartedNow(id, at.X, at.Y, at.X, at.Y,
                        emerge, monster.NextSequence(), 0x0800, id), "Summon emergence", id, monster, WorldId: id));
                }
                player.Minions.StatRevision++;
                SkillDynamic.MarkChanged(player, (1UL << (int)SkillDynamicKey.LivingSpectres) | (1UL << (int)SkillDynamicKey.VaalMinionRoster));
                MarkPlayerStats(player, PlayerStatStep.Sources);
                MarkPlayerStats(player, PlayerStatStep.Golems);
                if (!pools.Fatal)
                {
                    if (definition == ItemTauntingContraption)
                        TauntFromSummonLocked(player, fighter, 40, FlaskGrounds.TauntSeconds, committed);
                    PresentTransferredGolemDotBuffsLocked(player, fighter, committed);
                    TrackMinionRadiantFaith(player, fighter);
                }
                if (pools.Fatal) GolemDieLocked(player, fighter, AreaTime(player), emitLife: false, canReform: false);
                else
                {
                    ReconcileGuardianBlessingLocked(player);
                    if (definition.Family == "Spectre") ApplySpectreBuffVisualLocked(player, id, fighter);
                }
            });
        if (id != 0 && definition.Family == "Spectre" && !pools.Fatal
            && !IsItemisedCorpseBody(variety)
            && (corpseVariety is null || !IsItemisedCorpseBody(corpseVariety)))
            RememberSpectreVariety(player, corpseVariety?.Id ?? variety.Id);
        if (id != 0 && !arrival && replacingOld is null && spectreChild is null && !pools.Fatal)
            await UseParentFlasksOnSummon(player, fighter);
        return id;
    }

    // Creating and refreshing a summon share one receipt. A proxy's consumption cannot recharge its owner's flask.
    static void ConsumeSummonCorpseLocked(Player player, SpawnedMonster corpse, bool playerConsumesCorpse = true)
    {
        if (corpse.CorpseConsumed) return;
        corpse.CorpseConsumed = true;
        if (playerConsumesCorpse) NoteCorpseConsumedLocked(player, corpse);
    }

    /// <summary>How long the body of a summon that died stays before it is removed: 21 frames.</summary>
    public const double SummonBodySeconds = 21 * Program.TickSeconds;

    /// <summary>A summon that ended in play (its time is up, it was killed, its owner died, a new one replaced it past the
    /// limit) dies where it stands: its life goes to 0 (not again when it was killed, which showed it already), it is not a
    /// corpse anyone can use, and RemoveMinionBodiesLocked takes the body away later, once. Under the Monsters lock.</summary>
    static void SummonBodyDiesLocked(Player player, GolemState.Golem golem, bool shown, double now)
    {
        SkillDynamic.MarkChanged(player, (1UL << (int)SkillDynamicKey.LivingSpectres) | (1UL << (int)SkillDynamicKey.VaalMinionRoster));
        var m = golem.Monster;
        m.CorpseConsumed = true;
        SetStats(player, golem.Id, [(Stat.HideMiniLifeBar, 1)]);
        if (!shown)
            player.Minions.OutputQueue.Add(new([], "summon life 0", golem.Id, m, PlayerMinions.OutputKind.Life));
        if (!player.Minions.Bodies.Exists(b => b.Id == golem.Id))
            player.Minions.Bodies.Add((golem.Id, m, now + SummonBodySeconds));
    }

    /// <summary>Removes a summon the way the game does past its limit, with its death effects if it still lives. The
    /// caller holds the player's projectile mutation.</summary>
    public static void RetireSummonWithDeathEffectsLocked(Player player, GolemState.Golem fighter, double now)
    {
        if (!fighter.Monster.Dead && fighter.Monster.Life > 0 && fighter.Definition.Kind != VolatileAnomalyFamily)
        {
            OwnedMinionDeathEffectsLocked(player, fighter, now);
            RemoveSummonLocked(player, fighter, now, dies: true);
        }
        else RemoveSummonLocked(player, fighter, now);
    }

    // dies: see SummonBodyDiesLocked. Not for one already dead and waiting to be re-formed (a Spectre with a finite ReviveAt).
    static void RemoveSummonLocked(Player player, GolemState.Golem fighter, double now, bool reconcileBlessing = true, bool dies = false)
    {
        bool diesHere = dies && !double.IsFinite(fighter.ReviveAt);   // each summon by its own ReviveAt; its children by theirs
        if (fighter.Definition.Kind == "Phantasm")
            player.Area.Buffs.Clear(player.Id, PhantasmalMightBuff, fighter.Id);
        if (fighter.Definition.Kind == MistyReflectionEffect)
            player.Area.Buffs.Clear(fighter.Id, MirageWarriorDisplayBuffRow);
        if (fighter.Definition.Kind is "Spectre" or "AnimatedGuardian")
            ClearMinionSoulEaterLocked(player, fighter);
        if (fighter.Definition.Kind == "Spectre")
        {
            RemoveFallenSpectreVisualLocked(player, fighter.Id);
            ClearTurtleBoonLocked(player, fighter);
            ClearSpectreSpecialAuras(player, fighter);
            ClearSpectreTimedPayloadsLocked(player, fighter);
            foreach (var child in player.Summons.Fighters.Values.Where(child => child.Monster.SummonerId == fighter.Id).ToArray())
                RemoveSummonLocked(player, child, now, reconcileBlessing: false, dies);
        }
        ClearEffigyHexesLocked(fighter, now);
        if (fighter.Definition.Kind == ItemHarbingerFamily) ClearItemHarbingerLocked(player, fighter);
        SpectreChildParents.Remove(fighter);
        player.Summons.Fighters.Remove(fighter.Id); player.Summons.Until.Remove(fighter.Id);
        player.Summons.Definitions.Remove(fighter.Id); player.Summons.Weapons.Remove(fighter.Id);
        RemoveGolemBodyLocked(player, fighter, now, reconcileBlessing, diesHere);
        player.Minions.StatRevision++;
        SkillDynamic.MarkChanged(player, (1UL << (int)SkillDynamicKey.LivingSpectres) | (1UL << (int)SkillDynamicKey.VaalMinionRoster));
        MarkPlayerStats(player, PlayerStatStep.Sources);
        MarkPlayerStats(player, PlayerStatStep.Golems);
    }

    static SupportedGem? SpectreRecoverySourceLocked(Player player, GolemState.Golem spectre)
    {
        if (!GemSourceLifetimeCurrentLocked(player, spectre.Source, spectre.Definition.Effect, spectre.GemSource))
            return null;
        var gem = SupportedSkill(player, spectre.Source);
        return gem.RequirementsMet
            && SkillsFor(player).EffectId(gem.Effect) == spectre.Definition.Id
            && GemSkillInstanceDisabled(player, gem.Effect, spectre.Source, triggered: true) is null
            ? gem : null;
    }

    static bool CanReformSpectreLocked(Player player, GolemState.Golem spectre, double now)
    {
        if (!GolemCurrent(player, spectre) || !spectre.Monster.Dead || now < spectre.ReviveAt
            || now >= player.Summons.Until[spectre.Id]
            || SpectreRecoverySourceLocked(player, spectre) is not { } gem) return false;
        return SummonLimit(player, player.Summons.Definitions[spectre.Id], gem) > 0;
    }

    static bool RefreshSpectreLimitLocked(Player player, IReadOnlyDictionary<uint, int> playerStats, double now)
    {
        var state = player.Summons;
        var spectres = state.Fighters.Values.Where(g => g.Definition.Kind == "Spectre"
            && (!g.Monster.Dead || double.IsFinite(g.ReviveAt)) && now < state.Until[g.Id]).ToArray();
        if (spectres.Length == 0) return false;
        foreach (var spectre in spectres)
        {
            if (PendingSpectreRecovery(spectre))
                spectre.Limit = SpectreRecoverySourceLocked(player, spectre) is { } gem
                    ? SummonLimit(state.Definitions[spectre.Id], MergeSummonStats(gem.Stats, spectre.RetainedSkillStats), playerStats) : 0;
            else
                spectre.Limit = SummonLimit(state.Definitions[spectre.Id], spectre.Own, playerStats);
        }
        int capacity = spectres.Max(g => g.Limit);
        if (spectres.Length <= capacity) return false;
        foreach (var excess in spectres.OrderBy(g => g.SummonedAt).Take(spectres.Length - capacity))
            RetireSummonWithDeathEffectsLocked(player, excess, now);
        return true;
    }

    static bool RefreshSupportedSummonLimitsLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        var state = player.Summons;
        var current = DarkMonarchSelection(stats);
        bool HadSupportedLimit(GolemState.Golem fighter) => GolemStat(fighter.Own, Stat.SupportUndeadArmyMinionMaximumCountPlusPctFinal) != 0;
        if (current is null && !state.Fighters.Values.Any(fighter => HadSupportedLimit(fighter)
            || DarkMonarchSelection(fighter.Player) is not null))
            return false;
        var families = state.Fighters.Values.Where(fighter => !fighter.Monster.Dead
                && now < state.Until[fighter.Id] && fighter.Definition.Kind != "Spectre")
            .GroupBy(fighter => (Pool: SummonLimitPool(state.Definitions[fighter.Id]), RangedBonus: SpiritGuardsAnimatedWeapon(fighter)));
        bool changed = false;
        foreach (var family in families)
        {
            if (family.Key.RangedBonus) continue; // Reconciled with the separate jewel cap below.
            string type = CanonicalMinionFamily(family.Key.Pool.Family);
            bool doubledFamily = type == current || family.Any(fighter => type == DarkMonarchSelection(fighter.Player));
            if (!doubledFamily && !family.Any(HadSupportedLimit)) continue;
            foreach (var fighter in family)
            {
                var gem = SupportedSkill(player, fighter.Source);
                if (fighter.Definition.Kind == "Phantasm") gem = PhantasmGem(player, gem);
                if (fighter.Definition.Kind == LivingLightningFamily && LivingLightningDefinition(player, gem) is not null)
                    gem = LivingLightningGem(player, gem);
                fighter.Limit = SummonLimit(state.Definitions[fighter.Id], gem.Stats, stats);
            }
            int surplus = family.Count() - family.Max(fighter => fighter.Limit);
            foreach (var fighter in family.OrderBy(fighter => fighter.SummonedAt).Take(surplus))
            {
                RetireSummonWithDeathEffectsLocked(player, fighter, now);
                changed = true;
            }
        }
        return changed;
    }

    sealed record CarriedTemporarySummon(SummonCatalog.Definition Definition, ushort Source, string Variety,
        double Life, double RemainingSeconds, double SummonedAt,
        Dictionary<byte, Item>? Equipment, GolemState.MinionResourceSnapshot? Resources,
        uint? Host, int? Socket, Dictionary<uint, int>? RetainedSkillStats);
    sealed record TemporarySummonTransfer(string Character, DateTime At, CarriedTemporarySummon[] Minions);

    static readonly ConcurrentDictionary<uint, TemporarySummonTransfer> CarriedTemporarySummons = new();

    /// <summary>Delve_Main embeds the old Delve_Hub encampment as its Hub sub-area; the Delve module grants
    /// ThisIsMyHideout only there, so temporary minions keep the old Hub exclusion without excluding the mine.</summary>
    static bool InDelveEmbeddedHub(Player player) =>
        player.Layout.Id == "Delve_Main" && GameEvents.HasAreaQuestFlag(player, Quests.ThisIsMyHideout);

    /// <summary>Whether an area is a combat zone that allows temporary following minions to carry across transitions
    /// (excludes towns, hideouts, and non-combat hubs such as Kingsmarch, Menagerie, Delve Hub / Delve_Main's embedded
    /// Hub, Rogue Harbour, Sanctum Foyer, Monastery of the Keepers, and Aspirants' Plaza).</summary>
    public static bool IsCombatAreaForTemporaryMinions(ushort areaHash, string? areaId = null)
    {
        if (WaypointCatalog.Areas.IsTown(areaHash) || HideoutCatalog.ByArea(areaHash) is not null)
            return false;
        string? id = areaId ?? AreaTransitionCatalog.IdOf(areaHash);
        return id is not (WaypointCatalog.DelveHub or WaypointCatalog.MenagerieHub or WaypointCatalog.SanctumHub
            or WaypointCatalog.Kingsmarch or WaypointCatalog.HeistHub or WaypointCatalog.ChayulaHub
            or WaypointCatalog.LabyrinthPlaza);
    }

    /// <summary>Whether a living summoned minion is a temporary following minion eligible to carry across a combat
    /// area transition (PoE 3.28.0 Hotfix 4 / 3.29: temporary minions that follow the player persist between combat
    /// areas with remaining duration, excluding permanent minions, stationary/non-following minions such as ordinary
    /// Skeletons, SRS, and Mirror/Blink Arrow clones, auto-managed Harbingers, and Spectre child minions).</summary>
    public static bool IsCarryableTemporaryMinion(SummonCatalog.Definition? definition, GolemState.Golem fighter,
        double until, double now) =>
        definition is { Persistent: false, Follows: true }
        && definition.Family != ItemHarbingerFamily
        && definition.Id != "RaiseZombieAltY"
        && fighter.Monster is { Dead: false, Life: > 0, SummonerId: null }
        && double.IsFinite(until) && until > now;

    /// <summary>Captures eligible temporary following minions on departure from a combat area to another combat area,
    /// discarding buffs and stolen modifiers while preserving remaining duration.</summary>
    public static void CarryTemporarySummons(Player player, uint ticket)
    {
        if (player.Closed || player.PlayerLife == 0) return;
        foreach (var (old, entry) in CarriedTemporarySummons)
            if (DateTime.UtcNow - entry.At > TimeSpan.FromMinutes(5)) CarriedTemporarySummons.TryRemove(old, out _);
        if (InTown(player) || InDelveEmbeddedHub(player) || !IsCombatAreaForTemporaryMinions(player.Layout.Hash, player.Layout.Id))
            return;
        if (player.TransferredTo is (ushort destinationArea, _)
            && !IsCombatAreaForTemporaryMinions(destinationArea))
            return;
        var state = player.Summons;
        List<CarriedTemporarySummon>? carried = null;
        using (ProjectileMutation(player, advance: false, phase: "carry temporary summons"))
        {
            if (player.Closed || player.PlayerLife == 0 || state.Fighters.Count == 0) return;
            double now = AreaTime(player);
            foreach (var (id, fighter) in state.Fighters)
            {
                if (!state.Definitions.TryGetValue(id, out var definition)
                    || !state.Until.TryGetValue(id, out double until)
                    || !IsCarryableTemporaryMinion(definition, fighter, until, now))
                    continue;
                double remaining = until - now;
                if (remaining <= 0) continue;
                var gem = SupportedSkill(player, fighter.Source);
                uint? host = null;
                int? socket = null;
                if (gem.WornGrant is { } grant)
                {
                    host = grant.Host;
                    socket = grant.Socket;
                }
                else if (gem.SourceGem is not null)
                {
                    object sourceId = PlayerInventories.GemIdentity(gem.SourceGem);
                    var place = ItemsOf(player).SocketedGemPlaces().FirstOrDefault(p =>
                        ReferenceEquals(PlayerInventories.GemIdentity(p.Gem), sourceId));
                    if (place.ItemId != 0)
                    {
                        host = place.ItemId;
                        socket = place.Socket;
                    }
                }
                string variety = fighter.Monster.Variety?.Id ?? definition.Variety;
                (carried ??= []).Add(new(definition, fighter.Source, variety, SavedLifeFraction(fighter.Monster),
                    remaining, fighter.SummonedAt,
                    fighter.Equipment.Count > 0 ? new Dictionary<byte, Item>(fighter.Equipment) : null,
                    CaptureResources(fighter, now), host, socket,
                    fighter.RetainedSkillStats.Count > 0 ? new Dictionary<uint, int>(fighter.RetainedSkillStats) : null));
            }
        }
        if (carried is not { Count: > 0 }) return;
        carried.Sort((a, b) => a.SummonedAt.CompareTo(b.SummonedAt));
        CarriedTemporarySummons[ticket] = new(CharacterName(player), DateTime.UtcNow, [.. carried]);
    }

    static void DiscardCarriedTemporarySummons(uint ticket) => CarriedTemporarySummons.TryRemove(ticket, out _);

    static async Task RestoreCarriedTemporarySummons(Player player)
    {
        if (!CarriedTemporarySummons.TryGetValue(player.Ticket, out var entry)
            || entry.Character != CharacterName(player))
            return;
        if (!CarriedTemporarySummons.TryRemove(new KeyValuePair<uint, TemporarySummonTransfer>(player.Ticket, entry)))
            return;
        if (DateTime.UtcNow - entry.At > TimeSpan.FromMinutes(5)
            || InTown(player) || InDelveEmbeddedHub(player) || !IsCombatAreaForTemporaryMinions(player.Layout.Hash, player.Layout.Id))
            return;
        foreach (var carried in entry.Minions)
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0) break;
            ushort source = RestoredMinionSource(player, carried.Definition.Id, carried.Source, carried.Host, carried.Socket);
            if (source == 0) continue;
            int bodySize = Monsters.Find(carried.Variety) is { } v ? Math.Clamp(v.ObjectSize - 1, 0, 127) : 1;
            // Drop buffs (arrival: true, remaining != null suppresses Fresh Meat) and drop stolen mods/rarity.
            await SummonFighterCore(player, source, carried.Definition, NextToPlayer(player, bodySize),
                restoredVariety: carried.Variety, life: carried.Life, restoredEquipment: carried.Equipment,
                remaining: carried.RemainingSeconds, resources: carried.Resources,
                inheritedMods: null, rarity: MonsterRarity.Normal, retainedStats: carried.RetainedSkillStats,
                arrival: true);
        }
    }

    static async Task<bool> TryRestoreSummons(Player player, SummonedMinions state)
    {
        var guard = SummonRestoreGuards.GetOrCreateValue(state);
        if (guard.Restoring) return false;
        guard.Restoring = true;
        try
        {
            if (guard.NextIndex == 0)
            {
                var guardian = CharacterSaves.Load(CharacterName(player))?.ModuleData?.GetValueOrDefault(GuardianSaveKey);
                if (guardian is not null)
                    try { state.GuardianEquipment = JsonSerializer.Deserialize<Dictionary<byte, Item>>(guardian) ?? []; }
                    catch (JsonException) { state.GuardianEquipment = []; }
            }
            var saved = CharacterSaves.Load(CharacterName(player))?.ModuleData?.GetValueOrDefault(SummonSaveKey);
            SummonedMinions.Saved[] restore = [];
            if (saved is not null)
            {
                try { restore = JsonSerializer.Deserialize<SummonedMinions.Saved[]>(saved) ?? []; }
                catch (JsonException) { restore = []; }
            }
            bool transientAbort = false;
            for (int i = guard.NextIndex; i < restore.Length; i++)
            {
                if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0)
                { transientAbort = true; break; }
                var old = restore[i];
                if (SummonData.Find(old.Effect) is not { } definition || !definition.Persistent
                    && (definition.Id != "SummonSkeletons" || !PermanentSkeletonWarriors(definition, CharacterPlayerStats(player))))
                {
                    guard.NextIndex = i + 1;
                    continue;
                }
                ushort source = RestoredSummonSource(player, old);
                if (source == 0) { guard.NextIndex = i + 1; continue; }
                string restoredVariety = definition.Family == "Zombie" || definition.Id == "SummonSkeletons"
                    ? ResolveSummonCosmeticVariety(player, source, definition) ?? definition.Variety
                    : old.Variety;
                int bodySize = Monsters.Find(restoredVariety) is { } v ? Math.Clamp(v.ObjectSize - 1, 0, 127) : 1;
                uint restoredId = await SummonFighter(player, source, definition,
                    NextToPlayer(player, bodySize), restoredVariety: restoredVariety, life: old.Life, restoredEquipment: old.Equipment,
                    resources: old.Resources, legacyArrival: old.Resources is null && !old.RecoverOnArrival, arrival: true);
                if (restoredId == 0)
                {
                    if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0)
                    {
                        transientAbort = true;
                        break;
                    }
                    var check = SupportedSkill(player, source);
                    bool nonTransientDead = old.Resources is { Life: 0 }
                        || old.Resources is null && (!double.IsFinite(old.Life) || old.Life <= 0);
                    if (!nonTransientDead
                        && check.RequirementsMet && SkillsFor(player).EffectId(check.Effect) == definition.Id
                        && Monsters.Find(old.Variety) is { Supported: true }
                        && SummonLimit(player, definition, check) >= 1
                        && (definition.Family != "AnimatedGuardian" || old.Equipment is { Count: > 0 } || state.GuardianEquipment.Count > 0)
                        && GemSkillInstanceDisabled(player, check.Effect, source, triggered: true) is null
                        && ++guard.Retries < MaxMinionRestoreRetries)
                    {
                        transientAbort = true;
                        break;
                    }
                }
                guard.NextIndex = i + 1;
                guard.Retries = 0;
            }
            if (!transientAbort && CurrentGameWork && !player.Closed && !player.LeavingArea)
            {
                await RestoreCarriedTemporarySummons(player);
                if (CurrentGameWork && !player.Closed && !player.LeavingArea)
                    state.Restored = true;
            }
        }
        finally { guard.Restoring = false; }
        return state.Restored;
    }

    static bool PendingSpectreRecovery(GolemState.Golem fighter) =>
        fighter.Definition.Kind == "Spectre" && fighter.Monster.Dead && double.IsFinite(fighter.ReviveAt);

    public static async Task SummonsTick(Player player, double now)
    {
        if (!player.Connection.PlayerSent || !CurrentGameWork || player.Closed || player.LeavingArea
            || player.Frames.WaitingFirstFrame(player)) return;
        var state = player.Summons;
        EnsureSpectreBankLoaded(player);
        // Persistent summons are suppressed in Town; keep Restored = false so SaveSummons on leaving Town never wipes them.
        if (InTown(player))
        {
            DiscardCarriedTemporarySummons(player.Ticket);
            return;
        }
        await HitSummonsTick(player, now);
        await GuardianWeaponsTick(player);
        await SpectreChildrenTick(player);
        if (player.PlayerLife > 0 && state.LostPersistentOnDeath)
        {
            state.LostPersistentOnDeath = false;
            state.Restored = false;
            var resetGuard = SummonRestoreGuards.GetOrCreateValue(state);
            resetGuard.NextIndex = 0;
            resetGuard.Retries = 0;
        }
        if (!state.Restored && player.PlayerLife > 0 && !await TryRestoreSummons(player, state)) return;
        await SyncAnimatedGuardianPanel(player);
        if (state.Fighters.Count == 0 && state.HolyRegenerations.Count == 0)
        {
            if (HasPendingCorpsePactAura(player))
                using (ProjectileMutation(player))
                {
                    if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused) return;
                    CorpsePactAuraTickLocked(player, now);
                }
            return;
        }
        bool changed = false;
        var rescaled = new List<(GolemState.Golem Old, SummonCatalog.Definition Definition,
            Dictionary<byte, Item>? Equipment, string Variety, (int X, int Y) Aim)>();
        var reforming = new List<(GolemState.Golem Old, SummonCatalog.Definition Definition)>();
        using (ProjectileMutation(player))
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused) return;
            CorpsePactAuraTickLocked(player, now);
            if (state.VisibleHolyRegeneration is { } holy && now >= holy.Until)
                UpdateHolyRegenerationLocked(player, now);
            var playerStats = player.PlayerLife > 0 && now >= state.RefreshAt && state.Fighters.Count > 0
                ? CharacterPlayerStats(player) : null;
            if (playerStats is not null)
            {
                state.RefreshAt = now + .5;
                List<GolemState.Golem>? zombies = null;
                foreach (var fighter in state.Fighters.Values)
                    if (fighter.Definition.Kind == "Zombie" && !fighter.Monster.Dead && fighter.Monster.Life > 0)
                        (zombies ??= []).Add(fighter);
                if (zombies is { Count: > 0 })
                {
                    zombies.Sort(static (a, b) => b.SummonedAt.CompareTo(a.SummonedAt));
                    var newest = zombies[0];
                    if (SupportedSkill(player, newest.Source) is { RequirementsMet: true } skill)
                    {
                        int limit = SummonLimit(state.Definitions[newest.Id], skill.Stats, playerStats);
                        for (int i = limit; i < zombies.Count; i++)
                        {
                            RetireSummonWithDeathEffectsLocked(player, zombies[i], now);
                            changed = true;
                        }
                    }
                }
                changed |= RefreshSpectreLimitLocked(player, playerStats, now);
                changed |= RefreshSupportedSummonLimitsLocked(player, playerStats, now);
            }
            bool trackLoyalFew = playerStats is not null && GolemStat(playerStats, Stat.KeystoneAbyssGhastly) != 0;
            bool sharedSkeletonCapAll = playerStats is not null
                && GolemStat(playerStats, Stat.KeystoneAbyssGhastly) != 0;
            Dictionary<ushort, SupportedGem>? supportedCache = null;
            Dictionary<(string Kind, string Family, uint Variant, bool SpiritGuards), int>? poolCounts = null;
            int sharedSkeletonFalse = 0, sharedSkeletonTrue = 0;
            void RebuildPoolCounts()
            {
                poolCounts ??= [];
                poolCounts.Clear();
                sharedSkeletonFalse = 0;
                sharedSkeletonTrue = 0;
                foreach (var g in state.Fighters.Values)
                {
                    if (g.Monster.Dead) continue;
                    bool sg = SpiritGuardsAnimatedWeapon(g);
                    if (sharedSkeletonCapAll && g.Definition.Kind is "Skeleton" or "VaalSkeleton")
                    {
                        if (sg) sharedSkeletonTrue++; else sharedSkeletonFalse++;
                    }
                    else
                    {
                        var pool = SummonLimitPool(state.Definitions[g.Id]);
                        var pk = (g.Definition.Kind, pool.Family, pool.Variant, sg);
                        poolCounts[pk] = poolCounts.GetValueOrDefault(pk) + 1;
                    }
                }
            }
            void DecrementPoolCount(GolemState.Golem removed)
            {
                if (poolCounts is null || removed.Monster.Dead || removed.Definition.Kind == "Spectre") return;
                bool sg = SpiritGuardsAnimatedWeapon(removed);
                if (sharedSkeletonCapAll && removed.Definition.Kind is "Skeleton" or "VaalSkeleton")
                {
                    if (sg) sharedSkeletonTrue = Math.Max(0, sharedSkeletonTrue - 1);
                    else sharedSkeletonFalse = Math.Max(0, sharedSkeletonFalse - 1);
                }
                else if (state.Definitions.TryGetValue(removed.Id, out var rDef))
                {
                    var rp = SummonLimitPool(rDef);
                    var pk = (removed.Definition.Kind, rp.Family, rp.Variant, sg);
                    if (poolCounts.TryGetValue(pk, out int c)) poolCounts[pk] = Math.Max(0, c - 1);
                }
            }
            if (playerStats is not null)
            {
                supportedCache = [];
                RebuildPoolCounts();
            }
            (bool Zombie, bool Skeleton, bool Spectre)? loyalFew = null;
            using var planning = player.BeginPlanningBlockers(now);
            foreach (var fighter in state.Fighters.Values.ToArray())
            {
                if (!state.Until.TryGetValue(fighter.Id, out double until)) continue;
                if (player.PlayerLife == 0)
                {
                    if (state.Definitions.TryGetValue(fighter.Id, out var def) && def.Persistent
                        && double.IsPositiveInfinity(until))
                        state.LostPersistentOnDeath = true;
                    bool wasSpectre = fighter.Definition.Kind == "Spectre";
                    RemoveSummonLocked(player, fighter, now, dies: true);
                    if (wasSpectre && poolCounts is not null) RebuildPoolCounts();
                    loyalFew = null;
                    changed = true;
                    continue;
                }
                if (now >= until || !SpectreChildStillOwned(player, fighter))
                {
                    int beforeRem = state.Fighters.Count;
                    DecrementPoolCount(fighter);
                    if (now >= until && !fighter.Monster.Dead && fighter.Monster.Life > 0)
                    {
                        if (fighter.Definition.Kind == VolatileAnomalyFamily)
                            ReleaseVolatileAnomalyLocked(player, fighter, now);
                        else OwnedMinionDeathEffectsLocked(player, fighter, now);
                    }
                    // A Spectre child whose parent is gone dies where it stands too; only a Volatile Anomaly is removed at once.
                    RemoveSummonLocked(player, fighter, now, dies: fighter.Definition.Kind != VolatileAnomalyFamily);
                    if (poolCounts is not null
                        && (fighter.Definition.Kind == "Spectre"
                            || beforeRem - state.Fighters.Count != 1)) RebuildPoolCounts();
                    loyalFew = null; changed = true; continue;
                }
                if (fighter.Monster.Dead || fighter.Monster.Life == 0)
                {
                    if (double.IsFinite(fighter.ReviveAt))
                    {
                        if (now < fighter.ReviveAt)
                        {
                            if (playerStats is null || !PendingSpectreRecovery(fighter)
                                || SpectreRecoverySourceLocked(player, fighter) is { } pendingGem
                                    && SummonLimit(state.Definitions[fighter.Id], MergeSummonStats(pendingGem.Stats, fighter.RetainedSkillStats), playerStats) > 0)
                                continue;
                            int beforeDead = state.Fighters.Count;
                            DecrementPoolCount(fighter);
                            RemoveSummonLocked(player, fighter, now, dies: false);
                            if (poolCounts is not null
                                && (fighter.Definition.Kind == "Spectre"
                                    || beforeDead - state.Fighters.Count != 1)) RebuildPoolCounts();
                            loyalFew = null; changed = true; continue;
                        }
                        if (CanReformSpectreLocked(player, fighter, now))
                        {
                            reforming.Add((fighter, state.Definitions[fighter.Id]));
                            continue;
                        }
                    }
                    int beforeDead2 = state.Fighters.Count;
                    DecrementPoolCount(fighter);
                    RemoveSummonLocked(player, fighter, now, dies: true);
                    if (poolCounts is not null
                        && (fighter.Definition.Kind == "Spectre"
                            || beforeDead2 - state.Fighters.Count != 1)) RebuildPoolCounts();
                    loyalFew = null; changed = true; continue;
                }
                if (playerStats is null) { GolemStepLocked(player, fighter, now); continue; }
                if (state.Definitions[fighter.Id] is { Id: "SummonSkeletons", Persistent: true } definition
                    && !PermanentSkeletonWarriors(definition, playerStats))
                {
                    int beforePerm = state.Fighters.Count;
                    DecrementPoolCount(fighter);
                    RetireSummonWithDeathEffectsLocked(player, fighter, now);
                    if (poolCounts is not null && beforePerm - state.Fighters.Count != 1) RebuildPoolCounts();
                    loyalFew = null; changed = true; continue;
                }
                if (!supportedCache!.TryGetValue(fighter.Source, out var gem))
                {
                    gem = SupportedSkill(player, fighter.Source);
                    supportedCache[fighter.Source] = gem;
                }
                if (fighter.Definition.Kind == "Phantasm") gem = PhantasmGem(player, gem);
                if (fighter.Definition.Kind == LivingLightningFamily)
                {
                    if (LivingLightningDefinition(player, gem) is null)
                    {
                        int beforeLl = state.Fighters.Count;
                        DecrementPoolCount(fighter);
                        RetireSummonWithDeathEffectsLocked(player, fighter, now);
                        if (poolCounts is not null && beforeLl - state.Fighters.Count != 1) RebuildPoolCounts();
                        loyalFew = null; changed = true; continue;
                    }
                    gem = LivingLightningGem(player, gem);
                }
                if (fighter.Definition.Kind == "Phantasm" && GolemStat(gem.Stats, Stat.BaseNumberOfSupportGhostsAllowed) <= 0)
                {
                    int beforePh = state.Fighters.Count;
                    DecrementPoolCount(fighter);
                    RetireSummonWithDeathEffectsLocked(player, fighter, now);
                    if (poolCounts is not null && beforePh - state.Fighters.Count != 1) RebuildPoolCounts();
                    loyalFew = null; changed = true; continue;
                }
                if (fighter.SourceIdentity is not null && (fighter.Definition.Kind == "Phantasm" || SentinelNativeType(fighter.Definition.Kind) != 0)
                    && (gem.SourceGem is null || !ReferenceEquals(fighter.SourceIdentity, PlayerInventories.GemIdentity(gem.SourceGem)))
                    || SkillsFor(player).EffectId(gem.Effect) != fighter.Definition.Id || !gem.RequirementsMet)
                {
                    int beforeRet = state.Fighters.Count;
                    DecrementPoolCount(fighter);
                    RetireSummonWithDeathEffectsLocked(player, fighter, now);
                    if (poolCounts is not null
                        && (fighter.Definition.Kind == "Spectre"
                            || beforeRet - state.Fighters.Count != 1)) RebuildPoolCounts();
                    loyalFew = null; changed = true; continue;
                }
                gem = gem with { Stats = MergeSummonStats(gem.Stats, fighter.RetainedSkillStats) };
                bool spiritGuards = SpiritGuardsAnimatedWeapon(fighter);
                var summon = state.Definitions[fighter.Id];
                var limitPool = SummonLimitPool(summon);
                int liveLimit = spiritGuards ? RangedAnimatedWeaponLimit(playerStats) : SummonLimit(player, summon, gem);
                bool sharedSkeletonCap = sharedSkeletonCapAll
                    && fighter.Definition.Kind is "Skeleton" or "VaalSkeleton";
                int currentPoolCount = sharedSkeletonCap
                    ? (spiritGuards ? sharedSkeletonTrue : sharedSkeletonFalse)
                    : poolCounts!.GetValueOrDefault((fighter.Definition.Kind, limitPool.Family, limitPool.Variant,
                        spiritGuards));
                if (liveLimit <= 0 || currentPoolCount > liveLimit)
                {
                    int beforeRetire = state.Fighters.Count;
                    DecrementPoolCount(fighter);
                    RetireSummonWithDeathEffectsLocked(player, fighter, now);
                    if (poolCounts is not null
                        && (fighter.Definition.Kind == "Spectre"
                            || beforeRetire - state.Fighters.Count != 1)) RebuildPoolCounts();
                    loyalFew = null; changed = true; continue;
                }
                int actorLevel = GolemStat(gem.Stats, fighter.Definition.Kind == "Spectre" ? Stat.RaisedSpectreLevel : Stat.BaseDisplayMinionActorLevel);
                if (actorLevel <= 0 && (fighter.Definition.Kind.StartsWith("Dominating", StringComparison.Ordinal) || fighter.Definition.Kind == "VaalDomination"))
                    actorLevel = SkillsFor(player).PlayerLevelReq(gem.Effect, gem.Level);
                if (actorLevel > 0 && actorLevel != fighter.Monster.Level)
                {
                    rescaled.Add((fighter, state.Definitions[fighter.Id],
                        fighter.Equipment.Count > 0 ? fighter.Equipment : null, fighter.Monster.Variety!.Id,
                        fighter.Monster.Walk.Position(now)));
                    continue;
                }
                fighter.Own = SummonOwnStats(player, fighter.Definition.Kind, gem);
                fighter.GemLevel = gem.Level; fighter.Quality = gem.Quality;
                ApplyMinionRadiantFaith(player, fighter, now);
                bool farrulModsChanged = ReconcileFarrulBeastSpectreModsLocked(player, fighter, playerStats);
                if (trackLoyalFew) loyalFew ??= LoyalFewPresenceFor(player, now);
                int fightersBeforeStep = state.Fighters.Count;
                bool wasDeadBeforeStep = fighter.Monster.Dead;
                RefreshGolemLocked(player, fighter, playerStats, now, loyalFew);
                if (farrulModsChanged) SyncFarrulSpectreOriginModsLocked(player, fighter);
                PresentPhantasmalMightLocked(player, fighter, playerStats, now);
                GolemStepLocked(player, fighter, now, playerStats, refreshed: !farrulModsChanged
                    && fighter.Definition.Kind != "Phantasm");
                if (poolCounts is not null
                    && (state.Fighters.Count != fightersBeforeStep
                        || fighter.Monster.Dead != wasDeadBeforeStep)) RebuildPoolCounts();
            }
        }
        foreach (var (old, definition) in reforming)
            if (await SummonFighterCore(player, old.Source, definition, old.Monster.Walk.Position(now),
                restoredVariety: old.Monster.Variety!.Id, inheritedMods: old.InheritedMods, reformingSpectre: old) != 0)
                changed = true;
        foreach (var (old, definition, equipment, variety, aim) in rescaled)
            if (await SummonFighter(player, old.Source, definition, aim,
                restoredVariety: variety, restoredEquipment: equipment, replacingOld: old) != 0)
                changed = true;
        if (HeldMinionSaveDue(player, golems: false)) changed = true;
        if (changed) SaveSummons(player);
    }

    // Cleanup can run after hit resolution, so registry membership alone is insufficient.
    static bool LivingSummonAt(Player player, GolemState.Golem summon, double now) =>
        !summon.Monster.Dead && summon.Monster.Life > 0 && player.Summons.Until.TryGetValue(summon.Id, out double until)
        && now < until && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(summon.Id), summon.Monster);

    static int LivingSummons(Player player, string family, double now)
    {
        int count = 0;
        foreach (var minion in player.Summons.Fighters.Values)
            if (minion.Definition.Kind == family && !minion.Monster.Dead && minion.Monster.Life > 0
                && player.Summons.Until.TryGetValue(minion.Id, out double until) && now < until)
                count++;
        return count;
    }

    static void ApplyZombieDamageBonus(Player player, Dictionary<uint, int> stats, double now)
    {
        if (GolemStat(stats, Stat.DamagePlusPctPerRaisedZombie) is not (int amount and not 0)) return;
        int live = LivingSummons(player, "Zombie", now);
        if (live > 0)
            stats[Stat.DamagePlusPct] = ActorScale.Saturate((long)GolemStat(stats, Stat.DamagePlusPct) + (long)amount * live);
    }

    static (int Minions, int Permanent, double EarliestExpiry) ActiveMinionCounts(Player player, double now,
        Dictionary<string, int>? byFamily = null)
    {
        // Include minions registered outside the summon and golem rosters exactly once.
        // A permanent minion has no duration.
        int minions = 0, permanent = 0;
        double earliestExpiry = double.PositiveInfinity;
        foreach (var (id, fighter) in player.Summons.Fighters)
            if (!fighter.Monster.Dead && fighter.Monster.Life > 0 && player.Summons.Until.TryGetValue(id, out double until) && now < until)
            {
                minions++;
                if (byFamily is not null)
                {
                    // MinionType shares the skeleton stat but assigns Animate Weapon of
                    // Ranged Arms a separate counter. Vaal minions also have a total.
                    string kind = fighter.Definition.Kind;
                    string family = kind switch
                    {
                        "VaalSkeleton" => "Skeleton",
                        "AnimatedWeapon" when fighter.Definition.Id == "AnimateWeaponAltY" => "RangedAnimatedWeapon",
                        _ => kind,
                    };
                    byFamily[family] = byFamily.GetValueOrDefault(family) + 1;
                    if (kind is "VaalSkeleton" or "VaalAbsolution" or "VaalDomination" or "VaalAnimatedWeapon")
                        byFamily["Vaal"] = byFamily.GetValueOrDefault("Vaal") + 1;
                }
                if (double.IsPositiveInfinity(until)) permanent++;
                else earliestExpiry = Math.Min(earliestExpiry, until);
            }
        foreach (var (id, fighter) in player.Reservations.Fighters)
            if (!fighter.Monster.Dead && fighter.Monster.Life > 0 && player.Reservations.Until.TryGetValue(id, out double until) && now < until)
            {
                minions++;
                if (byFamily is not null && fighter.Definition.Kind == "Purity")
                    byFamily["Purity"] = byFamily.GetValueOrDefault("Purity") + 1;
                if (double.IsPositiveInfinity(until)) permanent++;
                else earliestExpiry = Math.Min(earliestExpiry, until);
            }
        foreach (var golem in player.Golems.All.Values)
            if (!golem.Monster.Dead && golem.Monster.Life > 0) { minions++; permanent++; }
        foreach (var owned in player.Minions.All)
        {
            if ((!owned.RuleSummoned && !owned.SpiritChieftain && ElementalRelicNativeType(owned.Kind) is null)
                || owned.Monster.Dead || owned.Monster.Life == 0
                || player.Summons.Fighters.ContainsKey(owned.Id) || player.Golems.All.ContainsKey(owned.Id)
                || player.Reservations.Fighters.ContainsKey(owned.Id)
                || !player.Area.Monsters.TryGetValue(owned.Id, out var held) || !ReferenceEquals(held, owned.Monster)) continue;
            double until = owned.SpiritChieftain
                ? Math.Min(owned.Until, player.SpiritChieftains.Active(now)?.Until ?? now)
                : owned.Until;
            if (now >= until) continue;
            minions++;
            if (double.IsPositiveInfinity(until)) permanent++;
            else earliestExpiry = Math.Min(earliestExpiry, until);
        }
        if (player.Beasts.Active is { } beast && BeastBodyCurrent(player, beast))
        {
            minions++;
            permanent++;
            if (byFamily is not null) byFamily["Beast"] = 1;
        }
        // Manifested weapons have no duration and are owned by Rampage, not PlayerMinions.
        int dervishes = LivingDancingDervishes(player);
        if (byFamily is not null) byFamily["DancingDervish"] = dervishes;
        return (minions + dervishes, permanent + dervishes, earliestExpiry);
    }

    static void AddSummonCounts(Player player, StatMap stats)
    {
        // Use the same lifetime and life checks for the family rows and total.
        // An expired summon may remain registered until the next cleanup pass.
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var (minions, permanent, earliestExpiry) = ActiveMinionCounts(player, AreaTime(player), counts);
        if (double.IsFinite(earliestExpiry)) StatsChangeAt(earliestExpiry, () => AreaTime(player));
        foreach (var (kind, key) in SummonCountNames)
            stats[key] = counts.GetValueOrDefault(kind);
        stats[Stat.NumberOfDominatedMonsters] = counts.GetValueOrDefault("DominatingNormal")
            + counts.GetValueOrDefault("DominatingMagic") + counts.GetValueOrDefault("DominatingRare");
        stats[Stat.NumberOfActiveMinions] = minions;
        stats[Stat.NumberOfActivePermanentMinions] = permanent;
    }
    static readonly IReadOnlyDictionary<string, uint> SummonCountNames = new Dictionary<string, uint>
    {
        ["DominatingNormal"] = Stat.NumberOfDominatedNormalMonsters, ["DominatingMagic"] = Stat.NumberOfDominatedMagicMonsters,
        ["DominatingRare"] = Stat.NumberOfDominatedRareMonsters, ["VaalDomination"] = Stat.NumberOfDominatedVaalMonsters,
        ["Absolution"] = Stat.NumberOfActiveAbsolutionSentinels, ["VaalAbsolution"] = Stat.NumberOfActiveVaalAbsolutionSentinels,
        ["Phantasm"] = Stat.NumberOfActivePhantasms, ["Zombie"] = Stat.NumberOfActiveZombies, ["Spectre"] = Stat.NumberOfActiveSpectres,
        ["Skeleton"] = Stat.NumberOfActiveSkeletons, ["RagingSpirit"] = Stat.NumberOfActiveRagingSpirits, ["HolyRelic"] = Stat.NumberOfActiveRelics,
        ["Reaper"] = Stat.NumberOfActiveReapers, ["VaalAnimatedWeapon"] = Stat.NumberOfActiveVaalAnimatedWeapons,
        ["AnimatedWeapon"] = Stat.NumberOfActiveAnimatedWeapons, ["AnimatedGuardian"] = Stat.NumberOfActiveAnimatedArmour,
        ["HolyArmament"] = Stat.NumberOfActiveHolyStrikeAnimatedWeapons,
        ["Beast"] = Stat.NumberOfActiveBeastMinions,
        ["DancingDervish"] = Stat.NumberOfActiveManifestedUniqueWeapons,
        ["SpectralWolf"] = Stat.NumberOfActiveWolves, ["SpectralTiger"] = Stat.NumberOfActiveTigers,
        ["Spider"] = Stat.NumberOfActiveSpiderMinions, [SpectralSpiritFamily] = Stat.NumberOfActiveEssenceSpirits,
        [VoidSpawnFamily] = Stat.NumberOfActiveVoidSpawn, ["Purity"] = Stat.NumberOfActiveHeraldOfLightMinions,
        ["RangedAnimatedWeapon"] = Stat.NumberOfActiveRangedAnimatedWeapons, ["Vaal"] = Stat.NumberOfActiveMinionsFromVaalSkills,
    };
}
