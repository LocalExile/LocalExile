public static partial class Game
{
    public static int MonsterMaximumMana(Func<uint, int> get)
    {
        const int DefaultMonsterBaseMana = 200; // Metadata/Monsters/Monster.ot: base_maximum_mana = 200
        if (get(Stat.KeystoneBloodMagic) != 0 || get(Stat.NoMana) != 0 || get(Stat.BaseNoMana) != 0) return 0;
        int mana = Math.Max(0, ActorScale.Saturate((long)DefaultMonsterBaseMana + get(Stat.BaseMaximumMana)));
        return (int)Math.Clamp(Math.Floor(mana * Math.Max(0, 1 + get(Stat.MaximumManaPlusPct) / 100d)), 0, int.MaxValue);
    }

    internal const int MercenaryBladefallEffect = 5305;
    const int BladefallBaseRadius = 12;
    // shortcut: use the Dawn sequence's base separation and local interval until the mercenary animation is measured.
    const double BladefallBaseGap = 8, BladefallWaveInterval = .10;

    internal static int MercenaryBladefallRadius(Func<uint, int> get) => SkillArea.Radius(BladefallBaseRadius, get, spell: true);

    static void ReleaseMercenaryBladefall(Player player, uint id, SpawnedMonster source, MonsterAttack attack,
        (int X, int Y) from, (int X, int Y) aim, ushort sequence)
    {
        var area = player.Area;
        var stats = GolemData.Skill(SkillsFor(player), MercenaryBladefallEffect, source.Level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        int waves = Math.Max(Get(Stat.VirtualBladefallNumberOfVolleys), Get(Stat.BladefallNumberOfVolleys));
        double scale = source.Effects.AreaScaleFactor;
        double radius = attack.AreaRadius * scale;
        double gap = BladefallBaseGap * radius / BladefallBaseRadius
            * Math.Max(0, 1 + Get(Stat.BladefallVolleyGapDistancePlusPct) / 100d);
        var forward = GroundSlamWave.Direction(from, aim);
        if (forward == default) forward = (1, 0);

        System.Diagnostics.Debug.Assert(waves > 0 && radius > 0);
        for (int wave = 0; wave < waves; wave++)
        {
            double distance = gap * wave;
            var centre = (aim.X + (int)Math.Round(forward.X * distance), aim.Y + (int)Math.Round(forward.Y * distance));
            double damage = Math.Max(0, 1 + wave * Get(Stat.BladefallDamagePerStagePlusPctFinal) / 100d);
            var hit = attack with { Damage = attack.Damage.Scale(damage), AreaRadius = radius };
            SendAfter(player, wave * BladefallWaveInterval, async () =>
            {
                bool Current() => ReferenceEquals(player.Area, area) && MonsterPresent(player, id, source);
                if (!Current()) return;
                var struck = new HashSet<uint>();
                foreach (var peer in AreaPlayers(player).ToArray())
                    await MonsterPeerAreaHit(peer, area, id, source, hit, centre, radius, sequence,
                        hitOnce: struck, current: Current);
            });
        }
    }

}
