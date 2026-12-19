using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // Bladefall of Trarthus (BladefallVolleys): using it turns it on, as the original server does (2026-11-07). The use is
    // answered with 0x1ce, the skill_cost_over_time buff (its one-entry list 0) with the player's mana_spent_per_minute
    // (0x1b3), and the righteous_blades buff, whose BuffVisuals rain the blades around the player; both carry the skill
    // bar's icon. Each volley targets separate enemies when possible. Each enemy can take one hit as the blades land,
    // and the blades linger for the skill's duration subject to the ground-blade cap. The mana runs down at the spent rate on top
    // of regeneration; when it is out (or the player dies) the buffs come off and the rate goes back to 0. Using it again
    // while it runs does nothing (no 0x1ce): the original server answered a second press with nothing.
    public static bool IsBladefallTrarthus(int effect) => Skills.EffectId(effect) == BladefallVolleys.EffectId;

    public static Task<bool> ActivateBladefallTrarthus(Player player, ushort skillId) =>
        Task.FromResult(TryActivateBladefall(player, skillId, out _));

    // Pay the first recovery interval before recording a manual use. Waiting a timer tick here
    // races the recovery timer, a second press, and the retirement of the gem or module.
    static bool TryActivateBladefall(Player player, ushort skillId, out uint paidMana)
    {
        paidMana = 0;
        if (!CurrentGameWork || player.BladefallTrarthus is not null || player.PlayerLife == 0
            || player.Closed || player.LeavingArea || player.Paused || InTown(player)
            || BladefallVolleys.BuffRow(BladefallVolleys.CostBuff) is not ushort costRow
            || BladefallVolleys.BuffRow(BladefallVolleys.BladesBuff) is not ushort bladesRow) return false;
        var gem = SupportedSkill(player, skillId);
        if (!IsBladefallTrarthus(gem.Effect) || IsTotemSkill(player, skillId) || PlacedKind(gem) != (false, false)
            || CaptureGemSourceLifetimeLocked(player, skillId, gem.Effect) is not { } source
            || !player.GemSourceLifetimes.IsCurrent(source)) return false;
        int Own(uint k) => gem.Stats.GetValueOrDefault(k);
        var drain = BladefallDrainFor(player, gem);
        var session = ProjectilesFor(player);
        double now = ProjectileWorldTime(player);
        var state = new BladefallTrarthusState(costRow, bladesRow, skillId)
        {
            PaysLife = drain.Life, CostPerMinute = drain.Rate,
            ManaCostPctPerMinute = drain.Life ? null : Own(Stat.BaseManaCostPctPerMinute),
            ShownManaCostPerMinute = drain.Shown, SourceLifetime = source,
            NextVolley = now + BladefallVolleySeconds(player, Own), BuffsSetFrame = player.Area.Frame,
            PaidUntil = now + FrameSeconds,
        };
        if (!PayBladefallPress(player, state, drain.ShieldFirst, out paidMana)) return false;
        player.BladefallTrarthus = state;
        session.ActiveBladefall = state;
        player.LingeringBladeSources.Add(state);
        (ushort Id, ushort Action)? icon = SkillsFor(player).ActionHash(gem.Effect) is ushort action ? (skillId, action) : null;
        player.Area.Buffs.Set(player.Id, new(costRow, player.Id, skillId, ActiveSkill: icon, List: [0]));
        SetBladefallCost(player, state.PaysLife, state.ShownManaCostPerMinute);
        player.Area.Buffs.Set(player.Id, new(bladesRow, player.Id, skillId, ActiveSkill: icon));
        InArea(player, area => { if (!state.Ended) _ = RunBladefallTrarthus(player, state); });
        return true;
    }

    static (bool Life, bool ShieldFirst, int Rate, int Shown) BladefallDrainFor(Player player, SupportedGem gem)
    {
        var stats = CharacterPlayerStats(player);
        bool life = Lifetap.ConvertsCostToLife(gem.Stats, stats);
        bool freeMana = !life && NoManaCostFor(player,
            ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.NoManaCost) + gem.Stats.GetValueOrDefault(Stat.NoManaCost)));
        int rate = TrarthusCostPerMinute(stats, gem.Stats, gem.Stats.GetValueOrDefault(Stat.BaseManaCostPctPerMinute),
            life ? player.Pools.Life : player.Pools.Mana);
        return (life, BladefallShieldFirst(stats, gem.Stats), rate, freeMana ? 0 : rate);
    }

    static bool CanStartBladefall(Player player, ushort skill)
    {
        var gem = SupportedSkill(player, skill);
        if (IsTotemSkill(player, skill) || PlacedKind(gem) != (false, false)) return true;
        if (player.BladefallTrarthus is not null || InTown(player)) return false;
        var drain = BladefallDrainFor(player, gem);
        return CanPayBladefallPress(player, drain.Life, drain.ShieldFirst, drain.Shown * FrameSeconds / 60);
    }

    static bool CanPayBladefallPress(Player player, bool life, bool shieldFirst, double due) =>
        life ? player.PlayerLife > 1 && due < player.PlayerLife - 1
            : due <= (double)player.PlayerMana + (shieldFirst ? player.EnergyShield.Current : 0);

    static bool BladefallShieldFirst(IReadOnlyDictionary<uint, int> stats, IReadOnlyDictionary<uint, int> own) =>
        own.GetValueOrDefault(Stat.SpendEnergyShieldForCostsBeforeMana) != 0
        || stats.GetValueOrDefault(Stat.VirtualSpendEnergyShieldForCostsBeforeMana) != 0
        || stats.GetValueOrDefault(Stat.KeystoneEldritchBattery) != 0;

    static void RecordBladefallLifeSpent(Player player, BladefallTrarthusState state, uint payment, double now,
        IReadOnlyDictionary<uint, int>? stats = null)
    {
        if (payment == 0) return;
        player.RecentEvents.RecordAmount(StatConditions.SpentLife, now, payment);
        CorruptingFeverOnLifeSpentLocked(player, payment, state.Skill, now);
        LifeSpentForArcaneSurge(player, payment, stats ?? PlayerStatValues(player), now);
    }

    static bool PayBladefallPress(Player player, BladefallTrarthusState state, bool shieldFirst, out uint paidMana)
    {
        paidMana = 0;
        double due = state.ShownManaCostPerMinute * FrameSeconds / 60;
        if (!CanPayBladefallPress(player, state.PaysLife, shieldFirst, due)) return false;
        if (state.PaysLife)
        {
            uint life = Lifetap.PayOngoingLife(player.PlayerLife, due, ref state.LifeCostCarry, out state.OutOfLife);
            player.PlayerLife -= life;
            RecordBladefallLifeSpent(player, state, life, ProjectileWorldTime(player));
            return true;
        }
        uint shield = shieldFirst ? player.EnergyShield.Current : 0;
        // An interval can cost a fraction of a point. Collect the first point now and
        // credit the excess against later intervals, so even a small paid press counts.
        paidMana = (uint)BladefallManaDue(player, state, due, shield, press: true);
        player.PlayerMana -= paidMana;
        if (paidMana > 0) ManaSpentLocked(player, paidMana, PlayerStatValues(player));
        return true;
    }

    static double BladefallManaDue(Player player, BladefallTrarthusState state, double cost, uint shield, bool press = false)
    {
        double due = state.ManaCostCarry + cost;
        uint whole = (uint)Math.Clamp(Math.Ceiling(due - 1e-9), 0, uint.MaxValue);
        uint fromShield = Math.Min(whole, shield);
        // The recovery writer combines fractional mana with regeneration and recoup.
        // Only the immediate press and shield spends require whole points here.
        double mana = press ? whole - fromShield : Math.Max(0, due - fromShield);
        state.ManaCostCarry = due - fromShield - mana;
        if (fromShield > 0)
        {
            player.EnergyShield.Spend(fromShield);
            player.Frames.Area?.Life.Resend(player);
        }
        return mana;
    }

    // The shortest gap between two volleys. A mana stacker's frequency (+2% per 100 maximum mana) goes far past the old
    // 50 ms floor, which held every such character at 20 volleys a second; a live recording at 177k maximum mana shows
    // the frequency's own 19 ms. Past that the original's limit is not known: 1/120 s is a chosen bound.
    const double MinVolleySeconds = 1.0 / 120;
    // At most this many volleys in one loop step: a step that falls further behind drops the rest rather than
    // catching up later.
    const int MaxVolleysPerStep = 8;
    // The loop's step: the projectile runtime's own (Projectiles: 16 ms), so the hits it schedules are not batched.
    const double LoopSeconds = 0.016;
    // When a falling blade strikes the ground: blade_fell_audio.ao (MiscAnimated BladefallGroundBladeAudio) plays its
    // impact particles (rain_of_blade_02/impact.pet) at 0.1963 of its 1000 ms "start" fall (rig.amd), so the hit comes
    // then; the fall itself, and the blade's Landed update, still take the whole second.
    public const double BladefallTrarthusImpactSeconds = 0.1963;
    // The burst where a blade strikes (MiscAnimated TrarthanBladefallImpact: a particle effect, its fxRIG "impact" one
    // second long). A live recording (2026-12-07, 177k maximum mana, a volley every 19 ms) shows it on every blade.
    public const string BladefallTrarthusImpactArt = "Metadata/Effects/Spells/bladeburst/trarthan_impact.ao";
    // The worn skill effect's burst: MiscAnimatedArtVariations bladefall_aoe (0 trarthan_impact.ao → 1 Golden, 2
    // Demonic, 3 Sawblade, 4 and 6 Illusionist, 5 and 7 VoidEmperor). A variation with no row keeps the default.
    const string ImpactArtTable = "bladefall_aoe";
    const double ImpactArtSeconds = 1.0;
    // The lingering cap counts only blades that have struck the ground: in that recording ~290 blades a second strike
    // (about 57 in the air at once) and every one lands, so falling blades do not count. Past this many in the air a
    // new blade still hits but is not drawn, to keep an extreme frequency from flooding the client.
    const int MaxFallingBlades = 400;

    sealed class GroundBlades
    {
        public readonly Dictionary<uint, double> Falling = [];
        public readonly Queue<uint> Lingering = new();
        // Only default blades return to the object type's own art at landing.
        public readonly HashSet<uint> Worn = [];
        public int Most = int.MaxValue;
    }

    // AreaDelta owns both the broadcast and late-join replay. Keep creation, expiry and
    // retirement on that same frame. The transfer path takes tracked projectile IDs before
    // invalidating the session, so these shared objects must stay with their owning state.
    static void PresentBladeEffect(Player player, BladefallTrarthusState state,
        Queue<(uint Id, double Until)> effects, uint type, byte[] blob, double now)
    {
        if (state.Ended || player.Closed || player.LeavingArea) return;
        uint id = player.TakeObjectId();
        effects.Enqueue((id, now + ImpactArtSeconds));
        player.Area.Delta.Add(id, InstanceEntities.CreateObject(id, type, blob), null, AreaDelta.Kind.Create);
    }

    static void ExpireBladeEffects(Player player, Queue<(uint Id, double Until)> effects, double now)
    {
        while (effects.TryPeek(out var effect) && effect.Until <= now)
        {
            effects.Dequeue();
            RemoveBladeObject(player, effect.Id);
        }
    }

    static void RemoveBladeObject(Player player, uint id)
    {
        var area = player.Area;
        if (area.Owned) area.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id));
        else area.Defer(a => a.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id)));
    }

    static double BladefallVolleySeconds(Player player, Func<uint, int> own) =>
        Math.Max(MinVolleySeconds, BladefallVolleys.FrequencyMs(own(Stat.BladefallBaseVolleyFrequencyMs),
            own(Stat.BladefallVolleyFrequencyPlusPctPer100MaximumMana), player.Pools.Mana) / 1000.0);

    static void SetBladefallCost(Player player, bool life, int perMinute) =>
        player.Area.Stats.Set(player.Id, life ? Stat.LifeSpentPerMinute : Stat.ManaSpentPerMinute, perMinute);

    // Its cost per minute: base_mana_cost_%_per_minute of the pool, then the character's and supported skill's cost
    // modifiers (reduced Mana Cost of Skills, increased Mana Cost, Lifetap, Inspiration, Cost Efficiency), as for any
    // other spell cost. Without them a reduced Mana Cost (a ring that Kalandra's Touch reflects included) did nothing for it.
    static int TrarthusCostPerMinute(IReadOnlyDictionary<uint, int> stats, IReadOnlyDictionary<uint, int> own, int percent, long pool)
    {
        int Read(uint k)
        {
            long sum = (long)stats.GetValueOrDefault(k) + own.GetValueOrDefault(k);
            // Bladefall of Trarthus is a Spell: spell-scoped cost efficiency applies alongside generic cost efficiency,
            // matching MergeSkillStatsInto(SkillCostScope.Spell).
            if (k == ItemChargeCosts.ManaEfficiency)
                sum += (long)stats.GetValueOrDefault(Stat.BaseSpellManaCostEfficiencyPlusPct)
                    + own.GetValueOrDefault(Stat.BaseSpellManaCostEfficiencyPlusPct);
            else if (k == Stat.BaseSkillCostEfficiencyPlusPct)
                sum += (long)stats.GetValueOrDefault(Stat.BaseSpellSkillCostEfficiencyPlusPct)
                    + own.GetValueOrDefault(Stat.BaseSpellSkillCostEfficiencyPlusPct);
            return ActorScale.Saturate(sum);
        }
        return ManaRecoveryRules.CostPerMinute(BladefallVolleys.ManaPerMinute(percent, pool), Read);
    }

    // The mana Bladefall of Trarthus spends over this recovery step (StartResourceRecovery takes it off with regeneration).
    public static double BladefallManaSpent(Player player, double seconds) =>
        BladefallManaSpent(player, seconds, RecoveryFlaskWaivesManaCost(player) ? seconds : 0);

    static double BladefallManaSpent(Player player, double seconds, double waivedSeconds)
    {
        if (player.BladefallTrarthus is not { Ended: false, PaysLife: false } state) return 0;
        var stats = CharacterPlayerStats(player);
        var own = SupportedSkill(player, state.Skill).Stats;
        if (state.ManaCostPctPerMinute is int percent)
            state.CostPerMinute = TrarthusCostPerMinute(stats, own, percent, player.Pools.Mana);
        int noManaCost = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.NoManaCost) + own.GetValueOrDefault(Stat.NoManaCost));
        int shown = NoManaCostFor(player, noManaCost) ? 0 : state.CostPerMinute;
        if (shown != state.ShownManaCostPerMinute)
        {
            state.ShownManaCostPerMinute = shown;
            SetBladefallCost(player, false, shown);
        }
        double cost = noManaCost == 0 ? state.CostPerMinute / 60.0 * Math.Max(0, seconds - waivedSeconds) : 0;
        return BladefallManaDue(player, state, cost, BladefallShieldFirst(stats, own) ? player.EnergyShield.Current : 0);
    }

    public sealed partial class ProjectileSession
    {
        internal BladefallTrarthusState? ActiveBladefall;

        // A module unload drops AreaDelay timers without resuming their continuations.
        void ClearBladefall()
        {
            if (ActiveBladefall is { } state) StopBladefall(Player, state);
            ActiveBladefall = null;
        }
    }

    public static Task EndBladefallTrarthus(Player player, string why)
    {
        if (player.BladefallTrarthus is { } state)
        {
            StopBladefall(player, state);
            if (ServerTrace.Skills) Note($"Bladefall of Trarthus ends ({why})");
        }
        return Task.CompletedTask;
    }

    static void StopBladefall(Player player, BladefallTrarthusState state)
    {
        if (!ReferenceEquals(player.BladefallTrarthus, state)) return;
        state.Ended = true;
        player.BladefallTrarthus = null;
        if (player.ProjectileRuntime is { } session && ReferenceEquals(session.ActiveBladefall, state))
            session.ActiveBladefall = null;
        player.LingeringBladeSources.Remove(state);
        foreach (var blade in state.Blades) RemoveBladeObject(player, blade.Id);
        state.Blades.Clear();
        ExpireBladeEffects(player, state.Impacts, double.PositiveInfinity);
        ExpireBladeEffects(player, state.Sounds, double.PositiveInfinity);
        SetBladefallCost(player, state.PaysLife, 0);
        void ClearBuffs()
        {
            if (player.BladefallTrarthus is not null) return;
            player.Area.Buffs.Clear(player.Id, state.CostBuff, player.Id);
            player.Area.Buffs.Clear(player.Id, state.BladesBuff, player.Id);
        }
        // Keep a same-frame add visible before clearing it. The deferred clear must survive
        // timer cancellation on reload and must never clear a replacement activation.
        if (player.Area.Owned && player.Area.Frame == state.BuffsSetFrame && !player.Closed && !player.LeavingArea
            && CurrentGameWork && player.ProjectileRuntime is { Active: true })
            player.Area.Timers.After(player.Area.Frame, 1, _ => ClearBuffs());
        else ClearBuffs();
    }

    static int IndexOfBlade(List<(uint Id, (int X, int Y) At, double Landed, double Gone)> blades, uint id)
    {
        for (int i = 0; i < blades.Count; i++)
            if (blades[i].Id == id) return i;
        return -1;
    }

    // The projectile session also retires the toggle if its area timers are dropped.
    static async Task RunBladefallTrarthus(Player player,
        BladefallTrarthusState state)
    {
        const double Lands = 1.0;
        var random = AreaRng(player);
        var ground = new GroundBlades();
        var landed = new List<uint>();
        var gone = new List<uint>();
        var struck = new List<uint>();
        var live = new HashSet<uint>();
        try
        {
            while (!state.Ended && CurrentGameWork && !player.Closed && !player.LeavingArea)
            {
                await WhilePaused(player);
                if (state.Ended || !CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0
                    || state.OutOfLife || state.OutOfMana || state.SourceLifetime is not { } source
                    || !player.GemSourceLifetimes.IsCurrent(source)) break;
                double now = AreaTime(player);
                ExpireBladeEffects(player, state.Impacts, now);
                ExpireBladeEffects(player, state.Sounds, now);
                landed.Clear();
                gone.Clear();
                struck.Clear();
                live.Clear();
                for (int i = state.Blades.Count - 1; i >= 0; i--)
                {
                    var blade = state.Blades[i];
                    if (blade.Gone <= now)
                    {
                        gone.Add(blade.Id);
                        state.Blades.RemoveAt(i);
                        ground.Falling.Remove(blade.Id);
                        ground.Worn.Remove(blade.Id);
                    }
                    else
                    {
                        live.Add(blade.Id);
                        if (blade.Landed > 0 && blade.Landed <= now)
                        {
                            if (!ground.Worn.Remove(blade.Id)) landed.Add(blade.Id);
                            state.Blades[i] = (blade.Id, blade.At, 0, blade.Gone);
                        }
                    }
                }
                // Blades that have struck join the lingering ones; past the cap the oldest live lingering blade goes.
                foreach (var (id, strikeAt) in ground.Falling)
                    if (strikeAt <= now || !live.Contains(id)) struck.Add(id);
                if (struck.Count > 1) struck.Sort();
                foreach (uint id in struck)
                {
                    ground.Falling.Remove(id);
                    if (live.Contains(id)) ground.Lingering.Enqueue(id);
                }
                // Count only blades still present in state.Blades so expired, Blade Blast, or Animated Weapon removals
                // never consume the lingering cap.
                int liveLingering = Math.Max(0, live.Count - ground.Falling.Count);
                while (liveLingering > ground.Most && ground.Lingering.Count > 0)
                {
                    uint oldest = ground.Lingering.Dequeue();
                    if (!live.Remove(oldest)) continue;
                    int at = IndexOfBlade(state.Blades, oldest);
                    if (at >= 0) state.Blades.RemoveAt(at);
                    ground.Worn.Remove(oldest);
                    gone.Add(oldest);
                    liveLingering--;
                }
                while (ground.Lingering.TryPeek(out uint head) && !live.Contains(head))
                    ground.Lingering.Dequeue();
                if (ground.Lingering.Count > liveLingering * 2 + 64)
                {
                    int queued = ground.Lingering.Count;
                    for (int i = 0; i < queued; i++)
                    {
                        uint id = ground.Lingering.Dequeue();
                        if (live.Contains(id)) ground.Lingering.Enqueue(id);
                    }
                }
                foreach (uint id in landed)
                    if (live.Contains(id))
                        player.Area.Delta.Add(id, InstanceEntities.ComponentUpdate(id, GroundBladeObject.AnimatedIndex,
                            GroundBladeObject.Landed()));
                foreach (uint id in gone) RemoveBladeObject(player, id);
                if (state.Ended || !ReferenceEquals(player.BladefallTrarthus, state)) return;
                if (now >= state.NextVolley)
                {
                    // Every volley due since the last step, not just one: at high maximum mana several fall per step.
                    var own = SupportedSkill(player, state.Skill).Stats;
                    double interval = BladefallVolleySeconds(player, own.GetValueOrDefault);
                    int fired = 0;
                    while (now >= state.NextVolley && fired < MaxVolleysPerStep && CurrentGameWork
                        && ReferenceEquals(player.BladefallTrarthus, state) && !state.Ended)
                    {
                        // Each volley at its own time, not the step's: the volleys of one step land (and hit) spread
                        // over it instead of all at once, so a fast Bladefall hits in a stream rather than in bursts.
                        BladefallVolley(player, state, ground, random, Math.Max(now - LoopSeconds, state.NextVolley), Lands);
                        state.NextVolley += interval;
                        fired++;
                    }
                    if (state.NextVolley < now) state.NextVolley = now + interval;
                }
                await AreaDelay(player, LoopSeconds);
            }
        }
        catch (OperationCanceledException) when (!CurrentGameWork) { }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        { if (!player.Closed) Console.WriteLine($"[gateway] {player.Connection.Remote} Bladefall of Trarthus stopped: {ServerLog.Describe(ex)}"); }
        finally
        {
            StopBladefall(player, state);
        }
    }

    static void BladefallVolley(Player player,
        BladefallTrarthusState state, GroundBlades ground, Random random, double now, double lands)
    {
        using var statScope = new PlayerStatScope(player);
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == state.Skill);
        if (gem.Name is null || !IsBladefallTrarthus(gem.Effect) || state.SourceLifetime is not { } sourceLifetime
            || !GemSourceLifetimeCurrentLocked(player, state.Skill, gem.Effect, sourceLifetime))
        { StopBladefall(player, state); return; }
        var supported = SupportedSkill(player, state.Skill);
        int Own(uint k) => supported.Stats.GetValueOrDefault(k);
        if (!ReferenceEquals(player.BladefallTrarthus, state)) return;
        // A cosmetic change affects new volleys. In-flight blades retain the captured art.
        int variation = SkillArtVariation(player, gem.Gem);
        if (variation == 0) variation = Own(Stat.SkillArtVariation);
        var bladeRows = Art.AnimatedRows("bladefall_ground_blade", variation);
        var soundRows = Art.AnimatedRows("bladefall_ground_blade_audio", variation);
        bool worn = variation != 0 && bladeRows.Length > 0;
        int? defaultRow = Art.MiscAnimatedRow(BladefallVolleys.GroundBladeArt);
        string impactArt = variation == 0 ? BladefallTrarthusImpactArt : Art.Animated(ImpactArtTable, variation) ?? BladefallTrarthusImpactArt;
        var at = player.Walk.Position(now);
        int count = Math.Max(0, Own(Stat.BladefallCreateXLingeringBladesPerVolley));
        if (count == 0) return;
        var stats = CharacterPlayerStats(player);
        var area = SkillAreaStats(player, supported.Stats, gem.Effect, stats);
        int Area(uint key) => area.GetValueOrDefault(key);
        int volleyRadius = Math.Max(1, SkillArea.Radius(Own(Stat.ActiveSkillBaseAreaOfEffectRadius), Area, spell: true));
        int bladeRadius = Math.Max(1, SkillArea.Radius(Own(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius), Area, spell: true));
        bool CanLand((int X, int Y) cell) => player.Layout.WalkableFor(cell.X, cell.Y, 0) && !player.Barrier.Contains(cell);
        var points = player.Area.MonstersNear(at, volleyRadius)
            .Where(entry => ArcProxyTarget(player, entry.Key, entry.Value))
            .Select(entry => (entry.Key, At: entry.Value.Walk.Position(now)))
            .Select(entry => (entry.Key, entry.At, Distance: Dist(at, entry.At)))
            .Where(entry => entry.Distance <= volleyRadius && CanLand(entry.At))
            .OrderBy(entry => entry.Distance).ThenBy(entry => entry.Key)
            .Take(count).Select(entry => entry.At).ToList();
        // The blades aimed at enemies come first; the rest land at random in the volley area.
        while (points.Count < count)
        {
            var cell = at;
            for (int tries = 0; tries < 8; tries++)
            {
                double angle = random.NextDouble() * Math.Tau, distance = Math.Sqrt(random.NextDouble()) * volleyRadius;
                var candidate = (X: at.X + (int)Math.Round(Math.Cos(angle) * distance), Y: at.Y + (int)Math.Round(Math.Sin(angle) * distance));
                if (Dist(at, candidate) <= volleyRadius && CanLand(candidate)) { cell = candidate; break; }
            }
            points.Add(cell);
        }

        var session = ProjectilesFor(player);
        var epoch = player.ProjectileEpoch;
        bool Current() => CurrentGameWork && player.PlayerLife > 0 && !player.Closed && !player.LeavingArea && player.ProjectileEpoch == epoch
            && GemSourceLifetimeCurrentLocked(player, state.Skill, gem.Effect, sourceLifetime);
        // The volley's blades strike together BladefallTrarthusImpactSeconds into their fall (not when the fall ends): each plays its burst
        // where it lands, and the enemies within a blade's radius of any of them take the volley's one hit, so a kill
        // comes with the blades that land on the enemy.
        double strikesAt = now + BladefallTrarthusImpactSeconds;
        session.ScheduleContact(ProjectileRuntime.Time(strikesAt), Current, () =>
        {
            // A blade that lands after the skill ended still hits (it was in the air at the end), but it no longer plays
            // its burst: the skill is off, and a burst without it reads as the skill still running.
            double impactAt = ProjectileWorldTime(player);
            // Once at contact, including volleys with no monster target. The shared handler
            // owns sight, breakable tiers, opened state, loot and party publication.
            if (CampaignChests.HasBreakables(player))
                session.Enqueue(() => session.Active && player.PlayerLife > 0 && !sourceLifetime.Retired
                    ? GameEvents.RunBreakablesHit(player, at, volleyRadius) : Task.CompletedTask);
            if (!state.Ended) InArea(player, _ =>
            {
                if (state.Ended || !session.Active) return;
                foreach (var cell in points)
                {
                    if (state.Impacts.Count >= MaxFallingBlades) break;
                    var effect = new EffectObject(cell.X, cell.Y, impactArt)
                        { Awake = true, AnimatedFlags = 9, Flags0 = EffectObject.FixedRotation };
                    PresentBladeEffect(player, state, state.Impacts, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                        effect.Blob(), impactAt);
                }
            });
            var targets = new HashSet<uint>();
            foreach (var cell in points)
                foreach (var (id, monster) in player.Area.MonstersNear(cell, bladeRadius))
                    if (!targets.Contains(id) && ArcProxyTarget(player, id, monster)
                        && Dist(cell, monster.Walk.Position(impactAt)) <= bladeRadius)
                        targets.Add(id);
            if (targets.Count == 0) return;
            var hit = AreaSkillHitForUse(null, player, state.Skill, gem, at, at, immediate: true,
                contactTargets: [.. targets], radiusOverride: bladeRadius, triggeredCurrent: Current, scheduledSession: session);
            if (!hit.IsCompleted) throw new InvalidOperationException("A Bladefall of Trarthus impact must not yield.");
            hit.GetAwaiter().GetResult();
        });

        if (state.Ended || player.Closed || player.LeavingArea || !worn && defaultRow is null) return;
        double lasts = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), stats.GetValueOrDefault, Own);
        ground.Most = Own(Stat.MaximumNumberOfBladesLeftInGround) is int m and > 0 ? m : int.MaxValue;
        // Cosmetic selection must not consume the area's gameplay RNG. Match the same
        // index in both tables for multi-row variants such as Sawblade.
        for (int i = 0; i < points.Count && ground.Falling.Count < MaxFallingBlades; i++)
        {
            var cell = points[i];
            uint id = player.TakeObjectId();
            int choice = worn ? i % bladeRows.Length : 0;
            uint row = (uint)(worn ? bladeRows[choice] : defaultRow!.Value);
            float rotation = (float)(random.NextDouble() * Math.Tau);
            var blade = new GroundBladeObject(cell.X, cell.Y, rotation, row);
            state.Blades.Add((id, cell, now + lands, now + lasts));
            ground.Falling[id] = strikesAt;
            if (worn) ground.Worn.Add(id);
            player.Area.Delta.Add(id, InstanceEntities.CreateObject(id,
                InstanceEntities.ObjectTypeHash(BladefallVolleys.GroundBlade), blade.Blob()), null, AreaDelta.Kind.Create);
            if (worn && choice < soundRows.Length && state.Sounds.Count < MaxFallingBlades)
            {
                var sound = new GroundBladeObject(cell.X, cell.Y, rotation, (uint)soundRows[choice]);
                PresentBladeEffect(player, state, state.Sounds, InstanceEntities.ObjectTypeHash(BladefallVolleys.GroundBlade),
                    sound.Blob(), now);
            }
        }
    }
}
