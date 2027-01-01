using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    public const string UnhingeEffect = "Unhinge";
    public const string UnhingeGrant = "GrantsUnhingeUnique__1";
    public const uint UnhingedCriticalFinal = Stat.CriticalStrikeChancePlusPctFinalWhileUnhinged;
    public const uint SaneDamageFinal = Stat.PhysicalAndChaosDamageTakenPlusPctFinalWhileNotUnhinged;
    public const uint SaneHitRecovery = Stat.RegeneratePctLifeOver1SecondWhenHitWhileNotUnhinged;
    public const uint UnhingedCorpseDestroy = Stat.EnemiesExplodeOnKillWhileUnhinged;
    public const ushort UnhingedBuffRow = 1723;

    /// <summary>
    /// Resolve the live equipped grant and reconcile source ownership. Unhinge itself starts sane; toggling changes only
    /// this connection-owned state. A changed owner, host/mod/GEPL identity, inactive item, mode refusal or death retires
    /// the toggle and queues its native buff for removal.
    /// </summary>
    static UnhingedState UnhingedAt(Player player, double now)
    {
        var state = player.Unhinged;
        var owner = ResourceEffectsOf(player);
        if (!ResourceEffectsCurrent(player, owner))
        {
            RetireUnhinged(player);
            return state;
        }
        var equipment = ItemsOf(player).EquipmentSnapshot();
        var grant = AllWornGrantedSkillsOf(player, equipment)
            .Select(g => (WornGrantedSkills.Grant?)g)
            .FirstOrDefault(g => g is { } candidate
                && candidate.EffectId == UnhingeEffect && candidate.ModId == UnhingeGrant
                && candidate.EffectsPerLevelRow == 69315 && !candidate.Support
                && !IsInactive(player, candidate.Host)
                && LeagueFor(player).Rules.AllowsGemEffect(candidate.EffectId));
        if (grant is not { } matched)
        {
            RetireUnhinged(player);
            return state;
        }
        if (!ReferenceEquals(state.Owner, owner) || state.Source != matched)
        {
            if (state.Retire() is ushort old and not 0) player.RetiredUnhingedBuffs.Add(old);
            state.Install(owner, matched);
        }
        return state;
    }

    static void RetireUnhinged(Player player)
    {
        if (player.Unhinged.Retire() is ushort buff and not 0) player.RetiredUnhingedBuffs.Add(buff);
    }

    public static bool Unhinged(Player player)
    {
        return UnhingedAt(player, ResourceEffectsTime(player)).Active;
    }

    /// <summary>The exact raw sane Damage Taken final for one component. It has no effect on elemental damage.</summary>
    public static int UnhingedPhysicalChaosTakenPct(DamageType type, Func<uint, int> get) =>
        type is DamageType.Physical or DamageType.Chaos ? get(SaneDamageFinal) : 0;

    /// <summary>Apply the sane physical/chaos final once, after ordinary mitigation/increased taken.</summary>
    public static int ApplyUnhingedTaken(int damage, DamageType type, Func<uint, int> get) =>
        (int)Math.Clamp((long)Math.Max(0, damage) * Math.Max(0L, 100L + UnhingedPhysicalChaosTakenPct(type, get)) / 100,
            0, int.MaxValue);

    /// <summary>
    /// Accepted hit contact while sane starts or refreshes one non-stacking one-second regeneration contribution. This
    /// runs after block/avoidance/range admission, so a fully absorbed or blocked hit still recovers and a miss does not.
    /// </summary>
    public static void UnhingedHitRecoveryLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        if (player.PlayerLife == 0) return;
        int Get(uint key) => stats.GetValueOrDefault(key);
        var state = UnhingedAt(player, now);
        if (state.Exists && !state.Enabled)
            BeginOneSecondHitRecovery(player, state.HitRecovery, now, Get(SaneHitRecovery), Get);
        BeginOneSecondHitRecovery(player, player.HitRegenRecovery, now,
            Get(Stat.VirtualRegeneratePctLifeOver1SecondWhenHit), Get);
    }

    static void BeginOneSecondHitRecovery(Player player, TimedLifeRecovery recovery, double now, int percent, Func<uint, int> get)
    {
        if (percent <= 0) return;
        bool oath = PanelStats.ZealotsOath(get);
        uint pool = oath ? player.Pools.EnergyShield : player.PlayerMaxLife;
        BeginOneSecondRegeneration(recovery, now, pool * (double)percent / 100, get);
    }

    static void BeginOneSecondRegeneration(TimedLifeRecovery recovery, double now, double amount, Func<uint, int> get)
    {
        bool oath = PanelStats.ZealotsOath(get);
        double multiplier = oath
            ? (PanelStats.LifeRegenerationBlocked(get) || !EnergyShield.ConversionAllowed(get) ? 0 : EnergyShield.RegenerationMultiplier(get))
            : PanelStats.LifeRegenerationMultiplier(get);
        double perSecond = amount * multiplier;
        if (perSecond > 0) recovery.Begin(now, 1, perSecond);
    }

    public static bool UnhingedCorpseDestruction(Player player)
    {
        if (!Unhinged(player)) return false;
        var stats = CharacterPlayerStats(player);
        return UnhingedCorpseDestroy is var key && stats.GetValueOrDefault(key) != 0;
    }

    static bool CanDestroyCorpse(Player player, SpawnedMonster m) => m.Hostile
        && m.Effects[Stat.CorpseCannotBeDestroyed] == 0 && !IsSpectreCorpse(m)
        && (MapModsOf(player)?.Get(Stat.MapCorpseCannotBeDestroyed) ?? 0) == 0;

    static bool HitKillDestroysCorpseLocked(Player player, SpawnedMonster m, bool directPlayerHit,
        IReadOnlyDictionary<uint, int>? playerStats, out bool ifIgnited)
    {
        ifIgnited = false;
        if (!CanDestroyCorpse(player, m)) return false;
        var stats = playerStats ?? PlayerStatValues(player);
        if (stats.GetValueOrDefault(Stat.EnemiesExplodeOnKill) != 0) return true;
        if (directPlayerHit && UnhingedCorpseDestruction(player)) return true;
        // Decided here for the killing hit's own ignite too, which comes after this (TakeUnhingedHitKillLocked).
        ifIgnited = stats.GetValueOrDefault(Stat.IgnitedEnemiesExplodeOnKill) != 0
            || stats.GetValueOrDefault(Stat.BaseChanceToDestroyCorpseOnKillPctVsIgnited) is > 0 and var ignitedChance
                && RandomRolls.Chance(ignitedChance, 100, AreaRng(player));
        if (ifIgnited && (m.Ignites.IgnitedAt(ProjectileWorldTime(player)) || m.Ignites.DiedBurning)) return true;
        if (stats.GetValueOrDefault(Stat.DestroyCorpsesOnKillPctChance) is > 0 and var destroyChance
            && RandomRolls.Chance(destroyChance, 100, AreaRng(player)))
            return true;
        return false;
    }

    /// <summary>Freeze the hit-kill corpse-destruction decision as part of the lethal hit mutation, before hit
    /// notifications can yield. Covers Axe Mastery / Kitava's Feast (<c>enemies_explode_on_kill</c>), Unhinged,
    /// Pyre / Cremator (<c>ignited_enemies_explode_on_kill</c>), and chance-based corpse destruction on hit kills.</summary>
    public static void CaptureUnhingedHitKillLocked(Player player, SpawnedMonster m, bool playerHit) =>
        CaptureHitCorpseDestructionLocked(player, m, playerHit, playerStats: null);

    internal static void CaptureHitCorpseDestructionLocked(Player player, SpawnedMonster m, bool directPlayerHit,
        IReadOnlyDictionary<uint, int>? playerStats)
    {
        if (m.Life == 0)
            m.UnhingedHitKill = new(player, HitKillDestroysCorpseLocked(player, m, directPlayerHit, playerStats, out bool ifIgnited))
            {
                DestroyIfIgnited = ifIgnited,
            };
    }

    /// <summary>Consume the decision for this exact monster and owner. No current-state fallback is allowed.</summary>
    public static bool TakeUnhingedHitKillLocked(Player player, SpawnedMonster m)
    {
        var receipt = m.UnhingedHitKill;
        if (receipt is null || !ReferenceEquals(receipt.Owner, player)) return false;
        m.UnhingedHitKill = null;
        return receipt.DestroyCorpse || receipt.DestroyIfIgnited
            && (m.Ignites.IgnitedAt(ProjectileWorldTime(player)) || m.Ignites.DiedBurning);
    }

    /// <summary>Marks a hit-killed monster's corpse destroyed immediately in the kill commit so death skills (such as
    /// Porcupine spines), corpse consumption, warcries, Raise Zombie, Detonate Dead, and re-entry snapshots never see
    /// the corpse. Returns true when the caller should send <c>0x02bd</c> removal (false if already consumed; a
    /// shattered kill is removed before this by <c>ShatterCorpseLocked</c>).</summary>
    internal static bool DestroyHitKillCorpseLocked(Player player, uint id, SpawnedMonster m)
    {
        if (m.CorpseConsumed || !CanDestroyCorpse(player, m)) return false;
        m.CorpseConsumed = true;
        ApplyJewelRound5CorpseConsumedRecoveryLocked(player, PlayerStatValues(player));
        var area = player.Area;
        area.Monsters.Remove(id);
        player.ReleaseCorpseBody(id, m);
        foreach (var peer in player.Frames.Players()) peer.ReleaseCorpseBody(id, m);
        return true;
    }

    /// <summary>The gore burst a corpse destroyed on hit kill leaves where it was, for as long as Deathrattle's corpse
    /// explosion shows the same art (<see cref="CorpseExplosionAo"/>): without it the monster only vanished. A send
    /// that fails is logged, not thrown: the caller still has the corpse's removal to send.</summary>
    public static async Task SendDestroyedCorpseArt(Player player, (int X, int Y) at)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea) return;
        uint effect = player.TakeObjectId();
        var area = player.Area;
        try
        {
            if (!await SendWorldCreate(player, effect, () => InstanceEntities.CreateObject(effect,
                    InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                    new EffectObject(at.X, at.Y, CorpseExplosionAo).Blob()),
                    $"0x02bb create effect 0x{effect:x} {CorpseExplosionAo} at ({at.X}, {at.Y}) "
                    + "(corpse destroyed on hit kill)",
                    wake: true, awaitBirth: false))
                return;
        }
        catch (Exception ex) when (ErebixDarkness.IsOutputFailure(player, ex))
        {
            Console.WriteLine(
                $"[gateway] {player.Connection.Remote} corpse art 0x{effect:x} not delivered: {ex.Message}");
            return;
        }
        SendAfter(player, CorpseExplosionArtMs / 1000.0, async () =>
        {
            if (!CurrentGameWork) return;
            if (!player.Closed && !player.LeavingArea) { await SendWorldRemoval(player, effect, null); return; }
            RemoveFromArea(area, effect, player);
        });
    }

    // For a removal with nobody left to send it through: the area and its replay still have to drop the object.
    internal static void RemoveFromArea(GameArea area, uint id, Player by, string? log = null)
    {
        var remove = InstanceProtocol.RemoveObject(id);
        if (area.Owned) area.Delta.RemoveSharedObject(id, remove, log);
        else area.Objects.RecordDirect(id, remove, AreaDelta.Kind.Remove, by, log);
    }

    // Sends a kill's corpse change on the area frame. The killer's projectile queue drops its items once the killer
    // leaves (ProjectileEpoch++), which would leave the corpse on the screens of those still in the area.
    static void StartPastDeparture(Func<Task> send) =>
        AreaFrames.Start(async () =>
        {
            // Not the killer's updates or queue guard: they must not drop sends meant for who is still here.
            AreaUpdateContext.Value = null;
            Program.ActingPlayer.Value = null;
            Program.ProjectileOutputGuard.Value = null;
            await send();
        });

    // An object's removal through a player still in the area: <paramref name="first"/>, or the next one when a send is
    // refused or its output fails. With nobody to send it through, the area and its replay still drop the object.
    // With destroy, 0x01a8 goes ahead of the 0x02bd, so the client runs the object's end effects.
    internal static async Task RemoveThroughPlayersHere(Player first, GameArea area, InstanceState? instance, uint id,
        string log, bool destroy = false)
    {
        // Not the first player's updates or queue guard: they must not drop sends meant for who is still here.
        AreaUpdateContext.Value = null;
        Program.ActingPlayer.Value = null;
        Program.ProjectileOutputGuard.Value = null;
        bool Here(Player p) => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Area, area);
        foreach (var viewer in (instance?.PlayersExcept(first.Id) ?? []).Prepend(first).Where(Here))
        {
            bool sent = false;
            try
            {
                sent = destroy ? await SendWorldDestroy(viewer, id, log)
                    : await TrySendWorldRemoval(viewer, id, log, still: null, atGate: null, onAdmitted: null,
                        sendRemaining: false);
                // Apart from the removal, so that a count that fails to send does not send the removal again.
                if (sent && !destroy) await SendRemainingMonsters(viewer);
            }
            catch (Exception ex) when (ErebixDarkness.IsOutputFailure(viewer, ex))
            {
                Console.WriteLine($"[gateway] {viewer.Connection.Remote} removal of 0x{id:x} failed: {ex.Message}");
            }
            if (sent) return;
        }
        RemoveFromArea(area, id, first, log);
    }

    // A consumed corpse leaves through the killer, or through another player still in the area.
    static void RemoveCorpsePastDeparture(Player killer, uint id, string log, bool destroy = false)
    {
        var area = killer.Area;
        var instance = killer.Instance;
        StartPastDeparture(async () =>
        {
            if (!CurrentGameRules) return;
            await RemoveThroughPlayersHere(killer, area, instance, id, log, destroy);
        });
    }

    public static Task PublishUnhingedCorpseDestruction(Player player, uint id, SpawnedMonster m, bool committed)
    {
        if (!committed) return Task.CompletedTask;
        if (!CurrentGameWork || player.Closed || player.LeavingArea
            || !player.Area.Monsters.TryGetValue(id, out var current) || !ReferenceEquals(current, m)) return Task.CompletedTask;
        if (!DestroyHitKillCorpseLocked(player, id, m)) return Task.CompletedTask;
        return SendWorldRemoval(player, id,
            $"0x02bd corpse of 0x{id:x} destroyed on hit kill", still: () =>
                CurrentGameWork && !player.Closed && !player.LeavingArea);
    }

    public static async Task<bool> ToggleUnhinged(Player player, ushort skillId, int effect, Func<bool> current) =>
        (await ToggleUnhingedWithActivation(player, skillId, effect, current)).Accepted;

    static async Task<(bool Accepted, bool Activated)> ToggleUnhingedWithActivation(Player player, ushort skillId,
        int effect, Func<bool> current)
    {
        bool toggled = false, activated = false;
        await SendWorldRecord(player, player.Id, [], "0x01c1 player buff unhinged toggled", atGate: () =>
        {
            using var mutation = ProjectileMutation(player, advance: false);
            if (!current()) return null;
            var actor = GemSkillEffects(player).FirstOrDefault(g => g.Id == skillId);
            if (actor.Effect != effect || SkillEffectId(player, skillId) != UnhingeEffect) return null;
            double now = ResourceEffectsTime(player);
            var state = UnhingedAt(player, now);
            if (!state.Exists || state.Source is not { } source || IsInactive(player, source.Host)) return null;
            activated = state.Toggle();
            toggled = true;
            if (activated)
            {
                player.Area.Buffs.Set(player.Id, new(UnhingedBuffRow, player.Id));
                PhaseRunOnSkillUse(player, skillId);
                WitheringStepOnSkillUse(player, skillId);
            }
            else player.Area.Buffs.Clear(player.Id, UnhingedBuffRow, player.Id);
            return [];
        });
        return (toggled, activated);
    }

    public static Task SendUnhinged(Player player) =>
        SendWorldRecords(player, player.Id, () => UnhingedPresentationRecords(player));

    public static byte[]? UnhingedPresentation(Player player) =>
        UnhingedPresentationRecords(player) is { } records ? [.. records.SelectMany(p => p)] : null;

    static byte[][]? UnhingedPresentationRecords(Player player)
    {
        player.RetiredUnhingedBuffs.Clear();
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.RageRetired) return null;
        var state = UnhingedAt(player, ResourceEffectsTime(player));
        if (state.Exists && state.Enabled) player.Area.Buffs.Keep(player.Id, new(UnhingedBuffRow, player.Id));
        else player.Area.Buffs.Clear(player.Id, UnhingedBuffRow, player.Id);
        return null;
    }
}
