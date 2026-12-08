using GameServer.Core.Protocol.Instance;
using static CampaignBossHelpers;
using static Game;

static class BasilicaStatues
{
    internal const string Area = "MapWorldsBasilica";
    const int Raise = 6326, Summon = 6321, Clear = 6654, StatueRow = 5480;
    const string Root = "Metadata/Monsters/AvariusCasticus/";
    const string Templar = "Metadata/Monsters/AvariusMinion/EnlightenedDuelist_";
    const string RangedTemplar = "Metadata/Monsters/AvariusMinion/EnlightenedDuelistRanged";
    static readonly RuleTable<SpawnedMonster, Statues> Encounters = new();

    sealed class Statues
    {
        public required (int X, int Y)[] Points;
        public required (int X, int Y, string Variety)[][] Formations;
        public int UsedStatues, Charges;
        public uint ActiveStatue;
        public (int X, int Y) ActivePoint;
        public bool Cleared;
    }

    internal static bool Skill(MonsterCatalog.Variety? variety, int effect) =>
        variety?.Row == 5467 && effect is Raise or Summon or Clear;

    static Statues State(Player player, SpawnedMonster boss) => Encounters.GetValue(boss, _ =>
    {
        var placed = AreaPlacements(player);
        return new()
        {
            Points = placed.Of(Root + "AvariusStatueSpawner").Select(point => (point.X, point.Y)).Distinct().ToArray(),
            Formations = Enumerable.Range(1, 5).Select(group =>
            {
                string marker = Root + "AvariusTemplarMarker" + group;
                return placed.Of(marker).Select(point => (point.X, point.Y, Templar))
                    .Concat(placed.Of(marker + "Ranged").Select(point => (point.X, point.Y, RangedTemplar)))
                    .Distinct().ToArray();
            }).Where(formation => formation.Length > 0).ToArray(),
        };
    });

    internal static bool Usable(Player player, SpawnedMonster boss, int effect)
    {
        if (player.Layout.Id != Area) return false;
        var state = State(player, boss);
        if (state.Cleared || state.Formations.Length == 0) return false;
        return effect switch
        {
            Raise => state.Charges == 0 && state.UsedStatues < state.Points.Length,
            Summon => state.Charges > 0,
            Clear => state.Charges == 0 && state.Points.Length > 0 && state.UsedStatues == state.Points.Length,
            _ => false,
        };
    }

    internal static async Task Resolve(Player player, uint id, SpawnedMonster boss, int action, int effect)
    {
        if (!Usable(player, boss, effect)) return;
        var area = player.Area;
        var state = State(player, boss);
        bool Current() => ReferenceEquals(player.Area, area) && MonsterActionCurrent(player, id, boss, action);

        if (effect == Raise)
        {
            int gain = ArenaHazards.Stat(player, Raise, boss.Level, Stat.Of("gain_consume_charges_on_skill_use"));
            if (gain <= 0) return;
            var point = state.Points[state.UsedStatues];
            uint statueId = area.Monsters.Where(entry => entry.Value.Variety?.Row == StatueRow && !entry.Value.Dead
                && Dist(entry.Value.SpawnAnchor, point) <= 4).Select(entry => entry.Key).FirstOrDefault();
            if (statueId == 0)
                statueId = await SpawnAdd(player, InnocenceEncounter.DormantStatue, boss.Level,
                    point, id, entranceGrace: true, ownedCurrent: Current);
            if (!Current() || !area.Monsters.TryGetValue(statueId, out var statue)) return;
            using (ProjectileMutation(player))
            {
                if (!Current()) return;
                statue.Aggro = false;
                statue.EntranceGrace = true;
                SetInvulnerable(player, statueId, statue, true);
                state.ActiveStatue = statueId;
                state.ActivePoint = point;
                state.Charges = Math.Min(1, gain);
                state.UsedStatues++;
            }
            await SetMonsterTransition(player, statueId, statue, 3);
            return;
        }
        if (effect == Summon)
        {
            int cost = ArenaHazards.Stat(player, Summon, boss.Level, Stat.Of("expend_consume_charges_on_skill_use"));
            using (ProjectileMutation(player))
            {
                if (!Current() || cost <= 0 || state.Charges < cost) return;
                state.Charges -= cost;
            }
            var formation = state.Formations.MinBy(group =>
                group.Average(point => Dist(state.ActivePoint, (point.X, point.Y))))!;
            uint consumed = state.ActiveStatue;
            state.ActiveStatue = 0;
            if (consumed != 0) await RetireMonsters(player, [consumed]);
            foreach (var point in formation)
            {
                if (!ReferenceEquals(player.Area, area) || !MonsterPresent(player, id, boss)) return;
                await SpawnAdd(player, point.Variety, boss.Level, (point.X, point.Y), id,
                    ownedCurrent: () => ReferenceEquals(player.Area, area) && MonsterPresent(player, id, boss));
            }
            return;
        }
        if (!Current()) return;
        state.Cleared = true;
        var statues = area.Monsters.Where(entry => entry.Value.Variety?.Row == StatueRow && !entry.Value.Dead
            && state.Points.Any(point => Dist(point, entry.Value.SpawnAnchor) <= 4)).Select(entry => entry.Key).ToArray();
        await RetireMonsters(player, statues);
    }
}
