using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Heist;

static partial class HeistWingGuards
{
    const byte SoldierRow = 2;
    const string WildSoldier = "Metadata/Monsters/LeagueHeist/NPCAllies/HeistSoldier1Wild";
    const string SoldierSlot = "Heist.Huck";

    // A guest can open the first cache before the map owner even enters. Keep
    // the owner's equipment on the run, as for signed missions. The area's
    // final stats (including random notables) decide whether to use it.
    static void PrepareSoldier(MapOpening request)
    {
        if (request.Campaign || request.Opening is not { Area.UsesAtlas: true } opening
            || !MapDevices.IsRandomLeagueMapArea(opening.Area.Hash16)
            || ItemsOf(request.Player).Items(HeistTables.FirstNpcEquipmentRow + SoldierRow).Count == 0) return;
        Dictionary<string, string> content = opening.ContentData is null ? [] : new(opening.ContentData);
        HeistCrew.Capture(request.Player, [SoldierRow], content);
        request.Opening = opening with { ContentData = content };
    }

    sealed class Soldier
    {
        public uint Id;
        public Support? Support;
        public Dictionary<uint, int>? Players;
        public double Refresh;
    }

    static readonly ConditionalWeakTable<InstanceState, Soldier> Soldiers = new();

    static Func<Player, double, Task>? SoldierTick(Player player) =>
        MapRunOf(player) is { Atlas: true }
            && player.Instance.KeptAreaStats?.GetValueOrDefault(Stat.MapHeistHuckSpawnsFromSmugglersCache) > 0
            ? Accompany : null;

    static async Task Accompany(Player player, double dt)
    {
        var instance = player.Instance;
        if (player.Closed || player.LeavingArea || player.Paused || MapRunOf(player) is not { } run) return;
        var soldier = Soldiers.GetOrCreateValue(instance);
        if (soldier.Players is { Count: > 0 } gear && !HeistAlertModifiers.Loaded(player))
        {
            await HeistAlertModifiers.Apply(player, null, null, gear);
            if (player.Instance != instance || player.Closed || player.LeavingArea) return;
        }
        if (!IsMonsterRunner(player)) return;
        if (soldier.Id == 0)
        {
            if (!instance.ContentState.TryGetValue("HeistCache.First", out var first)) return;
            var stats = HeistCrew.Snapshot(run).GetValueOrDefault(SoldierRow);
            int Bonus(uint stat) => stats?.GetValueOrDefault(stat) ?? 0;
            if (!uint.TryParse(instance.ContentState.GetValueOrDefault(SoldierSlot), out uint id))
            {
                if (first.Split(',') is not [var x, var y, var level]
                    || !int.TryParse(x, out int cx) || !int.TryParse(y, out int cy) || !int.TryParse(level, out int areaLevel)
                    || Monsters.Find(WildSoldier) is not { Supported: true } type) return;
                byte rank = (byte)Math.Clamp(areaLevel + Bonus(Stat.HeistContractNpcLevelPlus), 1, 100);
                var equipment = HeistCrew.Combat(run, [SoldierRow], null, SoldierRow);
                // Friendly spawns skip hostile species mods. Wild Huck has
                // MasterDamageFinalVsUniqueMonsters in addition to his gear.
                const uint unique = Stat.MasterDamagePlusPctFinalVsUniqueMonsters;
                equipment[unique] = MonsterModRolls.SpeciesEffects(type.ActiveSpeciesModsOrEmpty, AreaRng(player))[unique];
                var kit = CombatKit(player, type, rank, equipment);
                // His warcry is an Actor skill, numbered after the kit.
                var skills = SkillsFor(player);
                List<GrantedSkill>? actor = null;
                if ((type.GrantedEffects ?? []).FirstOrDefault(effect => IsHuckCry(player, effect)) is > 0 and var cry
                    && skills.FindByRow((ushort)(0x4000 + kit.Length), cry, skills.MonsterEffectLevel(cry, rank)) is { } granted)
                    actor = [.. BossKits.SkillsOf(player, type, rank, kit), granted];
                id = await SpawnRogue(player, SoldierSlot, type, rank, equipment, kit, (cx, cy), actor);
                if (id == 0 || player.Instance != instance || player.Closed || player.LeavingArea) return;
            }
            soldier.Support = new Support(SoldierRow, Equipment(player, Bonus), Huck(player));
            soldier.Players = HeistCrew.Combat(run, [SoldierRow], null);
            soldier.Id = id;
        }

        var leader = Escort(player, run.Owner);
        if (leader is null || !player.Area.Monsters.TryGetValue(soldier.Id, out var ally)) return;
        SetAllyLeader(ally, leader);
        if ((soldier.Refresh -= dt) <= 0)
        {
            soldier.Refresh = 0.25;
            SupportRogue(player, soldier.Id, soldier.Support!, null);
        }
        await FollowRogue(player, leader, soldier.Id, recover: false);
    }

    static Player? Escort(Player player, string owner)
    {
        if (player.Frames.MemberCount == 1) return player.PlayerLife > 0 ? player : null;
        Player? leader = null;
        foreach (var peer in player.Frames.Players())
        {
            if (peer.PlayerLife == 0) continue;
            if (CharacterName(peer) == owner) return peer;
            leader ??= peer;
        }
        return leader;
    }
}
