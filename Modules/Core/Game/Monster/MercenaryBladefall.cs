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

    internal const int MercenaryTrarthusBladefall = 5306;

    sealed record MercenaryBladeRain(SpawnedMonster Source, MonsterAttack Attack, ushort Sequence, int Blades,
        double VolleyRadius, double BladeRadius, double Interval, double Until, ushort Visual, ushort Cost)
    {
        public double Next;
    }

    sealed record MercenaryBladeMana(double ReadyAt);

    static readonly RuleTable<GameArea, Dictionary<uint, MercenaryBladeRain>> MercenaryBladeRains = new();
    static readonly RuleTable<SpawnedMonster, MercenaryBladeMana> MercenaryBladeRefill = new();

    internal static bool MercenaryTrarthusReady(SpawnedMonster source, double now) =>
        !MercenaryBladeRefill.TryGetValue(source, out var state) || now >= state.ReadyAt;

    internal static void StartMercenaryTrarthusLocked(Player player, uint id, SpawnedMonster source, MonsterAttack attack,
        MonsterSkillUse use, ushort sequence)
    {
        double now = AreaTime(player);
        if (!MonsterPresent(player, id, source) || !MercenaryTrarthusReady(source, now)
            || BladefallVolleys.BuffRow(BladefallVolleys.BladesBuff) is not ushort visual
            || BladefallVolleys.BuffRow(BladefallVolleys.CostBuff) is not ushort cost) return;

        int Get(uint key) => use.Stats.GetValueOrDefault(key);
        int mana = MonsterMaximumMana(key => source.Effects[key]);
        if (mana <= 0) return;
        int frequency = BladefallVolleys.FrequencyMs(Get(Stat.BladefallBaseVolleyFrequencyMs),
            Get(Stat.BladefallVolleyFrequencyPlusPctPer100MaximumMana), mana);
        int blades = Get(Stat.BladefallCreateXLingeringBladesPerVolley);
        if (frequency <= 0 || blades <= 0) return;

        int spent = BladefallVolleys.ManaPerMinute(Get(Stat.ManaDegenerationPerMinutePct), mana);
        double recovered = (source.Effects[Stat.BaseManaRegenerationRatePerMinute]
            + mana * (source.Effects[Stat.ManaRegenerationRatePerMinutePct] / 100d))
            * Math.Max(0, 1 + source.Effects[Stat.ManaRegenerationRatePlusPct] / 100d);
        double drain = spent - recovered;
        double until = drain > 0 ? now + 60d * mana / drain : double.PositiveInfinity;
        double refill = recovered > 0 ? until + 60d * mana / recovered : double.PositiveInfinity;
        double interval = frequency / 1000d;
        double scale = source.Effects.AreaScaleFactor;
        double radius = SkillArea.Radius(Get(Stat.ActiveSkillBaseAreaOfEffectRadius), Get, spell: true) * scale;
        double blade = SkillArea.Radius(Get(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius), Get, spell: true) * scale;
        var state = new MercenaryBladeRain(source, attack with { Use = null, AreaRadius = blade }, sequence, blades,
            radius, blade, interval, until, visual, cost) { Next = now + interval };
        MercenaryBladeRains.GetOrCreateValue(player.Area)[id] = state;
        MercenaryBladeRefill.AddOrUpdate(source, new(refill));
        var icon = SkillsFor(player).ActionHash(MercenaryTrarthusBladefall) is ushort action
            ? ((ushort Id, ushort Action)?)(attack.SkillId, action) : null;
        player.Area.Buffs.Set(id, new(visual, id, attack.SkillId, ActiveSkill: icon));
        player.Area.Buffs.Set(id, new(cost, id, attack.SkillId, ActiveSkill: icon, List: [0]));
        SetStats(player, id, [(Stat.BladefallVolleyFrequencyMs, frequency), (Stat.ManaSpentPerMinute, spent)]);
    }

    static async Task TickMercenaryTrarthus(Player player)
    {
        var area = player.Area;
        if (!MercenaryBladeRains.TryGetValue(area, out var storms)) return;
        double now = AreaTime(player);
        var peers = AreaPlayers(player).ToArray();
        foreach (var (id, storm) in storms.ToArray())
        {
            if (!ReferenceEquals(player.Area, area)) return;
            bool Current() => MonsterPresent(player, id, storm.Source)
                && ReferenceEquals(player.Area, area) && !MonsterDamageSuppressed(storm.Source, AreaTime(player));
            if (storm.Until <= now || !MonsterPresent(player, id, storm.Source))
            {
                storms.Remove(id);
                area.Buffs.Clear(id, storm.Visual, id);
                area.Buffs.Clear(id, storm.Cost, id);
                SetStats(player, id, [(Stat.BladefallVolleyFrequencyMs, 0), (Stat.ManaSpentPerMinute, 0)]);
                continue;
            }
            if (now < storm.Next) continue;
            storm.Next += (1 + Math.Floor((now - storm.Next) / storm.Interval)) * storm.Interval;
            if (!Current()) continue;

            var at = storm.Source.Walk.Position(now);
            bool CanLand((int X, int Y) point) =>
                player.Layout.WalkableFor(point.X, point.Y, 0) && !player.Barrier.Contains(point);
            var points = MercenaryCombatTargets(peers, area, storm.Source, now)
                .Where(target => Dist(at, target.Position) <= storm.VolleyRadius && CanLand(target.Position))
                .OrderBy(target => Dist(at, target.Position)).ThenBy(target => target.Id)
                .Take(storm.Blades).Select(target => target.Position).ToList();
            var random = AreaRng(player);
            while (points.Count < storm.Blades)
            {
                double angle = random.NextDouble() * Math.Tau;
                double distance = Math.Sqrt(random.NextDouble()) * storm.VolleyRadius;
                var cell = (X: at.X + (int)Math.Round(Math.Cos(angle) * distance),
                    Y: at.Y + (int)Math.Round(Math.Sin(angle) * distance));
                points.Add(CanLand(cell) ? cell : at);
            }

            SendAfter(player, BladefallTrarthusImpactSeconds, async () =>
            {
                if (!Current()) return;
                var hitOnce = new HashSet<uint>();
                var victims = AreaPlayers(player).ToArray();
                foreach (var point in points)
                    foreach (var peer in victims)
                        await MonsterPeerAreaHit(peer, area, id, storm.Source, storm.Attack, point,
                            storm.BladeRadius, storm.Sequence, hitOnce: hitOnce, current: Current);
            });
        }
    }
}
