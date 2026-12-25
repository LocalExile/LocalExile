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

    internal const int MapBossBladefallEffect = 5321; // the Gardens map boss IguanaMapBoss's Bladefall
    // The monsters' own Bladefall: 5321 IguanaBossBladefall, 5322 IguanaBossChromeBladefall, 5319 UndyingBladefall.
    internal static bool IsMonsterBladefall(int? effect) => effect is MapBossBladefallEffect or 5322 or 5319;

    static void ReleaseMercenaryBladefall(Player player, uint id, SpawnedMonster source, MonsterAttack attack,
        (int X, int Y) from, (int X, int Y) aim, ushort sequence)
    {
        var area = player.Area;
        var instance = player.Instance;
        var stats = GolemData.Skill(SkillsFor(player), MercenaryBladefallEffect, source.Level).Stats;
        int Get(uint key) => ActorScale.Saturate((long)stats.GetValueOrDefault(key) + source.Effects[key]);
        int waves = Math.Max(Get(Stat.VirtualBladefallNumberOfVolleys), Get(Stat.BladefallNumberOfVolleys));
        double scale = source.Effects.AreaScaleFactor;
        double radius = attack.AreaRadius * scale;
        double gap = BladefallBaseGap
            * Math.Max(0, 1 + Get(Stat.BladefallVolleyGapDistancePlusPct) / 100d);
        var forward = GroundSlamWave.Direction(from, aim);
        if (forward == default) forward = (1, 0);

        if (waves <= 0 || radius <= 0) return;
        for (int wave = 0; wave < waves; wave++)
        {
            double distance = gap * wave;
            var centre = (aim.X + (int)Math.Round(forward.X * distance), aim.Y + (int)Math.Round(forward.Y * distance));
            double damage = Math.Max(0, 1 + wave * Get(Stat.BladefallDamagePerStagePlusPctFinal) / 100d);
            var hit = attack with { Damage = attack.Damage.Scale(damage), AreaRadius = radius };
            MonsterAreaAfter(player, area, BladefallWaveInterval * (wave + 1), async () =>
            {
                if (instance is null || AreaViewer(player, instance, area) is not { } view) return;
                bool Current(Player peer) => MonsterAreaAlive(area, id, source)
                    && !MonsterDamageSuppressed(source, AreaTime(peer));
                if (!Current(view)) return;
                _ = SpawnMonsterEffectObject(view, instance, area, centre,
                    "Metadata/Effects/Spells/rain_of_blade_02/bladefall.ao", .5, (float)Math.Max(.1, radius / 12f));
                var struck = new HashSet<uint>();
                foreach (var peer in AreaPlayersIn(instance, area))
                    await MonsterPeerAreaHit(peer, area, id, source, hit, centre, radius, sequence,
                        hitOnce: struck, current: () => Current(peer));
            });
        }
    }

    // A monster Bladefall volley as the 3.29.3c client draws it (update 141b42570, marker 141461870, blades 141b42d60):
    // a rectangle along caster -> aim. Volley k ends half a depth short of the aim plus k gaps, reaches 12 cells back
    // and is 44 + 6k cells wide before bladefall_width_+%. Offsets round half up per axis as the client's do
    // (1406722c0).
    internal readonly record struct MonsterBladefallVolley((int X, int Y) Back, (int X, int Y) Front, int Width)
    {
        public (int X, int Y) Centre => ((Back.X + Front.X) / 2, (Back.Y + Front.Y) / 2);

        public bool Covers((int X, int Y) at)
        {
            double x = Front.X - Back.X, y = Front.Y - Back.Y, length = Math.Sqrt(x * x + y * y);
            if (length == 0) return false;
            double px = at.X - Back.X, py = at.Y - Back.Y;
            double ahead = (px * x + py * y) / length;
            return ahead >= 0 && ahead <= length && Math.Abs(px * y - py * x) / length <= Width / 2d;
        }
    }

    internal static MonsterBladefallVolley MonsterBladefallShape(Func<uint, int> get, double areaScale,
        (int X, int Y) from, (int X, int Y) aim, int volley)
    {
        long area = double.IsFinite(areaScale) ? (long)Math.Clamp(Math.Floor(100 * areaScale), 0, int.MaxValue) : 0;
        // Int128: each factor is bounded, their product is not.
        var widthScale = 100L + get(Stat.BladefallWidthPlusPct);
        var gapScale = 100L + get(Stat.BladefallVolleyGapDistancePlusPct);
        int width = (int)Int128.Clamp((Int128)(44 + 6L * volley) * area * widthScale / 10000, 0, int.MaxValue);
        long depth = 12 * area / 100;
        long gap = (long)Int128.Clamp((Int128)8 * area * gapScale / 10000, 0, int.MaxValue);
        var forward = GroundSlamWave.Direction(from, aim);
        if (forward == default) forward = (1, 0);
        (int X, int Y) Step((int X, int Y) at, double cells) =>
            (at.X + (int)Math.Floor(forward.X * cells + .5), at.Y + (int)Math.Floor(forward.Y * cells + .5));
        var front = Step(Step(aim, -depth / 2d), gap * volley);
        return new(Step(front, -depth), front, width);
    }

    // The client's volley object starts at its own animation's point in the cast, not at this server's release. It
    // marks volley k 0.1 k s later and drops it 0.3 s after the mark. The start points were measured on the 3.29.3c
    // client: the Gardens boss and Chrome Iguana 1.53 s into a 1.88 s cast, the Undying Ravager 0.44 s into 1.2 s.
    static double MonsterBladefallStart(int effect) => effect == 5319 ? .37 : .81;
    const double MonsterBladefallMarkSeconds = .3;

    static int MonsterBladefallVolleys(Player player, SpawnedMonster source, int effect, out Func<uint, int> get)
    {
        var stats = GolemData.Skill(SkillsFor(player), effect, source.Level).Stats;
        get = key => ActorScale.Saturate((long)stats.GetValueOrDefault(key) + source.Effects[key]);
        return Math.Clamp(get(Stat.BladefallNumberOfVolleys), 0, 64);
    }

    // The client draws no volley while the caster's virtual count is 0.
    static void ShowMonsterBladefall(Player player, uint id, SpawnedMonster source, int effect) =>
        SetStats(player, id, [(Stat.VirtualBladefallNumberOfVolleys,
            MonsterBladefallVolleys(player, source, effect, out _))]);

    static void ReleaseMonsterBladefall(Player player, uint id, SpawnedMonster source, MonsterAttack attack,
        (int X, int Y) from, (int X, int Y) aim, ushort sequence, int effect, double startedAt, double seconds)
    {
        var area = player.Area;
        double first = startedAt + seconds * MonsterBladefallStart(effect)
            + MonsterBladefallMarkSeconds - AreaTime(player);
        var instance = player.Instance;
        int volleys = MonsterBladefallVolleys(player, source, effect, out var get);
        double scale = source.Effects.AreaScaleFactor;
        for (int i = 0; i < volleys; i++)
        {
            var volley = MonsterBladefallShape(get, scale, from, aim, i);
            double damage = Math.Max(0, 1 + (double)i * get(Stat.BladefallDamagePerStagePlusPctFinal) / 100d);
            var hit = attack with { Damage = attack.Damage.Scale(damage) };
            MonsterAreaAfter(player, area, Math.Max(0, first + BladefallWaveInterval * i), async () =>
            {
                bool Current(Player peer) => MonsterAreaAlive(area, id, source)
                    && !MonsterDamageSuppressed(source, AreaTime(peer));
                var struck = new HashSet<uint>();
                Player[] peers = instance is not null ? AreaPlayersIn(instance, area)
                    : ReferenceEquals(player.Area, area) ? [player] : [];
                foreach (var peer in peers)
                    await MonsterPeerAreaHit(peer, area, id, source, hit, volley.Centre, volley.Width / 2d, sequence,
                        hitOnce: struck, covers: (_, at) => volley.Covers(at), current: () => Current(peer));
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

    static void ClearMercenaryTrarthusStorm(GameArea area, uint id, MercenaryBladeRain storm)
    {
        area.Buffs.Clear(id, storm.Visual, id);
        area.Buffs.Clear(id, storm.Cost, id);
        area.Stats.Set(id, Stat.BladefallVolleyFrequencyMs, 0);
        area.Stats.Set(id, Stat.ManaSpentPerMinute, 0);
    }

    internal static void CleanupMercenaryTrarthusOnDeath(GameArea area, uint id, SpawnedMonster monster)
    {
        if (MercenaryBladeRains.TryGetValue(area, out var storms) && storms.Remove(id, out var storm))
            ClearMercenaryTrarthusStorm(area, id, storm);
        MercenaryBladeRefill.Remove(monster);
    }

    internal static void RemoveMercenaryTrarthusOnUnload()
    {
        foreach (var (area, storms) in MercenaryBladeRains)
        {
            void Remove(GameArea world)
            {
                foreach (var (id, storm) in storms) ClearMercenaryTrarthusStorm(world, id, storm);
                storms.Clear();
            }
            if (area.Driven && !area.Owned) area.Defer(Remove);
            else Remove(area);
        }
        MercenaryBladeRains.Clear();
        MercenaryBladeRefill.Clear();
    }

    internal static void StartMercenaryTrarthusLocked(Player player, uint id, SpawnedMonster source, MonsterAttack attack,
        MonsterSkillUse use, ushort sequence)
    {
        double now = AreaTime(player);
        if (!MonsterPresent(player, id, source) || !MercenaryTrarthusReady(source, now)
            || BladefallVolleys.BuffRow(BladefallVolleys.BladesBuff) is not ushort visual
            || BladefallVolleys.BuffRow(BladefallVolleys.CostBuff) is not ushort cost) return;

        int Get(uint key) => ActorScale.Saturate((long)use.Stats.GetValueOrDefault(key) + source.Effects[key]);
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
        double interval = Math.Max(1.0 / 120, frequency / 1000d);
        double radius = SkillArea.Radius(Get(Stat.ActiveSkillBaseAreaOfEffectRadius), Get, spell: true);
        double blade = SkillArea.Radius(Get(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius), Get, spell: true);
        if (radius <= 0 || blade <= 0) return;
        var state = new MercenaryBladeRain(source, attack with { Use = null, AreaRadius = blade }, sequence, blades,
            radius, blade, interval, until, visual, cost) { Next = now + interval };
        if (MercenaryBladeRains.TryGetValue(player.Area, out var previous) && previous.Remove(id, out var old))
            ClearMercenaryTrarthusStorm(player.Area, id, old);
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
        var instance = player.Instance;
        if (!MercenaryBladeRains.TryGetValue(area, out var storms)) return;
        double now = AreaTime(player);
        var peers = (instance is not null ? AreaPlayersIn(instance, area) : AreaPlayers(player).ToArray())
            .Where(peer => !peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Area, area)).ToArray();
        foreach (var (id, storm) in storms.ToArray())
        {
            bool Current(Player? peer = null) => MonsterAreaAlive(area, id, storm.Source)
                && !MonsterDamageSuppressed(storm.Source, peer is null ? now : AreaTime(peer));
            if (storm.Until <= now || !MonsterAreaAlive(area, id, storm.Source))
            {
                storms.Remove(id);
                ClearMercenaryTrarthusStorm(area, id, storm);
                MercenaryBladeRefill.Remove(storm.Source);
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

            MonsterAreaAfter(player, area, BladefallTrarthusImpactSeconds, async () =>
            {
                if (instance is null || AreaViewer(player, instance, area) is not { } view) return;
                bool Alive(Player peer) => MonsterAreaAlive(area, id, storm.Source)
                    && !MonsterDamageSuppressed(storm.Source, AreaTime(peer));
                if (!Alive(view)) return;
                var hitOnce = new HashSet<uint>();
                var victims = AreaPlayersIn(instance, area);
                foreach (var point in points)
                {
                    _ = SpawnMonsterEffectObject(view, instance, area, point, BladefallTrarthusImpactArt, 1);
                    foreach (var peer in victims)
                        await MonsterPeerAreaHit(peer, area, id, storm.Source, storm.Attack, point,
                            storm.BladeRadius, storm.Sequence, hitOnce: hitOnce, current: () => Alive(peer));
                }
            });
        }
    }
}
