using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

public static class EstuarySplit
{
    public const string Area = "MapWorldsEstuary";
    const int Sumter = 76;
    const int SplitCast = 6171;
    static readonly string[] Forms =
    [
        "Metadata/Monsters/Bandits/FrostfireMageFireForm",
        "Metadata/Monsters/Bandits/FrostfireMageFrostForm",
    ];
    static readonly RuleTable<SpawnedMonster, Split> Splits = new();

    sealed class Split
    {
        public double Contact;
        public (int X, int Y) Origin;
        public bool WasNonBlocking;
        public uint[] Children { get; } = new uint[Forms.Length];
    }

    public static bool Continuation(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == Sumter && effect == SplitCast;

    public static LifePhaseGate? Phases(string area, MonsterCatalog.Variety variety) =>
        area == Area && variety.Row == Sumter ? new([66, 33]) : null;

    public static async Task Tick(Player player)
    {
        if (!CurrentGameWork || player.Paused || player.Closed || player.LeavingArea || !IsMonsterRunner(player)) return;
        var found = player.Area.Monsters.FirstOrDefault(entry =>
            entry.Value.Variety?.Row == Sumter && !entry.Value.Dead && entry.Value.Life > 0);
        if (found.Value is not { LifePhases: { } phases } boss || !MonsterPresent(player, found.Key, boss)) return;
        uint owner = found.Key;
        double now = AreaTime(player);
        var split = Splits.GetValue(boss, _ => new());
        if (!phases.Active)
        {
            using (ProjectileMutation(player))
            {
                if (!phases.Begin(boss.Life, boss.MaxLife)) return;
                Array.Clear(split.Children);
                split.Origin = boss.Walk.Position(now);
                split.Contact = now + 1;
                split.WasNonBlocking = boss.NonBlocking;
                boss.ActionGeneration++;
                boss.ClientSwingAt = null;
                boss.Walk.Teleport(split.Origin.X, split.Origin.Y, now);
                boss.BusyUntil = double.PositiveInfinity;
            }

            if (boss.Kit.FirstOrDefault(skill => skill.Effect == SplitCast) is { } cast)
            {
                var at = split.Origin;
                await SendWorldRecord(player, owner, InstanceProtocol.ActionStartedNow(owner, at.X, at.Y,
                    at.X, at.Y, cast.Attack.SkillId, player.NextActionSequence(), player.MonsterOrderFlags, owner),
                    "[Estuary] Sumter splits", () => MonsterPresent(player, owner, boss));
            }
            return;
        }

        if (now < split.Contact) return;
        if (!boss.WorldHidden)
        {
            boss.NonBlocking = true;
            await SetWorldHidden(player, owner, boss, true);
        }
        int phase = phases.Completed;
        for (int slot = 0; slot < Forms.Length; slot++)
        {
            if (split.Children[slot] != 0) continue;
            if (Monsters.Find(Forms[slot]) is not { } form) return;
            int index = slot;
            var at = CampaignBossHelpers.WalkableNear(player, (split.Origin.X + (slot == 0 ? -7 : 7), split.Origin.Y));
            uint child = await SpawnMonster(player, form, boss.Level, MonsterRarity.Normal, at.X, at.Y,
                instanceOwned: true, extraKit: BossKits.SummonKit(player, form, boss.Level),
                owned: (id, monster) =>
                {
                    split.Children[index] = id;
                    monster.SummonerId = owner;
                    monster.NoRewards = true;
                    monster.Aggro = true;
                },
                ownedAdmission: () => MonsterPresent(player, owner, boss) && phases.Active
                    && phases.Completed == phase && split.Children[index] == 0,
                ownedCurrent: () => MonsterPresent(player, owner, boss) && phases.Active && phases.Completed == phase);
            if (child == 0) return;
        }
        if (split.Children.Any(id => player.Area.Monsters.GetValueOrDefault(id) is { Dead: false, Life: > 0 })) return;

        using (ProjectileMutation(player))
        {
            if (!MonsterPresent(player, owner, boss)) return;
            phases.Finish();
            boss.NonBlocking = split.WasNonBlocking;
            boss.BusyUntil = now;
            boss.Aggro = true;
        }
        await SetWorldHidden(player, owner, boss, false);
    }
}
