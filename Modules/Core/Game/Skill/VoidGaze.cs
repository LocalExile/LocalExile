using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string VoidGazeEffect = "VoidGaze";
    // BuffDefinitions row 918 (void_gaze, Name="Void Gaze", Stats=['base_chaos_damage_resistance_%']).
    public const ushort VoidGazeBuffRow = 918;

    sealed class VoidGazeState
    {
        public double Until;
        public int ChaosResistanceDelta;
        public uint SourceId;
        public ushort SkillId;
        public ulong Generation;
    }

    static readonly RuleTable<SpawnedMonster, VoidGazeState> VoidGazeDebuffs = new();
    static volatile bool AnyVoidGazeApplied;

    /// <summary>Chaos resistance delta from an active Void Gaze debuff on <paramref name="monster"/> (negative reduces resistance).</summary>
    public static int VoidGazeChaosResistancePct(SpawnedMonster monster, double now)
    {
        if (!AnyVoidGazeApplied || !VoidGazeDebuffs.TryGetValue(monster, out var state)) return 0;
        if (monster.Dead || monster.Life == 0) return 0;
        if (double.IsNaN(now)) return state.ChaosResistanceDelta;
        return now < state.Until ? state.ChaosResistanceDelta : 0;
    }

    static void TriggerVoidGazeOnSkillUse(Player player, (int X, int Y) aim, double now)
    {
        int effect = SkillsFor(player).EffectRow(VoidGazeEffect);
        if (effect < 0 || !CurrentGameWork || player.Closed || player.LeavingArea
            || player.PendingTransfer is not null || player.Paused || player.PlayerLife == 0 || InTown(player))
            return;

        using var mutation = ProjectileMutation(player, advance: false);
        var session = ProjectilesFor(player);
        if (!session.Active) return;

        var source = PlayerSkillSourcesLocked(player).FirstOrDefault(s => s.Active
            && s.WornGrant is { EffectId: VoidGazeEffect } grant && !IsInactive(player, grant.Host));
        if (source is null) return;
        var gem = SupportedSkill(player, source.Id);
        int chance = gem.Stats.GetValueOrDefault(Stat.CastOnSkillUsePct);
        if (chance <= 0 || GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null)
            return;

        var cooldown = CooldownForSkill(player, source.Id);
        if (cooldown is not null)
        {
            if (!RandomRolls.Chance(chance, 100, AreaRng(player))) return;
            if (!TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { }, out var ticket,
                    null, true, null, source.Id, null, reserveAttack: false, triggered: true, advanceProjectiles: false,
                    cooldownAt: now)
                || ticket?.TryExecute(player, gem.Effect) != true) return;
            ticket.CommitNativeUse(player, source.Id, synchronizeProgress: true);
            if (ticket.Paid is { } paid && (paid.Mana > 0 || paid.Life > 0))
                session.Enqueue(() => SendSkillCost(player, paid.Life, "Void Gaze cost"));
            session.Enqueue(() => SendNativeCooldownRefresh(player));
        }
        else
        {
            if (!RandomRolls.Chance(chance, 100, AreaRng(player))) return;
            if (!PayMana(player, source.Id, out uint mana, out uint life, 100, triggered: true)) return;
            if (mana > 0 || life > 0)
                session.Enqueue(() => SendSkillCost(player, life, "Void Gaze cost"));
        }

        int delta = gem.Stats.GetValueOrDefault(Stat.BaseChaosDamageResistancePct);
        var playerStats = CharacterPlayerStats(player);
        double duration = SkillDurationModifiers.Seconds(gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            playerStats.GetValueOrDefault, gem.Stats.GetValueOrDefault);
        if (delta == 0 || duration <= 0) return;

        int radius = SkillRadius(player, gem.Stats, spell: true, gem.Effect);
        ApplyVoidGazeLocked(player, source.Id, aim, radius, delta, duration, now);

        var action = InstanceProtocol.InstantAction(player.Id, source.Id, aim.X, aim.Y,
            sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        session.Enqueue(() => SendWorldRecord(player, player.Id, action, "0x01ce Void Gaze triggered on skill use"));
    }

    internal static int ApplyVoidGazeLocked(Player player, ushort skillId, (int X, int Y) centre, int radius,
        int chaosResistanceDelta, double duration, double now)
    {
        if (chaosResistanceDelta == 0 || duration <= 0 || radius <= 0) return 0;
        int affected = 0;
        foreach (var (id, target) in player.Area.MonstersNear(centre, radius))
        {
            if (!target.Hostile || target.Dead || target.Life == 0 || target.OwnerId is not null
                || target.Invulnerable || target.WorldHidden || ArenaHazards.Untargetable(player, target))
                continue;
            if (Dist(target.Walk.Position(now), centre) > radius) continue;

            double scaled = duration / Math.Max(0.25, target.RecipientDebuffRate);
            var state = VoidGazeDebuffs.GetOrCreateValue(target);
            if (now < state.Until && state.ChaosResistanceDelta < chaosResistanceDelta)
            {
                // Keep stronger negative chaos resistance if already present, only extending duration if longer.
                state.Until = Math.Max(state.Until, now + scaled);
            }
            else
            {
                state.ChaosResistanceDelta = chaosResistanceDelta;
                state.Until = now + scaled;
                state.SourceId = player.Id;
                state.SkillId = skillId;
            }
            ulong gen = ++state.Generation;
            AnyVoidGazeApplied = true;
            player.Area.Buffs.Set(id, new(VoidGazeBuffRow, state.SourceId, state.SkillId,
                U68: Buff.Seconds(state.Until - now), KeepInstance: true));

            ScheduleVoidGazeCleanup(player, player.Area, id, target, state, gen, state.Until - now);
            affected++;
        }
        return affected;
    }

    static void ScheduleVoidGazeCleanup(Player player, GameArea area, uint monsterId, SpawnedMonster target,
        VoidGazeState state, ulong gen, double delaySeconds)
    {
        if (delaySeconds <= 0) return;
        AfterSeconds(player, delaySeconds + 0.05, () =>
        {
            void Finish()
            {
                if (state.Generation != gen) return;
                double at = area.Time;
                if (!target.Dead && target.Life > 0 && at < state.Until)
                {
                    ScheduleVoidGazeCleanup(player, area, monsterId, target, state, gen, state.Until - at);
                    return;
                }
                area.Buffs.Clear(monsterId, VoidGazeBuffRow, state.SourceId);
                VoidGazeDebuffs.Remove(target);
            }
            if (ReferenceEquals(player.Area, area))
            {
                using (ProjectileMutation(player, advance: false)) Finish();
            }
            else
            {
                Finish();
            }
        });
    }

    static void RetimeVoidGaze(SpawnedMonster target, double now, double oldRate, double rate)
    {
        if (!AnyVoidGazeApplied || !VoidGazeDebuffs.TryGetValue(target, out var state) || state.Until <= now) return;
        double scale = Math.Max(0.25, oldRate) / Math.Max(0.25, rate);
        state.Until = now + (state.Until - now) * scale;
    }
}
