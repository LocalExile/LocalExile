public static partial class Game
{
    internal const int MercenaryCreepingFrostTrap = 2278;

    static async Task MercenaryCreepingFrostImpact(Player player, GameArea area, uint id, SpawnedMonster monster,
        MonsterAttack attack, ushort sequence, Func<uint, int> get, double burstRadius, (int X, int Y) at)
    {
        if (!ReferenceEquals(player.Area, area)) return;

        // The projectile runtime hits the connection that triggered the trap and its allied actors.
        foreach (var peer in AreaPlayers(player))
            if (!ReferenceEquals(peer, player))
                await MonsterPeerAreaHit(peer, area, id, monster, attack, at, burstRadius, sequence);

        int limit = get(Stat.ArcticBreathMaximumNumberOfSkullsAllowed);
        int radius = SkillArea.Radius(get(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius), get, spell: true);
        double seconds = (get(Stat.BaseSkillEffectDuration) / 1000d)
            * Math.Max(0, 1 + get(Stat.ArcticBreathDurationPlusPct) / 100d);
        int cold = get(Stat.BaseColdDamageToDealPerMinute);
        double speed = 10 * Math.Max(0, 1 + ((long)get(Stat.ArcticBreathChillingAreaMovementVelocityPlusPct)
            + get(Stat.ChillingAreaMovementVelocityPlusPct)) / 100d);
        if (GroundKindOf("Maelstorm") is not { } maelstrom || limit <= 0 || cold <= 0) return;
        var kind = maelstrom with
        {
            Type = "CreepingFrost", Art = "Metadata/Effects/Spells/arctic_breath_02/aura/arctic_aura.ao",
            ArtRadius = 23 * WorldPerCell, UseEffectObject = true,
        };
        var stats = new Dictionary<uint, int>
        {
            [Stat.BaseColdDamageTakenPerMinute] = cold,
            [Stat.ActionSpeedMinusPctFromChill] = 10,
        };
        System.Diagnostics.Debug.Assert(burstRadius > 0 && radius > 0 && seconds > 0);
        await PlaceHostileGround(player, id, kind, stats, at, radius * monster.Effects.AreaScaleFactor, seconds,
            combatParticipants: monster.CombatParticipants, moveSpeed: speed, moveLimit: limit, expectedArea: area);
    }
}
