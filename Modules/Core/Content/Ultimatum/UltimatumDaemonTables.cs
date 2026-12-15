using GameServer.Core;

namespace GameServer.Modules.Ultimatum;

public static partial class UltimatumTables
{
    public enum DaemonKind { Cloud, BloodRing, Sand, Graveyard, Frost, Flame, Saw, Revenant }
    public sealed record DaemonConfig(DaemonKind Kind, MonsterCatalog.Variety Variety, int Count, int Rank, double Interval, int EmitterEffect = -1)
    {
        public bool TrialGraveyard { get; init; }
    }
    static readonly Dictionary<ushort, DaemonConfig> daemons = [];
    public static DaemonConfig? Daemon(ushort hash) => daemons.GetValueOrDefault(hash);

    static void LoadDaemonData()
    {
        daemons.Clear();
        foreach (var choice in Modifiers)
        {
            var kind = choice.Id switch
            {
                var id when id.StartsWith("ChaosCloudDaemon", StringComparison.Ordinal) => DaemonKind.Cloud,
                var id when id.StartsWith("AltarDaemon", StringComparison.Ordinal) => DaemonKind.BloodRing,
                var id when id.StartsWith("QuicksandDaemon", StringComparison.Ordinal) => DaemonKind.Sand,
                var id when id.StartsWith("GraveyardDaemon", StringComparison.Ordinal) => DaemonKind.Graveyard,
                var id when id.StartsWith("RevenantDaemon", StringComparison.Ordinal) => DaemonKind.Revenant,
                var id when id.StartsWith("FrostInfectionDaemon", StringComparison.Ordinal) => DaemonKind.Frost,
                var id when id.StartsWith("FlamespitterDaemon", StringComparison.Ordinal) => DaemonKind.Flame,
                var id when id.StartsWith("SawbladeDaemon", StringComparison.Ordinal) => DaemonKind.Saw,
                _ => (DaemonKind?)null,
            };
            if (kind is null) continue;
            bool trialGraveyard = kind == DaemonKind.Graveyard && choice.Id.EndsWith("Trial", StringComparison.Ordinal);
            char tier = trialGraveyard ? choice.Id[^6] : choice.Id[^1];
            if (tier is < '1' or > '9') continue;
            var row = ClientTables.Table("UltimatumModifiers")[choice.Row];
            if (row.IntOrNull("DaemonSpawningData") is not int spawn
                || ClientTables.Table("DaemonSpawningData").Row(spawn) is not { } data
                || data.Ints("MonsterVarieties") is not [int monster]) continue;
            var variety = global::Game.Monsters.Find(ClientTables.Table("MonsterVarieties")[monster].Text("Id") ?? "");
            if (kind == DaemonKind.Revenant) variety = global::Game.Monsters.Find("Metadata/Monsters/LeagueUltimatum/Wraith/Revenant");
            if (variety is not { Supported: true } || kind != DaemonKind.Graveyard && variety.GrantedEffects is not { Count: > 0 }) continue;
            int rank = tier - '0';
            int emitter = variety.GrantedEffects?.FirstOrDefault() ?? -1;
            int count = kind == DaemonKind.Sand ? 1 : Math.Clamp(data.Int("__col2"), 1, 5);
            if (kind == DaemonKind.Saw)
            {
                int behaviour = ClientTables.Table("GrantedEffects")[emitter].Int("SkillID");
                var moving = ClientTables.Table("MoveDaemon").FirstOrDefault(r => r.Int("__col0") == behaviour);
                if (moving.IntOrNull("MonsterVarietiesKeys") is not int child) continue;
                variety = global::Game.Monsters.Find(ClientTables.Table("MonsterVarieties")[child].Text("Id") ?? "");
                if (variety is not { Supported: true }) continue;
                count = Math.Clamp(moving.Int("__col1"), 1, 8);
            }
            if (kind == DaemonKind.Frost)
            {
                // DaemonSpawningData names the periodic summoner. Its child owns
                // the charged state and the cold hit (including rank IV's freeze).
                if (Skills.MonsterSummon(emitter, 1) is not { } summon
                    || global::Game.Monsters.Find(summon.Variety.ToString()) is not { Supported: true, GrantedEffects.Count: 1 } pustule)
                    continue;
                variety = pustule;
                count = summon.Count;
            }
            daemons[choice.Hash] = new(kind.Value, variety, count, rank,
                kind == DaemonKind.Sand ? Math.Max(.1, data.Int("__col4") / 1000d) : 0, emitter) { TrialGraveyard = trialGraveyard };
        }
    }
}
