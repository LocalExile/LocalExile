using GameServer.Core;
public static partial class Game
{
    internal const int PitStriderStab = 8396, PitStriderBlade = 9919, PitStriderDetonate = 7760,
        PitStriderExplosion = 7761, PitStriderBladeHit = 7762;
    const string PitStriderBladeArt = "Metadata/Effects/Spells/monsters_effects/League_AbyssTwo/CorpseStrider/abyss_crystal_blade.ao";
    const string PitStriderBlastArt = "Metadata/Effects/Spells/monsters_effects/League_AbyssTwo/CorpseStrider/abyss_crystal_blade_explosion.ao";
    static readonly (double At, float X, float Y)[] PitStriderStabs =
    [
        (2.799233, -46.1253f, -95.5923f), (3.193820, 20.5183f, -128.4102f),
        (3.563758, -34.5737f, -126.1354f), (3.871940, 11.1558f, -135.8598f),
    ];

    internal static bool UsesPitStriderBlades(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 10667 && effect is PitStriderStab or PitStriderDetonate;

    // ExecuteGEAL 168 targets blades in a 60-cell radius. A blade left behind must not lock out another stab.
    static double BladeReach(SpawnedMonster owner) => 60 * owner.Effects.AreaScaleFactor;

    internal static bool PitStriderHasBlades(Player player, SpawnedMonster owner, double now)
    {
        if (!MonsterMarkers.TryGetValue(player.Area, out var placed)) return false;
        var origin = owner.Walk.Position(now);
        double reach = BladeReach(owner);
        foreach (var pending in placed.Markers.Values)
            if (pending.Marker is { Effect: PitStriderBlade } marker && ReferenceEquals(marker.Monster, owner)
                && double.IsPositiveInfinity(marker.StrikeAt) && Dist(origin, marker.At) <= reach) return true;
        return false;
    }

    static async Task RunPitStriderBlades(Player player, uint id, SpawnedMonster owner, MonsterAttack cast,
        int action, double start, double seconds, (int X, int Y) origin, (int X, int Y) aim)
    {
        if (owner.Variety is not { } variety || ClientTables.TableOrNull("GeometryAttack") is not { } geometry
            || geometry.Row(1329) is not { } blast) return;
        var instance = player.Instance;
        bool Current() => ReferenceEquals(player.Instance, instance) && MonsterActionCurrent(player, id, owner, action);
        MonsterAttack HitFor(int effect) => BossKits.TriggeredHit(player, owner, variety, effect, cast.SkillId);
        var forward = GroundSlamWave.Direction(origin, aim);
        if (cast.Effect == PitStriderStab)
        {
            if (geometry.Row(1330) is not { } stab) return;
            var bladeHit = HitFor(PitStriderBladeHit);
            double halfWidth = stab.Int("__col7") * owner.Effects.AreaScaleFactor / 2;
            double radius = blast.Int("__col6") * owner.Effects.AreaScaleFactor;
            var explosion = HitFor(PitStriderExplosion)
                with { Effect = PitStriderBlade, AreaRadius = radius };
            var blade = new MonsterDelayedStrike(double.PositiveInfinity, PitStriderBladeArt, PitStriderBlastArt, .6, false);
            foreach (var beat in PitStriderStabs)
            {
                if (!ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, owner, action, start + seconds * (beat.At / 4.666)))) return;
                var contact = new ContactPoint(beat.X, beat.Y, 0).Scaled(variety.ModelScale);
                double length = Math.Clamp(Dist(origin, aim), 8, cast.Range);
                double lateral = contact.X / WorldUnits.PerCell;
                var tip = (origin.X + (int)Math.Round(forward.X * (length + contact.ForwardCells) - forward.Y * lateral),
                    origin.Y + (int)Math.Round(forward.Y * (length + contact.ForwardCells) + forward.X * lateral));
                var at = ArenaHazards.Landing(player, owner, origin, tip);
                if (at == origin) continue;
                await PlaceMonsterMarker(player, id, owner, explosion, blade, at, action);
                await StagedAttack.HitPlayers(instance, id, owner, bladeHit,
                    p => ArakaaliLasers.Field.LineDistance(p, origin, at) <= halfWidth, Current);
            }
            return;
        }

        if (!ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, owner, action, start + seconds * (2.409334 / 3.333)))) return;
        if (geometry.Row(1328) is not { } wave) return;
        double reach = wave.Int("__col6") * owner.Effects.AreaScaleFactor;
        var detonator = HitFor(PitStriderDetonate);
        await SendWorldBatch(player, [], _ =>
        {
            if (!Current() || !MonsterMarkers.TryGetValue(player.Area, out var placed)) return null;
            double bladeReach = BladeReach(owner);
            double detonateAt = AreaTime(player) + blast.Int("__col3") / 1000d;
            foreach (var pending in placed.Markers.Values.ToArray())
                if (pending.Marker is { Effect: PitStriderBlade } marker && ReferenceEquals(marker.Monster, owner)
                    && double.IsPositiveInfinity(marker.StrikeAt) && Dist(origin, marker.At) <= bladeReach)
                    placed.Markers[marker.Id] = pending with
                    {
                        Marker = marker with
                        {
                            StrikeAt = detonateAt,
                            Payload = marker.Payload with { Effect = PitStriderExplosion },
                        },
                    };
            return null;
        });
        double strike = AreaTime(player) + wave.Int("__col3") / 1000d;
        if (!ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, owner, action, strike))) return;
        var end = (origin.X + (int)Math.Round(forward.X * reach), origin.Y + (int)Math.Round(forward.Y * reach));
        await StagedAttack.HitPlayers(instance, id, owner, detonator,
            p => ArakaaliLasers.Field.LineDistance(p, origin, end) <= wave.Int("__col26") / 2d, Current);
    }
}
