using GameServer.Core.Protocol.Instance;
using static CampaignBossHelpers;

public static partial class Game
{
    internal const string SiegeTahsinArea = "MapWorldsSiege";
    const int SiegeTahsinRow = 5785;
    const ushort SiegeShield = 848, SiegeShieldBeam = 44;
    const string SiegeShieldSpot = "Metadata/Monsters/Tukohama/ShieldingTotemSpawner";
    static readonly RuleTable<GameArea, SiegeProtection> SiegeProtections = new();

    sealed class SiegeProtection
    {
        public readonly Dictionary<uint, uint> Tethers = [];
        public bool Begun;
    }

    static LifePhaseGate? SiegeTahsinPhases(string area, MonsterCatalog.Variety variety) =>
        area == SiegeTahsinArea && variety.Row == SiegeTahsinRow ? new([50]) : null;

    internal static async Task TickSiegeTahsin(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || !IsMonsterRunner(player)) return;
        var area = player.Area;
        var found = area.Monsters.FirstOrDefault(pair => pair.Value.Variety?.Row == SiegeTahsinRow);
        if (found.Value is not { LifePhases: { } phases } boss || phases.Completed != 0) return;
        uint id = found.Key;
        bool Current() => ReferenceEquals(player.Area, area) && MonsterPresent(player, id, boss);
        if (!Current()) return;

        var protection = SiegeProtections.GetValue(area, _ => new());
        if (!protection.Begun)
        {
            using (ProjectileMutation(player))
            {
                if (!Current() || !phases.Begin(boss.Life, boss.MaxLife)) return;
                protection.Begun = true;
                boss.ActionGeneration++;
                boss.Walk.StopAt(AreaTime(player));
                boss.ClientSwingAt = null;
                SetInvulnerable(player, id, boss, true, SiegeShield);
            }
            await SendWorldRecord(player, id, InstanceProtocol.ActionEnded(id), "[Siege] Tahsin's protection", Current);

            var points = AreaPlacements(player).Of(SiegeShieldSpot);
            foreach (var point in points.DistinctBy(p => (p.X, p.Y)))
            {
                if (!Current()) return;
                uint totem = await SpawnAdd(player, TukohamaEncounter.ShieldTotem, boss.Level,
                    (point.X, point.Y), id, rarity: MonsterRarity.Unique, ownedCurrent: Current);
                if (totem != 0) protection.Tethers.Add(totem, 0);
            }
        }

        foreach (var (totem, link) in protection.Tethers.ToArray())
        {
            if (!Current()) return;
            if (!area.Monsters.TryGetValue(totem, out var source) || !Alive(source))
            {
                protection.Tethers.Remove(totem);
                if (link != 0) await SendWorldRemoval(player, link, null);
                continue;
            }
            if (link != 0) continue;
            var from = source.Walk.Position(AreaTime(player));
            var to = boss.Walk.Position(AreaTime(player));
            uint beamId = player.TakeObjectId();
            var beam = new BeamEffectObject(from.X, from.Y, totem, to.X * BeamEffectObject.WorldPerCell,
                to.Y * BeamEffectObject.WorldPerCell, id, SiegeShieldBeam);
            if (await SendWorldCreate(player, beamId, () => InstanceEntities.CreateObject(beamId,
                InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beam.Blob()), "[Siege] protection tether",
                () => Current() && Alive(source), awaitBirth: false))
                protection.Tethers[totem] = beamId;
        }

        if (protection.Tethers.Count != 0) return;
        using (ProjectileMutation(player))
        {
            if (!Current()) return;
            SetInvulnerable(player, id, boss, false, SiegeShield);
            phases.Finish();
            boss.BusyUntil = AreaTime(player);
        }
    }
}
