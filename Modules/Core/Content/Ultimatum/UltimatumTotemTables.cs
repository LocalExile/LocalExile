using System.Globalization;
using System.Text.RegularExpressions;
using GameServer.Core;

namespace GameServer.Modules.Ultimatum;

public static partial class UltimatumTables
{
    public sealed record TotemGrant(int Effect, ushort Row, double Seconds, double Radius, IReadOnlyDictionary<uint, int> Stats);
    public sealed record TotemConfig(MonsterCatalog.Variety Variety, TotemGrant Allies, TotemGrant Enemies);
    static readonly Dictionary<ushort, TotemConfig> totems = [];
    public static TotemConfig? Totem(ushort hash) => totems.GetValueOrDefault(hash);
    static readonly Regex TotemCommand = new(@"AddBuff\(\s*(ultimatum_(?:physical|elemental)_charge)\s*,\s*(\d+(?:\.\d+)?)\s*,\s*(-?\d+(?:\s*,\s*-?\d+)*)\s*\)",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    static void LoadTotemData()
    {
        totems.Clear();
        foreach (var choice in Modifiers.Where(m => m.Id is "PhysTotemDaemon" or "EleTotemDaemon"))
        {
            var modifier = ClientTables.Table("UltimatumModifiers")[choice.Row];
            if (modifier.IntOrNull("DaemonSpawningData") is not int spawn
                || ClientTables.Table("DaemonSpawningData").Row(spawn) is not { } data
                || data.Ints("MonsterVarieties") is not [int monster]) continue;
            string? id = ClientTables.Table("MonsterVarieties")[monster].TextOrNull("Id");
            if (id is null || global::Game.Monsters.Find(id) is not { Supported: true, GrantedEffects.Count: 2 } variety) continue;
            var grants = variety.GrantedEffects.Select(TotemGrantOf).ToArray();
            if (grants is [TotemGrant allies, TotemGrant enemies]) totems[choice.Hash] = new(variety, allies, enemies);
        }
    }

    static TotemGrant? TotemGrantOf(int effect)
    {
        var granted = ClientTables.Table("GrantedEffects")[effect];
        string variation = granted.Int("SkillID").ToString(CultureInfo.InvariantCulture);
        var row = ClientTables.TableOrEmpty("ExecuteGEAL").FirstOrDefault(r => r.TextOrNull("Id") == variation);
        if (row.TextOrNull("ScriptCommand") is not string command || TotemCommand.Match(command) is not { Success: true } match) return null;
        string buff = match.Groups[1].Value;
        var definition = ClientTables.Table("BuffDefinitions").FirstOrDefault(r => r.TextOrNull("Id") == buff);
        int[] keys = definition.Ints("GrantedStats");
        int[] values = match.Groups[3].Value.Split(',').Select(v => int.Parse(v.Trim(), CultureInfo.InvariantCulture)).ToArray();
        double seconds = double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        double radius = row.Int("__col5");
        if (keys.Length != values.Length || keys.Length == 0 || seconds <= 0 || radius <= 0) return null;
        var stats = keys.Zip(values).ToDictionary(p => (uint)(p.First + 1), p => p.Second);
        if (stats.TryGetValue(Stat.AttackCastMovementSpeedPlusPct, out int speed))
            foreach (uint key in new[] { Stat.AttackSpeedPlusPct, Stat.BaseCastSpeedPlusPct, Stat.BaseMovementVelocityPlusPct })
                stats[key] = stats.GetValueOrDefault(key) + speed;
        return new(effect, checked((ushort)definition.Index), seconds, radius, stats);
    }
}
