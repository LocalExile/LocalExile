using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static CampaignBossHelpers;

public static partial class Game
{
    internal const int PitSerpentSummon = 10394, PitSerpentDetonate = 7733, PitSerpentCrystal = 9916, PitSerpentBlast = 7732;
    internal const double PitSerpentSpinSeconds = 4.066;

    internal static bool UsesPitSerpentCrystals(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 10663 && effect is PitSerpentSummon or PitSerpentDetonate;

    internal static bool PitSerpentCanUse(Player player, SpawnedMonster owner, int? effect, double now)
    {
        IEnumerable<MonsterPlacedObjects.Marker> crystals = MonsterMarkers.TryGetValue(player.Area, out var placed)
            ? placed.Markers.Values.Select(p => p.Marker).Where(marker => marker.Effect == PitSerpentCrystal
                && ReferenceEquals(marker.Monster, owner) && double.IsPositiveInfinity(marker.StrikeAt))
            : [];
        return effect == PitSerpentSummon ? !crystals.Any() : crystals.Any(marker => marker.ReadyAt <= now);
    }

    static async Task RunPitSerpentCrystals(Player player, uint id, SpawnedMonster owner, MonsterAttack cast,
        int action, double start, double seconds, (int X, int Y) origin, (int X, int Y) aim)
    {
        if (owner.Variety is not { } variety
            || ClientTables.TableOrNull("GeometryAttack")?.Row(1303) is not { } blastGeometry) return;

        if (cast.Effect == PitSerpentSummon)
        {
            if (ClientTables.TableOrNull("GeometryTrigger")?.Row(484) is not { } summon
                || summon.Int("GrantedEffect") != PitSerpentCrystal
                || !await WaitMonsterActionTime(player, id, owner, action, start + seconds * (.82948 / 1.5))) return;
            const string art = "Metadata/Effects/Spells/monsters_effects/League_AbyssTwo/SerpentClanCaster/abyss_crystal.ao";
            const string impact = "Metadata/Effects/Spells/monsters_effects/League_AbyssTwo/SerpentClanCaster/abyss_crystal_explosion.ao";
            var crystal = new MonsterDelayedStrike(double.PositiveInfinity, art, impact, .5, false);
            var hit = BossKits.AttackFor(player, variety, owner.Level, PitSerpentBlast, cast.SkillId);
            var payload = hit with
            {
                Effect = PitSerpentCrystal, Damage = owner.Effects.Hit(hit.Damage, owner.Level, hit.SkillPhysicalToCold),
                AreaRadius = blastGeometry.Int("__col6") * owner.Effects.AreaScaleFactor,
            };
            var centre = ArenaHazards.Landing(player, owner, origin, aim);
            int count = Math.Clamp(summon.Int("__col3"), 1, 12);
            var positions = new HashSet<(int, int)>();
            for (int i = 0; i < count; ++i)
            {
                var at = RingSpot(player, centre, i * Math.Tau / count, summon.Int("__col8"));
                if (positions.Add(at))
                    await PlaceMonsterMarker(player, id, owner, payload, crystal, at, readyAfter: summon.Int("__col4") / 1000d);
            }
            return;
        }

        bool Current() => MonsterActionCurrent(player, id, owner, action);
        await SendWorldRecord(player, id, InstanceProtocol.AnimationUpdate(id, 0, 27, (float)(PitSerpentSpinSeconds / seconds)),
            null, Current);
        if (!await WaitMonsterActionTime(player, id, owner, action, start + seconds * (2.635448 / PitSerpentSpinSeconds))) return;
        await SendWorldBatch(player, [], _ =>
        {
            if (!Current() || !MonsterMarkers.TryGetValue(player.Area, out var placed)) return null;
            double now = AreaTime(player);
            foreach (var pending in placed.Markers.Values.ToArray())
                if (pending.Marker is { Effect: PitSerpentCrystal } marker && ReferenceEquals(marker.Monster, owner)
                    && marker.ReadyAt <= now && double.IsPositiveInfinity(marker.StrikeAt))
                    placed.Markers[marker.Id] = pending with
                    {
                        Marker = marker with
                        {
                            StrikeAt = now + blastGeometry.Int("__col3") / 1000d,
                            Payload = marker.Payload with { Effect = PitSerpentBlast },
                        },
                    };
            return null;
        });
    }
}
