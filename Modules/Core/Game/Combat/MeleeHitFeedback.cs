using System.Net.Sockets;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    // The native hit AO owns the impact mesh, particles and sound layers. A predictive pathing attack need not
    // remain in Actor+1b0 when its result arrives. Explicit presentation uses an unbound immediate result so a
    // retained action cannot also play this skill's impact (0x141e977f0 / 0x141e97e20).
    internal static string? MeleeImpactArt(string? effect) => effect is "HeavyStrike" or "HeavyStrikeAltX" or "HeavyStrikeAltY"
        ? "Metadata/Effects/Spells/heavy_strike_02/heavy_strike_hit.ao" : null;

    internal static byte[] MeleeHitFeedback(uint attacker, ushort sequence, uint target, byte code, byte angle,
        bool critical, string? impactArt, uint orderKey = 0, ushort checkpoint = 0,
        SpawnedMonster.NativeKnockback? knockback = null,
        byte actionByte = 0, byte skillIndex = 0, ushort stunMs = 0, bool killingBlow = false, bool blocked = false)
    {
        // Retail 0x01af flags: 0x0040 blocked (0x4241, or 0x4641 with 0x0400 + u34 ms for block recovery),
        // 0x0400 stun (+ u34 ms for directional TakeHit 0x141e9cda0), 0x8000 killing blow (kill audio).
        ushort flags = blocked
            ? (ushort)(0x4201 | InstanceProtocol.ActionHitBlocked
                | (critical ? 0x20 : 0)
                | (stunMs > 0 ? InstanceProtocol.ActionHitStun : 0))
            : (ushort)(0x4200 | HitTypeFlag(code) | (critical ? 0x20 : 0)
                | (stunMs > 0 ? InstanceProtocol.ActionHitStun : 0)
                | (killingBlow ? InstanceProtocol.ActionHitKillingBlow : 0));
        byte kind = 3;
        ushort u3c = 0, u3e = 0;
        if (!blocked)
            ApplyNativeKnockback(knockback, ref flags, ref kind, ref angle, out u3c, out u3e);
        // Even sentinel 0xfffe when stunned avoids 3.29.3c FUN_141e97e20 ES stun suppression ((seq * 0x41a7) & 1).
        ushort hitSequence = impactArt is null ? sequence : (ushort)(stunMs > 0 ? 0xfffe : 0xffff);
        return InstanceProtocol.ActionHit(attacker, hitSequence, target,
            actionByte: actionByte, skillIndex: skillIndex, flags: flags, kind: kind, code: code, angle: angle, u34: stunMs,
            u3c: u3c, u3e: u3e, orderKey: orderKey, checkpoint: checkpoint);
    }

    /// <summary>Retail <c>S→C 0x01af ActionHit</c> for secondary/reflected hits with the damage type in the low bits:
    /// <c>sequence=0</c>, <c>0x5001</c> physical (Impale), <c>0x5004</c> fire.</summary>
    internal static byte[] SecondaryHitFeedback(uint attacker, uint target, byte angle, bool killingBlow,
        uint orderKey = 0, ushort checkpoint = 0, byte code = 0) =>
        InstanceProtocol.ActionHit(attacker, sequence: 0, target,
            flags: (ushort)(0x4000 | HitTypeFlag(code) | InstanceProtocol.ActionHitSecondary
                | (killingBlow ? InstanceProtocol.ActionHitKillingBlow : 0)),
            kind: 0x03, code: code, angle: angle, orderKey: orderKey, checkpoint: checkpoint);

    /// <summary>Plays <paramref name="art"/> once at <paramref name="at"/>, drawn <paramref name="radius"/> cells wide:
    /// an area a server-run actor's hit makes there, which the client does not predict for it.</summary>
    public static void PresentAreaImpact(Player player, string art, (int X, int Y) from, (int X, int Y) at, double radius) =>
        ProjectilesFor(player).Enqueue(() => PresentMeleeImpact(player, art, from, at, AreaArtScale(radius, art)));

    static async Task PresentMeleeImpact(Player player, string art, (int X, int Y) from, (int X, int Y) at, float scale = 1)
    {
        var session = ProjectilesFor(player);
        uint id;
        if (!session.Active || player.LeavingArea) return;
        id = player.TakeObjectId();
        player.TrackProjectileObject(id);
        var effect = new EffectObject(at.X, at.Y, art)
        {
            AnimatedFlags = 9, Flags0 = EffectObject.FixedRotation, Scale = scale,
            Rotation = (float)Math.Atan2(at.X - from.X, from.Y - at.Y)
        };
        bool created = await SendWorldCreate(player, id,
            () => session.Active ? InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob()) : null,
            "native melee impact", wake: true);
        if (!created) { player.UntrackProjectileObject(id); return; }
        if (!session.Active) return;
        // Existing connection scheduler/outbox: no per-hit task, timer or worker.
        long until = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(AreaTime(player)))
            + ProjectileRuntime.Time(2);
        session.Runtime.Schedule(until, () => session.WorldRecords(id, () =>
        {
            player.UntrackProjectileObject(id);
            return [InstanceProtocol.RemoveObject(id)];
        }, remove: true));
    }
}
