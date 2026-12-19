using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using Progression = GameServer.Core.World.Progression;

// A kill of the instance's shared monsters (SharedMonsters.cs) happens on the host's connection, whoever landed the last
// hit. Every other living player in the instance near enough gets their own share of it: the experience for their level
// (and their gems'), the kill's quest flags and a quest kill's level, sent on their own connection by their own loop.
public static partial class Game
{
    /// <summary>One member's share of a party kill's experience (<see cref="Progression.PartyMultiplier"/>).</summary>
    public sealed record PartyExperienceShare(Player Player, double Multiplier);

    /// <summary>
    /// The living players in the instance near enough to the kill (the presence: a private area is entered as the
    /// party's instance) and their shares of its experience. A dead, leaving or too distant player takes no share, as
    /// the game's experience range does. The wiki's Experience page: the monster's experience is multiplied by the
    /// party size and split by (level + 10)^2.71, capped at each player's solo experience.
    /// </summary>
    public static IReadOnlyList<PartyExperienceShare> PartyExperienceShares(Player host, (int X, int Y) at)
    {
        var members = new List<Player>();
        if (host.PlayerLife > 0 && Dist(at, host.Walk.Position(AreaTime(host))) <= ExperienceRange)
            members.Add(host);
        var seen = new HashSet<Player> { host };
        foreach (var peer in host.Instance?.Presence.PlayersExcept(host.Id) ?? [])
        {
            if (peer is not { } other || !seen.Add(other) || other.Closed || other.LeavingArea || !other.Connection.PlayerSent
                || peer.PlayerLife == 0 || Dist(at, peer.Walk.Position(AreaTime(peer))) > ExperienceRange) continue;
            members.Add(other);
        }
        if (members.Count == 0) return [];
        if (members.Count == 1) return [new(members[0], 1)];
        var levels = members.Select(EffectivePartyLevel).ToList();
        return [.. members.Select((m, i) => new PartyExperienceShare(m, Progression.PartyMultiplier(levels, i)))];
    }

    public static double PartyExperienceShareOf(IReadOnlyList<PartyExperienceShare> shares, Player player) =>
        shares.FirstOrDefault(s => ReferenceEquals(s.Player, player))?.Multiplier ?? 1;

    readonly record struct PendingKillShare(
        InstanceState Instance, Player Host, uint Id, SpawnedMonster Monster, MonsterCatalog.Variety Variety,
        MonsterInfo ModMonster, (int X, int Y) At, double XpMultiplier, bool InXpRange, bool InflictedBleed);

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, System.Collections.Concurrent.ConcurrentQueue<PendingKillShare>>
        PendingKillShares = new();

    public static void ShareKill(Player host, uint id, SpawnedMonster m, MonsterCatalog.Variety variety,
        (int X, int Y) at, IReadOnlyList<PartyExperienceShare> shares, double now)
    {
        var instance = host.Instance;
        if (!instance.World.MonsterOrigins.ContainsKey(id)) return; // a player's minion or ally
        if (host.Summons.Fighters.Count != 0)
            using (ProjectileMutation(host, advance: false))
                foreach (var fighter in GuardianGravebindRecipients(host, m, at, now))
                    ApplyMinionOnKillLocked(host, fighter, m, at, now);
        var peers = instance.Presence.PlayersExcept(host.Id);
        if (peers.Length == 0) return;
        foreach (var other in peers)
        {
            if (other is not { Closed: false, LeavingArea: false } || other.Summons.Fighters.Count == 0
                || !ReferenceEquals(other.Area, host.Area)) continue;
            var recipients = GuardianGravebindRecipients(other, m, at, now).ToArray();
            if (recipients.Length == 0) continue;
            int epoch = other.ProjectileEpoch;
            other.KillShares.Enqueue(_ =>
            {
                using (ProjectileMutation(other, advance: false))
                    if (other.ProjectileActive(epoch) && ReferenceEquals(other.Instance, instance))
                        foreach (var fighter in recipients)
                            if (!fighter.Monster.Dead && fighter.Monster.Life > 0 && GolemCurrent(other, fighter))
                                ApplyMinionOnKillLocked(other, fighter, m, at, now);
                return Task.CompletedTask;
            });
        }
        var monster = ModMonster(m, at);
        foreach (var peer in peers)
        {
            if (peer is not { Closed: false, LeavingArea: false, Connection.PlayerSent: true } other
                || !ReferenceEquals(other.Instance, instance)) continue;
            double mult = 0;
            bool inRange = false;
            for (int i = 0; i < shares.Count; i++)
            {
                if (ReferenceEquals(shares[i].Player, other))
                {
                    mult = shares[i].Multiplier;
                    inRange = true;
                    break;
                }
            }
            bool inflictedBleed = inRange && m.BleedSourcesAtDeath?.Contains(other.Id) == true;
            PendingKillShares.GetOrCreateValue(other).Enqueue(new(instance, host, id, m, variety, monster, at, mult, inRange, inflictedBleed));
        }
    }

    // A hit has an exact killing skill. On a degeneration death, the oldest active effect supplies the loot modifiers.
    static void RecordDegenLoot(World area, SpawnedMonster monster, double at, DegenLootSource? expiring = null)
    {
        var loot = DegenLootSource.Earliest(expiring, monster.Ignites.EarliestLootAt(at));
        loot = DegenLootSource.Earliest(loot, monster.Bleeds.EarliestLootAt(at));
        loot = DegenLootSource.Earliest(loot, monster.Poisons.EarliestLootAt(at));
        loot = DegenLootSource.Earliest(loot, monster.Decay.EarliestLootAt(at));
        loot = DegenLootSource.Earliest(loot, monster.EssenceDrain.EarliestLootAt(at));
        loot = DegenLootSource.Earliest(loot, monster.Contagion.EarliestLootAt(at));
        loot = DegenLootSource.Earliest(loot, EarliestChaosDebuffLootAt(area, monster, at));
        loot = DegenLootSource.Earliest(loot, EarliestDamageAuraLootAt(area, monster, at));
        loot = DegenLootSource.Earliest(loot, ProjectileSession.EarliestDamageGroundLootAt(area, monster, at));
        loot = DegenLootSource.Earliest(loot, EarliestToxicPodLootAt(monster, at));
        loot = DegenLootSource.Earliest(loot, EarliestPlagueBearerLootAt(area, monster, at));
        loot = DegenLootSource.Earliest(loot, EarliestCorruptedBloodLootAt(monster, at));
        if (loot is { } source) source.Loot.Record(monster);
    }

    // The 0x1b1 death kind of a monster's life after damage over time: DeathFromDegen at life 0.
    // shortcut: a variety whose DeathFromDegen clip frees its body later than its Death clip (five Faridun Flesh Hulks,
    // 166 against 150 ms) keeps the plain death, since the corpse is timed by the Death clip (KeepCorpseLocked); send
    // the kind for them too once the corpse takes the time of the clip that plays.
    public static byte DotDeathKind(SpawnedMonster m, uint life) =>
        life == 0 && !(m.Variety is { } variety && Monsters.DegenDeathClipDiffers(variety.Id))
            ? InstanceProtocol.DeathKindDegen : InstanceProtocol.DeathKindNormal;

    // An ignite, bleed or poison killed the monster on the runner's tick: the kill is the one's whose hit landed last,
    // on their own connection (their client gets the corpse, their kill effects and rewards; the others their shares).
    public static async Task DotKilled(Player player, uint id,
        SpawnedMonster m)
    {
        if (OtherDotKillOwner(player, m) is { } by)
        {
            by.KillShares.Enqueue(_ => MonsterKilled(by, id, m, byHit: false));
            return;
        }
        await MonsterKilled(player, id, m, byHit: false);
    }

    static Player? OtherDotKillOwner(Player player, SpawnedMonster monster) =>
        monster.LastHitBy is { Closed: false, LeavingArea: false } by
            && !ReferenceEquals(by, player) && ReferenceEquals(by.Instance, player.Instance) ? by : null;

    // To every other client in the instance that has the object (and has it awake), through its own send gate. A
    // client without it cannot read a message about it: an object's component update (0x2bc) is read by the object's
    // components, and a buried Gravel Eater's rise (0x2bc Transitionable) sent to a client it was never created on broke
    // its stream ("Unable to deserialise packet", live 2026-11-05 01:15:27). SyncInstanceMonsters creates it there.
    public static void ToOthers(Player player, uint id, byte[] bytes)
    {
        // In the area's frame the kill's records are the area's already (AreaDelta): every client has them.
        if (player.Area.Owned) return;
        foreach (var peer in player.Instance?.Presence.PlayersExcept(player.Id) ?? [])
            if (peer is { Connection.Outbox: { } outbox } other && !other.Closed && !other.LeavingArea)
                // Each send encrypts in place, potentially after waiting for its recipient's gate.
                _ = outbox((byte[])bytes.Clone(), null);
    }

    // This player's frame: the shares of the host's kills, coalescing XP/gem-XP/flask-bar updates across the batch.
    public static async Task ApplyKillShares(Player player)
    {
        while (player.KillShares.TryDequeue(out var share)) await share(player);
        if (!PendingKillShares.TryGetValue(player, out var queue) || queue.IsEmpty) return;

        ulong totalXp = 0, totalGemXp = 0;
        string? lastXpLog = null;
        int xpKills = 0;
        int flaskKillCount = 0;
        double totalFlaskGain = 0;
        int lastMarkedFlaskGain = 0;
        string? lastFlaskLog = null;
        bool hasGravebind = HasGravebind(player);
        HashSet<string>? questCheckedVarieties = null;
        var quests = QuestsOf(player);
        string layoutId = player.Layout.Id;

        while (queue.TryDequeue(out var entry))
        {
            if (HardcoreProgressBlocked(player) || player.Closed || player.LeavingArea) continue;
            var m = entry.Monster;
            var variety = entry.Variety;
            bool sameInstance = ReferenceEquals(entry.Instance, player.Instance);

            if (entry.InXpRange && player.PlayerLife > 0)
            {
                if (sameInstance) SoulEaterSoul(player, entry.Id, entry.At);
                if (!MonsterGivesNoRewards(m))
                {
                    var (xp, gemXp) = ComputeKillExperience(player, m, variety, entry.ModMonster, entry.XpMultiplier);
                    totalXp += xp;
                    totalGemXp += gemXp;
                    if (xp > 0)
                    {
                        xpKills++;
                        lastXpLog = $"party kill: {m.Rarity} {m.Label} (by {CharacterName(entry.Host)})";
                    }
                }
                if (MonsterGrantsKillFlaskCharges(m))
                {
                    int bleedPct = BleedingKillFlaskChargesPct(player, entry.InflictedBleed);
                    int markedGain = MarkedKillFlaskGain(player, m);
                    if (markedGain == lastMarkedFlaskGain || flaskKillCount == 0)
                    {
                        totalFlaskGain += ScaledKillFlaskCharges(player, m.Rarity, bleedPct);
                        lastMarkedFlaskGain = markedGain;
                        lastFlaskLog = $"party kill: {m.Rarity} {m.Label}";
                        flaskKillCount++;
                    }
                    else
                    {
                        // Flush previous marked-gain bucket first to preserve exact areaIncrease scaling.
                        if (totalFlaskGain > 0)
                            await GainFlaskCharges(player, (_, _) => totalFlaskGain, lastFlaskLog!, lastMarkedFlaskGain);
                        totalFlaskGain = ScaledKillFlaskCharges(player, m.Rarity, bleedPct);
                        lastMarkedFlaskGain = markedGain;
                        lastFlaskLog = $"party kill: {m.Rarity} {m.Label}";
                        flaskKillCount = 1;
                    }
                }
                if (hasGravebind && !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && !m.CorpseConsumed
                    && Dist(player.Walk.Position(AreaTime(player)), entry.At) <= GravebindRadius
                    && ClaimGravebindPartyKill(m))
                {
                    RecordPlayerMonsterKill(player, m, AreaTime(player));
                    if (ChargesOnKillEvent(player, m, skillStats: null) is { } killEvent && player.PlayerLife > 0)
                        GainAfterKillRecovery(player, killEvent);
                    var sources = ReadEquippedLocalKillFlags(player);
                    QueueBloodRageOnKillLocked(player, m, sources.BloodRage);
                    if (sources.AnimateWeapon is { } animateWeapon) QueueJorrhastOnKillLocked(player, m, animateWeapon, entry.At);
                    await GameEvents.RunMonsterKilled(new(player, entry.ModMonster));
                    await ExplodeOnKill(player, entry.Id, m, entry.At);
                }
                if (!player.Closed && !player.LeavingArea && player.PlayerLife > 0
                    && quests.LevelAfterKill(layoutId, variety.Id) is int level and > 1
                    && level <= CharacterStats.LevelStarts.Count)
                {
                    uint needed = CharacterStats.LevelStarts[level - 1];
                    uint have = player.Character.Experience;
                    if (have < needed) await GainExperience(player, needed - have, $"quest: {m.Label} killed, level {level}");
                }
            }

            if (sameInstance && !player.Closed && !player.LeavingArea && !HardcoreProgressBlocked(player))
            {
                if ((questCheckedVarieties ??= new(StringComparer.Ordinal)).Add(variety.Id))
                {
                    var flags = QuestFlagsOnKill(player, variety.Id);
                    if (flags.Count > 0) await SetQuestFlags(player, flags);
                    await CharacterVoiceLines.GrantKillFlags(player, layoutId, variety.Id);
                }
                await DropQuestItemsForKill(player, variety.Id, entry.At, $"{m.Label} (party kill)");
                await ShareQuestKillEffects(player, m, variety, entry.At);
            }
        }

        if (!player.Closed && !player.LeavingArea && player.PlayerLife > 0 && !HardcoreProgressBlocked(player))
        {
            if (totalGemXp > 0) await GainGemExperience(player, (uint)Math.Min(totalGemXp, uint.MaxValue));
            if (totalXp > 0)
                await GainExperience(player, (uint)Math.Min(totalXp, uint.MaxValue),
                    xpKills > 1 ? $"party kill batch ({xpKills} kills, last: {lastXpLog})" : lastXpLog!);
            if (totalFlaskGain > 0)
            {
                string flaskWhy = flaskKillCount > 1 ? $"party kill batch ({flaskKillCount} kills)" : lastFlaskLog!;
                if (FlaskCharges.FullShortcut) await GainFlaskCharges(player, int.MaxValue, flaskWhy);
                else await GainFlaskCharges(player, (_, _) => totalFlaskGain, flaskWhy, lastMarkedFlaskGain);
            }
        }
    }
}
