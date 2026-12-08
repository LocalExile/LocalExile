using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    internal const string LyciusArea = "MapWorldsLair";
    const string LyciusWolf = "Metadata/Monsters/Talisman/TalismanWolfKingWolfFormMapBossSimplified";
    const double WolfFormDuration = 8;
    static readonly RuleTable<SpawnedMonster, WolfForm> LyciusForms = new();

    sealed class WolfForm
    {
        public double Until;
        public uint Wolf;
        public bool WasNonBlocking;
    }

    internal static async Task BeginLyciusWolfForm(Player player, uint id, SpawnedMonster boss, int action)
    {
        if (player.Layout.Id != LyciusArea || Monsters.Find(LyciusWolf) is not { } form) return;
        var state = LyciusForms.GetValue(boss, _ => new());
        double now = AreaTime(player);
        var at = boss.Walk.Position(now);
        uint wolf = await SpawnMonster(player, form, boss.Level, MonsterRarity.Normal, at.X, at.Y,
            instanceOwned: true, extraKit: BossKits.SummonKit(player, form, boss.Level),
            ownedAdmission: () => state.Wolf == 0 && MonsterActionCurrent(player, id, boss, action),
            owned: (wolfId, wolfForm) =>
            {
                wolfForm.NoRewards = true;
                wolfForm.SummonerId = id;
                wolfForm.Aggro = true;
                CampaignBossHelpers.SetInvulnerable(player, wolfId, wolfForm, true);
                state.Wolf = wolfId;
                state.Until = AreaTime(player) + WolfFormDuration;
                state.WasNonBlocking = boss.NonBlocking;
                boss.NonBlocking = true;
                boss.BusyUntil = double.PositiveInfinity;
                boss.ActionGeneration++;
                boss.ClientSwingAt = null;
                CampaignBossHelpers.SetInvulnerable(player, id, boss, true);
            });
        if (wolf == 0 || state.Wolf != wolf) return;
        await SetWorldHidden(player, id, boss, true);
    }

    internal static async Task TickLyciusWolfForm(Player player)
    {
        if (!CurrentGameWork || player.Paused || player.Closed || player.LeavingArea || !IsMonsterRunner(player)) return;
        var found = player.Area.Monsters.FirstOrDefault(entry => entry.Value.Variety?.Row == 4907 && !entry.Value.Dead);
        if (found.Value is not { } boss || !MonsterPresent(player, found.Key, boss)) return;
        var state = LyciusForms.GetValue(boss, _ => new());
        double now = AreaTime(player);
        if (state.Wolf == 0 || now < state.Until) return;

        uint wolf = state.Wolf;
        var at = player.Area.Monsters.GetValueOrDefault(wolf)?.Walk.Position(now) ?? boss.Walk.Position(now);
        await CampaignBossHelpers.RetireMonsters(player, [wolf]);
        Task reveal;
        using (ProjectileMutation(player))
        {
            if (!MonsterPresent(player, found.Key, boss)) return;
            state.Wolf = 0;
            boss.Walk.Teleport(at.X, at.Y, now);
            boss.LastTarget = null;
            boss.BusyUntil = now;
            boss.NonBlocking = state.WasNonBlocking;
            CampaignBossHelpers.SetInvulnerable(player, found.Key, boss, false);
            reveal = SetWorldHidden(player, found.Key, boss, false);
        }
        await reveal;
    }
}

public static partial class MonsterSkills
{
    internal const int LyciusWolfCast = 5618;
}
