using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Mercenary;

/// <summary>
/// What a Mercenary says. Each class .ot (<c>Metadata/Monsters/Mercenaries/MercenaryWitch1.ot</c> ...) holds its lines in
/// client Functions (<see cref="MercenaryWire.ApproachFunction"/> and the rest): the server calls one (S→C 0x285, as a
/// server script's <c>CallOnClient</c>) and the client picks the class's <c>Merc_&lt;Voice&gt;_&lt;Event&gt;_Random</c> line, the
/// Mysterious Diver's (<c>Merc_DW_*</c>) or the Warpriest of the Ruckus's (<c>Merc_Neon_*</c>) where the build has its own,
/// rolls the Function's chance and says it from the Mercenary. When the Mercenary leaves the area at once (it dies, is
/// dismissed or sent to the reserve out of town, or its owner dies) there is no object left to say it, so the server says
/// the same line itself (S→C 0x1c7, from no object), as the Function would have picked it.
/// </summary>
public sealed partial class MercenaryModule
{
    /// <summary>[ESTIMATE] How near a player comes before the encounter Mercenary's first-approach line (the quest sight range),
    /// and how far a player who talked to it walks off before its "where's your courage" line.</summary>
    const double ApproachRange = Quests.SightRange, LeaveRange = Quests.SightRange * 2;

    /// <summary>[ESTIMATE] The least time between two combat Function calls of one Mercenary, and between two gear-change
    /// lines of one player's Mercenaries. The Functions roll their own chance on top (1 in 4 for a duel opponent's
    /// EnemyUltimate, 1 in 30 or 40 for a companion's Ultimate and KillUnique), so a call per action would say a line
    /// every few seconds; equipping several items in a row says one line.</summary>
    const double CombatVoiceSeconds = 4, GearVoiceSeconds = 5;

    /// <summary>The builds with a voice of their own, by the build Id each class .ot tests with <c>IsMercenaryBuild</c>.
    /// [data: MercenaryDuelist2.ot, MercenaryTemplar2.ot]</summary>
    static string? OwnVoiceOf(MercenaryTables.Build build) => build.Id switch
    {
        "DivingDuelist" or "DivingDuelistNoble" => "DW",
        "AurasMinionsTemplarSmiteRuckusNoble" => "Neon",
        _ => null,
    };

    /// <summary>The Mysterious Diver's names for the events whose line it says under another name. [data: MercenaryDuelist2.ot]</summary>
    static readonly Dictionary<string, string> DiverEvents = new(StringComparer.Ordinal)
    {
        ["JoinParty"] = "DefeatedJoin", ["Banish"] = "DefeatedBanish", ["SetToReserve"] = "Reserve",
        ["TakeItemGeneric"] = "DefeatedTakeItem", ["KillUnique"] = "KillRare",
    };

    /// <summary>The class's voice: its encounter variety's name after "Mercenary" (<c>MercenaryWitch2_</c> → <c>Witch2</c>).</summary>
    static string ClassVoiceOf(MercenaryTables.Class kind)
    {
        string name = kind.Path[(kind.Path.LastIndexOf('/') + 1)..].TrimEnd('_');
        return name.StartsWith("Mercenary", StringComparison.Ordinal) ? name["Mercenary".Length..] : name;
    }

    static readonly ConcurrentDictionary<(int Class, int Build, string Event), (ushort Npc, ushort Line)?> VoiceCache = new();

    /// <summary>The speaker (the class's encounter NPCs row) and the <c>_Random</c> NPCTextAudio row of <paramref name="evt"/>
    /// (<c>Retreat</c>, <c>Dismiss</c> ...) for this Mercenary: its build's own voice where that has the line, else its class's;
    /// null without either. The client says another line of the same <c>_Random</c> group at random.</summary>
    internal static (ushort Npc, ushort Line)? VoiceLine(MercenaryTables.Class kind, MercenaryTables.Build build, string evt) =>
        VoiceCache.GetOrAdd((kind.Row, build.Row, evt), _ =>
        {
            // The speaker is the NPCs row with the encounter variety's Id (Metadata/Monsters/Mercenaries/MercenaryWitch2_ ...).
            if (ClientTables.TableOrNull("NPCs")?.First("Id", kind.Path) is not { } npc || npc.Index > ushort.MaxValue
                || ClientTables.TableOrNull("NPCTextAudio") is not { } lines) return null;
            foreach (string? voice in new[] { OwnVoiceOf(build), ClassVoiceOf(kind) })
            {
                if (voice is null) continue;
                // Both Duelist .ot files use the same Take Item line even for Infamous builds.
                string name = evt == "TakeItemRare" && voice is "Duelist1" or "Duelist2" or "DW" ? "TakeItemGeneric" : evt;
                if (voice == "DW" && DiverEvents.TryGetValue(name, out var own)) name = own;
                if (lines.First("Id", $"Merc_{voice}_{name}_Random") is { } line && line.Index <= ushort.MaxValue)
                    return ((ushort)npc.Index, (ushort)line.Index);
            }
            return null;
        });

    /// <summary>Calls one of the Mercenary's voice Functions for everyone who sees it.</summary>
    async Task CallVoice(Player player, uint id, string function, string why)
    {
        if (id == 0 || !player.Area.Monsters.ContainsKey(id)) return;
        await Everyone(player, member => !member.Area.Monsters.TryGetValue(id, out var shown) || shown.Asleep ? Task.CompletedTask
            : SendWorldRecord(member, id, InstanceEntities.CallFunction(id, function), $"0x0285 mercenary 0x{id:x} {function} ({why})"));
    }

    /// <summary><see cref="CallVoice"/> from inside the companion's frame (its projectile lock): sent with the minion output.</summary>
    static void QueueVoiceLocked(Player player, uint id, SpawnedMonster m, string function, string why) =>
        player.Minions.OutputQueue.Add(new(InstanceEntities.CallFunction(id, function),
            $"0x0285 mercenary 0x{id:x} {function} ({why})", id, m, WorldId: id));

    /// <summary>The S→C 0x1c7 of <paramref name="evt"/> said from <paramref name="objectId"/> (0: from no object), or null.</summary>
    static byte[]? VoicePacket(MercenaryTables.Class kind, MercenaryTables.Build build, string evt, uint objectId = 0) =>
        VoiceLine(kind, build, evt) is { } v ? InstanceNpcs.TextAudio(objectId, v.Npc, v.Line) : null;

    /// <summary>Says <paramref name="evt"/> to the owner's party (the members in its instance) from <paramref name="objectId"/>,
    /// for a Mercenary with no object left to call a Function on (or one whose state the Function would refuse).</summary>
    static Task SayVoice(Player player, MercenaryTables.Class kind, MercenaryTables.Build build, string evt, string why,
        uint objectId = 0) =>
        SayVoice(player, kind, build, evt, why, objectId, still: null);

    static async Task SayVoice(Player player, MercenaryTables.Class kind, MercenaryTables.Build build, string evt,
        string why, uint objectId, Func<bool>? still)
    {
        if (still is not null && !still()) return;
        if (VoicePacket(kind, build, evt, objectId) is not { } packet) return;
        foreach (var member in Members(player))
        {
            try
            {
                await Send(member, packet, $"0x01c7 mercenary {evt} line ({why})",
                    still: () => !member.Closed && !member.LeavingArea
                        && ReferenceEquals(member.Instance, player.Instance)
                        && (still is null || still()));
            }
            catch (Exception ex) when (IsOutputFailure(member, ex)) { }
        }
    }

    /// <summary>Says <paramref name="evt"/> for the roster Mercenary <paramref name="key"/>: through <paramref name="function"/>
    /// when it stands in the area (companion, or its town or hideout standard), else from no object.</summary>
    async Task VoiceForKey(Player player, byte key, string function, string evt, string why)
    {
        uint id = FindSpawnedEntityForKey(player, key);
        if (id != 0)
        {
            await CallVoice(player, id, function, why);
            return;
        }
        if (LoadRoster(player).Slots.TryGetValue(key, out var merc) && MercenaryTables.ClassOf(merc.ClassRow) is { } kind
            && MercenaryTables.BuildOf(merc.BuildRow) is { } build)
            await SayVoice(player, kind, build, evt, why);
    }

    readonly ConditionalWeakTable<Player, StrongBox<double>> lastGearVoice = new();

    /// <summary>The roster Mercenary <paramref name="key"/> remarks on a change of its gear, at most once per
    /// <see cref="GearVoiceSeconds"/> for its owner.</summary>
    async Task GearChangedVoice(Player player, byte key)
    {
        double now = AreaTime(player);
        var last = lastGearVoice.GetValue(player, _ => new StrongBox<double>(double.NegativeInfinity));
        lock (last)
        {
            if (now - last.Value < GearVoiceSeconds && now >= last.Value) return;
            last.Value = now;
        }
        uint id = FindSpawnedEntityForKey(player, key);
        if (id != 0) await CallVoice(player, id, MercenaryWire.ChangeGearFunction, "its gear changed");
    }

    /// <summary>The area tick's voice cues for the encounter: its first-approach line when a player first comes near it, its
    /// retreat line when a player who talked to it walks off without a duel, and the duel opponent's combat line as it
    /// starts a skill.</summary>
    async Task EncounterVoiceTick(Player player)
    {
        if (player.Paused || !Alive(player) || Peek(player) is not { Body: not 0 } run) return;
        uint body;
        Stage stage;
        lock (run)
        {
            body = run.Body;
            stage = run.Stage;
        }
        if (!player.Area.Monsters.TryGetValue(body, out var m) || m.Dead) return;
        double now = AreaTime(player);
        string? function = null, why = null;
        if (stage is Stage.Met or Stage.Talk)
        {
            // Stage is shared by the party. Only a player who opened the panel can walk away from a conversation.
            if (stage == Stage.Talk && !GotEncounterInventories(player)) return;
            double distance = Dist(player.Walk.Position(now), m.Walk.Position(now));
            lock (run)
            {
                if (run.Stage != stage || run.Body != body) return;
                if (stage == Stage.Met && !run.Approached && distance <= ApproachRange)
                {
                    run.Approached = true;
                    (function, why) = (MercenaryWire.ApproachFunction, "a player came near");
                }
                else if (stage == Stage.Talk && !run.RetreatSpoken && distance > LeaveRange)
                {
                    run.Approached = true;
                    run.RetreatSpoken = true;
                    (function, why) = (MercenaryWire.LeavingFunction, "the player walked off after talking");
                }
            }
            if (function is null) return;
            Save(player, run);
        }
        else if (stage == Stage.Duel && IsMonsterRunner(player) && m.SwingGeneration is int swing)
        {
            lock (run)
            {
                if (swing == run.VoiceSwing) return;
                run.VoiceSwing = swing;
                if (now - run.LastCombatVoice < CombatVoiceSeconds && now >= run.LastCombatVoice) return;
                run.LastCombatVoice = now;
            }
            (function, why) = (MercenaryWire.EnemyCombatFunction, "the duel opponent used a skill");
        }
        if (function is not null) await CallVoice(player, body, function, why!);
    }

    /// <summary>A companion's combat line as it starts a skill (its Function rolls the chance), at most once per
    /// <see cref="CombatVoiceSeconds"/>.</summary>
    static void CompanionSkillVoiceLocked(Player player, CompanionRuntime comp, double now)
    {
        if (now - comp.LastCombatVoice < CombatVoiceSeconds && now >= comp.LastCombatVoice) return;
        comp.LastCombatVoice = now;
        QueueVoiceLocked(player, comp.EntityId, comp.Monster, MercenaryWire.FriendCombatFunction, "it used a skill");
    }

    /// <summary>A unique monster killed while a companion fights at its owner's side: the companion's KillUnique line (its
    /// Function waits 0.8 s and rolls its chance). The duel Mercenary itself is no such kill.</summary>
    void KillUniqueVoice(KillContext kill)
    {
        if (kill.Monster.Rarity != MonsterRarity.Unique || kill.VarietyId.StartsWith(MercenaryVarietyPrefix, StringComparison.Ordinal)
            || !companions.TryGetValue(kill.Player, out var comp) || comp.Closed) return;
        uint id = comp.EntityId;
        var player = kill.Player;
        kill.Later(() => CallVoice(player, id, MercenaryWire.KillUniqueFunction, "a unique monster was killed"));
    }

    const string MercenaryVarietyPrefix = "Metadata/Monsters/Mercenaries/";
}
