using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const string ChimeraArea = "MapWorldsChimera";
    const int ChimeraVariety = 5187, ChimeraHiddenAttack = 6110, ChimeraTeleport = 6232;
    const double ChimeraCloudRadius = 7, ChimeraSmokeHitInterval = .7, ChimeraArenaMargin = 95;
    const string ChimeraPhaseKey = "shaper-guardian-chimera";
    static readonly int[] ChimeraThresholds = [75, 50, 25];
    const string ChimeraTeleports = "Metadata/MiscellaneousObjects/TeleportMarker";
    static readonly string[][] ChimeraPitFamilies =
    [
        [
            "Metadata/Monsters/Goatman/GoatmanLeapSlamChimera",
            "Metadata/Monsters/Goatman/GoatmanLeapSlamChimeraTough_",
            "Metadata/Monsters/Goatman/GoatmanLeapSlamChimeraBoss"
        ],
        [
            "Metadata/Monsters/Lion/LionDesertSkinPunctureChimera",
            "Metadata/Monsters/Lion/LionDesertSkinPunctureChimeraTough",
            "Metadata/Monsters/Lion/LionDesertSkinPunctureChimeraBoss"
        ],
        [
            "Metadata/Monsters/Snake/SnakeSpitChimera",
            "Metadata/Monsters/Snake/SnakeSpitChimeraMelee",
            "Metadata/Monsters/Snake/SnakeSpitChimeraBoss"
        ]
    ];
    const string ChimeraSmokeArt = "Metadata/Effects/Spells/ground_effects_v2/smoke_blind_chimera/smoke_blind_chimera.ao";
    const string ChimeraTeleportArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Chimera/";
    static readonly RuleTable<GameArea, ChimeraSmokePhase> ChimeraSmokePhases = new();

    sealed class ChimeraSmokePhase(InstanceWorld world, (int X, int Y)[] spots, int[] familyOrder)
    {
        public readonly InstanceWorld World = world;
        public readonly (int X, int Y)[] Spots = spots;
        public readonly List<CampaignBossHelpers.TimedEffect> Clouds = [];
        public readonly List<CampaignBossHelpers.TimedEffect> Effects = [];
        public readonly HashSet<uint> Adds = [];
        public readonly int[] FamilyOrder = familyOrder;
        public int SpawnedInPhase;
        public double NextWaveAt;
        public (int X, int Y) HiddenAt;
        public double NextHit;
        public bool Hidden;
    }

    static void CleanupChimeraSmoke(GameArea area, ChimeraSmokePhase phase)
    {
        foreach (var (id, boss) in area.Monsters)
        {
            if (boss.Variety?.Row != ChimeraVariety || boss.LifePhases is not { Active: true } gate) continue;
            gate.Cancel();
            CampaignBossHelpers.ClearInvulnerableOnUnload(area, id, boss);
            if (boss.WorldHidden)
            {
                SetWorldHiddenField(boss, false);
                var peer = phase.World.Frames.Players().FirstOrDefault(p =>
                    ReferenceEquals(p.Area, area) && !p.Closed && !p.LeavingArea && p.Connection.PlayerSent);
                if (peer is not null && area.Owned && !boss.Dead && boss.Life > 0)
                    AddMonsterCreate(peer, id, boss, AreaTime(peer));
            }
            break;
        }
        CampaignBossHelpers.RetireMonsters(area, phase.World, phase.Adds);
        foreach (var effect in phase.Clouds.Concat(phase.Effects))
            RemoveGuardianObject(area, effect.Id);
    }

    static async Task SpawnChimeraPitWave(Player player, SpawnedMonster boss, uint bossId, ChimeraSmokePhase phase,
        (int X, int Y)[] spots, int round, double now, Func<bool> current)
    {
        // Use the outside arena markers nearest the gates, in left, back, right order.
        var left = spots.MinBy(spot => spot.X);
        var right = spots.MaxBy(spot => spot.X);
        var back = spots.Where(spot => spot != left && spot != right).MinBy(spot => spot.Y);
        (int X, int Y)[] gates = [left, back, right];

        var family = ChimeraPitFamilies[phase.FamilyOrder[round]];
        int waveEnd = (phase.SpawnedInPhase / 9 + 1) * 9;
        while (phase.SpawnedInPhase < waveEnd && current())
        {
            int slot = phase.SpawnedInPhase % 9;
            bool leader = phase.SpawnedInPhase == 35;
            var gate = gates[slot / 3];
            int offset = (slot % 3 - 1) * 3;
            int previousAdds = phase.Adds.Count;
            await CampaignBossHelpers.SpawnAdd(player, family[leader ? 2 : slot % 3 == 1 ? 1 : 0], boss.Level,
                (gate.X + offset, gate.Y), bossId, phase.Adds,
                rarity: leader ? MonsterRarity.Unique : MonsterRarity.Normal, ownedCurrent: current);
            if (phase.Adds.Count == previousAdds && !current()) return;
            phase.SpawnedInPhase++;
        }
        phase.NextWaveAt = now + 4;
    }

    internal static bool ChimeraSmokeOwnsSkill(Player player, SpawnedMonster boss, int? effect) =>
        (effect is ChimeraHiddenAttack or ChimeraTeleport) && boss.Variety?.Row == ChimeraVariety && player.Layout.Id == ChimeraArea;

    static (int X, int Y)[] ChimeraSpots(Player player) => CampaignBossHelpers.AreaPlacements(player).Of(ChimeraTeleports)
        .Select(spot => (spot.X, spot.Y)).Distinct().ToArray();

    // Every walkable pit cell in boss.arm lies within 83 cells of a TeleportMarker; outside boss.arm is >= 133 cells away.
    static bool ChimeraInArena(ChimeraSmokePhase phase, (int X, int Y) at) =>
        phase.Spots.Any(spot => Dist(at, spot) <= ChimeraArenaMargin);

    static void RestoreChimeraPhases(Player player, MonsterCatalog.Variety variety, SpawnedMonster boss)
    {
        if (player.Layout.Id == ChimeraArea && variety.Row == ChimeraVariety && ChimeraSpots(player).Length >= 3)
            CampaignBossHelpers.SyncSavedPhases(player.Instance, boss, ChimeraPhaseKey, ChimeraThresholds);
    }

    internal static async Task TickChimeraSmoke(Player player)
    {
        var area = player.Area;
        var guardian = area.Monsters.FirstOrDefault(entry => entry.Value.Variety?.Row == ChimeraVariety);
        if (guardian.Value is not { LifePhases: { } phases } boss) return;

        double now = AreaTime(player);
        var phase = ChimeraSmokePhases.GetValue(area, _ =>
        {
            int[] order = [0, 1, 2];
            AreaRng(player).Shuffle(order.AsSpan());
            return new(player.Instance.World, ChimeraSpots(player), order);
        });
        await CampaignBossHelpers.ExpireEffects(player, phase.Effects, now);
        bool Current() => !guardianArenasUnloading && ReferenceEquals(player.Area, area) && MonsterPresent(player, guardian.Key, boss);
        if (!Current())
        {
            if (ReferenceEquals(player.Area, area) && (boss.Dead || boss.Life == 0))
            {
                await CampaignBossHelpers.ClearAllEffects(player, phase.Clouds);
                await CampaignBossHelpers.RetireMonsters(player, phase.Adds);
                phase.Adds.Clear();
            }
            return;
        }
        if (boss.EntranceGrace) return;
        var peers = AreaPlayers(player).Where(peer => ReferenceEquals(peer.Area, area) && peer.PlayerLife > 0
            && !peer.Closed && !peer.LeavingArea && !InGracePeriod(peer)
            && ChimeraInArena(phase, peer.Walk.Position(now))).ToArray();
        if (peers.Length == 0) return;

        if (!phase.Hidden)
        {
            if (phases.NextPercent == 0) return;
            if (!phases.Active)
            {
                using (ProjectileMutation(player))
                {
                    if (!Current() || !area.Owned || !phases.Begin(boss.Life, boss.MaxLife)) return;
                    CampaignBossHelpers.MarkStarted(player.Instance, ChimeraPhaseKey);
                }
                phase.NextWaveAt = now + 1;
                boss.ActionGeneration++;
                CancelMonsterAction(area, boss);
                boss.Walk.StopAt(now);
                var origin = boss.Walk.Position(now);
                CampaignBossHelpers.SetInvulnerable(player, guardian.Key, boss, true);
                SetWorldHiddenField(boss, true);
                area.Delta.RemoveSharedObject(guardian.Key, InstanceProtocol.RemoveObject(guardian.Key));
                await CampaignBossHelpers.SpawnTimedEffect(player, phase.Effects, origin, ChimeraTeleportArt + "smoke_explode.ao", now + 1, still: Current);
                return;
            }

            var spots = phase.Spots;
            if (phase.SpawnedInPhase < 36)
            {
                if (now >= phase.NextWaveAt)
                    await SpawnChimeraPitWave(player, boss, guardian.Key, phase, spots, phases.Completed, now, Current);
                return;
            }
            phase.Adds.RemoveWhere(id => !area.Monsters.TryGetValue(id, out var add) || add.Dead || add.Life == 0);
            if (phase.Adds.Count > 0) return;

            var candidates = spots.Where(spot => peers.All(peer => Dist(peer.Walk.Position(now), spot) > ChimeraCloudRadius)).ToArray();
            if (candidates.Length == 0) return;

            phase.HiddenAt = candidates[AreaRng(player).Next(candidates.Length)];
            phase.Hidden = true;
            phase.NextHit = now + ChimeraSmokeHitInterval;
            boss.Walk.Teleport(phase.HiddenAt.X, phase.HiddenAt.Y, now);
        }

        foreach (var spot in phase.Spots)
        {
            if (!Current()) return;
            if (phase.Clouds.Any(cloud => cloud.At == spot && area.Objects.Has(cloud.Id))) continue;
            phase.Clouds.RemoveAll(cloud => cloud.At == spot);
            await CampaignBossHelpers.SpawnTimedEffect(player, phase.Clouds, spot, ChimeraSmokeArt, double.PositiveInfinity, still: Current);
        }
        if (!Current()) return;

        if (peers.Any(peer => Dist(peer.Walk.Position(now), phase.HiddenAt) <= ChimeraCloudRadius))
        {
            using (ProjectileMutation(player))
            {
                if (!Current() || !area.Owned) return;
                CampaignBossHelpers.MarkPhaseCompleted(player.Instance, ChimeraPhaseKey, phases.Completed);
                phases.Finish();
                phase.Hidden = false;
                phase.SpawnedInPhase = 0;
                boss.BusyUntil = now + .5;
                CampaignBossHelpers.SetInvulnerable(player, guardian.Key, boss, false);
                SetWorldHiddenField(boss, false);
                AddMonsterCreate(player, guardian.Key, boss, now);
                foreach (var cloud in phase.Clouds)
                    area.Delta.RemoveSharedObject(cloud.Id, InstanceProtocol.RemoveObject(cloud.Id));
                phase.Clouds.Clear();
            }
            if (Current())
                await CampaignBossHelpers.SpawnTimedEffect(player, phase.Effects, phase.HiddenAt,
                    ChimeraTeleportArt + "smoke_explode_arrive.ao", now + 1, still: Current);
            return;
        }

        if (now < phase.NextHit || boss.Attack is not { } baseAttack) return;
        phase.NextHit = now + ChimeraSmokeHitInterval;
        var hit = boss.Kit.FirstOrDefault(entry => entry.Effect == ChimeraHiddenAttack)?.Attack;
        if (hit is null)
        {
            var stats = GolemData.Skill(SkillsFor(player), ChimeraHiddenAttack, boss.Level).Stats;
            var damage = baseAttack.Damage.Scale(DamageFactor(stats.GetValueOrDefault(Stat.ActiveSkillDamagePlusPctFinal)));
            hit = new MonsterAttack(baseAttack.SkillId, 1, 0, damage) { Effect = ChimeraHiddenAttack };
        }
        await Task.WhenAll(peers.Select(peer => ArenaHazards.Hit(peer, guardian.Key, boss, hit,
            at => ChimeraInArena(phase, at),
            () => Current() && phase.Hidden && ReferenceEquals(peer.Area, area), minionFactor: 1, actorSource: false,
            affectsMinions: false)));
    }
}
