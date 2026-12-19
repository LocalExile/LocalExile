using GameServer.Core;

/// <summary>An animation event's position in the model's space (the rig .amd's "x y z" or an .ao event's "position",
/// world units): +X the model's left, −Y its front, −Z up (the Ranger's attack1_bow contact: 59.8 in front, 127.5 up;
/// its arrow_appear 26.8 behind, at the quiver). Only the forward and vertical parts are used: the grid's lateral
/// handedness is not established, and the lateral offsets are under a cell.</summary>
public readonly record struct ContactPoint(float X, float Y, float Z)
{
    public double ForwardUnits => -Y;
    public double UpUnits => -Z;
    /// <summary>How far in front of the model the event lies, in cells (negative: behind it).</summary>
    public double ForwardCells => ForwardUnits / WorldUnits.PerCell;
    /// <summary>The event's height above the model's ground in Positioned marker steps.</summary>
    public int HeightSteps => (int)Math.Round(UpUnits / WorldUnits.PerHeightStep);
    public ContactPoint Scaled(double factor) => new((float)(X * factor), (float)(Y * factor), (float)(Z * factor));
}

/// <summary>A rig clip's length, its contact keyframe's time (ms) and, when the keyframe carries one, its position, and
/// every contact keyframe's time in order (empty when the data predates the "contacts" key). Named events are ordered
/// ms lists, independent of whether the clip has a contact.</summary>
public readonly record struct AnimationClip(int Length, int Contact, ContactPoint? Point, uint Index = uint.MaxValue,
    bool CancellationKnown = false, int? Cancel = null, IReadOnlyList<int>? Contacts = null,
    IReadOnlyDictionary<string, IReadOnlyList<int>>? Events = null);

/// <summary>The kind of cast a run skill plays: an attack swing, or a spell projectile / area / buff cast.</summary>
public enum CastAnimationKind { Attack, Projectile, Area, Buff }

/// <summary>A rig animation the client can play with 0x1b2 kind 0: its name, index and natural length.</summary>
public readonly record struct CastAnimationClip(string Name, uint Index, int LengthMs);

/// <summary>
/// The "contact" keyframe of the character classes' animations (client.db's animation_* tables, from data/animation-contacts.json written by
/// <c>python -I scripts/re/anim_contacts.py</c> from each class's rig .amd and .ao event lists): per animated object, per
/// animation, its length and the contact time in ms, and the keyframe's position in the model's space ("positions").
/// A spell is released at the contact, which the client scales with the cast time, so the server releases it at the
/// same fraction of the cast (Witch spell_projectile_wand: 599 of 1066 ms); an ordinary arrow or wand bolt leaves from
/// the keyframe's point (the bow's nock, the wand's tip).
/// The default attack plays the class ACT's stance pool ("defaultAttack"): a rig clip, or a view of one (a one-hand sword
/// swings the two halves of doublestrike_sword), with the ACT's attack_time budget; <see cref="DefaultAttackClip"/>
/// says when its contact plays.
/// </summary>
public sealed class AnimationContacts
{
    /// <summary>The Witch's spell_projectile fraction, used when the file or the animation is missing.</summary>
    public const double DefaultSpellRelease = 599.0 / 1066;

    /// <summary>The default attack's contact fraction when the class's animation or weapon stance is missing
    /// (attack1_unarmed 333/833 = 0.4 is representative).</summary>
    public const double DefaultAttackContact = 0.4;

    private sealed record ActorAnimations(Dictionary<string, AnimationClip> Clips,
        Dictionary<string, AnimationClip> AllClips, Dictionary<string, DefaultAttackClip[]> AttackPools,
        Dictionary<(string Stance, string Skill), string> SkillClips, ActTables Act)
    {
        public readonly string[] ClipNames = Clips.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray();
        public readonly string[] AllClipNames = AllClips.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>The class ACT's own entries (animation_act_*) and the .ao chain's views and Melee damage windows.</summary>
    private sealed record ActTables(Dictionary<string, string?> StanceParents,
        Dictionary<(string Stance, string Action), ActEntry[]> Actions, Dictionary<string, (string Source, int Begin, int? End)> Views,
        Dictionary<string, double[][]> MeleeWindows)
    {
        public static readonly ActTables Empty = new([], [], [], []);
    }

    /// <summary>One ACT entry: a clip of the action's `then` sequence (with its attack_time budget), an @alias, or a
    /// delete (neither).</summary>
    private readonly record struct ActEntry(string? Animation, string? Alias, double? BudgetSeconds);

    private readonly Dictionary<string, ActorAnimations> _byAo;

    public AnimationClip? RunClip(string animatedObject, WeaponProfile weapon)
    {
        if (!_byAo.TryGetValue(animatedObject, out var actor)) return null;
        string suffix = WeaponSuffix(weapon) ?? "unarmed";
        if (weapon.Shield && actor.AllClips.TryGetValue($"run_{suffix}_shield", out var shield)) return shield;
        if (weapon.DualWield && actor.AllClips.TryGetValue($"run_{suffix}_{suffix}", out var dual)) return dual;
        return actor.AllClips.TryGetValue($"run_{suffix}", out var run) || actor.AllClips.TryGetValue("run_unarmed", out run)
            ? run : null;
    }

    /// <summary>The rigs in client.db.</summary>
    public AnimationContacts() : this(ClientTables.TableOrNull) { }

    /// <summary>The rigs in the animation_* tables <paramref name="tables"/> gives by name (null: none), for a test.</summary>
    public AnimationContacts(Func<string, ClientTable?> tables) => _byAo = Load(tables);

    /// <summary>When in a spell cast its projectile leaves, as a fraction of the cast: the class's spell_projectile
    /// animation (wand, unarmed, then any), else any spell animation's contact.</summary>
    /// <summary>A clip's length in ms (its rig's), null when the rig or the clip is missing.</summary>
    public int? ClipLengthMs(string animatedObject, string clip) =>
        _byAo.TryGetValue(animatedObject, out var actor) && actor.AllClips.TryGetValue(clip, out var found) ? found.Length : null;

    public double SpellRelease(string animatedObject) =>
        SpellContact(animatedObject, ["spell_projectile_wand", "spell_projectile_unarmed"], ["spell_projectile", "spell_"])
        ?? DefaultSpellRelease;

    /// <summary>When an area spell (Ice Nova: the class ACT's SpellAreaOfEffect* animations) lands, as a fraction of the
    /// cast: the class's spell_aoe clip (spellaoe in the newer rigs; Witch 266 of 766 ms), else the projectile release.</summary>
    public double SpellAreaRelease(string animatedObject) =>
        SpellContact(animatedObject, ["spell_aoe_wand", "spellaoe_wand", "spell_aoe_unarmed", "spellaoe_unarmed"],
            ["spell_aoe", "spellaoe"]) ?? SpellRelease(animatedObject);

    /// <summary>The native cast's early and late Move windows (0x141942b50), scaled from its actual clip events.</summary>
    public GameServer.Core.World.LockstepCastWindow? SpellMoveWindow(string animatedObject, WeaponProfile weapon,
        CastAnimationKind kind, double start, double duration, bool cannotCancelBeforeContact)
    {
        if (CastClip(animatedObject, weapon, kind) is not { } selected
            || !_byAo.TryGetValue(animatedObject, out var actor)
            || !actor.Clips.TryGetValue(selected.Name, out var clip) || !clip.CancellationKnown) return null;
        double? early = cannotCancelBeforeContact ? null
            : duration * Math.Max(.2, (double)clip.Contact / clip.Length - .3);
        return new(start, duration, early, duration * (clip.Cancel ?? clip.Contact) / clip.Length);
    }

    /// <summary>
    /// A cast that skips its wind-up: the client moves the clip to 10 ms before its contact as the action starts
    /// (0x141944380 with the contact event, less 0.01 s), so the action runs the rest of the clip and a Move
    /// cuts it short from its lock_cancelling (0x141942b50, past the early window). Returns how long the action lasts and
    /// its Move window, both over <paramref name="duration"/>, the whole clip's time; null without the clip's events.
    /// </summary>
    public (double Hold, GameServer.Core.World.LockstepCastWindow Window)? SkippedCastWindow(string animatedObject,
        WeaponProfile weapon, CastAnimationKind kind, double start, double duration)
    {
        const int SkipLeadMs = 10;
        if (CastClip(animatedObject, weapon, kind) is not { } selected
            || !_byAo.TryGetValue(animatedObject, out var actor)
            || !actor.Clips.TryGetValue(selected.Name, out var clip) || !clip.CancellationKnown || clip.Length <= 0) return null;
        int from = Math.Clamp(clip.Contact - SkipLeadMs, 0, clip.Length);
        double hold = duration * (clip.Length - from) / clip.Length;
        double late = Math.Min(hold, duration * Math.Max(0, (clip.Cancel ?? clip.Contact) - from) / clip.Length);
        return (hold, new(start, hold, null, late));
    }

    /// <summary>The cast clip's contact as a fraction of the clip (a Flame Dash that plays its start-up moves there);
    /// null without the clip.</summary>
    public double? CastContactFraction(string animatedObject, WeaponProfile weapon, CastAnimationKind kind) =>
        CastClip(animatedObject, weapon, kind) is { } selected && _byAo.TryGetValue(animatedObject, out var actor)
            && actor.Clips.TryGetValue(selected.Name, out var clip) && clip.Length > 0 ? (double)clip.Contact / clip.Length : null;

    double? SpellContact(string animatedObject, string[] names, string[] prefixes)
    {
        if (!_byAo.TryGetValue(animatedObject, out var actor)) return null;
        var anims = actor.Clips;
        foreach (string name in names)
            if (anims.TryGetValue(name, out var a) && a.Length > 0) return (double)a.Contact / a.Length;
        foreach (string prefix in prefixes)
            foreach (var (name, a) in anims.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                if (name.StartsWith(prefix, StringComparison.Ordinal) && a.Length > 0) return (double)a.Contact / a.Length;
        return null;
    }

    /// <summary>When a melee attack's weapon visually hits (the attack1 animation's contact keyframe), as a fraction of the
    /// attack: the class's <c>attack1_&lt;weapon&gt;</c> clip, then its shield/dual-wield variant, then any attack1 of that
    /// weapon. An attack gem's clip is taken to stretch to the attack time; the default attack's own clip is in
    /// <see cref="DefaultAttackContactSeconds"/>.</summary>
    public double AttackContact(string animatedObject, WeaponProfile weapon) =>
        AttackClip(animatedObject, weapon) is { } found ? (double)found.Clip.Contact / found.Clip.Length : DefaultAttackContact;

    /// <summary>Where the same keyframe lies in the model's space (the Ranger's attack1_bow: 5.5 cells in front, 16 steps
    /// up), or null without rig data for the class or weapon.</summary>
    public ContactPoint? AttackContactPoint(string animatedObject, WeaponProfile weapon) => AttackClip(animatedObject, weapon)?.Clip.Point;

    /// <summary>
    /// When a melee attack <em>skill's own</em> animation hits, as a fraction of its clip, and the clip's name: the rig's
    /// clip named for the skill (<paramref name="skillClip"/> "groundslam" → groundslam_maul), the weapon's stance first,
    /// then the skill's other variants, then its newer attack_&lt;skill&gt; clips. Null when the rig has no clip for the
    /// skill, so the caller keeps the attack1 keyframe (<see cref="AttackContact"/>) — the default attack's swing, not
    /// this skill's: the Str rig's attack1_maul contacts at 0.692 of the attack where groundslam_maul's is 0.633.
    /// </summary>
    public (string Name, double Contact)? SkillAttackContact(string animatedObject, WeaponProfile weapon, string? skillClip) =>
        SkillAttackClip(animatedObject, weapon, skillClip) is { } found
            ? (found.Name, (double)found.Clip.Contact / found.Clip.Length) : null;

    /// <summary>When an attack gem's clip lets a Move cut the swing short, as a fraction of the attack: the skill's own
    /// clip when the rig has one (or the weapon's attack1 clip), using its lock_cancelling keyframe where listed, else
    /// its contact keyframe (0x141942b50).</summary>
    public double AttackCutIn(string animatedObject, WeaponProfile weapon, string? skillClip = null)
    {
        return (SkillAttackClip(animatedObject, weapon, skillClip) ?? AttackClip(animatedObject, weapon)) is { Clip.Length: > 0 } found
            ? (double)(found.Clip.Cancel ?? found.Clip.Contact) / found.Clip.Length : DefaultAttackContact;
    }

    /// <summary>
    /// When a melee attack skill's <paramref name="index"/>-th strike lands, as a fraction of its clip, and the clip's
    /// name: the skill's own clip as <see cref="SkillAttackContact"/> finds it, its <paramref name="index"/>-th contact
    /// keyframe. Double Strike swings twice in one clip, and when the second swing lands differs per class rig
    /// (doublestrike_sword: 300 and 666 of 1000 ms for the Str rig, 299 and 899 for the Hunter's), so the frame is read
    /// rather than assumed. Null when the rig has no such clip or the clip has fewer contact frames — the caller then
    /// decides how to place the strike (a modelled fallback, never a constant here).
    /// </summary>
    public (string Name, double Contact)? SkillAttackContactAt(string animatedObject, WeaponProfile weapon, string? skillClip,
        int index)
    {
        if (SkillAttackClip(animatedObject, weapon, skillClip) is not { } found || found.Clip.Length <= 0
            || found.Clip.Contacts is not { } frames || index < 0 || index >= frames.Count) return null;
        return (found.Name, (double)frames[index] / found.Clip.Length);
    }

    /// <summary>
    /// The selected skill clip's natural length and the earliest/latest occurrences of a named event, all in ms.
    /// Resolves <paramref name="skillClipName"/> like <see cref="SkillAttackContact"/>; with
    /// <paramref name="includeWithoutContact"/> it also accepts clips that have no contact keyframe. Null when the
    /// rig, clip or event is absent, including client data from before named events were extracted.
    /// </summary>
    public (string Name, int LengthMs, int EarliestMs, int LatestMs)? SkillAnimationEventBounds(
        string animatedObject, WeaponProfile weapon, string? skillClipName, string eventName,
        bool includeWithoutContact = true)
    {
        if (string.IsNullOrEmpty(eventName)
            || SkillAttackClip(animatedObject, weapon, skillClipName, includeWithoutContact) is not { } found
            || found.Clip.Events is not { } events || !events.TryGetValue(eventName, out var times) || times.Count == 0)
            return null;
        return (found.Name, found.Clip.Length, times.Min(), times.Max());
    }

    /// <summary>The exact single clip selected by a supported skill's ACT stance, if the data resolves it.</summary>
    public (string Name, double Contact)? ActAttackContact(string animatedObject, WeaponProfile weapon, string skill)
    {
        if (weapon.DualWield || !_byAo.TryGetValue(animatedObject, out var actor)
            || StanceIn(actor, weapon) is not { } stance || !actor.SkillClips.TryGetValue((stance, skill), out string? name)
            || !actor.Clips.TryGetValue(name, out var clip) || clip.Length <= 0) return null;
        return (name, (double)clip.Contact / clip.Length);
    }

    /// <summary>Named events of the exact single clip selected by an ACT action and weapon stance.</summary>
    public (string Name, int LengthMs, IReadOnlyList<int> Times)? ActAnimationEvents(
        string animatedObject, WeaponProfile weapon, string action, string eventName) =>
        ActAnimationEvents(animatedObject,
            (_byAo.TryGetValue(animatedObject, out var actor) ? StanceIn(actor, weapon) : StanceFor(weapon)) ?? "Unarmed", action, eventName);

    public (string Name, int LengthMs, IReadOnlyList<int> Times)? ActAnimationEvents(
        string animatedObject, string stance, string action, string eventName)
    {
        if (!_byAo.TryGetValue(animatedObject, out var actor)
            || !actor.SkillClips.TryGetValue((stance, action), out string? name)
            || !actor.AllClips.TryGetValue(name, out var clip) || clip.Length <= 0
            || clip.Events is not { } events || !events.TryGetValue(eventName, out var times)) return null;
        return (name, clip.Length, times);
    }

    private (string Name, AnimationClip Clip)? SkillAttackClip(string animatedObject, WeaponProfile weapon, string? skillClip,
        bool includeWithoutContact = false)
    {
        if (string.IsNullOrEmpty(skillClip) || !_byAo.TryGetValue(animatedObject, out var actor)) return null;
        var anims = includeWithoutContact ? actor.AllClips : actor.Clips;
        // GemAttackContactDelay returns the clip whose first contact drives this use. Accept that exact name so a second
        // strike reads the same weapon-combination variant (for example doublestrike_sword_claw), not merely the main-hand
        // suffix variant that the generic resolver would otherwise choose.
        if (anims.TryGetValue(skillClip, out var exact) && exact.Length > 0) return (skillClip, exact);
        string stanceName = $"{skillClip}_{WeaponSuffix(weapon) ?? "unarmed"}";
        if (anims.TryGetValue(stanceName, out var stance) && stance.Length > 0)
            return (stanceName, stance);
        var names = includeWithoutContact ? actor.AllClipNames : actor.ClipNames;
        // Preserve ordinal fallback order without sorting the whole rig at every release.
        for (int pass = 0; pass < 2; pass++)
        {
            string prefix = pass == 0 ? skillClip + "_" : "attack_" + skillClip;
            int start = Array.BinarySearch(names, prefix, StringComparer.OrdinalIgnoreCase);
            if (start < 0) start = ~start;
            for (int i = start; i < names.Length && names[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase); i++)
            {
                var clip = anims[names[i]];
                if (clip.Length > 0) return (names[i], clip);
            }
        }
        return null;
    }

    /// <summary>
    /// How many clips the class ACT's pool for <paramref name="action"/> (an Animation.dat Id, <see cref="SkillAnimations.Key"/>)
    /// has in the weapon's stance: a `then` sequence is a combo the client plays in turn (Glacial Hammer with a mace:
    /// attack_maul_01a, attack_maul_01b, bash1_mace); 0 when the ACT has none (deleted, or no data).
    /// </summary>
    public int ActionClipCount(string animatedObject, WeaponProfile weapon, string action) =>
        _byAo.TryGetValue(animatedObject, out var actor) && ActPool(actor.Act, StanceIn(actor, weapon) ?? "Unarmed", action) is { } pool
            ? pool.Length : 0;

    /// <summary>
    /// The clip the client plays for <paramref name="action"/> in the weapon's stance at step <paramref name="step"/> of
    /// its ACT pool (taken modulo the pool's size), resolved as the client resolves it: the stance's own entry, else its
    /// parent's (the root block is "Unarmed"), an @alias read in the same stance. A view (the .ao chain's view_of) carries
    /// its source clip's events inside its span, shifted to its start. Null without data for the class, the action or the
    /// clip.
    /// </summary>
    static int? FirstEventMs(AnimationClip clip, string eventName, int begin, int stop)
    {
        if (clip.Events is null || !clip.Events.TryGetValue(eventName, out var times)) return null;
        for (int i = 0; i < times.Count; i++)
        {
            int t = times[i];
            if (t >= begin && t < stop) return t - begin;
        }
        return null;
    }

    public ActionClip? ActionClip(string animatedObject, WeaponProfile weapon, string action, int step)
    {
        if (!_byAo.TryGetValue(animatedObject, out var actor)
            || ActPool(actor.Act, StanceIn(actor, weapon) ?? "Unarmed", action) is not { Length: > 0 } pool) return null;
        var entry = pool[((step % pool.Length) + pool.Length) % pool.Length];
        string name = entry.Animation!;
        string source = name;
        int begin = 0;
        int? end = null;
        if (actor.Act.Views.TryGetValue(name, out var view)) (source, begin, end) = view;
        if (!actor.AllClips.TryGetValue(source, out var clip) || clip.Length <= 0) return null;
        int stop = Math.Min(end ?? clip.Length, clip.Length);
        if (begin < 0 || stop <= begin) return null;
        int? contact = FirstEventMs(clip, "contact", begin, stop);
        int? cancel = FirstEventMs(clip, "lock_cancelling", begin, stop);
        double? meleeUntil = null;
        if ((cancel ?? contact) is int free && actor.Act.MeleeWindows.TryGetValue(source, out var windows))
        {
            // Native 0x141e093c0 blocks cancel only while clip time is inside a Melee window (+1 client frame),
            // so walk sorted windows starting at the cancel/contact point and stop at any gap (e.g. Double Strike's
            // second strike window).
            const double frameMs = 1000.0 * global::ActionClip.MeleeFrameSeconds;
            double cursor = free;
            for (int i = 0; i < windows.Length; i++)
            {
                var w = windows[i];
                if (w[1] <= begin || w[0] >= stop) continue;
                double wBegin = Math.Max(w[0], begin) - begin;
                double wEnd = Math.Min(w[1], stop) - begin;
                if (wBegin > cursor + frameMs) break;
                if (wEnd >= cursor - frameMs && (meleeUntil is null || wEnd > meleeUntil.Value))
                {
                    meleeUntil = wEnd;
                    cursor = Math.Max(cursor, wEnd + frameMs);
                }
            }
        }
        return new ActionClip(name, source, begin, stop - begin, contact, cancel, meleeUntil,
            entry.BudgetSeconds);
    }

    static ActEntry[]? ActPool(ActTables act, string stance, string action, int depth = 0)
    {
        if (depth > 8) return null;   // an alias cycle
        for (string? s = act.StanceParents.ContainsKey(stance) ? stance : "Unarmed"; s is not null; s = act.StanceParents.GetValueOrDefault(s))
        {
            if (!act.Actions.TryGetValue((s, action), out var entries)) continue;
            if (entries is [{ Alias: { } alias }]) return ActPool(act, stance, alias, depth + 1);
            for (int i = 0; i < entries.Length; i++)
                if (entries[i].Animation is null) return null;
            return entries;
        }
        return null;
    }

    /// <summary>
    /// The rig clip a run skill's cast plays through 0x1b2 kind 0 (a clip change, which does not touch the action
    /// state, unlike 0x1d1's input lock). The weapon's own stance clip comes first, then the unarmed one, then any clip
    /// of the same kind: the older rigs name spells <c>spell_projectile_*</c>, the newer ones <c>spellprojectile_*</c>.
    /// </summary>
    public CastAnimationClip? CastClip(string animatedObject, WeaponProfile weapon, CastAnimationKind kind)
    {
        if (!_byAo.TryGetValue(animatedObject, out var actor)) return null;
        if (kind == CastAnimationKind.Attack)
            return AttackClip(animatedObject, weapon) is { } found && found.Clip.Index != uint.MaxValue
                ? new(found.Name, found.Clip.Index, found.Clip.Length) : null;
        string main = WeaponSuffix(weapon) ?? "unarmed";
        string[] names = kind switch
        {
            CastAnimationKind.Projectile =>
                [$"spell_projectile_{main}", $"spellprojectile_{main}", $"spell_upwards_{main}",
                 "spell_projectile_unarmed", "spellprojectile_unarmed", "spell_upwards_unarmed"],
            CastAnimationKind.Area =>
                [$"spell_aoe_{main}", $"spellaoe_{main}", $"spell_aoe_{main.Replace("staff", "stave")}",
                 "spell_aoe_unarmed", "spellaoe_unarmed"],
            _ =>
                [$"spell_buff_{main}", $"spellbuff_{main}", "spell_buff_unarmed", "spellbuff_unarmed"],
        };
        foreach (string name in names)
            if (actor.Clips.TryGetValue(name, out var clip) && clip.Length > 0 && clip.Index != uint.MaxValue)
                return new(name, clip.Index, clip.Length);
        string[] prefixes = kind switch
        {
            CastAnimationKind.Projectile => ["spell_projectile_", "spellprojectile_", "spell_upwards_"],
            CastAnimationKind.Area => ["spell_aoe", "spellaoe"],
            _ => ["spell_buff", "spellbuff"],
        };
        foreach (string prefix in prefixes)
            foreach (var (name, clip) in actor.Clips.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
                if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && clip.Length > 0 && clip.Index != uint.MaxValue)
                    return new(name, clip.Index, clip.Length);
        return null;
    }

    /// <summary>The suffix the class ACT uses for this weapon's stance clips (a two-hand axe plays the mace's,
    /// a one-hand axe the sword's: ItemClasses.ItemStance).</summary>
    static string? WeaponSuffix(WeaponProfile weapon) =>
        weapon.Unarmed ? "unarmed" : weapon.Bow ? "bow" : weapon.Staff ? "staff"
        : weapon.Sword && weapon.TwoHandMelee ? "2hsword" : weapon.Mace ? "maul"
        : weapon.Sword ? "sword" : weapon.Dagger ? "dagger" : weapon.Claw ? "claw" : weapon.Wand ? "wand"
        : weapon.Axe ? (weapon.TwoHandMelee ? "maul" : "sword") : null;

    private (string Name, AnimationClip Clip)? AttackClip(string animatedObject, WeaponProfile weapon)
    {
        if (!_byAo.TryGetValue(animatedObject, out var actor)) return null;
        var anims = actor.Clips;
        string? main = WeaponSuffix(weapon);
        if (main is null) return null;
        string[] candidates = weapon.Shield
            ? [$"attack1_{main}_shield", $"attack1_{main}"]
            : weapon.DualWield
            ? [$"attack1_{main}_{main}", $"attack1_{main}"]
            : [$"attack1_{main}"];
        foreach (string name in candidates)
            if (anims.TryGetValue(name, out var a) && a.Length > 0) return (name, a);
        foreach (var (name, a) in anims.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            if (name.StartsWith($"attack1_{main}", StringComparison.Ordinal) && a.Length > 0) return (name, a);
        return null;
    }

    /// <summary>The stance this rig's .act plays for the hands: the client's own name (<see cref="WeaponProfile.Stance"/>)
    /// when the .act has a block for it, else <see cref="StanceFor"/>. A pair with no block (a wand with another weapon)
    /// leaves the client in the stance it was in before (0x141e9d3f0 ignores a name it cannot find), which is not
    /// tracked here.</summary>
    static string? StanceIn(ActorAnimations actor, WeaponProfile weapon) =>
        weapon.Stance is { Length: > 0 } stance
            && (actor.Act.StanceParents.ContainsKey(stance) || actor.AttackPools.ContainsKey(stance)) ? stance : StanceFor(weapon);

    /// <summary>The ACT stance from the weapon flags alone, for a profile without <see cref="WeaponProfile.Stance"/>
    /// (ItemClasses.ItemStance: a one-hand mace or axe uses the sword pool, a two-hand axe the mace's). It cannot tell a
    /// thrusting sword or which hand holds which weapon.</summary>
    public static string? StanceFor(WeaponProfile weapon)
    {
        string? main = weapon.Unarmed ? (weapon.Shield ? "Shield" : "Unarmed") : weapon.Bow ? "Bow" : weapon.Staff ? "Staff"
            : weapon.Sword && weapon.TwoHandMelee ? "TwoHandSword" : (weapon.Mace || weapon.Axe) && weapon.TwoHandMelee ? "TwoHandMace"
            : weapon.Sword || weapon.Mace || weapon.Axe ? "OneHandSword" : weapon.Dagger ? "Dagger" : weapon.Claw ? "Claw" : weapon.Wand ? "Wand" : null;
        if (main is null || weapon.Unarmed || weapon.Bow || weapon.TwoHandMelee || weapon.Staff) return main;
        return weapon.Shield ? main + "Shield" : weapon.DualWield ? main + main : main;
    }

    /// <summary>
    /// The default attack's clip for this use: the stance pool's entry the native action-seeded selector picks (the
    /// Witch's four wand clips: <see cref="AnimationVariantSelector"/>), or, for a pair of views the client plays in an
    /// order not predicted (live 2026-11-03: 51 sword swings, no seed found), the one whose contact plays later, so that
    /// a Move held until it is never early. False without pool data for the class or stance: the caller falls back to
    /// the attack1 keyframe. Pools are unconditional, group-zero, weight-one entries; no conditional selection is guessed.
    /// </summary>
    public bool TryDefaultAttackClip(string animatedObject, WeaponProfile weapon, ushort sequence, double attackSeconds,
        out DefaultAttackClip selection)
    {
        selection = default;
        if (!_byAo.TryGetValue(animatedObject, out var actor) || StanceIn(actor, weapon) is not { } stance
            || !actor.AttackPools.TryGetValue(stance, out var pool)) return false;
        selection = pool.Any(a => a.Pair)
            ? pool.MaxBy(a => a.ContactSeconds(attackSeconds))
            : pool[AnimationVariantSelector.Select(sequence, pool.Select(a => a.Weight).ToArray())];
        return true;
    }

    /// <summary>The selected clip name and earliest/latest contact times (seconds) across the stance pool for
    /// <paramref name="attackSeconds"/>, or null without pool data for the class or stance.</summary>
    public (string Animation, double EarliestSeconds, double LatestSeconds)? DefaultAttackContactBounds(
        string animatedObject, WeaponProfile weapon, ushort sequence, double attackSeconds)
    {
        if (!TryDefaultAttackClip(animatedObject, weapon, sequence, attackSeconds, out var latest)) return null;
        var actor = _byAo[animatedObject];
        var pool = actor.AttackPools[StanceIn(actor, weapon)!];
        double earliest = pool.Any(a => a.Pair)
            ? pool.Min(a => a.ContactSeconds(attackSeconds))
            : latest.ContactSeconds(attackSeconds);
        return (latest.Animation, earliest, latest.ContactSeconds(attackSeconds));
    }

    /// <summary>When the default attack's contact plays after the swing's start (seconds): the stance pool's clip as the
    /// client plays it (<see cref="DefaultAttackClip.ContactSeconds"/>), else the attack1 keyframe's fraction of the
    /// attack.</summary>
    public double DefaultAttackContactSeconds(string animatedObject, WeaponProfile weapon, ushort sequence, double attackSeconds) =>
        TryDefaultAttackClip(animatedObject, weapon, sequence, attackSeconds, out var clip)
            ? clip.ContactSeconds(attackSeconds) : attackSeconds * AttackContact(animatedObject, weapon);

    /// <summary>A single swing using the ACT Melee action starts at the first clip of a paired stance.</summary>
    public double SingleMeleeContactSeconds(string animatedObject, WeaponProfile weapon, ushort sequence, double attackSeconds)
    {
        if (_byAo.TryGetValue(animatedObject, out var actor) && StanceIn(actor, weapon) is { } stance
            && actor.AttackPools.TryGetValue(stance, out var pool) && pool[0].Pair)
            return pool[0].ContactSeconds(attackSeconds);
        return DefaultAttackContactSeconds(animatedObject, weapon, sequence, attackSeconds);
    }

    /// <summary>When the client runs a Move it holds during the default attack's swing (seconds after the swing's start):
    /// the stance pool's clip's lock_cancelling event, else its contact (<see cref="DefaultAttackClip.CutInSeconds"/>);
    /// without pool data, the attack1 keyframe's fraction of the attack.</summary>
    public double DefaultAttackCutInSeconds(string animatedObject, WeaponProfile weapon, ushort sequence, double attackSeconds) =>
        TryDefaultAttackClip(animatedObject, weapon, sequence, attackSeconds, out var clip)
            ? clip.CutInSeconds(attackSeconds) : attackSeconds * AttackContact(animatedObject, weapon);

    private static Dictionary<string, ActorAnimations> Load(Func<string, ClientTable?> tables)
    {
        var result = new Dictionary<string, ActorAnimations>(StringComparer.OrdinalIgnoreCase);
        if (tables("animation_rigs") is not { } rigs) return result;
        ILookup<long, ClientRow> By(string table, string column) =>
            (tables(table) ?? ClientTable.FromRows(table, [])).By(column);
        var clipsByRig = By("animation_clips", "rig");
        // Every contact frame of a clip, in order: the clip then has only its earliest contact without them, and skills
        // that ask for a later frame get null and model the timing themselves.
        var framesByClip = By("animation_clip_contacts", "clip");
        var eventsByClip = By("animation_clip_events", "clip");
        var attacksByRig = By("animation_default_attacks", "rig");
        var skillClipsByRig = By("animation_skill_clips", "rig");
        var stancesByRig = By("animation_act_stances", "rig");
        var actionsByRig = By("animation_act_actions", "rig");
        var viewsByRig = By("animation_clip_views", "rig");
        var meleeByClip = By("animation_clip_melee_windows", "clip");
        foreach (var rig in rigs)
        {
            string ao = rig.Text("ao")!;
            var clips = new Dictionary<string, AnimationClip>(StringComparer.OrdinalIgnoreCase);
            var allClips = new Dictionary<string, AnimationClip>(StringComparer.OrdinalIgnoreCase);
            var melee = new Dictionary<string, double[][]>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in clipsByRig[rig.Index])
            {
                if (meleeByClip[c.Index].OrderBy(w => w.Real("begin")).ThenBy(w => w.Real("end"))
                    .Select(w => new[] { w.Real("begin"), w.Real("end") }).ToArray()
                    is { Length: > 0 } windows) melee[c.Text("name")!] = windows;
                if (c.IsNull("length")) continue;   // a clip listed only for its position, index or cancel
                var times = framesByClip[c.Index].Where(f => !f.IsNull("ms")).Select(f => f.Int("ms")).ToList();
                var events = eventsByClip[c.Index].Where(e => e.Text("name") is not null && !e.IsNull("ms"))
                    .GroupBy(e => e.Text("name")!, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => (IReadOnlyList<int>)g.Select(e => e.Int("ms")).Order().ToArray(),
                        StringComparer.Ordinal);
                var clip = new AnimationClip(c.Int("length"), c.IntOrNull("contact") ?? 0, Point(c, "position"),
                    c.IsNull("rig_index") ? uint.MaxValue : c.UInt("rig_index"),
                    c.BoolOrNull("cancel_listed") ?? false, c.IntOrNull("cancel"), times.Count > 0 ? times : null,
                    events.Count > 0 ? events : null);
                allClips[c.Text("name")!] = clip;
                if (!c.IsNull("contact")) clips[c.Text("name")!] = clip;
            }
            // The default attack's stance pools cover the wand's ACT-selected clip too, which main's "defaultWand" pools
            // served before the stance pools replaced them.
            var pools = new Dictionary<string, DefaultAttackClip[]>(StringComparer.Ordinal);
            foreach (var stance in attacksByRig[rig.Index].GroupBy(a => a.Text("stance")!))
            {
                var entries = stance.Select(a =>
                {
                    long[] slow = a.Longs("slow");
                    return new DefaultAttackClip(a.Text("animation")!, a.Text("source")!, a.Int("index"), a.Int("begin"),
                        a.Int("length"), a.Int("contact"), a.IntOrNull("cancel"),
                        slow.Length == 2 ? (int)slow[0] : null, slow.Length == 2 ? (int)slow[1] : null,
                        a.RealOrNull("budget"), stance.Key, a.UInt("weight"), a.BoolOrNull("item") ?? false,
                        a.BoolOrNull("pair") ?? false, Point(a, "position"));
                }).ToArray();
                if (entries.Length == 0 || entries.Any(a => string.IsNullOrWhiteSpace(a.Animation)
                    || a.LengthMs <= 0 || a.ContactMs < 0 || a.ContactMs > a.LengthMs || a.Weight != 1
                    || a.CancelMs is < 0 || a.CancelMs > a.LengthMs || a.BudgetSeconds is <= 0))
                    throw new InvalidDataException($"Invalid default attack animation pool {ao}/{stance.Key}.");
                pools.Add(stance.Key, entries);
            }
            var skillClips = skillClipsByRig[rig.Index].ToDictionary(
                r => (r.Text("stance")!, r.Text("skill")!), r => r.Text("animation")!);
            var act = new ActTables(
                stancesByRig[rig.Index].ToDictionary(r => r.Text("stance")!, r => r.Text("parent"), StringComparer.Ordinal),
                actionsByRig[rig.Index].GroupBy(r => (r.Text("stance")!, r.Text("action")!))
                    .ToDictionary(g => g.Key, g => g.OrderBy(r => r.Int("ord"))
                        .Select(r => new ActEntry(r.Text("animation"), r.Text("alias"), r.RealOrNull("budget"))).ToArray()),
                viewsByRig[rig.Index].ToDictionary(r => r.Text("name")!, r => (r.Text("source")!, r.Int("begin"), r.IntOrNull("end")),
                    StringComparer.OrdinalIgnoreCase),
                melee);
            result[ao] = new ActorAnimations(clips, allClips, pools, skillClips, act);
        }
        return result;
    }

    /// <summary>A list column of three numbers as a point (<see cref="Point(double[])"/>).</summary>
    public static ContactPoint? Point(ClientRow row, string column) => row.IsNull(column) ? null : Point(row.Reals(column));

    /// <summary>Three numbers as a point; anything else is no position, and so is the rig's placeholder for an event
    /// without one ("0 -0 -0" in the .amd), which would otherwise read as a release at the feet.</summary>
    public static ContactPoint? Point(double[] value)
    {
        if (value.Length != 3 || !value.All(double.IsFinite)) return null;
        float x = (float)value[0], y = (float)value[1], z = (float)value[2];
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z)) return null;
        return x == 0 && y == 0 && z == 0 ? null : new(x, y, z);
    }
}

/// <summary>
/// A default attack's clip from the class ACT's stance pool: a rig clip (<see cref="Source"/>, its index in the rig)
/// from <see cref="BeginMs"/> for <see cref="LengthMs"/> (a view of it, or all of it), its contact keyframe, its
/// lock_cancelling keyframe when it has one, and its slow span, all relative to that start, the ACT's attack_time
/// budget in seconds when it has one, and whether the item's own rig plays it (a bow's attack1_bow).
/// </summary>
public readonly record struct DefaultAttackClip(string Animation, string Source, int Index, int BeginMs, int LengthMs, int ContactMs,
    int? CancelMs, int? SlowBeginMs, int? SlowEndMs, double? BudgetSeconds, string Stance, uint Weight, bool Item, bool Pair,
    ContactPoint? Point)
{
    public double ContactFraction => (double)ContactMs / LengthMs;

    /// <summary>
    /// When the contact plays after the swing's start, for an attack of <paramref name="attackSeconds"/>. A clip without a
    /// budget is taken to stretch to the attack (a 600 ms wand clip's contact at 300 plays 0.333 s into a 0.667 s
    /// attack, a 1066 ms bow clip plays at 1.49 throughout a 0.714 s attack: live 2026-11-03, from held Moves; the
    /// client's own shot leaves at <see cref="ReleaseSeconds"/>). A budgeted clip plays
    /// over its budget and, when the attack is longer, the client stretches it to the attack time before the contact
    /// (the Ranger's attack_sword_01a, 365 ms with the contact at 299 and a 0.45 s budget, in a 0.645 s attack: the
    /// first 100 ms at 0.81 of the clip's speed, then 0.29 until 430 ms, then 0.81 again, the contact at 0.56 s; 01b,
    /// 768 ms with the contact at 534: 1.62, 0.38 and 1.62, the contact at 0.52 s). An attack shorter than the budget
    /// is taken to compress the clip to it (not measured).
    /// </summary>
    public double ContactSeconds(double attackSeconds) => PlayedAt(ContactMs, attackSeconds);

    /// <summary>
    /// When the client runs a Move it holds during the swing: the clip's lock_cancelling keyframe where it has one (the
    /// bow's attack1_bow at 600 of 1066 ms, after its contact at 399: live 2026-11-03, Moves 0.37 to 0.40 s into a
    /// 0.714 s attack ran at 0.40 to 0.43 s, later ones at once), else the contact (the wand's and the sword's clips
    /// carry none). A keyframe after the contact plays at the clip's pace after the stretch, as the contact does.
    /// </summary>
    public double CutInSeconds(double attackSeconds) => PlayedAt(CancelMs ?? ContactMs, attackSeconds);

    /// <summary>
    /// When the client's own shot leaves, on the clip clock it sets up (<c>0x141b0d690</c> → <c>0x141b0d420</c>): a clip
    /// without a budget that is shorter than the attack plays at its own speed outside its slow span, and the span takes
    /// up the rest, at most 8 times its length (the 600 ms wand clip's contact at 300, span 150–235, leaves 0.367 s into a
    /// 0.667 s attack). A budgeted clip, or one no shorter than the attack, leaves at <see cref="ContactSeconds"/>.
    /// The client fires on the frame tick after this (<c>Game.LockstepShotAt</c>): live 2026-11-05, the wand on frame 12
    /// of 33 ms (38 of 39), which bounds its release to 0.363–0.396 s and rules out the linear 0.333 s (frame 11); the
    /// 0.367 s here is the model's, consistent with that, not a measured value.
    /// </summary>
    public double ReleaseSeconds(double attackSeconds)
    {
        double length = LengthMs / 1000.0, at = ContactMs / 1000.0;
        if (BudgetSeconds is not null || attackSeconds <= length || SlowBeginMs is not { } b || SlowEndMs is not { } e || e <= b)
            return ContactSeconds(attackSeconds);
        double begin = b / 1000.0, end = e / 1000.0, span = end - begin;
        double spanPlayed = Math.Min(8 * span, attackSeconds - length + span);
        double pace = (length - span) / (attackSeconds - spanPlayed);
        if (at <= begin) return at / pace;
        if (at <= end) return begin / pace + (at - begin) * spanPlayed / span;
        return begin / pace + spanPlayed + (at - end) / pace;
    }

    double PlayedAt(int ms, double attackSeconds) => PlayedAt(ms, LengthMs, BudgetSeconds, attackSeconds);

    /// <summary>When a clip's moment <paramref name="ms"/> plays in an attack of <paramref name="attackSeconds"/>: over the
    /// attack for a clip without a budget, else at the clip's pace over its budget, with the rest of a longer attack
    /// added (<see cref="ContactSeconds"/>).</summary>
    public static double PlayedAt(double ms, double lengthMs, double? budgetSeconds, double attackSeconds)
    {
        if (budgetSeconds is not { } budget || attackSeconds < budget) return attackSeconds * ms / lengthMs;
        return ms / 1000.0 * budget / (lengthMs / 1000.0) + (attackSeconds - budget);
    }
}

/// <summary>
/// The clip an action plays from the class ACT's pool (<see cref="AnimationContacts.ActionClip"/>): a rig clip, or a view
/// of <see cref="Source"/> from <see cref="BeginMs"/>, its contact and lock_cancelling keyframes and the end of its last
/// Melee damage window, all relative to that start, and the ACT entry's attack_time budget in seconds.
/// </summary>
public readonly record struct ActionClip(string Animation, string Source, int BeginMs, int LengthMs, int? ContactMs, int? CancelMs,
    double? MeleeUntilMs, double? BudgetSeconds)
{
    /// <summary>One client frame: the Melee test (0x141e093c0) holds the action a frame past a window's end
    /// (0x1436ada24@3.29.3d = 1/30 s at the clip's pace).</summary>
    public const double MeleeFrameSeconds = 1.0 / 30;

    /// <summary>A spell's early and late Move windows from this clip (0x141942b50, as
    /// <see cref="AnimationContacts.SpellMoveWindow"/>): null without a contact.</summary>
    public GameServer.Core.World.LockstepCastWindow? SpellMoveWindow(double start, double duration, bool cannotCancelBeforeContact)
    {
        if (ContactMs is not int contact) return null;
        double? early = cannotCancelBeforeContact ? null : duration * Math.Max(.2, (double)contact / LengthMs - .3);
        return new(start, duration, early, duration * (CancelMs ?? contact) / LengthMs);
    }

    /// <summary>
    /// When the client lets a Move or another action cut an attack short, in seconds after the swing's start
    /// (0x141942b50, 0x141ca21a0): its lock_cancelling keyframe, else its contact, and not inside a Melee damage window
    /// plus one 1/30 s frame (attack_maul_01a, contact 499 of 566 ms and a window to 530, frees at its end; bash1_mace,
    /// contact 799 of 1166 and a window to 803, just after the window; cleave_maul at its lock_cancelling, 633 of 1133).
    /// A clip with neither keyframe holds the whole attack. Played as <see cref="DefaultAttackClip.PlayedAt"/>.
    /// </summary>
    public double AttackCutInSeconds(double attackSeconds)
    {
        if ((CancelMs ?? ContactMs) is not int free) return attackSeconds;
        double at = DefaultAttackClip.PlayedAt(free, LengthMs, BudgetSeconds, attackSeconds);
        if (MeleeUntilMs is double until)
            at = Math.Max(at, DefaultAttackClip.PlayedAt(until, LengthMs, BudgetSeconds, attackSeconds) + MeleeFrameSeconds);
        return Math.Min(at, attackSeconds);
    }
}
