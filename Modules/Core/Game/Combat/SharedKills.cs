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

    public static void ShareKill(Player host, uint id, SpawnedMonster m, MonsterCatalog.Variety variety,
        (int X, int Y) at, IReadOnlyList<PartyExperienceShare> shares, double now, Player? gravebindRecipient = null) =>
        ShareKillCore(host, id, m, variety, at, shares, now, gravebindRecipient,
            host.Instance.World.MonsterOrigins.ContainsKey(id),
            DescribeMonster(m, at, GameEvents.TakeKillRecipients(host, m)));

    static void ShareKillCore(Player host, uint id, SpawnedMonster m, MonsterCatalog.Variety variety,
        (int X, int Y) at, IReadOnlyList<PartyExperienceShare> shares, double now, Player? gravebindRecipient,
        bool sharedWorldMonster, MonsterInfo monster)
    {
        var instance = host.Instance;
        // ShatterCorpseLocked removes the monster from MonsterOrigins before ShareKill runs; callers that may shatter
        // capture this first so a shattered kill still pays the party.
        if (!sharedWorldMonster) return; // a player's minion or ally
        if (host.Summons.Fighters.Count != 0)
            using (ProjectileMutation(host, advance: false))
                foreach (var fighter in GuardianGravebindRecipients(host, m, at, now))
                    ApplyMinionOnKillLocked(host, fighter, m, at, now);
        foreach (var other in instance.Presence.PlayersExcept(host.Id))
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
        if (gravebindRecipient is { } recipient && ClaimGravebindPartyKill(m))
        {
            int epoch = recipient.ProjectileEpoch;
            recipient.KillShares.Enqueue(_ =>
                ApplyGravebindPartyKill(recipient, host, id, m, variety, at, epoch, monster));
        }
        foreach (var share in shares)
        {
            if (ReferenceEquals(share.Player, host)) continue;
            var other = share.Player;
            bool inflictedBleed = m.BleedSourcesAtDeath?.Contains(other.Id) == true;
            other.KillShares.Enqueue(async _ =>
            {
                if (HardcoreProgressBlocked(other) || other.Closed || other.LeavingArea) return;
                if (other.PlayerLife > 0)
                {
                    if (ReferenceEquals(instance, other.Instance)) SoulEaterSoul(other, id, at);
                    if (!MonsterGivesNoRewards(m))
                    {
                        var (xp, gemXp) = ComputeKillExperience(other, m, variety, monster, share.Multiplier);
                        if (gemXp > 0) await GainGemExperience(other, gemXp);
                        if (xp > 0) await GainExperience(other, xp, $"party kill: {m.Rarity} {m.Label} (by {CharacterName(host)})");
                    }
                    // Retail party parity: every living party member within kill range receives kill flask charges.
                    int speciesFlaskPct = SpeciesFlaskChargesPct(other, m);
                    if (MonsterGrantsKillFlaskCharges(m, speciesFlaskPct))
                        await GainKillCharges(other, m.Rarity, $"party kill: {m.Rarity} {m.Label}",
                            BleedingKillFlaskChargesPct(other, inflictedBleed), MarkedKillFlaskGain(other, m),
                            speciesFlaskPct);
                    if (!other.Closed && !other.LeavingArea && other.PlayerLife > 0
                        && QuestsOf(other).LevelAfterKill(other.Layout.Id, variety.Id) is int level and > 1
                        && level <= CharacterStats.LevelStarts.Count)
                    {
                        uint needed = CharacterStats.LevelStarts[level - 1], have;
                        have = other.Character.Experience;
                        if (have < needed) await GainExperience(other, needed - have, $"quest: {m.Label} killed, level {level}");
                    }
                }
            });
        }
        // The kill's quest credit, drops, voice flags and effects for every other player in the instance (including one
        // who died just before the boss fell or stood outside experience range): kill flags, quest item drops, a
        // multi-boss fight's flags, the room NPC the death frees, an area now cleared and the Voidstone follow from
        // the instance's monsters being dead, as they do for the killer (QuestEngine.ShareQuestKillEffects).
        foreach (var peer in instance.Presence.PlayersExcept(host.Id))
            if (peer is { Closed: false, LeavingArea: false, Connection.PlayerSent: true } other && ReferenceEquals(other.Instance, instance))
                other.KillShares.Enqueue(async _ =>
                {
                    if (other.Closed || other.LeavingArea || !ReferenceEquals(other.Instance, instance) || HardcoreProgressBlocked(other))
                        return;
                    await SetQuestFlags(other, QuestFlagsOnKill(other, variety.Id));
                    await CharacterVoiceLines.GrantKillFlags(other, other.Layout.Id, variety.Id);
                    // The kill's quest items: each player gets their own (none for one who has it or is past that quest).
                    await DropQuestItemsForKill(other, variety.Id, at, $"{m.Label} (party kill)");
                    await ShareQuestKillEffects(other, m, variety, at);
                });
    }

    static async Task ApplyGravebindPartyKill(Player recipient, Player source, uint id, SpawnedMonster monster,
        MonsterCatalog.Variety variety, (int X, int Y) position, int epoch, MonsterInfo death)
    {
        int? deathEpoch;
        bool onslaught, wardBreak, corpseConsumed;
        double now;
        using (ProjectileMutation(recipient, advance: false))
        {
            if (!recipient.ProjectileActive(epoch) || !ReferenceEquals(recipient.Instance, source.Instance)
                || HardcoreProgressBlocked(recipient) || recipient.PlayerLife == 0) return;
            now = ProjectileWorldTime(recipient);
            RampageOnKillLocked(recipient, monster);
            KillstreakOnKillLocked(recipient, monster);
            WitchbaneOnKill(recipient, monster, now);
            GainMaddeningPresenceOnKill(recipient, monster, now);
            IndexExistingHitMarksLocked(recipient);
            if (HitMarkedMonsters.TryGetValue(monster, out _))
                HitSummonsOnDeathLocked(recipient, id, monster, now);
            QueueItemKillImpaleReflectionLocked(recipient, monster, now);
            onslaught = OnslaughtOnKill(recipient, now, monster.TauntedAtDeath, monster);
            GainChaoticMightOnKill(recipient, now);
            wardBreak = GrantKillBuffsLocked(recipient, monster, meleeKill: false, now, AreaRng(recipient));
            var killEvent = ChargesOnKillEvent(recipient, monster, skillStats: null);
            deathEpoch = RecoverOnKill(recipient, monster, tincture: null);
            if (deathEpoch is null && recipient.PlayerLife > 0)
            {
                if (killEvent is not null) GainAfterKillRecovery(recipient, killEvent);
                else GainPhasingOnKill(recipient);
            }
            QueueEquipmentKillTriggersLocked(recipient, monster, position);
            corpseConsumed = !monster.CorpseConsumed && ConsumeCorpseOnKillLocked(recipient, id, monster, now);
            SporeguardOnKillLocked(recipient, position, now);
        }
        if (MapDeathMarkDuration(recipient, monster) is > 0 and var markMs)
            await ApplyMapDeathMarkOnKill(recipient, markMs);
        if (monster.TauntedAtDeath) RecordTauntedKillLocked(recipient, now);
        await GameEvents.RunMonsterKilled(new(recipient, death) { Producer = source });
        if (onslaught) await SendKillOnslaught(recipient);
        if (wardBreak) await SendWardBreak(recipient);
        await ApplyJewelRound5PunishmentOnKillLocked(recipient, CharacterPlayerStats(recipient), now);
        if (deathEpoch is int died)
            await PlayerDiedAtEpoch(recipient, "death from life lost on kill", died, cause: DeathCause.LifeLostOnKill);
        if (corpseConsumed)
            await SendWorldRemoval(recipient, id, $"0x02bd corpse 0x{id:x} ({monster.Label}) consumed on kill");
        await ExplodeOnKill(recipient, id, monster, position);
        await GameEvents.RunKill(new(recipient, monster, variety.Id, position)
        {
            CreditedByGravebind = true, Producer = source, RecipientsAtDeath = death.RecipientsAtDeath,
        });
    }

    // A point earned exactly at a boundary belongs to the interval that just ended.
    // Sample before cleanup discards Withered history or a later tick changes the spread.
    static void CommitDotDeathLocked(GameArea area, uint id, SpawnedMonster monster, double damageEnd,
        DegenLootSource? expiring = null)
    {
        double sample = Math.BitDecrement(damageEnd);
        monster.Poisons.RememberDotDeath(damageEnd);
        monster.BleedSourcesAtDeath = monster.Bleeds.InflictersAt(sample);
        CaptureLootAilmentsAtDeath(monster, sample);
        monster.WitherStacksAtDeath = ReadWithered(monster, sample).Count;
        RecordDegenLoot(area, monster, sample, expiring);
        monster.Contagion.Clear(damageEnd);
        if (monster.Contagion.HasPendingSpread) monster.EssenceDrain.Clear(damageEnd);
        monster.Dead = true;
        CleanupDeadMonsterLocked(area, id, monster, reapDamageEnd: damageEnd);
    }

    // A hit has an exact killing skill. On a degeneration death, the oldest active effect supplies the loot modifiers.
    static void RecordDegenLoot(GameArea area, SpawnedMonster monster, double at, DegenLootSource? expiring = null)
    {
        // The ordinary death snapshot uses the payment frame. A delayed kill can
        // precede either edge of Shock, including one already removed from presentation.
        monster.ShockedAtDeath = monster.Ailments.ShockedAtDeath(at);
        var loot = DegenLootSource.Earliest(expiring, monster.Ignites.EarliestLootAt(at));
        loot = DegenLootSource.Earliest(loot, monster.HeraldBurns.EarliestLootAt(at));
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

    // An unsourced ignite, bleed or poison killed the monster on the runner's tick: the kill is the one's whose hit landed last,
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

    // Finish on the area's frame. A departing source may never drain its personal KillShares.
    // Use the same scoped view as other cross-player kills, without privatizing the area's drops.
    static async Task FinishIgniteKill(Player runner, InstanceState? instance, Player? owner, uint id, SpawnedMonster m)
    {
        if (instance is not null)
        {
            if (owner is not null && IsStillIn(owner, instance))
            {
                UseOwnView(owner, instance);
            }
            else
            {
                owner = null;
                if (!StayInArea(ref runner, instance)) return;
            }
        }
        else if (runner.Instance is not null || runner.Closed || runner.LeavingArea) return;

        // The death record may have awaited the send gate. Restore the source captured under mutation.
        m.LastHitBy = owner;
        await MonsterKilled(owner ?? runner, id, m, byMinion: owner is null, byHit: false);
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

    // This player's frame: the shares of the host's kills.
    public static async Task ApplyKillShares(Player player)
    {
        // A party soul is already in this player's budget. The revision coalesces pack kills and survives reload.
        if (VaalSoulsUnpresented(player)) await SendVaalSouls(player);
        while (player.KillShares.TryDequeue(out var share)) await share(player);
    }
}
