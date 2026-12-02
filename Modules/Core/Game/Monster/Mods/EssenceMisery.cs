using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

/// <summary>Misery's chaos pulse (<c>RepeatedPulseDegen</c>) — the chaos element of the essence pulses (Hatred cold, Anger
/// fire, Wrath lightning, Misery chaos). The aura-nova around the rare applies a stack of the «Essence of Misery» debuff
/// (BuffDefinitions 744 <c>repeated_pulse_chaos</c>, a chaos damage-over-time that shows its stack count); the rare's attacks
/// apply further stacks. Each stack is its own degeneration with the pulse's duration, so they fall off one by one. Kept
/// apart from the other essence spells so a change here cannot disturb them.</summary>
public static partial class MapEssences
{
    const ushort MiseryBuffRow = 744; // repeated_pulse_chaos, "Essence of Misery"
    const ushort ProximityShieldBuffRow = 227; // proximity_shield_aura (BuffVisuals 233)
    const double ProximityShieldRadius = 22;

    sealed class ProximityShield
    {
        public double Until;
        public ushort Buff;
        public bool Active;
    }

    static int ActiveProximityShields;
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SpawnedMonster, ProximityShield> ProximityShields = new();

    /// <summary>Misery's <c>EssenceDaemonProximityShield</c> (GE 2842, triggered by <c>RepeatedPulseDegen</c>): raises a
    /// 5 s proximity bubble around the rare (<c>BuffDefinitions</c> 227) that blocks direct hits from attackers outside
    /// <see cref="ProximityShieldRadius"/> cells.</summary>
    public static void ActivateProximityShield(Player conn, SpawnedMonster monster, double duration = 5.0)
    {
        if (monster.Dead || monster.Life == 0 || duration <= 0) return;
        var shield = ProximityShields.GetOrCreateValue(monster);
        ushort buff = 0;
        bool send = false;
        lock (shield)
        {
            shield.Until = Math.Max(shield.Until, AreaTime(conn) + duration);
            if (!shield.Active)
            {
                shield.Active = true;
                Interlocked.Increment(ref ActiveProximityShields);
                shield.Buff = conn.NextBuff++;
                buff = shield.Buff;
                send = true;
            }
        }
        if (send && !conn.Closed)
            conn.Minions.OutputQueue.Add(new(InstanceEntities.AddBuff(monster.ObjectId, buff, ProximityShieldBuffRow,
                u68: BitConverter.SingleToUInt32Bits((float)duration)), "Misery proximity shield", WorldId: monster.ObjectId));
    }

    /// <summary>Zero-overhead hot-path check called from <see cref="Game.ApplyMonsterHitLocked"/>: blocks direct hits when
    /// the attacker stands outside an active Misery proximity shield.</summary>
    public static bool ProximityShieldBlocksLocked(Player conn, SpawnedMonster monster, (int X, int Y)? attackerAt)
    {
        if (Volatile.Read(ref ActiveProximityShields) == 0) return false;
        if (!ProximityShields.TryGetValue(monster, out var shield)) return false;
        lock (shield)
        {
            if (!shield.Active) return false;
            if (AreaTime(conn) >= shield.Until)
            {
                shield.Active = false;
                Interlocked.Decrement(ref ActiveProximityShields);
                return false;
            }
        }
        double now = AreaTime(conn);
        var from = attackerAt ?? conn.Walk.Position(now);
        var to = monster.Walk.Position(now);
        return Dist(from, to) > ProximityShieldRadius;
    }

    /// <summary>Deactivates any proximity shield tracked on <paramref name="monster"/>.</summary>
    public static void ClearProximityShield(SpawnedMonster monster)
    {
        if (!ProximityShields.TryGetValue(monster, out var shield)) return;
        lock (shield)
        {
            if (!shield.Active) return;
            shield.Active = false;
            shield.Buff = 0;
            Interlocked.Decrement(ref ActiveProximityShields);
        }
    }

    /// <summary>A killed monster's shield comes off (the kill event carries the object's id).</summary>
    public static void ClearProximityShield(Player player, uint monsterId)
    {
        if (player.Area.Monsters.TryGetValue(monsterId, out var monster)) ClearProximityShield(monster);
    }

    /// <summary>The instance is being torn down (its last player left): its shields' monsters go with it, so the
    /// hot-path counter must not stay above zero for the rest of the process.</summary>
    public static void ClearProximityShields(Player player)
    {
        foreach (var (_, monster) in player.Area.Monsters.ToArray()) ClearProximityShield(monster);
    }

    static void TickProximityShields(Player conn)
    {
        if (Volatile.Read(ref ActiveProximityShields) == 0 || conn.Closed || conn.Instance is null || !Areas.TryGetValue(conn.Instance, out var area) || area.Monoliths is null)
            return;
        double now = AreaTime(conn);
        foreach (var mono in area.Monoliths)
        {
            if (mono.Stage < 4 || mono.Monster == 0) continue;
            if (!conn.Area.Monsters.TryGetValue(mono.Monster, out var monster)) continue;
            if (!ProximityShields.TryGetValue(monster, out var shield)) continue;
            ushort remove = 0;
            lock (shield)
            {
                if (!shield.Active || (!monster.Dead && monster.Life > 0 && now < shield.Until)) continue;
                shield.Active = false;
                Interlocked.Decrement(ref ActiveProximityShields);
                remove = shield.Buff;
                shield.Buff = 0;
            }
            if (remove != 0)
                conn.Minions.OutputQueue.Add(new(InstanceEntities.RemoveBuff(mono.Monster, remove),
                    "Misery proximity shield ends", WorldId: mono.Monster));
        }
    }

    /// <summary>The chaos pulse applies one «Essence of Misery» stack to the players near the rare.</summary>
    static void ChaosDegen(Player source, (int X, int Y) at, double range, SpecialSpell spell)
        => ApplyMiseryNear(source, at, range, spell, 1);

    static void ApplyMiseryNear(Player source, (int X, int Y) at, double range, SpecialSpell spell, int stacks)
    {
        if (spell.Dps <= 0) return;
        foreach (var conn in PlayersNear(source, at, range).ToArray())
            ApplyMiseryStacks(conn, spell, stacks);
    }

    /// <summary>The rare's attack applies an extra «Essence of Misery» stack to the player it hits (the wiki). Called from
    /// the monster's melee contact; a monster with no Misery pulse is a cheap no-op.</summary>
    public static void MiseryOnAttack(Player conn, SpawnedMonster attacker, Player target)
    {
        if (conn.Instance is null || target.Immune || InGracePeriod(target)) return;
        if (!Casts.TryGetValue(conn.Instance, out var casts)) return;
        CastState? state;
        lock (casts) casts.TryGetValue(attacker.ObjectId, out state);
        if (state?.Spells.FirstOrDefault(s => s.Kind == "chaos") is { } spell)
            ApplyMiseryStacks(target, spell, 1);
    }

    static void ApplyMiseryStacks(Player conn, SpecialSpell spell, int stacks)
    {
        if (spell.Dps <= 0 || conn.Immune || InGracePeriod(conn)) return;
        double seconds = Math.Max(1, spell.Duration);
        double dps = spell.Dps * Math.Max(0, 1 - Math.Min(MaxResistance(conn, DamageType.Chaos), Resistance(conn, DamageType.Chaos)) / 100.0);
        var effects = Effects.GetOrCreateValue(conn);
        lock (effects)
            for (int i = 0; i < stacks; i++) effects.MiseryStacks.Add((dps, AreaTime(conn) + seconds));
        RefreshMisery(conn, effects);
    }

    /// <summary>Called from the essence tick: drops the expired stacks and refreshes the degeneration / buff count.</summary>
    static void TickMisery(Player conn, EssenceEffects effects)
    {
        if (effects.MiseryStacks.Count == 0 && effects.MiseryBuff == 0) return;
        RefreshMisery(conn, effects);
    }

    /// <summary>Recomputes the stack count and its chaos degeneration share (<c>Player.Degens</c>), and (re)sends the
    /// «Essence of Misery» buff with the live count only when the count changes.</summary>
    static void RefreshMisery(Player conn, EssenceEffects effects)
    {
        double now = AreaTime(conn); double dps; int count; ushort buff; double remaining; bool changed;
        lock (effects)
        {
            effects.MiseryStacks.RemoveAll(s => s.Until <= now);
            count = effects.MiseryStacks.Count;
            dps = effects.MiseryStacks.Sum(s => s.Dps);
            remaining = count > 0 ? effects.MiseryStacks.Max(s => s.Until) - now : 0;
            if (dps != effects.MiseryShare)
            {
                // Each player's own effects object is the degeneration source's key, so one source ending never cancels
                // another's degen.
                conn.Degens.Set(effects, DamageType.Chaos, dps);
                effects.MiseryShare = dps;
            }
            changed = count != effects.MiserySentCount;
            if (count == 0) { buff = effects.MiseryBuff; effects.MiseryBuff = 0; effects.MiserySentCount = 0; }
            else
            {
                if (effects.MiseryBuff == 0) effects.MiseryBuff = conn.NextBuff++;
                buff = effects.MiseryBuff;
                effects.MiserySentCount = count;
            }
        }
        if (conn.Closed || !changed) return;
        if (count == 0)
        {
            if (buff != 0) _ = SendWorldRecord(conn, conn.Id, InstanceEntities.RemoveBuff(conn.Id, buff), null);
        }
        else
        {
            _ = SendWorldRecord(conn, conn.Id, InstanceEntities.AddBuff(conn.Id, buff, MiseryBuffRow,
                u68: BitConverter.SingleToUInt32Bits((float)remaining), stacks: (ushort)count), $"essence of misery x{count}");
        }
    }
}