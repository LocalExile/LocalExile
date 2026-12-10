using GameServer.Core.World;

public static partial class Game
{
    internal const string ChimeraArea = "MapWorldsChimera";
    const int ChimeraVariety = 5187, ChimeraHiddenAttack = 6110, ChimeraTeleport = 6232;
    const double ChimeraCloudRadius = 7;
    const string ChimeraTeleports = "Metadata/MiscellaneousObjects/TeleportMarker";
    const string ChimeraSmokeArt = "Metadata/Effects/Spells/ground_effects_v2/smoke_blind_chimera/smoke_blind_chimera.ao";
    const string ChimeraTeleportArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Chimera/";
    static readonly Store<GameArea, ChimeraSmokePhase> ChimeraSmokePhases = new();

    sealed class ChimeraSmokePhase
    {
        public readonly List<CampaignBossHelpers.TimedEffect> Clouds = [];
        public readonly List<CampaignBossHelpers.TimedEffect> Effects = [];
        public (int X, int Y) HiddenAt;
        public int Completed;
        public double NextHit;
        public bool Hidden;
    }

    internal static bool ChimeraSmokeOwnsSkill(Player player, SpawnedMonster boss, int? effect) =>
        (effect is ChimeraHiddenAttack or ChimeraTeleport) && boss.Variety?.Row == ChimeraVariety && player.Layout.Id == ChimeraArea;

    internal static async Task TickChimeraSmoke(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || !IsMonsterRunner(player)) return;
        var area = player.Area;
        var guardian = area.Monsters.FirstOrDefault(entry => entry.Value.Variety?.Row == ChimeraVariety);
        if (guardian.Value is not { } boss) return;

        double now = AreaTime(player);
        var phase = ChimeraSmokePhases.GetValue(area, _ => new());
        await CampaignBossHelpers.ExpireEffects(player, phase.Effects, now);
        bool Current() => ReferenceEquals(player.Area, area) && MonsterPresent(player, guardian.Key, boss);
        if (!Current())
        {
            await CampaignBossHelpers.ClearAllEffects(player, phase.Clouds);
            return;
        }
        if (boss.EntranceGrace) return;
        var peers = AreaPlayers(player).Where(peer => ReferenceEquals(peer.Area, area) && peer.PlayerLife > 0
            && !peer.Closed && !peer.LeavingArea && !InGracePeriod(peer)).ToArray();
        if (peers.Length == 0) return;

        if (!phase.Hidden)
        {
            if (phase.Completed == 3 || (long)boss.Life * 4 > (long)boss.MaxLife * (3 - phase.Completed)) return;
            var spots = CampaignBossHelpers.AreaPlacements(player).Of(ChimeraTeleports)
                .Select(spot => (spot.X, spot.Y)).Distinct().ToArray();
            if (spots.Length < 2) return;
            var candidates = spots.Where(spot => peers.All(peer => Dist(peer.Walk.Position(now), spot) > ChimeraCloudRadius)).ToArray();
            if (candidates.Length == 0) return;

            phase.HiddenAt = candidates[AreaRng(player).Next(candidates.Length)];
            phase.Hidden = true;
            phase.NextHit = now + 1;
            boss.ActionGeneration++;
            boss.SwingGeneration = null;
            var origin = boss.Walk.Position(now);
            CampaignBossHelpers.SetInvulnerable(player, guardian.Key, boss, true);
            await SetWorldHidden(player, guardian.Key, boss, true);
            boss.Walk.Teleport(phase.HiddenAt.X, phase.HiddenAt.Y, now);
            await CampaignBossHelpers.SpawnTimedEffect(player, phase.Effects, origin, ChimeraTeleportArt + "smoke_explode.ao", now + 1);
            foreach (var spot in spots)
                await CampaignBossHelpers.SpawnTimedEffect(player, phase.Clouds, spot, ChimeraSmokeArt, double.PositiveInfinity);
            return;
        }

        if (peers.Any(peer => Dist(peer.Walk.Position(now), phase.HiddenAt) <= ChimeraCloudRadius))
        {
            phase.Hidden = false;
            phase.Completed++;
            await CampaignBossHelpers.ClearAllEffects(player, phase.Clouds);
            CampaignBossHelpers.SetInvulnerable(player, guardian.Key, boss, false);
            boss.BusyUntil = now + .5;
            await SetWorldHidden(player, guardian.Key, boss, false);
            await CampaignBossHelpers.SpawnTimedEffect(player, phase.Effects, phase.HiddenAt,
                ChimeraTeleportArt + "smoke_explode_arrive.ao", now + 1);
            return;
        }

        if (now < phase.NextHit || boss.Attack is not { } baseAttack) return;
        phase.NextHit = now + 1;
        var hit = boss.Kit.FirstOrDefault(entry => entry.Effect == ChimeraHiddenAttack)?.Attack;
        if (hit is null)
        {
            var stats = GolemData.Skill(SkillsFor(player), ChimeraHiddenAttack, boss.Level).Stats;
            var damage = baseAttack.Damage.Scale(DamageFactor(stats.GetValueOrDefault(Stat.ActiveSkillDamagePlusPctFinal)));
            hit = new MonsterAttack(baseAttack.SkillId, 1, 0, damage) { Effect = ChimeraHiddenAttack };
        }
        await Task.WhenAll(peers.Select(peer => ArenaHazards.Hit(peer, guardian.Key, boss, hit, _ => true,
            () => Current() && phase.Hidden && ReferenceEquals(peer.Area, area), minionFactor: 1, actorSource: false,
            affectsMinions: false)));
    }
}
