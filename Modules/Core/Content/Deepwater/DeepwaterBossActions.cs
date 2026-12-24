using GameServer.Core;
using GameServer.Core.World;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Deepwater;

/// <summary>Small shared helper for the story bosses' scripted beats (Kishara's Rest, Deepwater Fairgraves): basic
/// actions by <c>ActionTypes.Id</c>, clip lengths by pool from <c>client.db</c>'s <c>monster_contact_clips</c>, a
/// scripted action played on a monster (S→C 0x1ab + 0x1ac, as <c>Game.Emerge</c> does), kit entries the ordinary AI
/// never picks (so the actor knows a skill only the encounter plays), and NPC voice lines. Everything resolves at load;
/// an unresolved action or clip leaves the caller on its previous behaviour.</summary>
internal static class DeepwaterBossActions
{
    static Dictionary<string, ushort> BasicActions = new(StringComparer.Ordinal);
    // (variety id, pool) → longest clip length in seconds.
    static Dictionary<(string Variety, string Pool), double> Clips = [];

    public static void LoadGameData(IReadOnlyCollection<string> varieties)
    {
        var actions = new Dictionary<string, ushort>(StringComparer.Ordinal);
        foreach (var r in ClientTables.TableOrEmpty("ActionTypes"))
            if (r.TextOrNull("Id") is { Length: > 0 } id && r.IntOrNull("HASH16") is int hash)
                actions.TryAdd(id, (ushort)(hash & 0x3fff));
        BasicActions = actions;

        var profiles = new Dictionary<long, string>();
        foreach (var r in ClientTables.TableOrEmpty("monster_contacts"))
            if (r.TextOrNull("variety") is { } v && varieties.Contains(v) && r.LongOrNull("profile") is long p)
                profiles.TryAdd(p, v);
        var clips = new Dictionary<(string, string), double>();
        foreach (var r in ClientTables.TableOrEmpty("monster_contact_clips"))
        {
            if (r.LongOrNull("profile") is not long p || !profiles.TryGetValue(p, out var variety)) continue;
            if (r.TextOrNull("pool") is not { Length: > 0 } pool || r.RealOrNull("length") is not double ms || ms <= 0) continue;
            var key = (variety, pool);
            clips[key] = Math.Max(clips.GetValueOrDefault(key), ms / 1000d);
        }
        Clips = clips;
    }

    /// <summary>A basic action's skill id (<c>ActionTypes.HASH16 &amp; 0x3fff</c>, as <c>MonsterEmerge.SkillId</c>), or null.</summary>
    public static ushort? BasicAction(string id) => BasicActions.TryGetValue(id, out ushort skill) ? skill : null;

    /// <summary>The length (seconds) of the clip a variety plays for an animation pool, or null when its rig has none.</summary>
    public static double? ClipSeconds(string variety, string pool) =>
        Clips.TryGetValue((variety, pool), out double s) ? s : null;

    /// <summary>A kit entry for <paramref name="effect"/> the ordinary AI never chooses: no reach (BossKits.Choose skips an
    /// entry whose range is below the distance), a damage-taken threshold no fight reaches (the fallback skips triggers),
    /// and no damage or contact. It only puts the skill on the actor (SpawnMonster's <c>extraKit</c>) so the encounter can
    /// play it; <paramref name="seconds"/> is its clip's length so the client plays the clip at its own speed.</summary>
    public static MonsterKitSkill ScriptedEntry(Player player, MonsterCatalog.Variety variety, byte level, int effect, double seconds)
    {
        var attack = BossKits.AttackFor(player, variety, level, effect, 0x4000) with
        {
            Seconds = Math.Max(0.25, seconds),
            Range = -1,
            Damage = DamagePacket.Empty,
            NoContact = true,
            Spell = true,
            Projectile = null,
            Summon = null,
            Storm = null,
            Release = null,
            ReleaseEffect = null,
            Effect = effect,
        };
        return new MonsterKitSkill(effect, attack, 0) { TriggerThreshold = int.MaxValue };
    }

    /// <summary>The kit entry for <paramref name="effect"/> whose skill id is on the actor the client was given
    /// (<see cref="SpawnedMonster.SkillIds"/>), or null: an action naming a skill the actor lacks is never sent.</summary>
    public static MonsterKitSkill? KitEntry(SpawnedMonster m, int effect)
    {
        var kit = m.Kit;
        for (int i = 0; i < kit.Count; i++)
        {
            if (kit[i].Effect != effect) continue;
            ushort id = kit[i].Attack.SkillId;
            var actor = m.SkillIds;
            for (int j = 0; j < actor.Count; j++)
                if (actor[j].Id == id) return kit[i];
            return null;
        }
        return null;
    }

    /// <summary>The actor's skill id for <paramref name="effect"/> (<see cref="KitEntry"/>), or null.</summary>
    public static ushort? KitSkill(SpawnedMonster m, int effect) => KitEntry(m, effect)?.Attack.SkillId;

    /// <summary>Plays <paramref name="skill"/> on the monster at <paramref name="at"/> aimed at <paramref name="aim"/> (S→C
    /// 0x1ab + 0x1ac in one record, as Game.Emerge), once for the area (a world record reaches every client of it), and
    /// keeps the monster busy for <paramref name="seconds"/> so the AI neither moves it nor swings meanwhile (a hold for
    /// good stays, unless <paramref name="endsHold"/>: then it ends with the clip). A null <paramref name="label"/> logs
    /// nothing.</summary>
    public static async Task<bool> Play(Player player, uint id, SpawnedMonster m, ushort skill, (int X, int Y) at,
        (int X, int Y) aim, double seconds, string? label, bool endsHold = false)
    {
        if (player.Closed || player.LeavingArea || m.Dead) return false;
        double now = AreaTime(player);
        if (endsHold && m.BusyUntil is double.PositiveInfinity) m.BusyUntil = now + seconds;
        else m.ExtendBusy(now + seconds);
        bool sent = false;
        await global::Game.SendWorldRecord(player, id, [],
            label is null ? null : $"0x01ab Allflame {m.Label} 0x{id:x} plays {label} (0x{skill:x4}, {seconds:0.00} s) at ({at.X}, {at.Y})",
            atGate: () =>
            {
                if (player.Closed || m.Dead || player.Area.Monsters.GetValueOrDefault(id) != m) return null;
                global::Game.EmergeStartsLocked(player, m, seconds);
                sent = true;
                return InstanceProtocol.ActionStartedNow(id, at.X, at.Y, aim.X, aim.Y, skill, m.NextSequence(), 0x0800, id);
            });
        return sent;
    }

    /// <summary>Holds a monster for a scripted beat: busy for good, out of the AI's aggro, untouchable (no hits or
    /// ailments land) and not a minion target.</summary>
    public static void Hold(SpawnedMonster m)
    {
        m.BusyUntil = double.PositiveInfinity;
        m.ScriptHeld = true;
        m.EntranceGrace = true;
        m.Aggro = false;
    }

    /// <summary>Gives a held monster back to the AI.</summary>
    public static void Release(Player player, SpawnedMonster m)
    {
        m.BusyUntil = AreaTime(player);
        m.ScriptHeld = false;
        m.EntranceGrace = false;
        m.Aggro = true;
    }

    /// <summary>Sets a monster's Transitionable to <paramref name="state"/> for the area (0x2bc) and in the instance's
    /// record, so a client that joins later is created in it.</summary>
    public static async Task Transition(Player player, uint id, SpawnedMonster m, byte state, string label)
    {
        if (m.Variety is not { } variety) return;
        int index = variety.ComponentsOrBase.ToList().IndexOf("Transitionable");
        if (index < 0) return;
        if (player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
            player.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { TransitionState = state } };
        await global::Game.SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, (byte)index, state),
            $"0x02bc Allflame {label} 0x{id:x} Transitionable -> {state}");
    }

    /// <summary>One NPC voice line (S→C 0x1c7) to every member of the party in the area.</summary>
    public static async Task Say(Player player, uint objectId, ushort npcRow, ushort row, string label, uint delayMs = 0)
    {
        foreach (var member in DeepwaterLoot.Members(player))
        {
            if (member.Closed || member.LeavingArea) continue;
            await PlayerOf(member).Send(InstanceNpcs.TextAudio(objectId, npcRow, row, delayMs),
                $"0x01c7 {label} (NPCs {npcRow}, NPCTextAudio {row}{(delayMs > 0 ? $", +{delayMs}ms" : "")})");
        }
    }
}
