using System.Collections.Concurrent;
using System.Text.Json;
using GameServer.Core.Accounts;
using AccountCharacter = GameServer.Core.Accounts.Character;
using GameServer.Core.Protocol.Instance;
using GameServer.Storage;

// Shared transaction boundary for a mod-prepared character build after the old session has saved.
public static class CharacterBuildImports
{
    public const int MaxJsonLength = 8 * 1024 * 1024;

    public static CharacterBuildImports.Prepared Validate(string text, AccountCharacter record)
    {
        if (text.Length > MaxJsonLength) throw new InvalidDataException("The external converter response is too large.");
        using var json = JsonDocument.Parse(text);
        var root = json.RootElement;
        if (root.GetProperty("Version").GetInt32() != 1)
            throw new InvalidDataException("Unsupported character build import version.");
        var converted = root.GetProperty("Record").Deserialize<AccountCharacter>()
            ?? throw new InvalidDataException("The import result does not contain a character.");
        var save = root.GetProperty("Save").Deserialize<CharacterSaves.Save>()
            ?? throw new InvalidDataException("The import result does not contain a save.");
        if (converted.Id != record.Id || converted.AccountId != record.AccountId || converted.Name != record.Name
            || converted.League != record.League || converted.Level is < 1 or > 100 || !Enum.IsDefined(converted.Class)
            || save.Inventories is null || save.Inventories.Keys.Any(r => !CharacterBuildImports.Replaced.Contains(r))
            || save.Inventories.Values.Any(v => v is null) || save.Inventories.Values.Sum(v => v.Count) > 1024)
            throw new InvalidDataException("Invalid character build import result.");
        foreach (var item in save.Inventories.Values.SelectMany(v => v))
            _ = CharacterSaves.FromSaved(item.Item, Program.Items).Payload();
        if (save.ActiveAuras is { Count: > 0 } activeAuras)
        {
            if (activeAuras.Count > 32)
                throw new InvalidDataException("The import contains too many active auras.");
            var seenFamilies = new HashSet<string>(StringComparer.Ordinal);
            foreach (string? id in activeAuras)
            {
                if (string.IsNullOrEmpty(id)
                    || !(StanceCatalog.IsSource(id) || (AuraCatalog.Supported(id) && !AuraCatalog.IsStance(id))))
                    throw new InvalidDataException($"Imported active aura '{id}' is not supported.");
                string family = StanceCatalog.IsSource(id) ? StanceCatalog.SourceFamily(id) : AuraCatalog.Family(id);
                if (family != "Spellslinger" && !seenFamilies.Add(family))
                    throw new InvalidDataException($"Imported build contains duplicate active aura '{id}'.");
            }
        }
        if (save.Stance is { } stance && stance is not (StanceCatalog.BloodSelection or StanceCatalog.SandSelection))
            throw new InvalidDataException($"Imported stance '{stance}' is invalid; expected 'Blood' or 'Sand'.");
        Program.GameLogicOrNull?.ValidateImportedBuild(converted, save);
        string summary = root.GetProperty("Summary").GetString() ?? "";
        string[] warnings = root.GetProperty("Warnings").Deserialize<string[]>() ?? [];
        if (summary.Length > 800 || warnings.Length > 100 || warnings.Any(w => w is null || w.Length > 800))
            throw new InvalidDataException("The import result description is too long.");
        return new(record.Id, record.AccountId, record.League, converted.Class, converted.Level, save, summary, warnings);
    }

    public sealed record Prepared(Guid CharacterId, Guid AccountId, string League, CharacterClass Class,
        int Level, CharacterSaves.Save Save, string Summary, string[] Warnings);

    public sealed class Session(TimeProvider? time = null)
    {
        readonly TimeProvider clock = time ?? TimeProvider.System;
        Prepared? pending;
        long preparedAt;
        public Prepared? Confirmed { get; private set; }
        public void Clear() { pending = null; Confirmed = null; }
        public void Stage(Prepared build) { Clear(); pending = build; preparedAt = clock.GetTimestamp(); }
        public Prepared? Confirm()
        {
            var build = pending;
            pending = null;
            return build is not null && clock.GetElapsedTime(preparedAt) < TimeSpan.FromMinutes(5) ? build : null;
        }
        public void Accept(Prepared build) => Confirmed = build;
        public bool HasPending => pending is not null;
    }

    public static readonly ConcurrentDictionary<Guid, byte> Applying = new();
    public static readonly byte[] Replaced = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 14, 15, 23, 102];
    public static bool IsApplying(Guid id) => Applying.ContainsKey(id);

    public static void Release(Player player)
    {
        if (player.Character.Id is { } id && player.BuildImport.Confirmed is not null) Applying.TryRemove(id, out _);
        player.BuildImport.Clear();
    }

    // Called after all old-session writers and leaving hooks, while the instance socket is still open.
    public static void Apply(Prepared plan)
    {
        string? replaced = null;
        Saves.Atomically(() =>
        {
            var accounts = new SqliteAccountStore(Saves.Db);
            var record = accounts.GetCharacter(plan.CharacterId) ?? throw new InvalidDataException("The character no longer exists.");
            if (record.AccountId != plan.AccountId || record.League != plan.League || record.HardcoreDeath is not null)
                throw new InvalidDataException("The character's owner, league, or state has changed.");
            var current = CharacterSaves.Load(record.Name) ?? new CharacterSaves.Save([]);
            var merged = Merge(current, plan.Save);
            Program.GameLogicOrNull?.ValidateImportedBuild(record with { Class = plan.Class, Level = plan.Level }, merged);
            Saves.Db.SetMeta($"character-build-backup/{record.Id:N}/{Guid.NewGuid():N}", JsonSerializer.Serialize(new { Record = record, Save = current }));
            CharacterSaves.Write(record.Name, merged);
            accounts.UpdateCharacter(record with { Class = plan.Class, Level = plan.Level });
            replaced = record.Name;
            CharacterSaves.ForgetExperience(record.Name);
            PlayerInventories.Invalidate(record.Name);
        });
        // A rollback leaves the old build and all its derived identities intact.
        CharacterEquipmentState.Replaced(replaced!);
    }

    public static CharacterSaves.Save Merge(CharacterSaves.Save current, CharacterSaves.Save build)
    {
        var inventories = current.Inventories.Where(kv => !Replaced.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        uint next = inventories.Values.SelectMany(v => v).Select(i => i.Id).DefaultIfEmpty(0u).Max();
        foreach (byte row in Replaced)
            if (build.Inventories.TryGetValue(row, out var items))
                inventories[row] = items.Select(i => i with { Id = checked(++next) }).ToList();
        return current with
        {
            Inventories = inventories, SkillBar = build.SkillBar, Experience = build.Experience, Passives = build.Passives,
            MasteryEffects = build.MasteryEffects, Tattoos = build.Tattoos, TattooKeystones = build.TattooKeystones,
            ExtraPassivePoints = build.ExtraPassivePoints, ClusterPassives = build.ClusterPassives, MainAscendancy = build.MainAscendancy,
            Descendancy = build.Descendancy, DescendancyNodes = build.DescendancyNodes,
            PantheonMajor = build.PantheonMajor, PantheonMinor = build.PantheonMinor,
            ActiveAuras = build.ActiveAuras is { Count: > 0 } ? [.. build.ActiveAuras] : null,
            PetrifiedBlood = null,
            Stance = build.Stance is StanceCatalog.BloodSelection or StanceCatalog.SandSelection ? build.Stance : null,
            ModuleData = MergeModuleData(current.ModuleData, build.ModuleData),
            Life = null, Mana = null, VitalsOwner = null, Tutorial = null, StartWeapon = null,
            AttackInPlaceSlots = null, SkillBarMask52 = null,
        };
    }

    static Dictionary<string, string>? MergeModuleData(Dictionary<string, string>? current, Dictionary<string, string>? incoming)
    {
        var next = (current ?? []).Where(kv => kv.Key != "Game.Golems").ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (var pair in incoming ?? []) if (pair.Key != "Game.Golems") next[pair.Key] = pair.Value;
        return next.Count == 0 ? null : next;
    }

}
