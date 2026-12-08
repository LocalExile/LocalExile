using GameServer.Core.Protocol.Instance;
using static CampaignBossHelpers;
using static Game;

public static class SareshPillars
{
    public const int Start = 8382;
    public const int Summon = 3679;
    public const int Mid = 7702;
    public const int Final = 7703;
    public const int Variety = 10537;
    public const int BodyCast = 8379;
    public const double Lifetime = 15;
    internal const double Windup = 2.4;
    const string Art = "Metadata/Effects/Spells/monsters_effects/League_Faridun/Saresh/";
    internal const string MidArt = Art + "flesh_column_mid_explosion.ao";
    internal const string FinalArt = Art + "flesh_column_explosion.ao";

    public static bool Handles(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 10536 && effect is Start or Summon or Mid or Final;

    public static (double Offset, int Effect) Contact(int eventIndex) => eventIndex switch
    {
        0 => (.873, Mid),
        1 => (.946, Mid),
        2 => (1.060, Final),
        _ => throw new ArgumentOutOfRangeException(nameof(eventIndex)),
    };
}

public static partial class Game
{
    sealed class PillarSequence
    {
        public double CastAt = double.NaN;
        public int Next;
    }

    static readonly RuleTable<SpawnedMonster, PillarSequence> SareshPillarSequences = new();
    static readonly RuleTable<GameArea, List<TimedEffect>> SareshPillarVisuals = new();

    internal static Task ExpireSareshPillarEffects(Player player, double now) =>
        SareshPillarVisuals.TryGetValue(player.Area, out var effects) ? ExpireEffects(player, effects, now) : Task.CompletedTask;

    internal static async Task SpawnSareshPillar(Player player, uint owner, SpawnedMonster saresh, (int X, int Y) aim)
    {
        var skills = SkillsFor(player);
        if (MonsterSummonOf(skills, SareshPillars.Summon, saresh.Level) is not { Variety: SareshPillars.Variety } recipe
            || Monsters.Find(recipe.Variety.ToString()) is not { Supported: true } body)
            return;
        var start = WalkableNear(player, aim);
        var release = recipe with { NoRewards = true, DiesWithParent = true, DiesWhenParentDeleted = true };
        var action = skills.FindByRow(0x4000, SareshPillars.BodyCast, skills.MaxLevelAt(SareshPillars.BodyCast, saresh.Level), []);
        if (action is null) return;
        await SpawnMonster(player, body, saresh.Level, MonsterRarity.Normal, start.X, start.Y,
            scripted: true, nonBlocking: true, instanceOwned: true, ownedSkills: [action], ownedMaximumLife: 1,
            extraStats: [(Stat.HideMiniLifeBar, 1), (Stat.BaseCannotBeDamaged, 1), (Stat.IsHiddenMonster, 1)],
            ownedAdmission: () => MonsterSummonerCurrentLocked(player, owner, saresh),
            owned: (_, pillar) =>
            {
                RegisterMonsterSummonLocked(pillar, owner, saresh, release);
                pillar.ExpiresAt = AreaTime(player) + SareshPillars.Lifetime;
                pillar.DamageImmune = true;
            });
    }

    internal static async Task TickSareshPillars(Player player, uint owner, SpawnedMonster saresh, double now)
    {
        var pillars = player.Area.Monsters.Where(kv => kv.Value.Variety?.Row == SareshPillars.Variety
            && kv.Value.SummonerId == owner && !kv.Value.Dead && kv.Value.ExpiresAt > now).ToArray();
        foreach (var (id, pillar) in pillars)
        {
            var state = SareshPillarSequences.GetValue(pillar, _ => new());
            if (state.Next >= 3 || !MonsterPresent(player, owner, saresh)) continue;
            if (double.IsNaN(state.CastAt))
            {
                if (now < pillar.ExpiresAt - SareshPillars.Lifetime + SareshPillars.Windup) continue;
                var from = pillar.Walk.Position(now);
                state.CastAt = now;
                await SendWorldRecord(player, id, InstanceProtocol.ActionStartedNow(id,
                    from.X, from.Y, from.X, from.Y, 0x4000, player.NextActionSequence(), player.MonsterOrderFlags, 0), null);
            }
            var contact = SareshPillars.Contact(state.Next);
            if (now < state.CastAt + contact.Offset) continue;
            state.Next++;
            var at = pillar.Walk.Position(now);
            bool final = contact.Effect == SareshPillars.Final;
            var effects = SareshPillarVisuals.GetValue(player.Area, _ => []);
            await SpawnTimedEffect(player, effects, at, final ? SareshPillars.FinalArt : SareshPillars.MidArt, now + 1);
            await LandSareshPhase(player, owner, saresh, contact.Effect, at, final ? 24 : 16,
                MonsterActionSequence, GameServer.Core.World.DamageType.Chaos);
        }
    }
}
