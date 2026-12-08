using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static CampaignBossHelpers;
using static Game;

public static class TerraceMirrors
{
    public const string Area = "MapWorldsTerrace";
    const int Varhesh = 6063, Split = 6796;
    const string Reflection = "Metadata/Monsters/Frog/FrogGod/SilverFrogImageMap";
    const string Spawner = "Metadata/Monsters/Frog/FrogGod/FrogImageSpawner";
    static readonly RuleTable<SpawnedMonster, Mirrors> Encounters = new();

    sealed class Mirrors
    {
        public double At;
        public bool WasNonBlocking;
        public (int X, int Y) Origin;
        public (int X, int Y)[] Placements = [];
        public uint[] Images = [];
    }

    public static bool Continuation(MonsterCatalog.Variety variety, int effect) => variety.Row == Varhesh && effect == Split;

    public static LifePhaseGate? Phases(string area, MonsterCatalog.Variety variety) =>
        area == Area && variety.Row == Varhesh ? new([66, 33]) : null;

    public static async Task Tick(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || !IsMonsterRunner(player)) return;
        var found = player.Area.Monsters.FirstOrDefault(entry => entry.Value.Variety?.Row == Varhesh && !entry.Value.Dead);
        if (found.Value is not { LifePhases: { } phases } boss || !MonsterPresent(player, found.Key, boss)) return;
        uint id = found.Key;
        double now = AreaTime(player);
        var mirrors = Encounters.GetValue(boss, _ => new());
        if (!phases.Active)
        {
            using (ProjectileMutation(player))
            {
                if (!phases.Begin(boss.Life, boss.MaxLife)) return;
                mirrors.WasNonBlocking = boss.NonBlocking;
                mirrors.Origin = boss.Walk.Position(now);
                boss.Walk.Teleport(mirrors.Origin.X, mirrors.Origin.Y, now);
                boss.BusyUntil = double.PositiveInfinity;
                boss.ActionGeneration++;
                boss.ClientSwingAt = null;
                mirrors.At = now + SkillsFor(player).CastTimeMs(Split) / 1000d;
            }
            var placed = AreaPlacements(player).Of(Spawner).Select(point => (point.X, point.Y)).Distinct().ToArray();
            mirrors.Placements = placed.Length > 0 ? placed : Enumerable.Range(0, 6)
                .Select(slot => RingSpot(player, mirrors.Origin, slot * Math.Tau / 6, 16)).Distinct().ToArray();
            mirrors.Images = new uint[mirrors.Placements.Length];
            await SetMonsterStateAsync(player, id, boss, "mirror_images", mirrors.Images.Length);
            if (boss.Kit.FirstOrDefault(skill => skill.Effect == Split) is { } split)
            {
                var at = mirrors.Origin;
                await SendWorldRecord(player, id, InstanceProtocol.ActionStartedNow(id, at.X, at.Y, at.X, at.Y,
                    split.Attack.SkillId, player.NextActionSequence(), player.MonsterOrderFlags, id),
                    "[Terrace] Varhesh splits", () => MonsterPresent(player, id, boss));
            }
            return;
        }

        if (now < mirrors.At) return;
        if (!boss.WorldHidden)
        {
            boss.NonBlocking = true;
            await SetWorldHidden(player, id, boss, true);
        }
        if (Monsters.Find(Reflection) is not { } reflection) return;
        int round = phases.Completed;
        for (int i = 0; i < mirrors.Images.Length; i++)
        {
            if (mirrors.Images[i] != 0) continue;
            int slot = i;
            var at = WalkableNear(player, mirrors.Placements[i]);
            uint image = await SpawnMonster(player, reflection, boss.Level, MonsterRarity.Normal, at.X, at.Y,
                instanceOwned: true, extraKit: BossKits.SummonKit(player, reflection, boss.Level),
                owned: (imageId, monster) =>
                {
                    mirrors.Images[slot] = imageId;
                    monster.SummonerId = id;
                    monster.NoRewards = true;
                    monster.Aggro = true;
                }, ownedAdmission: () => Current() && mirrors.Images[slot] == 0, ownedCurrent: Current);
            if (image == 0) return;
        }
        int count = mirrors.Images.Count(image => player.Area.Monsters.GetValueOrDefault(image) is { Dead: false, Life: > 0 });
        if (count > 0)
        {
            await SetMonsterStateAsync(player, id, boss, "mirror_images", count);
            return;
        }

        Task reveal;
        using (ProjectileMutation(player))
        {
            if (!Current()) return;
            boss.BusyUntil = now + Yugul.RiseSeconds;
            boss.NonBlocking = mirrors.WasNonBlocking;
            boss.Aggro = true;
            phases.Finish();
            reveal = SetWorldHidden(player, id, boss, false);
        }
        await reveal;
        await SetMonsterTransition(player, id, boss, 2);
        await SetMonsterStateAsync(player, id, boss, "mirror_images", 0);
        var position = boss.Walk.Position(now);
        await SendWorldRecord(player, id, InstanceProtocol.ActionStartedNow(id, position.X, position.Y,
            position.X, position.Y, 0x0101, player.NextActionSequence(), player.MonsterOrderFlags, id),
            "[Terrace] Varhesh reappears", () => MonsterPresent(player, id, boss));

        bool Current() => phases.Active && phases.Completed == round && MonsterPresent(player, id, boss);
    }
}
