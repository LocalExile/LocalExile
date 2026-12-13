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

    static Dictionary<(string, string), int> Load(string model)
    {
        var result = new Dictionary<(string, string), int>();
        if (GamePack.Default.TryRead(model) is not { } data) return result;
        string text = TerrainText.Decode(data);
        int start = text.IndexOf("\nAnimationController", StringComparison.Ordinal);
        if (start < 0) return result;
        int end = text.IndexOf("\n}", start + 1, StringComparison.Ordinal);
        foreach (Match anim in Animation().Matches(end < 0 ? text[start..] : text[start..end]))
            foreach (Match hit in Event().Matches(anim.Groups["events"].Value))
                result.TryAdd((anim.Groups["name"].Value, hit.Groups["name"].Value),
                    (int)Math.Round(double.Parse(hit.Groups["t"].Value, CultureInfo.InvariantCulture) * 1000));
        return result;
    }

    [GeneratedRegex(@"""name""\s*:\s*""(?<name>[^""]+)""\s*,\s*""events""\s*:\s*\[(?<events>[^\]]*)\]")]
    private static partial Regex Animation();

    [GeneratedRegex(@"""time""\s*:\s*(?<t>[0-9.eE+-]+)\s*,\s*""name""\s*:\s*""(?<name>[^""]+)""")]
    private static partial Regex Event();
}
