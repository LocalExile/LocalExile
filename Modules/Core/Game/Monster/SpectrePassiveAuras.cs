using GameServer.Core;

public static partial class Game
{
    const string ForestWarriorOnslaught = "ForestWarriorOnslaught";

    sealed class SpectrePassiveAuras(PlayerMinions.Aura[] passive)
    {
        public readonly PlayerMinions.Aura[] Passive = passive;
        public PlayerMinions.Aura[] Active = [];
        public PlayerMinions.Aura[] Presence = [];
        public PlayerMinions.Aura[] Combined = passive;
    }

    static readonly RuleTable<GolemState.Golem, SpectrePassiveAuras> SpectrePassiveAuraStates = new();
    static readonly RuleTable<Player, GameArea> SpectreOnslaughtPlayers = new();
    static Dictionary<int, PlayerMinions.Aura[]> SpectrePassiveAurasByVariety = [];

    static void LoadSpectrePassiveAuras()
    {
        var templates = ClientTables.TableOrEmpty("BuffTemplates");
        PlayerMinions.Aura FromTemplate(string id, string family, ushort row, uint key, int value, int radius = 60)
        {
            foreach (var template in templates)
            {
                if (template.Text("Id") != id) continue;
                var values = template.Ints("Buff_StatValues");
                if (values.Length > 0) value = values[0];
                radius = template.Int("AuraRadius");
                break;
            }
            return NativeMinionAura(family, row, radius, [(key, value)]);
        }

        int painRadius = 80, painCritMulti = 30;
        foreach (var entry in ClientTables.TableOrEmpty("AddBuffToTargetVarieties"))
        {
            if (entry.Int("BuffDefinitions") != 2381 || entry.Int("__col3") is not (> 0 and var r)) continue;
            var values = entry.Ints("__col1");
            if (values.Length > 0) painCritMulti = values[0];
            painRadius = r;
            break;
        }
        var painArtist = NativeMinionAura("PainArtistCriticalMultiplier", 2381, painRadius,
            [(Stat.BaseCriticalStrikeMultiplierPlus, painCritMulti)]) with { AffectsSource = false };
        var spirit = FromTemplate("AzmeriKudukuLuckyLightningDamage", "SpiritOfFortuneLuck", 2403,
            Stat.ExtraDamageRollsWithLightningDamage, 1);
        var officer = FromTemplate("NearbyAlliesReducedColdDamageTakenAzmeriAdmiral", "AegisOfTheSea", 2493,
            Stat.ColdDamageTakenPlusPct, -5, radius: 30) with { AffectsSource = false };
        var impale = FromTemplate("AzmeriSwordAttackImpaleChance", "DancingSwordImpaleChance", 2406,
            Stat.AttacksImpaleOnHitPctChance, 20);
        var impaleEffect = FromTemplate("AzmeriSwordImpaleEffect", "DancingSwordImpaleEffect", 2404,
            Stat.ImpaleDebuffEffectPlusPct, 30);
        int onslaughtRadius = 60;
        uint[] onslaughtValues = [20, 20, 20];
        foreach (var template in templates)
        {
            if (template.Text("Id") != "AzmeriVikingOnslaught") continue;
            var values = template.Ints("Buff_StatValues");
            if (values.Length > 0) onslaughtValues = [.. values.Select(v => unchecked((uint)v))];
            if (template.Int("AuraRadius") is > 0 and var r) onslaughtRadius = r;
            break;
        }
        var onslaught = new PlayerMinions.Aura(ForestWarriorOnslaught, 215, onslaughtRadius, [(Stat.CurrentlyHasOnslaught, 1)])
        { SharesWithAllies = true, BuffValues = onslaughtValues };
        SpectrePassiveAurasByVariety = new()
        {
            [10221] = [painArtist], [10222] = [painArtist], [10236] = [spirit],
            [10269] = [onslaught], [10272] = [officer], [10281] = [impale], [10282] = [impale, impaleEffect],
        };
    }

    static PlayerMinions.Aura[] WithSpectrePassiveAuras(GolemState.Golem source, PlayerMinions.Aura[] active)
    {
        var passive = source.Monster.Variety is { } body ? SpectrePassiveAurasByVariety.GetValueOrDefault(body.Row, []) : [];
        var presence = FarrulPresence(source);
        if (passive.Length == 0 && presence.Length == 0 && !SpectrePassiveAuraStates.TryGetValue(source, out _)) return active;
        var state = SpectrePassiveAuraStates.GetValue(source, _ => new(passive));
        if (!ReferenceEquals(state.Active, active) || !ReferenceEquals(state.Presence, presence))
        {
            state.Active = active;
            state.Presence = presence;
            state.Combined = [.. state.Passive, .. presence, .. active];
        }
        return state.Combined;
    }

    static void UpdateSpectreOnslaught(Player player)
    {
        if (player.Frames.Area is { } area && !InTown(player)
            && SharedMinionAurasReaching(player, player.Id).Any(aura => aura.EffectId == ForestWarriorOnslaught))
            SpectreOnslaughtPlayers.AddOrUpdate(player, area);
        else SpectreOnslaughtPlayers.Remove(player);
    }

    static void ClearSpectreOnslaught(Player player)
    {
        if (SpectreOnslaughtPlayers.Remove(player))
            MarkPlayerStats(player, PlayerStatStep.Onslaught);
    }

    static bool HasSpectreOnslaught(Player player) =>
        player.PlayerLife > 0 && !InTown(player)
        && SpectreOnslaughtPlayers.TryGetValue(player, out var area)
        && ReferenceEquals(area, player.Frames.Area);

    static IEnumerable<UtilityFlasks.Source> SpectreOnslaughtSources(Player player, Func<uint, int> character) =>
        HasSpectreOnslaught(player) && ItemsFor(player).Onslaught is { } onslaught
            ? UtilityFlasks.OnslaughtSources(onslaught, Math.Max(0, 1 + character(Stat.OnslaughtEffectPlusPct) / 100d)) : [];
}
