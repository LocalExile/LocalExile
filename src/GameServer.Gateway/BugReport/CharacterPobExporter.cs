using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using GameServer.Core;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;

/// <summary>Compact character snapshot used to build a Path of Building share code.</summary>
public sealed record PobCharacterSnapshot(
    int Level,
    CharacterClass Class,
    string AscendancyName,
    IReadOnlyList<ushort> PassiveNodeIds,
    IReadOnlyDictionary<ushort, ushort> MasteryEffects,
    IReadOnlyList<PobEquippedItem> Items,
    IReadOnlyList<PobSkillGroup> SkillGroups);

/// <summary>One equipped item or flask for Path of Building XML export.</summary>
public sealed record PobEquippedItem(
    string SlotName,
    ItemRarity Rarity,
    string Name,
    string BaseName,
    int ItemLevel,
    int Quality,
    string SocketsText,
    bool Corrupted,
    bool Mirrored,
    bool Synthesised,
    ItemInfluence Influences,
    IReadOnlyList<string> ImplicitMods,
    IReadOnlyList<string> ExplicitMods);

/// <summary>One socketed skill group (linked gems inside an equipped slot) for PoB XML export.</summary>
public sealed record PobSkillGroup(
    string SlotName,
    IReadOnlyList<PobGem> Gems);

/// <summary>One socketed gem entry in a PoB skill group.</summary>
public sealed record PobGem(
    string Name,
    int Level,
    int Quality,
    bool Enabled = true);

/// <summary>Exports a live character or snapshot into a Path of Building share code.</summary>
public interface ICharacterPobExporter
{
    string Export(Player player, int maxLength = BugReportOptions.DefaultMaxPobLength);
    string Export(PobCharacterSnapshot snapshot, int maxLength = BugReportOptions.DefaultMaxPobLength);
}

/// <summary>
/// Exports live <see cref="Player"/> state (class, ascendancy, level, allocated passive nodes,
/// equipped items and mods, socketed gems, flasks) into a valid zlib + URL-safe base64 Path of Building
/// share code safely bounded under <c>24,000</c> characters.
/// </summary>
public sealed class CharacterPobExporter : ICharacterPobExporter
{
    public const string DefaultTreeVersion = "3_29";
    public const int MaxDecodedXmlBytes = 512 * 1024;

    static readonly (byte Row, string SlotName)[] EquipmentSlots =
    [
        (PlayerInventories.Weapon1, "Weapon 1"),
        (PlayerInventories.Offhand1, "Weapon 2"),
        (PlayerInventories.Weapon2, "Weapon 1 Swap"),
        (PlayerInventories.Offhand2, "Weapon 2 Swap"),
        (PlayerInventories.Helmet, "Helmet"),
        (PlayerInventories.BodyArmour, "Body Armour"),
        (PlayerInventories.Gloves, "Gloves"),
        (PlayerInventories.Boots, "Boots"),
        (PlayerInventories.Amulet, "Amulet"),
        (PlayerInventories.Ring1, "Ring 1"),
        (PlayerInventories.Ring2, "Ring 2"),
        (PlayerInventories.Ring3, "Ring 3"),
        (PlayerInventories.Belt, "Belt"),
    ];

    public string Export(Player player, int maxLength = BugReportOptions.DefaultMaxPobLength)
    {
        ArgumentNullException.ThrowIfNull(player);
        var snapshot = CaptureSnapshot(player);
        return Export(snapshot, maxLength);
    }

    public string Export(PobCharacterSnapshot snapshot, int maxLength = BugReportOptions.DefaultMaxPobLength)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        int cap = Math.Max(256, maxLength);

        // Progressive fallback so the returned PoB string is always valid XML and <= cap.
        string code = EncodeXml(BuildXml(snapshot, true, true, true, true));
        if (code.Length <= cap) return code;

        code = EncodeXml(BuildXml(snapshot, false, false, true, true));
        if (code.Length <= cap) return code;

        code = EncodeXml(BuildXml(snapshot, false, false, false, true));
        if (code.Length <= cap) return code;

        code = EncodeXml(BuildXml(snapshot, false, false, false, false));
        if (code.Length <= cap) return code;

        return EncodeXml(BuildMinimalXml(snapshot));
    }

    /// <summary>Captures a pure-data snapshot from a live <see cref="Player"/>.</summary>
    public static PobCharacterSnapshot CaptureSnapshot(
        Player player,
        ItemCatalog? items = null,
        PlayerInventories? inventories = null)
    {
        var ch = player.Character;
        int level = Math.Clamp(player.Pools.Level > 0 ? player.Pools.Level : 1, 1, 100);
        CharacterClass cls = ResolveClass(ch.ClassRow);
        string ascendancy = ch.MainAscendancy.Selection?.Id ?? "None";
        if (string.IsNullOrWhiteSpace(ascendancy)) ascendancy = "None";

        var nodeSet = new SortedSet<ushort>();
        foreach (ushort n in ch.Passives) nodeSet.Add(n);
        foreach (ushort n in ch.MainAscendancy.Allocated) nodeSet.Add(n);
        foreach (ushort n in ch.ClusterPassives) nodeSet.Add(n);
        foreach (ushort n in ch.DescendancyNodes) nodeSet.Add(n);

        var masteries = new Dictionary<ushort, ushort>(ch.MasteryEffects);
        var catalog = items ?? Program.Items;
        var inv = inventories;
        if (inv is null && catalog is not null && !string.IsNullOrEmpty(ch.Name))
            inv = PlayerInventories.For(ch.Name, catalog);

        var exportedItems = new List<PobEquippedItem>();
        var skillGroups = new List<PobSkillGroup>();

        if (inv is not null)
        {
            foreach (var (row, slotName) in EquipmentSlots)
            {
                var equipped = inv.Items(row).FirstOrDefault();
                if (equipped is null) continue;
                exportedItems.Add(ConvertItem(slotName, equipped.Item, catalog));
                CollectSkillGroups(slotName, equipped.Item, catalog, skillGroups);
            }

            foreach (var flask in inv.Items(PlayerInventories.Flask).OrderBy(f => f.X))
            {
                int flaskIndex = Math.Clamp(flask.X + 1, 1, 5);
                exportedItems.Add(ConvertItem($"Flask {flaskIndex}", flask.Item, catalog));
            }
        }

        return new PobCharacterSnapshot(
            Level: level,
            Class: cls,
            AscendancyName: ascendancy,
            PassiveNodeIds: [.. nodeSet],
            MasteryEffects: masteries,
            Items: exportedItems,
            SkillGroups: skillGroups);
    }

    /// <summary>Encodes UTF-8 XML using zlib (RFC 1950) + URL-safe base64 without padding.</summary>
    public static string EncodeXml(string xml)
    {
        byte[] raw = Encoding.UTF8.GetBytes(xml);
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(raw, 0, raw.Length);
        return Convert.ToBase64String(output.ToArray())
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    /// <summary>Decodes a Path of Building share code back into its UTF-8 XML string.</summary>
    public static string Decode(string pobCode)
    {
        if (string.IsNullOrWhiteSpace(pobCode))
            throw new FormatException("PoB code is empty.");
        string b64 = pobCode.Trim().Replace('-', '+').Replace('_', '/');
        int mod = b64.Length % 4;
        if (mod == 2) b64 += "==";
        else if (mod == 3) b64 += "=";
        else if (mod == 1) throw new FormatException("Invalid base64url length.");

        byte[] compressed = Convert.FromBase64String(b64);
        using var input = new MemoryStream(compressed);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        byte[] chunk = new byte[8192];
        int total = 0;
        while (true)
        {
            int toRead = Math.Min(chunk.Length, MaxDecodedXmlBytes - total + 1);
            int read = zlib.Read(chunk, 0, toRead);
            if (read == 0) break;
            total += read;
            if (total > MaxDecodedXmlBytes)
                throw new InvalidDataException(
                    $"Decoded PoB XML exceeds maximum size of {MaxDecodedXmlBytes} bytes.");
            output.Write(chunk, 0, read);
        }
        return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
    }

    static string BuildXml(
        PobCharacterSnapshot snapshot,
        bool includeMods,
        bool includeSwaps,
        bool includeItems,
        bool includeSkills)
    {
        int classId = (int)snapshot.Class;
        string className = snapshot.Class.ToString();
        string ascName = string.IsNullOrWhiteSpace(snapshot.AscendancyName) ? "None" : snapshot.AscendancyName;

        var buildEl = new XElement("Build",
            new XAttribute("level", snapshot.Level.ToString(CultureInfo.InvariantCulture)),
            new XAttribute("targetVersion", "3_0"),
            new XAttribute("className", className),
            new XAttribute("ascendClassName", ascName),
            new XAttribute("mainSocketGroup", "1"));

        string nodesCsv = string.Join(',', snapshot.PassiveNodeIds);
        var specEl = new XElement("Spec",
            new XAttribute("title", "LocalExile"),
            new XAttribute("treeVersion", DefaultTreeVersion),
            new XAttribute("classId", classId.ToString(CultureInfo.InvariantCulture)),
            new XAttribute("ascendClassId", "0"),
            new XAttribute("nodes", nodesCsv));

        if (snapshot.MasteryEffects.Count > 0)
        {
            string masteries = string.Join(',', snapshot.MasteryEffects
                .OrderBy(kv => kv.Key)
                .Select(kv => $"{{{kv.Key},{kv.Value}}}"));
            specEl.Add(new XAttribute("masteryEffects", masteries));
        }

        var treeEl = new XElement("Tree",
            new XAttribute("activeSpec", "1"),
            specEl);

        var itemsEl = new XElement("Items", new XAttribute("activeItemSet", "1"));
        var itemSetEl = new XElement("ItemSet", new XAttribute("id", "1"));

        if (includeItems)
        {
            int nextId = 1;
            foreach (var item in snapshot.Items)
            {
                if (!includeSwaps && item.SlotName.Contains("Swap", StringComparison.Ordinal))
                    continue;
                int id = nextId++;
                itemsEl.Add(new XElement("Item",
                    new XAttribute("id", id.ToString(CultureInfo.InvariantCulture)),
                    FormatPobItemText(item, includeMods)));
                itemSetEl.Add(new XElement("Slot",
                    new XAttribute("name", item.SlotName),
                    new XAttribute("itemId", id.ToString(CultureInfo.InvariantCulture))));
            }
        }
        itemsEl.Add(itemSetEl);

        var skillSetEl = new XElement("SkillSet", new XAttribute("id", "1"));
        if (includeSkills)
        {
            foreach (var group in snapshot.SkillGroups)
            {
                if (group.Gems.Count == 0) continue;
                if (!includeSwaps && group.SlotName.Contains("Swap", StringComparison.Ordinal))
                    continue;
                var skillEl = new XElement("Skill",
                    new XAttribute("slot", group.SlotName),
                    new XAttribute("enabled", "true"));
                foreach (var gem in group.Gems)
                {
                    skillEl.Add(new XElement("Gem",
                        new XAttribute("nameSpec", gem.Name),
                        new XAttribute("level", Math.Max(1, gem.Level).ToString(CultureInfo.InvariantCulture)),
                        new XAttribute("quality", Math.Max(0, gem.Quality).ToString(CultureInfo.InvariantCulture)),
                        new XAttribute("enabled", gem.Enabled ? "true" : "false")));
                }
                skillSetEl.Add(skillEl);
            }
        }

        var skillsEl = new XElement("Skills",
            new XAttribute("activeSkillSet", "1"),
            skillSetEl);

        var doc = new XDocument(
            new XDeclaration("1.0", "UTF-8", null),
            new XElement("PathOfBuilding", buildEl, treeEl, itemsEl, skillsEl));

        return doc.ToString(SaveOptions.DisableFormatting);
    }

    static string BuildMinimalXml(PobCharacterSnapshot snapshot)
    {
        string ascName = string.IsNullOrWhiteSpace(snapshot.AscendancyName) ? "None" : snapshot.AscendancyName;
        var doc = new XDocument(
            new XDeclaration("1.0", "UTF-8", null),
            new XElement("PathOfBuilding",
                new XElement("Build",
                    new XAttribute("level", snapshot.Level.ToString(CultureInfo.InvariantCulture)),
                    new XAttribute("className", snapshot.Class.ToString()),
                    new XAttribute("ascendClassName", ascName)),
                new XElement("Tree", new XAttribute("activeSpec", "1"),
                    new XElement("Spec",
                        new XAttribute("treeVersion", DefaultTreeVersion),
                        new XAttribute("nodes", ""))),
                new XElement("Items", new XAttribute("activeItemSet", "1")),
                new XElement("Skills", new XAttribute("activeSkillSet", "1"))));
        return doc.ToString(SaveOptions.DisableFormatting);
    }

    static string FormatPobItemText(PobEquippedItem item, bool includeMods)
    {
        var sb = new StringBuilder();
        sb.Append('\n');
        sb.Append("Rarity: ").Append(item.Rarity.ToString().ToUpperInvariant()).Append('\n');
        if (!string.IsNullOrWhiteSpace(item.Name)
            && !string.Equals(item.Name, item.BaseName, StringComparison.Ordinal))
            sb.Append(item.Name).Append('\n');
        sb.Append(item.BaseName).Append('\n');
        if (item.Quality > 0)
            sb.Append("Quality: ").Append(item.Quality).Append('\n');
        if (!string.IsNullOrEmpty(item.SocketsText))
            sb.Append("Sockets: ").Append(item.SocketsText).Append('\n');
        if (item.ItemLevel > 0)
            sb.Append("Item Level: ").Append(item.ItemLevel).Append('\n');
        AppendInfluenceLines(sb, item.Influences);

        if (includeMods)
        {
            sb.Append("Implicits: ").Append(item.ImplicitMods.Count).Append('\n');
            foreach (string mod in item.ImplicitMods) sb.Append(mod).Append('\n');
            foreach (string mod in item.ExplicitMods) sb.Append(mod).Append('\n');
        }
        else
        {
            sb.Append("Implicits: 0\n");
        }

        if (item.Synthesised) sb.Append("Synthesised Item\n");
        if (item.Mirrored) sb.Append("Mirrored\n");
        if (item.Corrupted) sb.Append("Corrupted\n");
        return sb.ToString();
    }

    static void AppendInfluenceLines(StringBuilder sb, ItemInfluence influences)
    {
        if (influences == ItemInfluence.None) return;
        if (influences.HasFlag(ItemInfluence.Shaper)) sb.Append("Shaper Item\n");
        if (influences.HasFlag(ItemInfluence.Elder)) sb.Append("Elder Item\n");
        if (influences.HasFlag(ItemInfluence.Crusader)) sb.Append("Crusader Item\n");
        if (influences.HasFlag(ItemInfluence.Redeemer)) sb.Append("Redeemer Item\n");
        if (influences.HasFlag(ItemInfluence.Hunter)) sb.Append("Hunter Item\n");
        if (influences.HasFlag(ItemInfluence.Warlord)) sb.Append("Warlord Item\n");
    }

    static PobEquippedItem ConvertItem(string slotName, Item item, ItemCatalog? catalog)
    {
        string baseName = catalog?.ByHash(item.TypeHash)?.Name ?? $"Base#0x{item.TypeHash:x8}";
        string name = !string.IsNullOrWhiteSpace(item.CustomName) ? item.CustomName : baseName;
        string sockets = FormatSockets(item);

        var implicits = new List<string>();
        var explicits = new List<string>();
        var mods = catalog?.Mods;
        foreach (var mod in item.Mods)
        {
            if (mod.Section == ModSection.Hidden) continue;
            string line = DescribeMod(mod, mods);
            if (mod.Section is ModSection.Implicit or ModSection.Enchant)
                implicits.Add(line);
            else
                explicits.Add(line);
        }

        return new PobEquippedItem(
            SlotName: slotName,
            Rarity: item.Rarity,
            Name: name,
            BaseName: baseName,
            ItemLevel: item.ItemLevel,
            Quality: item.Quality,
            SocketsText: sockets,
            Corrupted: item.Corrupted,
            Mirrored: item.Mirrored,
            Synthesised: item.Synthesised,
            Influences: item.Influences,
            ImplicitMods: implicits,
            ExplicitMods: explicits);
    }

    internal static string DescribeMod(ItemMod mod, ModCatalog? catalog)
    {
        if (catalog?.ByHash(mod.Hash) is { } def)
        {
            if (def.Stats.Count == 0) return def.Id;
            return string.Join(", ", def.Stats.Select((s, i) =>
                string.Create(CultureInfo.InvariantCulture,
                    $"{s.Id} {(i < mod.Values.Count ? mod.Values[i] : 0)}")));
        }
        string vals = string.Join(',', mod.Values.Select(v => v.ToString(CultureInfo.InvariantCulture)));
        return string.Create(CultureInfo.InvariantCulture, $"mod_0x{mod.Hash:x4}({vals})");
    }

    static string FormatSockets(Item item)
    {
        if (item.Sockets.Count == 0) return "";
        var sb = new StringBuilder();
        var links = item.Links;
        if (links is { Count: > 0 })
        {
            int idx = 0;
            foreach (byte groupSize in links)
            {
                if (idx >= item.Sockets.Count) break;
                if (sb.Length > 0) sb.Append(' ');
                for (int j = 0; j < groupSize && idx < item.Sockets.Count; j++, idx++)
                {
                    if (j > 0) sb.Append('-');
                    sb.Append(SocketLetter(item.Sockets[idx].Colour));
                }
            }
            for (; idx < item.Sockets.Count; idx++)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(SocketLetter(item.Sockets[idx].Colour));
            }
        }
        else
        {
            for (int i = 0; i < item.Sockets.Count; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(SocketLetter(item.Sockets[i].Colour));
            }
        }
        return sb.ToString();
    }

    static char SocketLetter(SocketColour colour) => colour switch
    {
        SocketColour.Red => 'R',
        SocketColour.Green => 'G',
        SocketColour.Blue => 'B',
        SocketColour.White => 'W',
        SocketColour.Abyss => 'A',
        SocketColour.Delve => 'D',
        _ => 'W',
    };

    static void CollectSkillGroups(
        string slotName,
        Item item,
        ItemCatalog? catalog,
        List<PobSkillGroup> groups)
    {
        if (item.Sockets.Count == 0) return;

        var links = item.Links;
        if (links is { Count: > 0 })
        {
            int idx = 0;
            foreach (byte groupSize in links)
            {
                var gems = new List<PobGem>();
                for (int j = 0; j < groupSize && idx < item.Sockets.Count; j++, idx++)
                    if (item.Sockets[idx].Gem is { } gem)
                        gems.Add(ConvertGem(gem, catalog));
                if (gems.Count > 0) groups.Add(new PobSkillGroup(slotName, gems));
            }
            for (; idx < item.Sockets.Count; idx++)
                if (item.Sockets[idx].Gem is { } gem)
                    groups.Add(new PobSkillGroup(slotName, [ConvertGem(gem, catalog)]));
        }
        else
        {
            foreach (var socket in item.Sockets)
                if (socket.Gem is { } gem)
                    groups.Add(new PobSkillGroup(slotName, [ConvertGem(gem, catalog)]));
        }
    }

    static PobGem ConvertGem(Item gem, ItemCatalog? catalog)
    {
        string name = catalog?.ByHash(gem.TypeHash)?.Name ?? $"Gem#0x{gem.TypeHash:x8}";
        int level = catalog?.GemLevel(gem) ?? 1;
        return new PobGem(name, Math.Max(1, level), gem.Quality, Enabled: true);
    }

    internal static CharacterClass ResolveClass(int classRow)
    {
        if (ClientTables.Has("Characters"))
        {
            var table = ClientTables.Table("Characters");
            if (classRow >= 0 && classRow < table.Count)
            {
                int integerId = table[classRow].Int("IntegerId");
                if (Enum.IsDefined(typeof(CharacterClass), integerId))
                    return (CharacterClass)integerId;
            }
        }
        return classRow switch
        {
            0 => CharacterClass.Marauder,
            1 => CharacterClass.Witch,
            2 => CharacterClass.Scion,
            3 => CharacterClass.Ranger,
            4 => CharacterClass.Duelist,
            5 => CharacterClass.Shadow,
            6 => CharacterClass.Templar,
            _ => CharacterClass.Witch,
        };
    }
}
