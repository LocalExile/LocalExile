using System.Collections.Immutable;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core;
using GameServer.Modding;
using DamageConversion = GameServer.Core.World.DamageConversion;

/// <summary>
/// Buffs a passive applies (Agents/docs/protocol/11-skills.md §10e): PassiveSkills.dat <c>PassiveSkillBuffs</c> →
/// BuffTemplates → BuffDefinitions. Ruthless reads <c>BuffsHardmode</c> only for a row with HasHardmodeAlternate, as
/// PassiveTree does for the stats: every other row's BuffsHardmode is either a copy or empty (Elemental Valiance,
/// Unwavering Crusade, Heartstopper). A template's <c>Buff_StatValues</c> are the values of its definition's
/// <c>GrantedStats</c>, in order (Stats row + 1 is the client key); <c>AuraRadius</c> is the "nearby" radius in cells
/// (60: 6 m; 0 is a buff on the player himself); <c>__col4</c> lists who gets it, read as 1 the player, 2 allies,
/// 3 enemies (every Augury of Penitence, Occultist and Saboteur enemy aura has [3]; not confirmed in the client).
/// One table, three views, each limited to the templates whose stats have a consumer:
/// <list type="bullet">
/// <item>enemy auras (<see cref="EnemyAurasFor"/>, Game.EnemyAuraActs): Overwhelm's crit multiplier,
/// a module's own (<see cref="Apply"/>) and the <c>SaboteurBlind</c> blind (Born in the Shadows: a
/// stat-less generic_buff_aura, shown on monsters as BuffDefinitions <c>blinded</c>). Game.EnemyDebuffsTick puts
/// them on every living hostile monster within their radius of the living player; hits read them.</item>
/// <item>player-and-ally auras (<see cref="AllyAurasFor"/>): the relic trigger (Program.TriggerElementalRelicLocked).</item>
/// <item>self buffs (<see cref="SelfBuffsFor"/>): permanent and unconditional (AuraRadius 0); their stats join the
/// passives' sum (CharacterStatSources) and the buff is published on the player (<see cref="Presentation"/>). The other
/// radius-0 templates carry their own timing or condition (Trickster's alternating damage taken, Occultist's wither
/// pulse, Chieftain's while stationary) and are not applied.</item>
/// </list>
/// </summary>
public static class PassiveBuffAuras
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadGameData()
    {
        normal = Load("data", ruthless: false);
        ruthlessAuras = Load("data", ruthless: true);
    }

    /// <summary>A passive's buff: its BuffTemplates row and Id, BuffDefinitions row, radius (cells, 0 on the player),
    /// whom it affects (<c>__col4</c>) and its stats.</summary>
    public sealed record Aura(int Row, string Template, ushort Definition, int Radius, IReadOnlyList<int> Targets,
        IReadOnlyList<(uint Key, int Value)> Stats)
    {
        public ushort BuffRow => Definition;
        public bool Enemies => Targets.Contains(EnemiesTarget);
        public bool AffectsPlayerAndAllies => Targets.Contains(PlayerTarget) && Targets.Contains(AlliesTarget);
    }

    const int PlayerTarget = 1, AlliesTarget = 2, EnemiesTarget = 3;

    // Enemy auras applied by name: their stats have consumers (Game.EnemyAuraActs).
    static readonly HashSet<string> EnemyAuraTemplates =
    [
        "SlayerCritMultiplier", // Slayer Overwhelm: 1343 slayer_crit_multi_aura, -30 to their crits on the player
    ];

    // The templates of a module's own nodes (Apply), once per Apply: an owner's unload takes away only its own.
    static ImmutableList<string> moduleTemplates = [];

    /// <summary>Has the server apply this BuffTemplates row of a module's own nodes until the module unloads. With a radius
    /// it is an enemy aura, and its stats must be ones the game's rules read on a monster (elemental_damage_taken_+%,
    /// MonsterTakesMitigated; a conversion of its hits, Game.EnemyAuraConversionLocked). With radius 0 it is a permanent,
    /// unconditional buff on the player: its stats join the passives' sum and the buff is shown.</summary>
    public static IDisposable Apply(IModuleLifetime owner, string template)
    {
        ImmutableInterlocked.Update(ref moduleTemplates, list => list.Add(template));
        SourceRevisionClock.Bump();
        return owner.Own(new Applied(template));
    }

    sealed class Applied(string template) : IDisposable
    {
        public void Dispose()
        {
            ImmutableInterlocked.Update(ref moduleTemplates, list => list.Remove(template));
            SourceRevisionClock.Bump();
        }
    }

    /// <summary>The passive blind aura: every enemy in it is Blinded (Game.Blinded).</summary>
    public const string BlindTemplate = "SaboteurBlind";

    // On the player and his allies within the radius.
    static readonly HashSet<string> AllyAuraTemplates =
    [
        // Paladin Elemental Valiance and the Guardian's Unwavering Crusade: 2258 trigger_allied_guardian_relic_on_kill
        "GuardianAlliesSpawnRelicsForYouOnKill",
    ];

    static Dictionary<ushort, Aura[]> normal = default!;
    static Dictionary<ushort, Aura[]> ruthlessAuras = default!;

    /// <summary>Zero-allocation check for whether any node in <paramref name="nodes"/> grants a passive buff.</summary>
    public static bool AnyFor(IReadOnlyList<ushort> nodes, bool ruthless = false)
    {
        if (nodes.Count == 0) return false;
        var map = ruthless ? ruthlessAuras : normal;
        for (int i = 0; i < nodes.Count; i++)
            if (map.ContainsKey(nodes[i])) return true;
        return false;
    }

    /// <summary>Zero-allocation check for whether any node in <paramref name="nodes"/> grants a passive buff.</summary>
    public static bool AnyFor(HashSet<ushort> nodes, bool ruthless = false)
    {
        if (nodes.Count == 0) return false;
        var map = ruthless ? ruthlessAuras : normal;
        foreach (ushort node in nodes)
            if (map.ContainsKey(node)) return true;
        return false;
    }

    /// <summary>Every buff of these node sets (PassiveSkillGraphIds), one per template, with zero allocation when none match.</summary>
    public static IReadOnlyList<Aura> For(IReadOnlyList<ushort> passives, IReadOnlyList<ushort> ascendancy,
        HashSet<ushort> descendancy, IReadOnlyList<ushort>? extra = null, bool ruthless = false)
    {
        var map = ruthless ? ruthlessAuras : normal;
        List<Aura>? found = null;
        HashSet<string>? seen = null;
        void AddNode(ushort node)
        {
            if (!map.TryGetValue(node, out var auras)) return;
            for (int j = 0; j < auras.Length; j++)
                if ((seen ??= []).Add(auras[j].Template)) (found ??= []).Add(auras[j]);
        }
        for (int i = 0; i < passives.Count; i++) AddNode(passives[i]);
        for (int i = 0; i < ascendancy.Count; i++) AddNode(ascendancy[i]);
        if (descendancy.Count > 0) foreach (ushort node in descendancy) AddNode(node);
        if (extra is { Count: > 0 })
            for (int i = 0; i < extra.Count; i++) AddNode(extra[i]);
        return found is null ? [] : found;
    }

    /// <summary>Every buff of these nodes (PassiveSkillGraphIds), one per template however many nodes grant it.</summary>
    public static IReadOnlyList<Aura> For(IEnumerable<ushort> nodes, bool ruthless = false)
    {
        if (nodes is ICollection<ushort> { Count: 0 }) return [];
        using var e = nodes.GetEnumerator();
        if (!e.MoveNext()) return [];
        var map = ruthless ? ruthlessAuras : normal;
        List<Aura>? found = null;
        HashSet<string>? seen = null;
        do
        {
            if (!map.TryGetValue(e.Current, out var auras)) continue;
            foreach (var aura in auras)
                if ((seen ??= []).Add(aura.Template)) (found ??= []).Add(aura);
        }
        while (e.MoveNext());
        return found is null ? [] : found;
    }

    /// <summary>The enemy auras of these nodes the server applies.</summary>
    public static IReadOnlyList<Aura> EnemyAurasFor(IEnumerable<ushort> nodes, bool ruthless, Func<Aura, bool> acts)
    {
        var all = For(nodes, ruthless);
        if (all.Count == 0) return [];
        List<Aura>? matched = null;
        for (int i = 0; i < all.Count; i++)
            if (acts(all[i])) (matched ??= []).Add(all[i]);
        return matched is null ? [] : matched;
    }

    /// <summary>Whether this enemy aura is applied: by name.</summary>
    public static bool AppliedByName(Aura aura) => aura.Template == BlindTemplate || EnemyAuraTemplates.Contains(aura.Template)
        || moduleTemplates.Contains(aura.Template);

    /// <summary>The player-and-ally auras of these nodes the server applies.</summary>
    public static IReadOnlyList<Aura> AllyAurasFor(IEnumerable<ushort> nodes, bool ruthless)
    {
        var all = For(nodes, ruthless);
        if (all.Count == 0) return [];
        List<Aura>? matched = null;
        for (int i = 0; i < all.Count; i++)
        {
            var a = all[i];
            if (a.Radius > 0 && AllyAuraTemplates.Contains(a.Template) && a.AffectsPlayerAndAllies)
                (matched ??= []).Add(a);
        }
        return matched is null ? [] : matched;
    }

    /// <summary>The player-and-ally auras of these nodes accepted by <paramref name="acts"/>.</summary>
    public static IReadOnlyList<Aura> AllyAurasFor(IEnumerable<ushort> nodes, bool ruthless, Func<Aura, bool> acts)
    {
        var all = For(nodes, ruthless);
        if (all.Count == 0) return [];
        List<Aura>? matched = null;
        for (int i = 0; i < all.Count; i++)
        {
            var a = all[i];
            if (a.Radius > 0 && a.AffectsPlayerAndAllies && acts(a))
                (matched ??= []).Add(a);
        }
        return matched is null ? [] : matched;
    }

    /// <summary>The self buffs of these nodes the server applies: the ones a module's nodes give (<see cref="Apply"/>).</summary>
    public static IReadOnlyList<Aura> SelfBuffsFor(IEnumerable<ushort> nodes, bool ruthless)
    {
        var all = For(nodes, ruthless);
        if (all.Count == 0) return [];
        List<Aura>? matched = null;
        for (int i = 0; i < all.Count; i++)
        {
            var a = all[i];
            if (a.Radius == 0 && moduleTemplates.Contains(a.Template))
                (matched ??= []).Add(a);
        }
        return matched is null ? [] : matched;
    }

    /// <summary>The radius-0 buffs of these nodes accepted by <paramref name="acts"/>.</summary>
    public static IReadOnlyList<Aura> SelfBuffsFor(IEnumerable<ushort> nodes, bool ruthless, Func<Aura, bool> acts)
    {
        var all = For(nodes, ruthless);
        if (all.Count == 0) return [];
        List<Aura>? matched = null;
        for (int i = 0; i < all.Count; i++)
        {
            var a = all[i];
            if (a.Radius == 0 && acts(a))
                (matched ??= []).Add(a);
        }
        return matched is null ? [] : matched;
    }

    /// <summary>The largest blind radius of these auras, or null without one.</summary>
    public static int? BlindRadius(IEnumerable<Aura> auras) =>
        auras.Where(a => a.Template == BlindTemplate && a.Enemies && a.Radius > 0).Select(a => (int?)a.Radius).Max();

    public static Dictionary<uint, int> WithSelfBuffs(Dictionary<uint, int> stats, IEnumerable<ushort> nodes, bool ruthless)
    {
        foreach (var buff in SelfBuffsFor(nodes, ruthless))
            foreach (var (key, value) in buff.Stats)
                stats[key] = (int)Math.Clamp((long)stats.GetValueOrDefault(key) + value, int.MinValue, int.MaxValue);
        return stats;
    }

    // The signature compiled mods call, from before granted.
    public static byte[]? Presentation(Player player) => Presentation(player, null);

    /// <summary>The 0x1c1/0x1c2 that bring the player's published self buffs to the allocated ones, or null. Run at the
    /// send gate; a new area's connection starts with none, so area entry publishes them again. <paramref name="granted"/>
    /// are passives a module grants without allocating them (an item that grants a notable), whose buffs show too.</summary>
    public static byte[]? Presentation(Player player, IReadOnlyCollection<ushort>? granted = null)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return null;
        var wanted = SelfBuffsFor([.. player.Character.Passives, .. player.Character.MainAscendancy.Allocated, .. granted ?? []],
                Program.LeagueFor(player).HardMode)
            .Select(b => b.Definition).ToHashSet();
        var bytes = new List<byte>();
        foreach (var (definition, _) in player.PassiveBuffs.Where(b => !wanted.Contains(b.Key)).ToArray())
        {
            player.Area.Buffs.Clear(player.Id, definition, player.Id);
            player.PassiveBuffs.Remove(definition);
        }
        foreach (ushort definition in wanted.Where(d => !player.PassiveBuffs.ContainsKey(d)))
        {
            player.PassiveBuffs[definition] = 1;
            player.Area.Buffs.Set(player.Id, new(definition, player.Id));
        }
        return bytes.Count == 0 ? null : [.. bytes];
    }

    static Dictionary<ushort, Aura[]> Load(string folder, bool ruthless)
    {
        var result = new Dictionary<ushort, Aura[]>();
        if (new[] { "PassiveSkills", "BuffTemplates", "BuffDefinitions" }.Any(t => !ClientTables.Has(t))) return result;
        var passives = ClientTables.Table("PassiveSkills");
        var templates = ClientTables.Table("BuffTemplates");
        var definitions = ClientTables.Table("BuffDefinitions");
        var cache = new Dictionary<int, Aura?>();
        Aura? Template(int row)
        {
            if (cache.TryGetValue(row, out var known)) return known;
            Aura? aura = null;
            if (row >= 0 && row < templates.Count
                && templates[row] is var t && t.Text("Id") is { } id
                && t.IntOrNull("BuffDefinitionsKey") is >= 0 and <= ushort.MaxValue and int definition && definition < definitions.Count)
            {
                var granted = definitions[definition].Ints("GrantedStats");
                var values = t.Ints("Buff_StatValues");
                // A template whose values do not line up with its definition's stats is left out rather than misapplied.
                if (granted.Length == values.Length)
                    aura = new(row, id, (ushort)definition, t.Int("AuraRadius"),
                        [.. t.Ints("__col4")],
                        [.. granted.Zip(values, (stat, value) => ((uint)(stat + 1), value))]);
            }
            return cache[row] = aura;
        }
        foreach (var row in passives)
        {
            if (row.Int("PassiveSkillGraphId") is not (> 0 and <= ushort.MaxValue and var node)) continue;
            bool alternate = ruthless && row.BoolOrNull("HasHardmodeAlternate") == true;
            string column = alternate ? "BuffsHardmode" : "PassiveSkillBuffs";
            if (!row.Has(column) || row.IsNull(column)) continue;
            if (row.Ints(column).Select(Template).OfType<Aura>().ToArray() is { Length: > 0 } auras)
                result.TryAdd((ushort)node, auras);
        }
        return result;
    }

    /// <summary>One connection's monsters blinded by the player's passive blind aura, with the ids of the buffs that show
    /// it. Its own lock, so a hit can ask without the area's frame; the area's frame may be held when it is taken, never
    /// the other way round.</summary>
    public sealed class BlindState
    {
        readonly Dictionary<uint, ushort> _blinded = [];
        readonly Lock _lock = new();

        public bool Any
        {
            get { lock (_lock) return _blinded.Count > 0; }
        }

        public bool Blinded(uint monster)
        {
            lock (_lock) return _blinded.Count > 0 && _blinded.ContainsKey(monster);
        }

        /// <summary>The buffs to add and to remove so that exactly <paramref name="inside"/> are blinded. A monster that
        /// is gone (<paramref name="exists"/> false) is forgotten without a message. Call in the area's frame, which
        /// <paramref name="next"/> needs.</summary>
        public List<(uint Monster, ushort Buff, bool Added)> Reconcile(IReadOnlySet<uint> inside, Func<uint, bool> exists, Func<ushort> next)
        {
            lock (_lock)
            {
                var changes = new List<(uint, ushort, bool)>();
                foreach (var (id, buff) in _blinded.Where(kv => !inside.Contains(kv.Key)).ToList())
                {
                    _blinded.Remove(id);
                    if (exists(id)) changes.Add((id, buff, false));
                }
                foreach (uint id in inside.Where(id => !_blinded.ContainsKey(id)))
                    changes.Add((id, _blinded[id] = next(), true));
                return changes;
            }
        }
    }
}
