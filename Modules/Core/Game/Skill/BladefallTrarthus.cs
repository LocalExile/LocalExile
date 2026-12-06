using System.Net.Sockets;
using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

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

    public static async Task<bool> ActivateBladefallTrarthus(Player player, ushort skillId)
    {
        if (BladefallVolleys.BuffRow(BladefallVolleys.CostBuff) is not ushort costRow
            || BladefallVolleys.BuffRow(BladefallVolleys.BladesBuff) is not ushort bladesRow) return false;
        var gem = SupportedSkill(player, skillId);
        int Own(uint k) => gem.Stats.GetValueOrDefault(k);
        (ushort Id, ushort Action)? icon = SkillsFor(player).ActionHash(gem.Effect) is ushort action ? (skillId, action) : null;
        BladefallTrarthusState state;
        if (player.BladefallTrarthus is not null || player.PlayerLife == 0 || player.Closed || player.LeavingArea) return false;
        var stats = CharacterPlayerStats(player);
        bool paysLife = Lifetap.ConvertsCostToLife(gem.Stats, stats);
        bool freeMana = NoManaCostFor(player, stats.GetValueOrDefault(Stat.NoManaCost));
        if (paysLife ? player.PlayerLife <= 1 : !freeMana && player.PlayerMana == 0) return false;
        int percent = Own(Stat.BaseManaCostPctPerMinute);
        int rate = BladefallVolleys.ManaPerMinute(percent, paysLife ? player.Pools.Life : player.Pools.Mana);
        state = new(player.NextBuff++, player.NextBuff++, skillId)
        {
            PaysLife = paysLife, CostPerMinute = rate, ManaCostPctPerMinute = paysLife ? null : percent,
            ShownManaCostPerMinute = freeMana ? 0 : rate,
            NextVolley = ProjectileWorldTime(player) + BladefallVolleySeconds(player, Own),
        };
        player.BladefallTrarthus = state;
        player.LingeringBladeSources.Add(state);
        player.Area.Buffs.Set(player.Id, new(costRow, player.Id, skillId, ActiveSkill: icon, List: [0]));
        await SendBladefallCost(player, state.PaysLife, !paysLife && freeMana ? 0 : rate);
        player.Area.Buffs.Set(player.Id, new(bladesRow, player.Id, skillId, ActiveSkill: icon));
        Note($"{BladefallVolleys.BladesBuff} (BuffDefinitions row {bladesRow}): " +
            $"a volley every {BladefallVolleySeconds(player, Own) * 1000:0} ms, {state.CostPerMinute / 60.0:0.#} {(state.PaysLife ? "life" : "mana")} per second");
        StartBladefallTrarthus(player, state);
        return true;
    }

    static double BladefallVolleySeconds(Player player, Func<uint, int> own) =>
        Math.Max(.05, BladefallVolleys.FrequencyMs(own(Stat.BladefallBaseVolleyFrequencyMs),
            own(Stat.BladefallVolleyFrequencyPlusPctPer100MaximumMana), player.Pools.Mana) / 1000.0);

    static Task SendBladefallCost(Player player, bool life, int perMinute)
    {
        SetStats(player, player.Id, [(life ? Stat.LifeSpentPerMinute : Stat.ManaSpentPerMinute, perMinute)]);
        return Task.CompletedTask;
    }

    // The mana Bladefall of Trarthus spends over this recovery step (StartResourceRecovery takes it off with regeneration).
    public static double BladefallManaSpent(Player player, double seconds) =>
        BladefallManaSpent(player, seconds, RecoveryFlaskWaivesManaCost(player) ? seconds : 0);

    static double BladefallManaSpent(Player player, double seconds, double waivedSeconds)
    {
        if (player.BladefallTrarthus is not { Ended: false, PaysLife: false } state) return 0;
        if (state.ManaCostPctPerMinute is int percent)
            state.CostPerMinute = BladefallVolleys.ManaPerMinute(percent, player.Pools.Mana);
        int noManaCost = CharacterPlayerStats(player).GetValueOrDefault(Stat.NoManaCost);
        int shown = NoManaCostFor(player, noManaCost) ? 0 : state.CostPerMinute;
        if (shown != state.ShownManaCostPerMinute)
        {
            state.ShownManaCostPerMinute = shown;
            SetStats(player, player.Id, [(Stat.ManaSpentPerMinute, shown)]);
        }
        return noManaCost == 0 ? state.CostPerMinute / 60.0 * Math.Max(0, seconds - waivedSeconds) : 0;
    }

    public static async Task EndBladefallTrarthus(Player player, string why)
    {
        BladefallTrarthusState? state;
        state = player.BladefallTrarthus;
        player.BladefallTrarthus = null;
        if (state is not null) state.Ended = true;
        if (state is null) return;
        foreach (string buff in (string[])[BladefallVolleys.CostBuff, BladefallVolleys.BladesBuff])
            if (BladefallVolleys.BuffRow(buff) is ushort row) player.Area.Buffs.Clear(player.Id, row, player.Id);
        Note($"Bladefall of Trarthus ends ({why})");
        await SendBladefallCost(player, state.PaysLife, 0);
    }

    // blade_fell_audio.ao plays its impact particle at 0.1963s (and transitions to loop at 0.5008s);
    // the original server sends 0x02bc Landed() back to blade_fell.ao about 1.0s after spawn.
    const double BladefallImpactSeconds = 0.20;
    const double BladefallLandedSeconds = 1.0;

    static (uint FallRow, uint? LandedRow)? BladefallGroundBladeArt(int variation, Random random, uint? fallbackRow)
    {
        var audioRows = Art.MiscAnimatedRows("bladefall_ground_blade_audio", variation);
        if (audioRows.Count == 0 && variation != 0)
            audioRows = Art.MiscAnimatedRows("bladefall_ground_blade_audio", 0);
        if (audioRows.Count == 0)
            return fallbackRow is uint row ? (row, null) : null;
        int pick = audioRows.Count == 1 ? 0 : random.Next(audioRows.Count);
        uint fallRow = (uint)audioRows[pick];
        if (variation == 0) return (fallRow, null);
        var silentRows = Art.MiscAnimatedRows("bladefall_ground_blade", variation);
        uint landedRow = silentRows.Count > 0 ? (uint)silentRows[pick % silentRows.Count] : fallRow;
        return (fallRow, landedRow);
    }

    static string? BladefallTrarthusImpactArt(int variation) =>
        Art.Animated("bladefall_aoe", variation) ?? Art.Animated("bladefall_aoe", 0);

    // The volleys while it runs, then the blades' last moments after it ends, stepped inside the area's frame
    // so ProjectileRuntime contact scheduling and SendWorldCreate/Record/Removal stay frame-ordered and race-free.
    static void StartBladefallTrarthus(Player player, BladefallTrarthusState state)
    {
        uint? bladeRow = Art.MiscAnimatedRow(BladefallVolleys.GroundBladeArt) is int r ? (uint)r : null;
        var random = AreaRng(player);
        EveryFrameAsPlayer(player,
            () => !player.LeavingArea && ((!state.Ended && ReferenceEquals(player.BladefallTrarthus, state)) || state.Blades.Count > 0),
            p => StepBladefallTrarthus(p, state, bladeRow, random),
            stopped: () =>
            {
                state.LandedArtRows.Clear();
                player.LingeringBladeSources.Remove(state);
            });
    }

    static async Task StepBladefallTrarthus(Player player, BladefallTrarthusState state, uint? bladeRow, Random random)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea) return;
        double now = ProjectileWorldTime(player);
        var landed = new List<(uint Id, uint? LandedRow)>();
        var gone = new List<uint>();
        for (int i = state.Blades.Count - 1; i >= 0; i--)
        {
            var blade = state.Blades[i];
            if (blade.Gone <= now)
            {
                gone.Add(blade.Id);
                state.LandedArtRows.Remove(blade.Id);
                state.Blades.RemoveAt(i);
            }
            else if (blade.Landed > 0 && blade.Landed <= now)
            {
                uint? landedRow = state.LandedArtRows.Remove(blade.Id, out uint customRow) ? customRow : null;
                landed.Add((blade.Id, landedRow));
                state.Blades[i] = (blade.Id, blade.At, 0, blade.Gone);
            }
        }
        foreach (var (id, landedRow) in landed)
            await SendWorldRecord(player, id, [], null, atGate: () =>
                state.Blades.Any(blade => blade.Id == id)
                    ? InstanceEntities.ComponentUpdate(id, GroundBladeObject.AnimatedIndex, GroundBladeObject.Landed(landedRow)) : null);
        foreach (uint id in gone)
            await SendWorldRemoval(player, id, null);
        if (state.Ended || !ReferenceEquals(player.BladefallTrarthus, state)) return;
        if (now >= state.NextVolley)
        {
            await BladefallVolley(player, state, bladeRow, random, now, BladefallImpactSeconds, BladefallLandedSeconds);
            var own = SupportedSkill(player, state.Skill).Stats;
            double interval = BladefallVolleySeconds(player, n => n is var k ? own.GetValueOrDefault(k) : 0);
            state.NextVolley = Math.Max(now, state.NextVolley + interval);
        }
    }

    static async Task BladefallVolley(Player player,
        BladefallTrarthusState state, uint? bladeRow, Random random, double now, double impactSeconds, double landedSeconds)
    {
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == state.Skill);
        if (gem.Name is null) { await EndBladefallTrarthus(player, "the gem is gone"); return; }
        var supported = SupportedSkill(player, state.Skill);
        int Own(uint k) => supported.Stats.GetValueOrDefault(k);
        if (!ReferenceEquals(player.BladefallTrarthus, state)) return;
        var at = player.Walk.Position(now);
        int count = Math.Max(0, Own(Stat.BladefallCreateXLingeringBladesPerVolley));
        if (count == 0) return;
        var sourceLifetime = CaptureGemSourceLifetimeLocked(player, state.Skill, gem.Effect);
        if (sourceLifetime is null) return;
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

        int variation = SkillArtVariation(player, gem.Gem);
        string? impactArt = BladefallTrarthusImpactArt(variation);
        var session = ProjectilesFor(player);
        var epoch = player.ProjectileEpoch;
        bool Current() => player.PlayerLife > 0 && !player.Closed && !player.LeavingArea && player.ProjectileEpoch == epoch
            && GemSourceLifetimeCurrentLocked(player, state.Skill, gem.Effect, sourceLifetime);
        using (ProjectileMutation(player))
        {
            long impactAtTick = session.Runtime.Now + ProjectileRuntime.Time(impactSeconds);
            session.ScheduleContact(impactAtTick, Current, () =>
            {
                double impactAt = ProjectileWorldTime(player);
                var hitIds = new HashSet<uint>();
                foreach (var cell in points)
                {
                    if (impactArt is not null)
                        session.Effect(cell.X, cell.Y, impactArt, ProjectileRuntime.Time(0.6), bladeRadius);
                    var cellTargets = new List<uint>();
                    foreach (var (id, monster) in player.Area.MonstersNear(cell, bladeRadius))
                        if (ArcProxyTarget(player, id, monster) && Dist(cell, monster.Walk.Position(impactAt)) <= bladeRadius
                            && hitIds.Add(id))
                            cellTargets.Add(id);
                    if (cellTargets.Count == 0) continue;
                    var hit = AreaSkillHitForUse(null, player, state.Skill, gem, at, cell, immediate: true,
                        contactTargets: cellTargets, radiusOverride: bladeRadius, triggeredCurrent: Current, scheduledSession: session);
                    if (!hit.IsCompleted) throw new InvalidOperationException("A Bladefall of Trarthus impact must not yield.");
                    hit.GetAwaiter().GetResult();
                }
            });
        }

        if (BladefallGroundBladeArt(variation, random, bladeRow) is null) return;
        double lasts = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), stats.GetValueOrDefault, Own);
        int most = Own(Stat.MaximumNumberOfBladesLeftInGround) is int m and > 0 ? m : int.MaxValue;
        var created = new List<(uint Id, GroundBladeObject Blade)>();
        var removed = new List<uint>();
        foreach (var cell in points)
        {
            if (BladefallGroundBladeArt(variation, random, bladeRow) is not var (fallRow, landedRow)) continue;
            uint id = player.TakeObjectId();
            created.Add((id, new GroundBladeObject(cell.X, cell.Y, (float)(random.NextDouble() * Math.Tau), fallRow)));
            if (landedRow is uint customLanded) state.LandedArtRows[id] = customLanded;
            state.Blades.Add((id, cell, now + landedSeconds, now + lasts));
            if (state.Blades.Count > most)
            {
                uint oldest = state.Blades[0].Id;
                removed.Add(oldest);
                state.LandedArtRows.Remove(oldest);
                state.Blades.RemoveAt(0);
            }
        }
        foreach (uint id in removed)
            await SendWorldRemoval(player, id, null);
        foreach (var (id, blade) in created)
            await SendWorldCreate(player, id, () =>
                state.Blades.Any(entry => entry.Id == id)
                    ? InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(BladefallVolleys.GroundBlade), blade.Blob())
                    : null, awaitBirth: false);
    }
}
