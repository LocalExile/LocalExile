using GameServer.Core.Protocol.Instance;

/// <summary>Combat cues whose native actor stance or animation differs from the default action mapping.</summary>
internal static class MonsterNativeCombatCues
{
    const string BruteType = "Metadata/Monsters/FaridunLeague/FaridunFleshHulk/FleshHulk";
    const string HillockType = "Metadata/Monsters/LeagueBetrayal/BetrayalHillock_";
    const string PurifierType = "Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian4_";

    internal const string BoulderState = "have_boulder";
    internal const byte BoulderStance = 1; // FleshHulk.act's second, wheel-carrying stance.
    // Both wheel effects set action_attack_or_cast_time_uses_animation_length.
    internal const double WheelClipSeconds = 2.5;
    internal const int BoulderThrow = 1867, BoulderSlam = 7259;
    internal const int HillockSlam = 9207, HillockLeap = 2617, HillockLeapExplosion = 9146;
    const int HolySwordSpray = 9021;
    internal const byte HillockSlamAnimation = 33; // Animation.dat's SpellAreaOfEffectCold.
    internal const double HillockLeapContact = 1036.0 / 2000.0;
    internal const double HillockLeapRadius = 15;

    internal static bool IsBoulderCarrier(MonsterCatalog.Variety? variety) =>
        variety is not null && variety.BaseType.StartsWith(BruteType, StringComparison.Ordinal)
        && variety.StateMachine?.IndexOf(BoulderState) >= 0;

    internal static bool UsesBoulder(MonsterCatalog.Variety? variety, int? effect) =>
        effect is BoulderThrow or BoulderSlam && IsBoulderCarrier(variety);

    internal static MonsterRelease? BoulderRelease(MonsterCatalog.Variety variety, int effect) =>
        !UsesBoulder(variety, effect) ? null
            : effect == BoulderSlam ? new("Wheel_attack_02", 1248.0 / 2500.0, null, false)
            : new("Wheel_throw_01", 1129.0 / 2500.0, new(0, -135, -225), false);

    internal static bool IsPurifierSpray(MonsterCatalog.Variety? variety, int? effect) =>
        effect == HolySwordSpray && (variety?.Id is PurifierType or PurifierType + "Standalone" or PurifierType + "StandaloneScarab");

    internal static MonsterRelease? PurifierRelease(MonsterCatalog.Variety variety, int effect) =>
        IsPurifierSpray(variety, effect) ? new("holy_unarmed_spray", 864.0 / 2000.0, null, false) : null;

    internal static bool IsHillock(MonsterCatalog.Variety? variety) => variety?.Id is HillockType
        or "Metadata/Monsters/LeagueBetrayal/StandaloneHillock";

    internal static bool IsHillockLeapPayload(MonsterCatalog.Variety? variety, int? effect) =>
        effect == HillockLeapExplosion && IsHillock(variety);

    internal static MonsterAttack ConfigureAttack(MonsterCatalog.Variety variety, int effect, MonsterAttack attack)
    {
        if (effect == HillockSlam && IsHillock(variety))
            return attack with
            {
                StationaryAttack = true,
                Release = new("hillock_groundslam_sword_unarmed_01", 767.0 / 1500.0, null, false),
            };
        if (effect == MonsterCandidateCues.LyciaSlamImpact && MonsterCandidateCues.IsLycia(variety))
            return attack with { AreaHitsAllPlayers = true, AreaRadius = 28 }; // GeometryAttack 974
        if (IsHillockLeapPayload(variety, effect))
            return attack with { AreaHitsAllPlayers = true };
        if (effect == HillockLeap && IsHillock(variety) && attack.AreaRadius <= 0)
            return attack with { AreaRadius = HillockLeapRadius };
        // A missing release can also be repaired at swing time, after speed modifiers have been applied.
        return BoulderRelease(variety, effect) is { } release
            ? attack with { StationaryAttack = true, Release = release }
            : attack;
    }

    internal static byte[] StartAnimation(uint id, double seconds, byte animation, (int X, int Y) from, (int X, int Y) target) =>
        [.. InstanceProtocol.Orientation(id, MathF.Atan2(target.X - from.X, from.Y - target.Y)),
            .. InstanceProtocol.ActorAnimation(id, (float)seconds, animation)];

    internal static byte[] StartRigClip(uint id, uint clip, float speed, (int X, int Y) from, (int X, int Y) target) =>
        [.. InstanceProtocol.Orientation(id, MathF.Atan2(target.X - from.X, from.Y - target.Y)),
            .. InstanceProtocol.AnimationUpdate(id, 0, clip, speed)];

    internal static byte[][] StartRigClipRecords(uint id, uint clip, float speed,
        (int X, int Y) from, (int X, int Y) target) =>
    [
        InstanceProtocol.Orientation(id, MathF.Atan2(target.X - from.X, from.Y - target.Y)),
        InstanceProtocol.AnimationUpdate(id, 0, clip, speed),
    ];

    internal static Task<bool> TriggerGeometry(Player player, uint id, SpawnedMonster monster, int action,
        MonsterAttack attack, (int X, int Y) target, ushort sequence) =>
        Game.SendMonsterAction(player, id, monster, action,
            () => InstanceProtocol.InstantAction(id, attack.SkillId, target.X, target.Y,
                targetObjectId: player.Id, sequence: sequence, triggered: true));
}
