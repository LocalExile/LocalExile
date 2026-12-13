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
        bool freeMana = NoManaCostFor(player, ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.NoManaCost) + Own(Stat.NoManaCost)));
        // Its cost is over time, so an empty pool does not refuse the activation: it runs until a step cannot pay that
        // cost (Manastorm's sacrifice empties the pool inside this same cast).
        if (paysLife && player.PlayerLife <= 1) return false;
        int percent = Own(Stat.BaseManaCostPctPerMinute);
        int rate = TrarthusCostPerMinute(stats, gem.Stats, percent, paysLife ? player.Pools.Life : player.Pools.Mana);

        if (ServerTrace.Skills && GemSkillEffects(player).FirstOrDefault(g => g.Id == skillId) is { Name: not null } worn)
        {
            int artVariation = SkillArtVariation(player, worn.Gem);
            Console.WriteLine($"[gateway] {player.Connection.Remote} Bladefall of Trarthus art variation {artVariation}: "
                + $"ground blade {(Art.AnimatedRow(BladefallVolleys.GroundBladeArtTable, artVariation) ?? Art.MiscAnimatedRow(BladefallVolleys.GroundBladeArt))?.ToString() ?? "none"}, "
                + $"sound {(Art.AnimatedRow(BladefallVolleys.GroundBladeSoundTable, artVariation))?.ToString() ?? "none"}, "
                + $"burst {Art.Animated(ImpactArtTable, artVariation) ?? ImpactArt}");
        }
        state = new(player.NextBuff++, player.NextBuff++, skillId)
        {
            PaysLife = paysLife, CostPerMinute = rate, ManaCostPctPerMinute = paysLife ? null : percent,
            ShownManaCostPerMinute = freeMana ? 0 : rate,
            NextVolley = AreaTime(player) + BladefallVolleySeconds(player, Own),
        };
        player.BladefallTrarthus = state;
        player.LingeringBladeSources.Add(state);
        state.BuffsSetFrame = player.Area.Frame;
        // The press passes only if the skill pays one whole drain step of its own, decided by the same step and the same
        // numbers as every step after it (Player.cs): a press can never pass and then end on the next frame. With no
        // mana to cover it, nothing is sent and nothing of the skill is drawn.
        await AreaDelay(player, LoopSeconds);
        if (state.Ended || state.OutOfMana || !ReferenceEquals(player.BladefallTrarthus, state)
            || player.Closed || player.LeavingArea)
        {
            player.BladefallTrarthus = null;
            state.Ended = true;
            player.LingeringBladeSources.Remove(state);
            return false;
        }
        // The frame the buffs really go out in: an end in it lets the add leave first (EndBladefallTrarthus).
        state.BuffsSetFrame = player.Area.Frame;
        player.Area.Buffs.Set(player.Id, new(costRow, player.Id, skillId, ActiveSkill: icon, List: [0]));
        await SendBladefallCost(player, state.PaysLife, !paysLife && freeMana ? 0 : rate);
        player.Area.Buffs.Set(player.Id, new(bladesRow, player.Id, skillId, ActiveSkill: icon));
        Note($"{BladefallVolleys.BladesBuff} (BuffDefinitions row {bladesRow}): " +
            $"a volley every {BladefallVolleySeconds(player, Own) * 1000:0} ms, {state.CostPerMinute / 60.0:0.#} {(state.PaysLife ? "life" : "mana")} per second");
        _ = RunBladefallTrarthus(player, state);
        return true;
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
    const double ImpactSeconds = 0.1963;
    // The burst where a blade strikes (MiscAnimated TrarthanBladefallImpact: a particle effect, its fxRIG "impact" one
    // second long). A live recording (2026-12-07, 177k maximum mana, a volley every 19 ms) shows it on every blade.
    const string ImpactArt = "Metadata/Effects/Spells/bladeburst/trarthan_impact.ao";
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
        // The MiscAnimated row each blade was drawn with: a worn effect's art stays after it lands, the default's goes
        // back to the object type's own (Landed).
        public readonly Dictionary<uint, uint> Art = [];
        public int Most = int.MaxValue;
    }

    /// <summary>A blade's burst where it struck (<see cref="ImpactArt"/>), removed once it has played. Called inside
    /// <see cref="ProjectileSession.ScheduleContact"/> while <see cref="ProjectileMutation"/> holds the runtime.</summary>
    static void PresentTrarthusImpact(Player player, ProjectileSession session, BladefallTrarthusState state, (int X, int Y) at,
        string art)
    {
        if (!session.Active || player.LeavingArea) return;
        uint id = player.TakeObjectId();
        var effect = new EffectObject(at.X, at.Y, art) { AnimatedFlags = 9, Flags0 = EffectObject.FixedRotation };
        bool created = false, ended = false;
        player.TrackProjectileObject(id);
        state.Impacts.Add(id);
        // Hundreds a second: not logged, and the queue does not wait for each one to be written (nothing after it
        // depends on it), which had held the blades' hits back by up to a frame per burst.
        session.Create(id, () =>
        {
            if (Volatile.Read(ref ended)) return null;
            created = true;
            state.CreatedImpacts.Add(id);
            return InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob());
        }, wake: true);
        session.Runtime.Schedule(session.Runtime.Now + ProjectileRuntime.Time(ImpactArtSeconds), () =>
        {
            Volatile.Write(ref ended, true);
            state.Impacts.Remove(id);
            state.CreatedImpacts.Remove(id);
            session.WorldRecords(id, () =>
            {
                player.UntrackProjectileObject(id);
                return created ? [InstanceProtocol.RemoveObject(id)] : null;
            }, remove: true);
        });
    }

    /// <summary>How long a blade falls before it lies in the ground: the sound object sent beside a worn effect's
    /// blade lives only for the fall, then goes.</summary>
    const double BladeFallSeconds = 1.0;

    /// <summary>An object of its own that plays a worn effect's blade sound where the blade falls
    /// (<see cref="BladefallVolleys.GroundBladeSoundTable"/>); the blade's art stays its own object's, as before.
    /// Kept in the state's own sound list, apart from the bursts, so the skill's end removes both. Capped like the
    /// falling blades (<see cref="MaxFallingBlades"/>): a sound lives for its whole fall while a blade leaves the air
    /// at its strike, so without the cap a fast volley would leave the client with several times the blades' objects.</summary>
    static void PresentBladeSound(Player player, ProjectileSession session, BladefallTrarthusState state,
        (int X, int Y) at, float rotation, uint row)
    {
        if (!session.Active || player.LeavingArea || state.Sounds.Count >= MaxFallingBlades) return;
        uint id = player.TakeObjectId();
        var sound = new GroundBladeObject(at.X, at.Y, rotation, row);
        bool created = false, ended = false;
        player.TrackProjectileObject(id);
        state.Sounds.Add(id);
        session.Create(id, () =>
        {
            if (Volatile.Read(ref ended)) return null;
            created = true;
            state.CreatedSounds.Add(id);
            return InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(BladefallVolleys.GroundBlade), sound.Blob());
        }, wake: true);
        session.Runtime.Schedule(session.Runtime.Now + ProjectileRuntime.Time(BladeFallSeconds), () =>
        {
            Volatile.Write(ref ended, true);
            state.Sounds.Remove(id);
            state.CreatedSounds.Remove(id);
            session.WorldRecords(id, () =>
            {
                player.UntrackProjectileObject(id);
                return created ? [InstanceProtocol.RemoveObject(id)] : null;
            }, remove: true);
        });
    }

    static double BladefallVolleySeconds(Player player, Func<uint, int> own) =>
        Math.Max(MinVolleySeconds, BladefallVolleys.FrequencyMs(own(Stat.BladefallBaseVolleyFrequencyMs),
            own(Stat.BladefallVolleyFrequencyPlusPctPer100MaximumMana), player.Pools.Mana) / 1000.0);

    static Task SendBladefallCost(Player player, bool life, int perMinute)
    {
        SetStats(player, player.Id, [(life ? Stat.LifeSpentPerMinute : Stat.ManaSpentPerMinute, perMinute)]);
        return Task.CompletedTask;
    }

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
        // The client starts the toggle's own effect from its press. An end in the frame that set the buffs would leave the
        // frame's buff map holding the add and the removal together, so it would send neither and the client would keep
        // showing the skill as active with nothing behind it. Let the add go out first; the removal follows next frame.
        if (state.BuffsSetFrame == player.Area.Frame && !player.Closed && !player.LeavingArea)
            await AreaDelay(player, FrameSeconds);
        if (player.Closed || player.LeavingArea) return;
        foreach (string buff in (string[])[BladefallVolleys.CostBuff, BladefallVolleys.BladesBuff])
            if (BladefallVolleys.BuffRow(buff) is ushort row) player.Area.Buffs.Clear(player.Id, row, player.Id);
        // Its bursts, its blades and the worn effect's blade sounds go with the skill: anything of it that outlives the
        // skill reads as the skill still running. A burst the client was not given yet is left to the removal it already
        // has scheduled: that one runs behind its own creation, while one sent here would reach the client before the
        // object it names.
        var given = new List<uint>();
        foreach (uint impact in state.Impacts)
            if (state.CreatedImpacts.Remove(impact)) given.Add(impact);
        foreach (uint impact in given)
        {
            state.Impacts.Remove(impact);
            if (player.UntrackProjectileObject(impact)) await Send(player, InstanceProtocol.RemoveObject(impact), null);
        }
        var givenSounds = new List<uint>();
        foreach (uint sound in state.Sounds)
            if (state.CreatedSounds.Remove(sound)) givenSounds.Add(sound);
        foreach (uint sound in givenSounds)
        {
            state.Sounds.Remove(sound);
            if (player.UntrackProjectileObject(sound)) await Send(player, InstanceProtocol.RemoveObject(sound), null);
        }
        foreach (var blade in state.Blades)
            if (player.UntrackProjectileObject(blade.Id)) await Send(player, InstanceProtocol.RemoveObject(blade.Id), null);
        state.Blades.Clear();
        Note($"Bladefall of Trarthus ends ({why}); buffs after the clear: cost " +
            $"{(player.Area.Buffs.HasActiveRow(player.Id, state.CostBuff) ? "on" : "off")}, blades " +
            $"{(player.Area.Buffs.HasActiveRow(player.Id, state.BladesBuff) ? "on" : "off")}");
        await SendBladefallCost(player, state.PaysLife, 0);
    }

    static int IndexOfBlade(List<(uint Id, (int X, int Y) At, double Landed, double Gone)> blades, uint id)
    {
        for (int i = 0; i < blades.Count; i++)
            if (blades[i].Id == id) return i;
        return -1;
    }

    // The volleys while it runs, then the blades' last moments after it ends; the connection's end (an area change)
    // stops it, as the area's objects go with it.
    static async Task RunBladefallTrarthus(Player player,
        BladefallTrarthusState state)
    {
        const double Lands = 1.0;
        uint defaultBladeRow = Art.MiscAnimatedRow(BladefallVolleys.GroundBladeArt) is int audioRow ? (uint)audioRow : 0;
        var random = AreaRng(player);
        var ground = new GroundBlades();
        var landed = new List<uint>();
        var gone = new List<uint>();
        var struck = new List<uint>();
        var live = new HashSet<uint>();
        try
        {
            while (CurrentGameWork && !player.Closed && !player.LeavingArea)
            {
                await WhilePaused(player);
                if (!CurrentGameWork || player.Closed || player.LeavingArea) break;
                double now = AreaTime(player);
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
                        ground.Art.Remove(blade.Id);
                    }
                    else
                    {
                        live.Add(blade.Id);
                        if (blade.Landed > 0 && blade.Landed <= now)
                        {
                            landed.Add(blade.Id);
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
                    ground.Art.Remove(oldest);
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
                    await Send(player, [], null, atGate: () =>
                        IndexOfBlade(state.Blades, id) >= 0 && ground.Art.GetValueOrDefault(id) == defaultBladeRow
                            ? InstanceEntities.ComponentUpdate(id, GroundBladeObject.AnimatedIndex, GroundBladeObject.Landed()) : null);
                foreach (uint id in gone) await Send(player, InstanceProtocol.RemoveObject(id), null);
                if (state.Ended || !ReferenceEquals(player.BladefallTrarthus, state))
                {
                    if (state.Blades.Count == 0) return;
                }
                else if (now >= state.NextVolley)
                {
                    // Every volley due since the last step, not just one: at high maximum mana several fall per step.
                    var own = SupportedSkill(player, state.Skill).Stats;
                    double interval = BladefallVolleySeconds(player, n => n is var k ? own.GetValueOrDefault(k) : 0);
                    int fired = 0;
                    while (now >= state.NextVolley && fired < MaxVolleysPerStep && CurrentGameWork
                        && ReferenceEquals(player.BladefallTrarthus, state) && !state.Ended)
                    {
                        // Each volley at its own time, not the step's: the volleys of one step land (and hit) spread
                        // over it instead of all at once, so a fast Bladefall hits in a stream rather than in bursts.
                        await BladefallVolley(player, state, ground, random, Math.Max(now - LoopSeconds, state.NextVolley), Lands);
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
            if (!CurrentGameWork && !player.Closed && !player.LeavingArea)
            {
                if (ReferenceEquals(player.BladefallTrarthus, state))
                    await EndBladefallTrarthus(player, "module reload");
                foreach (var blade in state.Blades) player.RetiredCombatObjects.Add(blade.Id);
                state.Blades.Clear();
                foreach (uint id in state.Impacts)
                    if (player.UntrackProjectileObject(id)) player.RetiredCombatObjects.Add(id);
                state.Impacts.Clear();
                foreach (uint id in state.Sounds)
                    if (player.UntrackProjectileObject(id)) player.RetiredCombatObjects.Add(id);
                state.Sounds.Clear();
            }
            // The bursts still playing when the volleys end (a skill that ended out of mana leaves the last ones): its
            // effect objects go with it, so nothing of the skill is drawn after it stopped.
            if (!player.Closed && !player.LeavingArea && state.Impacts.Count > 0)
            {
                foreach (uint id in state.Impacts)
                {
                    if (!player.UntrackProjectileObject(id)) continue;
                    await Send(player, InstanceProtocol.RemoveObject(id), null);
                }
                state.Impacts.Clear();
                state.CreatedImpacts.Clear();
            }
            // The same for the worn effect's blade sounds still playing.
            if (!player.Closed && !player.LeavingArea && state.Sounds.Count > 0)
            {
                foreach (uint id in state.Sounds)
                {
                    if (!player.UntrackProjectileObject(id)) continue;
                    await Send(player, InstanceProtocol.RemoveObject(id), null);
                }
                state.Sounds.Clear();
                state.CreatedSounds.Clear();
            }
            player.LingeringBladeSources.Remove(state);
        }
    }

    static async Task BladefallVolley(Player player,
        BladefallTrarthusState state, GroundBlades ground, Random random, double now, double lands)
    {
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == state.Skill);
        if (gem.Name is null) { await EndBladefallTrarthus(player, "the gem is gone"); return; }
        var supported = SupportedSkill(player, state.Skill);
        int Own(uint k) => supported.Stats.GetValueOrDefault(k);
        if (!ReferenceEquals(player.BladefallTrarthus, state)) return;
        // The skill effect worn in the gem's Cosmetics tab (skill_art_variation) or the gem's own: the ground blades and
        // the bursts show its art (SkillArtVariations bladefall), the default when none is worn. Read every volley, so a
        // change made while the skill runs shows on the blades still to fall.
        int variation = SkillArtVariation(player, gem.Gem);
        if (variation == 0) variation = Own(Stat.SkillArtVariation);
        // With an effect worn, the blade is drawn with the effect's own art (MiscAnimatedArtVariations
        // bladefall_ground_blade: 3999 default, 3992 Gold, 3991 Red, 3993-3996 Sawblade, 4042 Illusionist, 5721
        // VoidEmperor), which has no sound. The same blade's sound is the object its twin row in
        // bladefall_ground_blade_audio names (7781, 7776, 7775, 7777-7780, 7782, 7783), sent beside it as its own
        // object (PresentBladeSound). Without an effect it is the default sound object, as the original server sends it,
        // over the object type's own blade.
        int? wornBladeRow = variation != 0 ? Art.AnimatedRow(BladefallVolleys.GroundBladeArtTable, variation) : null;
        uint? bladeRow = (wornBladeRow ?? Art.MiscAnimatedRow(BladefallVolleys.GroundBladeArt)) is int bladeArt ? (uint)bladeArt : null;
        uint? soundRow = variation != 0 && Art.AnimatedRow(BladefallVolleys.GroundBladeSoundTable, variation) is int bladeSound
            ? (uint)bladeSound : null;
        string impactArt = Art.Animated(ImpactArtTable, variation) ?? ImpactArt;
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
        // The props the volley rains on break: the same set a hit or a landing projectile breaks (GameEvents.BreakablesHit
        // takes every chest of the breakable tier, crates, pots and urns as well as barrels, and the smashable doors), with
        // its own line-of-sight check. The area hit's breakables sit at its centre only, and that hit does not run at all
        // without an enemy within a blade's reach, so a run of volleys broke nothing.
        if (!state.Ended && !player.Closed && !player.LeavingArea && ReferenceEquals(player.BladefallTrarthus, state))
            await GameEvents.RunBreakablesHit(player, at, volleyRadius);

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
        // The volley's blades strike together ImpactSeconds into their fall (not when the fall ends): each plays its burst
        // where it lands, and the enemies within a blade's radius of any of them take the volley's one hit, so a kill
        // comes with the blades that land on the enemy.
        double strikesAt = now + ImpactSeconds;
        session.ScheduleContact(ProjectileRuntime.Time(strikesAt), Current, () =>
        {
            // A blade that lands after the skill ended still hits (it was in the air at the end), but it no longer plays
            // its burst: the skill is off, and a burst without it reads as the skill still running.
            if (!state.Ended) foreach (var cell in points) PresentTrarthusImpact(player, session, state, cell, impactArt);
            double impactAt = ProjectileWorldTime(player);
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

        if (bladeRow is not uint row) return;
        double lasts = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), stats.GetValueOrDefault, Own);
        ground.Most = Own(Stat.MaximumNumberOfBladesLeftInGround) is int m and > 0 ? m : int.MaxValue;
        var created = new List<(uint Id, GroundBladeObject Blade)>();
        // Every blade is drawn falling; the lingering cap is applied as blades strike (RunBladefallTrarthus).
        for (int i = 0; i < points.Count && ground.Falling.Count < MaxFallingBlades; i++)
        {
            var cell = points[i];
            uint id = player.TakeObjectId();
            created.Add((id, new GroundBladeObject(cell.X, cell.Y, (float)(random.NextDouble() * Math.Tau), row)));
            state.Blades.Add((id, cell, now + lands, now + lasts));
            ground.Falling[id] = strikesAt;
            ground.Art[id] = row;
        }
        foreach (var (id, blade) in created)
        {
            await Send(player, [], null, atGate: () =>
                IndexOfBlade(state.Blades, id) >= 0
                    ? InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(BladefallVolleys.GroundBlade), blade.Blob())
                    : null);
            // The worn effect's blade art carries no sound: the twin row that does falls beside it, at the same spot.
            if (soundRow is uint sound && IndexOfBlade(state.Blades, id) >= 0)
                PresentBladeSound(player, session, state, (blade.GridX, blade.GridY), blade.Rotation, sound);
        }
    }
}
