using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using GameServer.Data.Ggpk;
using GameServer.Data.Terrain;

namespace GameServer.Modules.Heist;

/// <summary>Event times of a Heist object's animations, from its .ao's AnimationController (e.g. a door's
/// <c>remove_blocking</c>, a chest's <c>drop_loot</c>): the moment the server applies what the event stands for.</summary>
static partial class HeistAnimations
{
    static readonly ConcurrentDictionary<string, Dictionary<(string Animation, string Event), int>> Events =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The time (ms) of <paramref name="name"/> in the model's <paramref name="animation"/>; null when the
    /// model, the animation or the event is not in the data.</summary>
    public static int? EventMs(string? model, string animation, string name) =>
        !string.IsNullOrEmpty(model) && Events.GetOrAdd(model, Load).TryGetValue((animation, name), out int ms) ? ms : null;

    /// <summary>The clip and event where a rogue's single-clip job skill lands (when the object gives way). Keyed by
    /// the rogue's .ao file name and the skill's GrantedEffects Id. The skill-to-clip link is in the .act, which is
    /// not in the game pack. Tibbs (HeistHeavyLifter1.act): HeavyStrike is groundslam_01 and Frenzy is attack_02.</summary>
    static readonly Dictionary<string, (string Clip, string Event)> Impacts = new(StringComparer.OrdinalIgnoreCase)
    {
        // A punch: attack_02 is the only Tibbs attack whose hit bone is his right wrist (R_wrist_jntBnd). The
        // others hit with R_Weapon. Its hit is its melee trail, since the clip has no contact event.
        ["HeistHeavyLifter1.ao|HeistTibbsMelee2"] = ("attack_02", "melee_trail"),
        // The weapon slammed down: groundslam_01's contact.
        ["HeistHeavyLifter1.ao|EAAHeistTibbsSmash"] = ("groundslam_01", "contact"),
    };

    /// <summary>When the rogue's single-clip <paramref name="skill"/> lands and how long it plays (s), with its
    /// clip stretched to the skill's <paramref name="castMs"/>. Null when the rogue, the skill or the clip is unknown.</summary>
    public static (double Impact, double Length)? ImpactSeconds(string? rogue, string skill, int castMs)
    {
        if (rogue is null || !Impacts.TryGetValue($"{Path.GetFileName(rogue.Replace('\\', '/'))}|{skill}", out var hit)) return null;
        return EventSeconds(rogue, hit.Clip, hit.Event, castMs);
    }

    /// <summary>When <paramref name="name"/> fires in the model's <paramref name="clip"/> and how long the clip plays
    /// (s), stretched to <paramref name="castMs"/> (0 keeps the clip's own length). Null when either is unknown.</summary>
    public static (double At, double Length)? EventSeconds(string? model, string clip, string name, int castMs)
    {
        if (ClipMs(model, clip) is not int ms || ms <= 0 || EventMs(model, clip, name) is not int at) return null;
        double scale = castMs > 0 ? castMs / (double)ms : 1;
        return (at * scale / 1000.0, ms * scale / 1000.0);
    }

    // Demolition (the user's retail check): the rogue sets the barrel down at its bomb_start_01's place_bomb, then
    // shields itself with EGHeistDemolitionistBarrelDetonate (place_cover_01 in Tibbs' and Vinderi's .act), and the
    // barrel blows up as the cover lands (its contact). The barrel's own explosion clip and how long its effect stays
    // (explode_door.amd / explode_chest.amd "animate", 1000 ms) come from their rigs.
    public const string PlaceClip = "bomb_start_01", PlaceEvent = "place_bomb", CoverClip = "place_cover_01", CoverEvent = "contact";
    public const string DoorBlast = "Metadata/Particles/monster_effects/League_Heist/demolition/explode_door.ao",
        ChestBlast = "Metadata/Particles/monster_effects/League_Heist/demolition/explode_chest.ao";
    // How long an explosion's effect object stays before it is removed, past its clip (s; Estimated).
    public const double BlastLinger = 1.0;

    static readonly ConcurrentDictionary<string, Dictionary<string, int>> Clips = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The length (ms) of the model's <paramref name="animation"/> clip in its rig (the .amd its
    /// AnimationController names); null when the model, the rig or the clip is not in the data.</summary>
    public static int? ClipMs(string? model, string animation) =>
        !string.IsNullOrEmpty(model) && Clips.GetOrAdd(model, LoadClips).TryGetValue(animation, out int ms) ? ms : null;

    static Dictionary<string, int> LoadClips(string model)
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (Controller(model) is not { } controller || Rig().Match(controller) is not { Success: true } rig) return result;
        string amd = rig.Groups["amd"].Value;
        // A game pack extracted before it held .amd files (game-pack 10) lacks the rig: callers fall back to the events.
        if (!GamePack.Covers(amd) || GamePack.Default.TryRead(amd) is not { } data)
        {
            Console.WriteLine($"[heist] {amd} is not in {GamePack.DefaultFile} (re-run scripts/dev/extract-data.ps1): {model}'s clip lengths are unknown");
            return result;
        }
        // An .amd lists each clip as its quoted name, once/loop and its length in ms.
        foreach (Match clip in Clip().Matches(TerrainText.Decode(data)))
            result.TryAdd(clip.Groups["name"].Value, int.Parse(clip.Groups["ms"].Value, CultureInfo.InvariantCulture));
        return result;
    }

    // The .ao's AnimationController section, or null.
    static string? Controller(string model)
    {
        if (GamePack.Default.TryRead(model) is not { } data) return null;
        string text = TerrainText.Decode(data);
        int start = text.IndexOf("\nAnimationController", StringComparison.Ordinal);
        if (start < 0) return null;
        int end = text.IndexOf("\n}", start + 1, StringComparison.Ordinal);
        return end < 0 ? text[start..] : text[start..end];
    }

    static Dictionary<(string, string), int> Load(string model)
    {
        var result = new Dictionary<(string, string), int>();
        if (Controller(model) is not { } controller) return result;
        foreach (Match anim in Animation().Matches(controller))
            foreach (Match hit in Event().Matches(anim.Groups["events"].Value))
                result.TryAdd((anim.Groups["name"].Value, hit.Groups["name"].Value),
                    (int)Math.Round(double.Parse(hit.Groups["t"].Value, CultureInfo.InvariantCulture) * 1000));
        return result;
    }

    [GeneratedRegex(@"""name""\s*:\s*""(?<name>[^""]+)""\s*,\s*""events""\s*:\s*\[(?<events>[^\]]*)\]")]
    private static partial Regex Animation();

    // A melee trail event has an end_time between its time and its name.
    [GeneratedRegex(@"""time""\s*:\s*(?<t>[0-9.eE+-]+)\s*,\s*(?:""end_time""\s*:\s*[0-9.eE+-]+\s*,\s*)?""name""\s*:\s*""(?<name>[^""]+)""")]
    private static partial Regex Event();

    [GeneratedRegex(@"\bmetadata\s*=\s*""(?<amd>[^""]+\.amd)""")]
    private static partial Regex Rig();

    [GeneratedRegex(@"""(?<name>[^""]+)""\s+(?:once|loop)\s+(?<ms>\d+)")]
    private static partial Regex Clip();
}
