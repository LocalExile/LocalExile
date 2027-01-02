using System.Runtime.CompilerServices;
using GameServer.Core.World;

public static partial class Game
{
    const int GuardianShareRadius = AuraCatalog.BaseRadius;
    const int LinkTargetExposureRadius = 30;
    const double GuardianPeriodicShareIntervalSeconds = 0.25;

    static readonly RuleTable<Player, StrongBox<double>> GuardianShareNextAt = new();
    static readonly RuleTable<Player, StrongBox<int>> LastLinkedMovementPct = new();
    static readonly RuleTable<Player, StrongBox<int>> OwnPreLinkMovementVelocityPct = new();
    static readonly RuleTable<Player, StrongBox<bool>> LinkTargetDeathXpWaiverPending = new();

    static bool IsAlliedAreaPeer(Player player, Player peer) =>
        !ReferenceEquals(player, peer) && peer.Id != player.Id && !peer.Closed && !peer.LeavingArea
        && peer.PendingTransfer is null && peer.Connection.PlayerSent
        && ReferenceEquals(player.Instance, peer.Instance) && ReferenceEquals(player.Area, peer.Area)
        && !PvpAreaIds.Contains(player.Layout.Id);

    static bool ConduitSharesType(IReadOnlyDictionary<uint, int> stats, ChargeType type) =>
        stats.GetValueOrDefault(Stat.KeystoneConduit) != 0
        || stats.GetValueOrDefault(Stat.ShareChargesWithPartyMembersInAura) != 0
        || stats.GetValueOrDefault(type switch
        {
            ChargeType.Endurance => Stat.EnduranceOnlyConduit,
            ChargeType.Frenzy => Stat.FrenzyOnlyConduit,
            ChargeType.Power => Stat.PowerOnlyConduit,
            _ => 0u,
        }) != 0;

    // Supreme Grandstanding receives gains. A shared grant never starts another sharing pass.
    static void ShareNearbyActorCharge(GameArea? area, (int X, int Y) origin, ChargeType type, int count, double now)
    {
        if (area is null || InGame.IsEmpty || count <= 0) return;
        foreach (var (recipient, _) in InGame)
        {
            if (!ReferenceEquals(recipient.Area, area) || recipient.Closed || recipient.LeavingArea
                || !recipient.Connection.PlayerSent || recipient.PlayerLife == 0
                || Dist(origin, recipient.Walk.Position(now)) > GuardianShareRadius
                || PlayerStat(recipient, Stat.KeystoneMagneticCharge) == 0) continue;
            ChargesOf(recipient).Enqueue(new ChargeEvent.Grant(type, count, "Supreme Grandstanding") { Shared = true });
        }
    }

    static bool ContainsId(List<uint>? ids, uint id)
    {
        if (ids is null) return false;
        for (int i = 0; i < ids.Count; i++) if (ids[i] == id) return true;
        return false;
    }

    static void GrantSharedChargeToOwnFightersLocked(Player owner, (int X, int Y) origin, double now, ChargeType type,
        double radius, int count)
    {
        void GrantGroup(Dictionary<uint, GolemState.Golem> group)
        {
            foreach (var fighter in group.Values)
                if (!fighter.Monster.Dead && fighter.Monster.Life > 0 && GolemCurrent(owner, fighter)
                    && Dist(origin, fighter.Monster.Walk.Position(now)) <= radius)
                    GrantMinionChargeLocked(owner, fighter, type, count, now, shared: true);
        }
        GrantGroup(owner.Golems.All);
        GrantGroup(owner.Summons.Fighters);
        GrantGroup(owner.Reservations.Fighters);
        if (owner.Beasts.Active is { } beast && !beast.Monster.Dead && beast.Monster.Life > 0
            && Dist(origin, beast.Monster.Walk.Position(now)) <= radius)
            GrantBeastChargeLocked(owner, beast, type, count, now, shared: true);
    }

    /// <summary>Consolidated handler for <see cref="ChargeSession.ShareCharges"/> (already gated by <c>!gain.Shared</c>):
    /// shares newly gained Endurance, Frenzy, or Power charges via Conduit (<c>ConduitRadius = 120</c>), Greatwolf's Call
    /// (<c>AuraCatalog.BaseRadius</c>), and Link5 to party members and linked allies without double-grants or ping-pong.</summary>
    public static void SharePlayerChargesOnGainLocked(Player player, ChargeType type, int count, double now)
    {
        if (!CurrentGameWork || count <= 0 || player.Closed || player.LeavingArea
            || player.PlayerLife == 0 || InTown(player)) return;

        var party = HumanPartyMembers(player);
        bool hasPartyPeer = false;
        if (party is not null)
        {
            for (int i = 0; i < party.Count; i++)
                if (IsAlliedAreaPeer(player, party[i]) && party[i].PlayerLife > 0) { hasPartyPeer = true; break; }
        }
        bool hasFighters = player.Golems.All.Count > 0
            || player.Summons.Fighters.Count > 0
            || player.Reservations.Fighters.Count > 0
            || player.Beasts.Active is not null;
        if (!hasPartyPeer && !hasFighters && player.Links.Incoming is null && player.Links.Count == 0)
            return;

        var stats = CharacterPlayerStats(player);
        bool conduit = ConduitSharesType(stats, type);
        bool guardian = stats.GetValueOrDefault(Stat.GuardianNearbyAlliesShareCharges) != 0;
        bool casterLinkShare = stats.GetValueOrDefault(Stat.LinkedTargetsShareEnduranceFrenzyPowerChargesWithYou) != 0;

        var here = player.Walk.Position(now);
        List<uint>? granted = null;

        if (hasPartyPeer && party is not null)
        {
            for (int i = 0; i < party.Count; i++)
            {
                var member = party[i];
                if (!IsAlliedAreaPeer(player, member) || member.PlayerLife == 0) continue;
                double dist = Dist(here, member.Walk.Position(AreaTime(member)));
                bool byConduit = conduit && dist <= ConduitRadius;
                var nearby = dist <= GuardianShareRadius ? PlayerStatValues(member) : null;
                bool byGuardian = nearby is not null && (guardian || nearby.GetValueOrDefault(Stat.GuardianNearbyAlliesShareCharges) != 0);
                bool magnetic = nearby is not null && nearby.GetValueOrDefault(Stat.KeystoneMagneticCharge) != 0;
                if ((byConduit || byGuardian || magnetic) && !ContainsId(granted, member.Id))
                {
                    ChargesOf(member).Enqueue(new ChargeEvent.Grant(type, count, byConduit ? "Conduit"
                        : byGuardian ? "Greatwolf's Call" : "Supreme Grandstanding") { Shared = true });
                    (granted ??= []).Add(member.Id);
                }
            }
        }

        if (guardian && hasFighters)
            GrantSharedChargeToOwnFightersLocked(player, here, now, type, GuardianShareRadius, count);

        if (player.Links.Incoming is { } incoming && ActivePlayerLink(incoming.Source, player, incoming.Link, now))
        {
            var source = incoming.Source;
            if (!ContainsId(granted, source.Id)
                && CharacterPlayerStats(source).GetValueOrDefault(Stat.LinkedTargetsShareEnduranceFrenzyPowerChargesWithYou) != 0)
            {
                ChargesOf(source).Enqueue(new ChargeEvent.Grant(type, count, "Link") { Shared = true });
                (granted ??= []).Add(source.Id);
            }
        }

        if (casterLinkShare && player.Links.Count > 0)
        {
            foreach (var link in player.Links.All)
            {
                if (link.PlayerTarget is { } peer && ActivePlayerLink(player, peer, link, now))
                {
                    if (!ContainsId(granted, peer.Id))
                    {
                        ChargesOf(peer).Enqueue(new ChargeEvent.Grant(type, count, "Link") { Shared = true });
                        (granted ??= []).Add(peer.Id);
                    }
                }
                else if (OwnedFighter(player, link.Target) is { } fighter && ActiveMinionLink(player, fighter, now) is not null)
                    GrantMinionChargeLocked(player, fighter, type, count, now, shared: true);
                else if (player.Companion is { } comp && comp.EntityId == link.Target
                    && !comp.Monster.Dead && comp.Monster.Life > 0
                    && ActiveCompanionLink(player, comp.EntityId, now) is not null)
                    GrantMonsterChargeLocked(player.Area, comp.EntityId, comp.Monster, type, now, count, allowFriendly: true);
            }
        }
    }

    static void RestoreSyncedChargeLocked(Player recipient, ChargeType type, int donorHeld, double remaining, double recipientNow)
    {
        if (remaining <= 0) return;
        var recipientStats = CharacterPlayerStats(recipient);
        if (ChargeTriggers.CannotGain(type, recipientStats.GetValueOrDefault)) return;
        bool wake = false;
        using (ProjectileMutation(recipient))
        {
            var session = ChargesOf(recipient);
            lock (session.StateGate)
            {
                if (session.Converted(type)) return;
                var limits = session.Limits(type);
                int targetCount = Math.Min(limits.Maximum, donorHeld);
                if (session.Effective(type) >= targetCount) return;
                double syncedRemaining = Math.Max(session.State.Remaining(type, recipientNow),
                    Math.Min(remaining, limits.DurationMs / 1000.0));
                session.State.Restore([new(type, targetCount, syncedRemaining * session.State.ExpiryRate)],
                    recipientNow);
            }
            if (session.Refresh(recipientNow).CountsChanged)
            {
                ChargePoolRefreshes.GetOrCreateValue(recipient).Pending = true;
                wake = true;
            }
        }
        if (wake) WakeCharges(recipient);
    }

    // Read the pair together, releasing the donor before calling into a recipient.
    static (int Held, double Expires) LinkedCharge(ChargeSession session, ChargeType type)
    {
        lock (session.StateGate) return (session.State.Held(type), session.State.ExpiresAt(type));
    }

    static void SyncPlayerChargeStateLocked(Player donor, Player recipient, ChargeType type, double donorNow)
    {
        if (donor.PlayerLife == 0 || recipient.PlayerLife == 0 || InTown(donor) || InTown(recipient)) return;
        var (donorHeld, donorExpires) = LinkedCharge(ChargesOf(donor), type);
        if (donorHeld > 0 && donorExpires > donorNow)
            RestoreSyncedChargeLocked(recipient, type, donorHeld, donorExpires - donorNow, AreaTime(recipient));
    }

    static void SyncPlayerAndFighterChargesLocked(Player owner, GolemState.Golem fighter, ChargeType type, double now)
    {
        var (ownerHeld, ownerExpires) = LinkedCharge(ChargesOf(owner), type);
        if (ownerHeld > 0 && ownerExpires > now)
        {
            int fighterHeld = fighter.CombatCharges is { } fc && fc.ExpiresAt(type) > now ? fc.Held(type) : 0;
            if (fighterHeld < ownerHeld) GrantMinionChargeLocked(owner, fighter, type, ownerHeld - fighterHeld, now, shared: true);
        }
        if (fighter.CombatCharges is { } mc && mc.Held(type) is int fHeld && fHeld > ownerHeld && mc.ExpiresAt(type) > now)
            RestoreSyncedChargeLocked(owner, type, fHeld, mc.ExpiresAt(type) - now, now);
    }

    static void SyncPlayerAndCompanionChargesLocked(Player owner, ActiveCompanion comp, ChargeType type, double now)
    {
        var body = comp.Monster;
        if (body.Dead || body.Life == 0 || !ReferenceEquals(owner.Area.Monsters.GetValueOrDefault(comp.EntityId), body)) return;
        var (ownerHeld, ownerExpires) = LinkedCharge(ChargesOf(owner), type);
        if (!(ownerExpires > now)) ownerHeld = 0;
        int compHeld = 0;
        double compUntil = double.NegativeInfinity;
        if (MonsterCharges.TryGetValue(body, out var state))
        {
            (compHeld, compUntil) = type switch
            {
                ChargeType.Endurance => (state.Endurance, state.EnduranceUntil),
                ChargeType.Frenzy => (state.Frenzy, state.FrenzyUntil),
                ChargeType.Power => (state.Power, state.PowerUntil),
                _ => (0, double.NegativeInfinity),
            };
            if (compUntil <= now) compHeld = 0;
        }
        if (ownerHeld > compHeld)
            GrantMonsterChargeLocked(owner.Area, comp.EntityId, body, type, now, ownerHeld - compHeld, allowFriendly: true);
        else if (compHeld > ownerHeld && compUntil > now)
            RestoreSyncedChargeLocked(owner, type, compHeld, compUntil - now, now);
    }

    static void SyncGuardianBeastChargesLocked(Player owner, BeastCompanions.ActiveBeast beast, double now)
    {
        if (!HasSourceValidBeastMinion(owner) || PlayerStat(owner, Stat.MinionsHaveSameNumOfChargesAsOwner) != 0) return;
        var session = ChargesOf(owner);
        ExpireBeastChargesLocked(owner, beast, now);
        foreach (var type in Charges.Types)
        {
            int held;
            lock (session.StateGate)
            {
                if (session.Converted(type)) continue;
                held = session.State.ExpiresAt(type) > now ? session.State.Held(type) : 0;
            }
            int other = BeastCharges.TryGetValue(beast, out var charges) && charges.ExpiresAt(type) > now
                ? charges.Held(type) : 0;
            int beastMax = BeastChargeMaximum(owner, beast.Monster.Effects, type);
            int target = Math.Min(held, beastMax);
            if (other < target)
                GrantBeastChargeLocked(owner, beast, type, target - other, now, shared: true);
            else if (other > held)
                RestoreSyncedChargeLocked(owner, type, other, charges!.ExpiresAt(type) - now, now);
        }
    }

    static void SyncAllFighterGroupChargesLocked(Player owner, Dictionary<uint, GolemState.Golem> fighters,
        (int X, int Y) origin, double now)
    {
        foreach (var fighter in fighters.Values)
        {
            if (fighter.Monster.Dead || fighter.Monster.Life == 0 || !GolemCurrent(owner, fighter)
                || Dist(origin, fighter.Monster.Walk.Position(now)) > GuardianShareRadius) continue;
            for (int t = 0; t < Charges.Types.Length; t++)
                SyncPlayerAndFighterChargesLocked(owner, fighter, Charges.Types[t], now);
        }
    }

    /// <summary>Periodically synchronizes Endurance, Frenzy, and Power charges between a Greatwolf's Call holder
    /// (<c>guardian_nearby_allies_share_charges</c>) and nearby party members or minions within aura radius,
    /// including when the Guardian is idle with 0 charges.</summary>
    public static void StepGuardianNearbyChargesLocked(Player player, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0 || InTown(player)) return;
        var party = HumanPartyMembers(player);
        bool hasPartyPeer = false;
        if (party is not null)
        {
            for (int i = 0; i < party.Count; i++)
                if (IsAlliedAreaPeer(player, party[i]) && party[i].PlayerLife > 0) { hasPartyPeer = true; break; }
        }
        bool hasFighters = player.Golems.All.Count > 0
            || player.Summons.Fighters.Count > 0
            || player.Reservations.Fighters.Count > 0
            || player.Beasts.Active is not null;
        if (!hasPartyPeer && !hasFighters) return;

        var nextAt = GuardianShareNextAt.GetOrCreateValue(player);
        if (now < nextAt.Value) return;
        nextAt.Value = now + GuardianPeriodicShareIntervalSeconds;
        var stats = CharacterPlayerStats(player);
        if (stats.GetValueOrDefault(Stat.GuardianNearbyAlliesShareCharges) == 0) return;

        var here = player.Walk.Position(now);
        if (hasPartyPeer && party is not null)
        {
            for (int i = 0; i < party.Count; i++)
            {
                var member = party[i];
                if (!IsAlliedAreaPeer(player, member) || member.PlayerLife == 0) continue;
                double memberNow = AreaTime(member);
                if (Dist(here, member.Walk.Position(memberNow)) > GuardianShareRadius) continue;
                for (int t = 0; t < Charges.Types.Length; t++)
                {
                    var type = Charges.Types[t];
                    SyncPlayerChargeStateLocked(player, member, type, now);
                    SyncPlayerChargeStateLocked(member, player, type, memberNow);
                }
            }
        }

        if (hasFighters)
        {
            SyncAllFighterGroupChargesLocked(player, player.Golems.All, here, now);
            SyncAllFighterGroupChargesLocked(player, player.Summons.Fighters, here, now);
            SyncAllFighterGroupChargesLocked(player, player.Reservations.Fighters, here, now);
            if (player.Beasts.Active is { } beast && Dist(here, beast.Monster.Walk.Position(now)) <= GuardianShareRadius)
                SyncGuardianBeastChargesLocked(player, beast, now);
        }
    }

    /// <summary>A manual cast replaces the link on its target. Other targets keep their links.</summary>
    public static LinkSkills.Link[] LinksToReplaceForCastLocked(Player player, ushort skillId, uint target,
        IReadOnlyDictionary<uint, int> playerStats) =>
        player.Links.On(target) is { } existing ? [existing] : [];

    /// <summary>Automatically links up to <c>link_to_X_additional_random_allies</c> additional eligible nearby allies
    /// (players, companions, or damageable minions) when casting a Link skill.</summary>
    public static void LinkAdditionalRandomAlliesLocked(Player player, ushort skillId, string effectId,
        SupportedGem gem, (ushort Source, ushort Target) rows, IReadOnlyDictionary<uint, int> playerStats,
        double now, bool infinite, double seconds, double lifePerMinute, int costPerMinute, List<byte> bytes)
    {
        int remainingSlots = playerStats.GetValueOrDefault(Stat.LinkToXAdditionalRandomAllies);
        if (remainingSlots <= 0) return;

        var here = player.Walk.Position(now);
        int range = LinkSkills.Range(playerStats.GetValueOrDefault(Stat.LinkSkillRangePlusPct));
        bool Reachable((int X, int Y) pos) => Dist(pos, here) <= range
            && MinionHasClearShot(player, here, pos, targetRadius: 0);

        List<LinkCandidate> unlinked = [];
        List<LinkCandidate> alreadyLinked = [];
        List<uint> seenIds = [];

        void AddPeerCandidate(Player peer)
        {
            if (peer.Id == player.Id || peer.PlayerLife == 0 || !LinkPeerPresent(player, peer)) return;
            if (player.Links.On(peer.Id) is not null || ContainsId(seenIds, peer.Id)) return;
            var pos = peer.Walk.Position(now);
            if (!Reachable(pos)) return;
            seenIds.Add(peer.Id);
            var candidate = new LinkCandidate(peer.Id, pos, peer);
            (peer.Links.Incoming is null ? unlinked : alreadyLinked).Add(candidate);
        }

        var framed = player.Frames.Players();
        for (int i = 0; i < framed.Length; i++) AddPeerCandidate(framed[i]);
        if (player.Instance is { } instance)
        {
            var presencePeers = instance.PlayersExcept(player.Id);
            for (int i = 0; i < presencePeers.Length; i++)
                if (IsAlliedAreaPeer(player, presencePeers[i])) AddPeerCandidate(presencePeers[i]);
        }

        if (player.Companion is { } comp && player.Links.On(comp.EntityId) is null
            && CompanionAliveInArea(player, comp) && !comp.Monster.Invulnerable
            && comp.Monster.Effects[Stat.BaseCannotBeDamaged] == 0
            && !ContainsId(seenIds, comp.EntityId))
        {
            var pos = comp.Monster.Walk.Position(now);
            if (Reachable(pos)) { seenIds.Add(comp.EntityId); unlinked.Add(new(comp.EntityId, pos)); }
        }

        bool allMinions = playerStats.GetValueOrDefault(Stat.LinkSkillsCanTargetMinions) != 0;
        if (allMinions || playerStats.GetValueOrDefault(Stat.LinkSkillsCanTargetAnimateGuardian) != 0)
        {
            foreach (var m in player.Minions.All)
            {
                if (!allMinions && m.Kind != "AnimatedGuardian") continue;
                if (player.Links.On(m.Id) is not null || ContainsId(seenIds, m.Id)) continue;
                if (!LinkTargetAliveLocked(player, m) || m.Monster.Invulnerable
                    || m.Monster.Effects[Stat.BaseCannotBeDamaged] != 0
                    || (OwnedFighter(player, m.Id) is { } fighter && GolemIgnoresDots(fighter))) continue;
                var pos = m.Monster.Walk.Position(now);
                if (Reachable(pos)) { seenIds.Add(m.Id); unlinked.Add(new(m.Id, pos, Minion: m)); }
            }
        }

        var rng = AreaRng(player);
        static void Shuffle(List<LinkCandidate> list, Random r)
        {
            for (int i = list.Count - 1; i > 0; i--) { int j = r.Next(i + 1); (list[i], list[j]) = (list[j], list[i]); }
        }
        Shuffle(unlinked, rng);
        Shuffle(alreadyLinked, rng);

        uint? buffDuration = infinite ? null : Buff.Seconds(seconds);
        double grace = playerStats.GetValueOrDefault(Stat.LinkGracePeriod8SecondOverride) != 0 ? 8 : LinkSkills.BreakSeconds;

        bool AttachCandidate(LinkCandidate candidate)
        {
            if (remainingSlots <= 0) return false;
            if (candidate.Peer?.Links.Incoming is { } oldIncoming)
            {
                EndLinkLocked(oldIncoming.Source, oldIncoming.Link, bytes);
                if (!oldIncoming.Source.Closed && !oldIncoming.Source.LeavingArea)
                {
                    LinksChangedLocked(oldIncoming.Source);
                    PublishByFrame(oldIncoming.Source, PlayerStatChange.Sources);
                }
            }
            var extraLink = new LinkSkills.Link(candidate.Id, skillId, effectId)
            {
                SkillStats = gem.Stats, BreakGraceSeconds = grace, PlayerTarget = candidate.Peer,
                StartedAt = now, Until = infinite ? double.PositiveInfinity : now + seconds,
                HalfAt = infinite ? double.PositiveInfinity : now + seconds / 2,
                ManaPerMinute = costPerMinute - lifePerMinute, LifePerMinute = lifePerMinute,
                LifePaidAt = now, ManaPaidAt = now, SourceBuff = player.NextBuff++, TargetBuff = player.NextBuff++,
                SourceRow = rows.Source, TargetRow = rows.Target,
            };
            if (candidate.Peer is { } peer)
            {
                peer.Links.Incoming = (player, extraLink);
                RefreshPlayerLinkStats(player, peer, extraLink, playerStats);
            }
            else if (player.Companion is { } activeComp && activeComp.EntityId == candidate.Id)
                LinkTargetTags.Add(extraLink, new(isCompanion: true, isPermanent: activeComp.IsPermanent, activeComp.Monster));
            else if (candidate.Minion is { } minion)
                LinkTargetTags.Add(extraLink, new(isCompanion: false, isPermanent: false, minion.Monster, minion));
            player.Links.Add(extraLink);
            if (effectId == "IntuitiveLink") CaptureIntuitiveLink(player, extraLink, gem);
            player.Area.Buffs.Set(player.Id, new(rows.Source, player.Id, skillId, U68: buffDuration, Tag: extraLink.SourceBuff));
            player.Area.Buffs.Set(candidate.Id, new(rows.Target, player.Id, skillId, U68: buffDuration, Tag: extraLink.TargetBuff));
            remainingSlots--;
            return true;
        }

        bool addedAny = false;
        for (int i = 0; i < unlinked.Count && remainingSlots > 0; i++)
            addedAny |= AttachCandidate(unlinked[i]);
        for (int i = 0; i < alreadyLinked.Count && remainingSlots > 0; i++)
            addedAny |= AttachCandidate(alreadyLinked[i]);
        if (addedAny) LinksChangedLocked(player);
    }

    public static void RecordPreLinkMovementVelocityPct(Player player, int ownMovementPct) =>
        OwnPreLinkMovementVelocityPct.GetOrCreateValue(player).Value = ownMovementPct;

    public static void ClearPreLinkMovementVelocityPct(Player player)
    {
        if (OwnPreLinkMovementVelocityPct.TryGetValue(player, out _))
            OwnPreLinkMovementVelocityPct.Remove(player);
    }

    static int HighestLinkedPeerMovementVelocityPct(Player player, double now)
    {
        int highest = int.MinValue;
        foreach (var link in player.Links.All)
        {
            if (link.PlayerTarget is not { } peer || !ActivePlayerLink(player, peer, link, now)) continue;
            int basePct = OwnPreLinkMovementVelocityPct.TryGetValue(peer, out var own)
                ? own.Value
                : peer.Pools.MovementVelocityPct;
            int peerPct = basePct + (peer.Pools.FixedMovementVelocity ? 0 : peer.Rampage.Current.MovementPercent);
            if (peerPct > highest) highest = peerPct;
        }
        return highest;
    }

    /// <summary>Overrides the caster's effective movement velocity modifier to the highest among actively linked party
    /// members (<c>movement_speed_is_equal_to_highest_linked_party_member</c>).</summary>
    public static int LinkedPartyMovementVelocityPct(Player player, IReadOnlyDictionary<uint, int> sources, int currentMovementPct)
    {
        if (player.Links.Count == 0 || player.PlayerLife == 0
            || sources.GetValueOrDefault(Stat.MovementSpeedIsEqualToHighestLinkedPartyMember) == 0)
            return currentMovementPct;
        int highestPeer = HighestLinkedPeerMovementVelocityPct(player, AreaTime(player));
        return highestPeer == int.MinValue ? currentMovementPct : highestPeer;
    }

    /// <summary>Runs per-tick Link mastery mechanics for <paramref name="player"/>: target exposure, linked charge
    /// sharing, and linked party movement speed change refreshes.</summary>
    public static void TickLinkMasteryEffectsLocked(Player player, IReadOnlyDictionary<uint, int> playerStats, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.Links.Count == 0) return;

        bool hasExposure = !InTown(player)
            && playerStats.GetValueOrDefault(Stat.EnemiesNearLinkSkillTargetHaveExposure) != 0
            && playerStats.GetValueOrDefault(Stat.CannotInflictExposure) == 0;
        bool hasLinkChargeShare = !InTown(player)
            && playerStats.GetValueOrDefault(Stat.LinkedTargetsShareEnduranceFrenzyPowerChargesWithYou) != 0;
        bool hasMoveOverride = playerStats.GetValueOrDefault(Stat.MovementSpeedIsEqualToHighestLinkedPartyMember) != 0;
        if (!hasExposure && !hasLinkChargeShare && !hasMoveOverride) return;

        int fireMag = hasExposure ? InflictedExposure(playerStats.GetValueOrDefault, DamageType.Fire, DefaultExposure) : 0;
        int coldMag = hasExposure ? InflictedExposure(playerStats.GetValueOrDefault, DamageType.Cold, DefaultExposure) : 0;
        int lightMag = hasExposure ? InflictedExposure(playerStats.GetValueOrDefault, DamageType.Lightning, DefaultExposure) : 0;

        foreach (var link in player.Links.All)
        {
            if (now >= LinkEndAt(link) || !LinkTargetAliveLocked(player, link)) continue;

            if (hasExposure && LinkTargetPosition(player, link, now) is { } targetPos)
            {
                foreach (var (_, monster) in player.Area.MonstersNear(targetPos, LinkTargetExposureRadius))
                {
                    if (!monster.Hostile || monster.Dead || monster.Life == 0 || monster.Invulnerable
                        || monster.Effects[Stat.ImmuneToExposure] != 0) continue;
                    if (Dist(monster.Walk.Position(now), targetPos) > LinkTargetExposureRadius) continue;
                    if (fireMag < 0) Expose(monster, 0, fireMag, now, seconds: 0.5, refreshWindow: 0.25);
                    if (coldMag < 0) Expose(monster, 1, coldMag, now, seconds: 0.5, refreshWindow: 0.25);
                    if (lightMag < 0) Expose(monster, 2, lightMag, now, seconds: 0.5, refreshWindow: 0.25);
                }
            }

            if (hasLinkChargeShare)
            {
                if (link.PlayerTarget is { } peer && ActivePlayerLink(player, peer, link, now))
                {
                    double peerNow = AreaTime(peer);
                    for (int t = 0; t < Charges.Types.Length; t++)
                    {
                        var type = Charges.Types[t];
                        SyncPlayerChargeStateLocked(player, peer, type, now);
                        SyncPlayerChargeStateLocked(peer, player, type, peerNow);
                    }
                }
                else if (OwnedFighter(player, link.Target) is { } fighter && ActiveMinionLink(player, fighter, now) is not null)
                {
                    for (int t = 0; t < Charges.Types.Length; t++)
                        SyncPlayerAndFighterChargesLocked(player, fighter, Charges.Types[t], now);
                }
                else if (player.Companion is { } comp && comp.EntityId == link.Target
                    && !comp.Monster.Dead && comp.Monster.Life > 0
                    && ActiveCompanionLink(player, comp.EntityId, now) is not null)
                {
                    for (int t = 0; t < Charges.Types.Length; t++)
                        SyncPlayerAndCompanionChargesLocked(player, comp, Charges.Types[t], now);
                }
            }
        }

        if (hasMoveOverride)
        {
            int highestPeer = HighestLinkedPeerMovementVelocityPct(player, now);
            var box = LastLinkedMovementPct.GetOrCreateValue(player);
            if (box.Value != highestPeer)
            {
                box.Value = highestPeer;
                LinksChangedLocked(player);
                PublishByFrame(player, PlayerStatChange.Sources);
            }
        }
    }

    static bool PlayerLinkBeamSuppressesAtLocked(Player caster, IReadOnlyDictionary<uint, int> casterStats,
        (int X, int Y) at, double now)
    {
        if (caster.PlayerLife == 0 || caster.Links.Count == 0
            || casterStats.GetValueOrDefault(Stat.LinkSkillsEnemiesInBeamAoeCannotInflictElementalAilments) == 0)
            return false;
        var from = caster.Walk.Position(now);
        foreach (var link in caster.Links.All)
        {
            if (now >= LinkEndAt(link) || !LinkTargetAliveLocked(caster, link)) continue;
            if (LinkTargetPosition(caster, link, now) is not { } to) continue;
            int radius = SkillArea.Radius(BondBeamRadius,
                key => casterStats.GetValueOrDefault(key) + link.SkillStats.GetValueOrDefault(key), spell: true);
            if (InsideBondBeam(at, from, to, radius)) return true;
        }
        return false;
    }

    /// <summary>Returns true if <paramref name="attacker"/> intersects any active link beam whose caster has
    /// <c>link_skills_enemies_in_beam_aoe_cannot_inflict_elemental_ailments</c>, suppressing elemental ailments.</summary>
    public static bool MonsterSuppressedByLinkBeamLocked(Player victim, SpawnedMonster attacker,
        IReadOnlyDictionary<uint, int> victimStats, double now)
    {
        if (!attacker.Hostile || attacker.Dead || attacker.Life == 0) return false;
        var attackerAt = attacker.Walk.Position(now);
        if (PlayerLinkBeamSuppressesAtLocked(victim, victimStats, attackerAt, now)) return true;

        if (victim.Frames.MemberCount <= 1) return false;
        var peers = victim.Frames.Players();
        for (int i = 0; i < peers.Length; i++)
        {
            var peer = peers[i];
            if (!IsAlliedAreaPeer(victim, peer) || peer.PlayerLife == 0 || peer.Links.Count == 0) continue;
            if (PlayerLinkBeamSuppressesAtLocked(peer, CharacterPlayerStats(peer), attackerAt, now)) return true;
        }
        return false;
    }

    /// <summary>Marks that <paramref name="player"/> died due to a linked target's death so
    /// <c>link_skill_lose_no_experience_on_link_target_death</c> can waive the death XP penalty.</summary>
    public static void MarkLinkTargetDeathForXpWaiver(Player player) =>
        LinkTargetDeathXpWaiverPending.GetOrCreateValue(player).Value = true;

    /// <summary>Returns true when <paramref name="player"/> is dying from a linked target's death and has
    /// <c>link_skill_lose_no_experience_on_link_target_death</c>.</summary>
    public static bool WaivesLinkTargetDeathXpPenalty(Player player) =>
        LinkTargetDeathXpWaiverPending.TryGetValue(player, out var box)
        && box.Value
        && CharacterPlayerStats(player).GetValueOrDefault(Stat.LinkSkillLoseNoExperienceOnLinkTargetDeath) != 0;

    /// <summary>Clears any pending link-target death XP waiver flag on <paramref name="player"/>.</summary>
    public static void ClearLinkTargetDeathXpWaiver(Player player)
    {
        if (LinkTargetDeathXpWaiverPending.TryGetValue(player, out var box)) box.Value = false;
    }
}
