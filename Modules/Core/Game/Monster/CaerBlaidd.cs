using GameServer.Core.Protocol.Instance;

public static class CaerBlaidd
{
    public const string Area = "MapWorldsUndergroundRiverUnique";
    const string Root = "Metadata/Monsters/Lion/LionMapWolf";
    internal const string Solus = Root + "FireBoss", Cold = Root + "ColdBossRevive", Lightning = Root + "LightningBossRevive";
    internal static readonly string Awake = Quests.InstanceFlag("caer-blaidd:final-pack-awake");
    // Encounter approach distance is server-side. Both native Revive clips are one second.
    const double WakeRange = 36, ReviveSeconds = 1;
    static readonly RuleTable<InstanceState, Pack> Packs = new();

    sealed class Pack
    {
        public readonly Dictionary<uint, SpawnedMonster> Members = [];
        public double? ReadyAt;
        public bool Finished;
    }

    internal static bool IsFinalPack(Player player, MonsterCatalog.Variety? variety) =>
        player.Layout.Id == Area && variety?.Id is Solus or Cold or Lightning;

    internal static bool Held(Player player, SpawnedMonster monster) =>
        monster.ScriptHeld && IsFinalPack(player, monster.Variety);

    internal static byte StartState(Player player, bool finalPack, byte otherwise) =>
        !finalPack ? otherwise : player.Instance.HasState(Awake) ? (byte)2 : (byte)1;

    internal static void Register(Player player, uint id, SpawnedMonster monster)
    {
        if (player.Instance.HasState(Awake)) return;
        if (monster.Variety?.Id is Cold or Lightning)
        {
            monster.EntranceGrace = true;
            monster.ScriptHeld = true;
            monster.BusyUntil = double.PositiveInfinity;
        }
        Packs.GetOrCreateValue(player.Instance).Members[id] = monster;
    }

    internal static bool ShouldWake(SpawnedMonster solus, (int X, int Y) observer, double now)
    {
        var origin = solus.Walk.Position(now);
        double dx = (double)origin.X - observer.X, dy = (double)origin.Y - observer.Y;
        return solus.Aggro || solus.Dead || solus.Life < solus.MaxLife || dx * dx + dy * dy <= WakeRange * WakeRange;
    }

    public static async Task Tick(Player player)
    {
        if (!Game.CurrentGameWork || !player.Connection.PlayerSent || player.Closed || player.LeavingArea || player.Paused
            || player.PendingTransfer is not null || player.RageRetired || player.PlayerLife == 0) return;
        await Step(player, Game.AreaTime(player));
    }

    internal static async Task Step(Player player, double now)
    {
        if (!Packs.TryGetValue(player.Instance, out var pack))
        {
            // The actors and their area-clock deadlines outlive a reload of the game module.
            pack = Packs.GetOrCreateValue(player.Instance);
            foreach (var (id, member) in player.Area.Monsters)
                if (member.OriginallyHostile && member.Rarity == MonsterRarity.Unique && IsFinalPack(player, member.Variety))
                    pack.Members[id] = member;
            if (player.Instance.HasState(Awake))
            {
                pack.ReadyAt = now;
                foreach (var (id, member) in pack.Members)
                {
                    if (!Held(player, member) || !Game.MonsterPresent(player, id, member)) continue;
                    if (member.Variety?.Id is Cold or Lightning && double.IsFinite(member.BusyUntil))
                        pack.ReadyAt = Math.Max(pack.ReadyAt.Value, member.BusyUntil);
                    if (player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin) && origin.Object.TransitionState != 2)
                        await CampaignBossHelpers.SetMonsterTransition(player, id, member, 2, "Caer Blaidd pack resumes");
                }
            }
        }
        if (pack.Finished) return;
        if (pack.ReadyAt is { } ready)
        {
            if (now < ready) return;
            foreach (var member in pack.Members.Values.Where(m => Held(player, m)))
            {
                member.ScriptHeld = false;
                if (member.Variety?.Id is Cold or Lightning)
                {
                    member.EntranceGrace = false;
                    member.BusyUntil = now;
                }
            }
            pack.Finished = true;
            pack.Members.Clear();
            return;
        }

        var solus = pack.Members.Values.FirstOrDefault(m => m.Variety?.Id == Solus);
        if (solus is null || Game.InGracePeriod(player) || !ShouldWake(solus, player.Walk.Position(now), now)
            || !player.Instance.SetState(Awake)) return;
        pack.ReadyAt = now + ReviveSeconds;
        var living = pack.Members.Where(p => Game.MonsterPresent(player, p.Key, p.Value)).ToArray();
        foreach (var (_, member) in living)
        {
            member.ScriptHeld = true;
            // Solus may already be mid-action. Only replace the revived wolves' indefinite wait.
            if (member.Variety?.Id is Cold or Lightning) member.BusyUntil = pack.ReadyAt.Value;
        }
        foreach (var (id, member) in living)
            await CampaignBossHelpers.SetMonsterTransition(player, id, member, 2, "Caer Blaidd pack awakens");
    }
}
