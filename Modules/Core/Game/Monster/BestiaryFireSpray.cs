internal static class BestiaryFireSpray
{
    const int Effect = 2387;
    const double ClipSeconds = .5;

    // Hellion rig.amd: the contact opens channel_breathe_fire, half a second per clip.
    internal static readonly MonsterRelease Contact = new("channel_breathe_fire", 0, new(0, -98.723f, -76.796f), false);

    internal static bool Handles(MonsterCatalog.Variety? variety, int? effect) => variety?.Row == 6540 && effect == Effect;

    internal static void Launch(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        SkillCatalog.MonsterProjectileInfo shot, int action, (int X, int Y) aim, double started, double duration, ushort sequence)
    {
        int castMs = Game.SkillsFor(player).CastTimeMs(Effect);
        if (castMs <= 0 || duration <= 0) return;
        int contacts = Math.Max(1, (int)Math.Ceiling(castMs / (ClipSeconds * 1000)));
        double interval = duration / contacts;
        using (Game.ProjectileMutation(player))
            for (int contact = 0; contact < contacts; contact++)
                Game.LaunchMonsterProjectile(player, id, monster, attack, shot, action, aim, started + contact * interval, sequence);
    }
}
