using GameServer.Core;
using GameServer.Core.World;

public static partial class Game
{
    internal const uint DivinationFlaskDuration = Stat.DivinationBuffOnFlaskUsedDurationCs;

    internal sealed record DivinationFlaskBuff(ushort Row, uint[] Values, Dictionary<uint, int> Stats);
    sealed record ActiveDivinationFlaskBuff(GameArea Area, uint Owner, DivinationFlaskBuff Buff, double Until);

    internal static IReadOnlyList<DivinationFlaskBuff> DivinationFlaskPool { get; private set; } = [];
    static readonly RuleTable<Player, ActiveDivinationFlaskBuff> DivinationFlasks = new();

    internal static void LoadDivinationFlaskBuffs()
    {
        var templates = ClientTables.Table("BuffTemplates");
        var definitions = ClientTables.Table("BuffDefinitions");
        DivinationFlaskPool = ClientTables.Table("DivinationBuffTemplates").Select(entry =>
        {
            var template = templates[entry.Int("Buff")];
            var definition = definitions[template.Int("BuffDefinitionsKey")];
            var values = template.Ints("Buff_StatValues").ToArray();
            var keys = definition.Ints("GrantedStats").ToArray();
            if (keys.Length != values.Length)
                throw new InvalidDataException($"Divination buff {definition.Index} has {values.Length} values for {keys.Length} stats");
            var stats = keys.Zip(values).ToDictionary(pair => (uint)(pair.First + 1), pair => pair.Second);
            foreach (int flag in definition.Ints("GrantedFlags")) stats[(uint)(flag + 1)] = 1;
            if (stats.ContainsKey(Stat.ImmuneToStatusAilments)) stats[Stat.ImmuneToElementalAilments] = 1;
            if (stats.ContainsKey(Stat.GlobalPoisonOnHit)) stats[Stat.BaseChanceToPoisonOnHitPct] = 100;
            if (stats.GetValueOrDefault(Stat.AttackAndCastSpeedPlusPctForYouAndAlliesAffectedByYourAuras) is > 0 and var speed)
                stats[Stat.AttackAndCastSpeedPlusPct] = speed;
            return new DivinationFlaskBuff((ushort)definition.Index, values.Select(value => unchecked((uint)value)).ToArray(), stats);
        }).ToArray();
    }

    internal static ushort? ActiveDivinationFlaskRow(Player player, double now) =>
        DivinationFlasks.TryGetValue(player, out var state) && state.Until > now ? state.Buff.Row : null;

    static void UseDivinationFlaskBuffLocked(Player player, int durationCs, double now)
    {
        if (durationCs <= 0 || DivinationFlaskPool.Count == 0) return;
        var buff = DivinationFlaskPool[AreaRng(player).Next(DivinationFlaskPool.Count)];
        var area = player.Area;
        double seconds = durationCs / 100d;
        var effect = new ActiveDivinationFlaskBuff(area, player.Id, buff, now + seconds);
        if (DivinationFlasks.TryGetValue(player, out var previous) && previous.Buff.Row != buff.Row)
            previous.Area.Buffs.Clear(previous.Owner, previous.Buff.Row, previous.Owner);
        DivinationFlasks.AddOrUpdate(player, effect);
        area.Buffs.Set(player.Id, new(buff.Row, player.Id, Values: buff.Values, U68: Buff.Seconds(seconds)));
        MarkPlayerStats(player, PlayerStatStep.Sources);
        PresentStats(player);
        AfterSeconds(player, seconds, () =>
        {
            if (DivinationFlasks.TryGetValue(player, out var active) && ReferenceEquals(effect, active))
                ClearDivinationFlaskBuff(player);
        });
    }

    static void AddDivinationFlaskStats(Player player, Dictionary<uint, int> sources)
    {
        if (player.PlayerLife == 0 || !DivinationFlasks.TryGetValue(player, out var effect)) return;
        if (!ReferenceEquals(effect.Area, player.Area)) return;
        double remaining = effect.Until - AreaTime(player);
        if (remaining <= 0) return;
        StatsChangeIn(remaining);
        foreach (var (stat, value) in effect.Buff.Stats)
            sources[stat] = ActorScale.Saturate((long)sources.GetValueOrDefault(stat) + value);
    }

    internal static void DivinationFlaskKill(KillContext kill)
    {
        var player = kill.Player;
        double now = AreaTime(player);
        if (!kill.PlayerKill || !kill.Monster.Hostile || player.PlayerLife == 0
            || !DivinationFlasks.TryGetValue(player, out var active) || now >= active.Until
            || !RandomRolls.Chance(active.Buff.Stats.GetValueOrDefault(Stat.GainSoulEaterFor20SecondsOnKillPctChance),
                100, AreaRng(player))) return;
        player.SoulEater.GrantNearbyUntil(now + 20);
        MarkPlayerStats(player, PlayerStatStep.UtilityFlasks);
        PresentStats(player);
        PresentIn(player, 20);
    }

    static void ClearDivinationFlaskBuff(Player player)
    {
        if (!DivinationFlasks.TryGetValue(player, out var effect) || !DivinationFlasks.Remove(player)) return;
        effect.Area.Buffs.Clear(effect.Owner, effect.Buff.Row, effect.Owner);
        MarkPlayerStats(player, PlayerStatStep.Sources);
        if (!player.Closed && !player.LeavingArea && player.PlayerLife > 0) PresentStats(player);
    }
}
