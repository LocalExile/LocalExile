using GameServer.Core.World;

public static partial class Game
{
    static readonly uint LinkRedirectCurseGrantStat = Stat.Of("link_skills_grant_redirect_curses_to_link_source");
    static readonly uint RedirectCursesToLinkSourceStat = Stat.Of("redirect_curses_to_link_source");

    readonly record struct PlayerLinkStats(LinkOffence Offence, int? AttackBlock = null, int BlockMax = 0,
        int RecoverOnBlock = 0, int StunThreshold = 0, int SoulTaken = 0, int Intercept = 0, int FullLifeDamage = 0,
        bool RedirectCurses = false, int? LifeLeechRate = null);

    sealed record LinkedPeerFlask(Player Caster, GameArea Area, ushort Buff, ushort? Extra, double Started, double Until,
        IReadOnlyList<UtilityFlasks.Source> Stats, ushort Row, ushort ExtraRow);

    static readonly RuleTable<Player, List<LinkedPeerFlask>> LinkedPeerFlasks = new();

    // Materialize the caster-dependent values in its frame. The recipient's stat graph never builds the caster's stats.
    sealed class PlayerLinkStatsState(PlayerLinkStats stats)
    {
        public PlayerLinkStats Stats = stats;
        public double LeechCarry;
    }
    static readonly RuleTable<LinkSkills.Link, PlayerLinkStatsState> PlayerLinkSnapshots = new();

    static void RefreshPlayerLinkStats(Player caster, Player peer, LinkSkills.Link link, IReadOnlyDictionary<uint, int> source)
    {
        long effect = Math.Max(0, 100L + source.GetValueOrDefault(Stat.LinkSkillBuffEffectPlusPct)
            + LinkTimingEffectIncrease(caster, link, key => source.GetValueOrDefault(key), AreaTime(caster))
            + PlayerStatValues(peer).GetValueOrDefault(Stat.LinkBuffEffectOnSelfPlusPct));
        int Scale(uint key) => ScaledLinkStat(link, key, effect);
        int maxBlock = caster.Pools.BlockChanceMax;
        bool redirectCurses = source.GetValueOrDefault(LinkRedirectCurseGrantStat) != 0;
        PlayerLinkStats baseSnapshot = link.EffectId switch
        {
            "FlameLink" or "DestructiveLink" => new(LinkOffenceAt(caster, link, effect)),
            "ProtectiveLink" => new(default,
                AttackBlock: caster.Pools.AttackBlockAtMaximum ? maxBlock : caster.Pools.BlockChance,
                BlockMax: maxBlock, RecoverOnBlock: Scale(Stat.BulwarkLinkGrantsRecoverXLifeOnBlock),
                StunThreshold: Scale(Stat.BulwarkLinkGrantsStunThresholdPlusPct)),
            "SoulLink" => new(default, SoulTaken: Scale(Stat.SoulLinkGrantsDamageTakenPlusPctFinal),
                Intercept: Math.Clamp(Scale(Stat.SoulLinkGrantsTakePctOfHitDamageFromSoulLinkSourceEnergyShieldBeforeYou), 0, 100)),
            "VampiricLink" => new(default, FullLifeDamage: Scale(Stat.RemoraLinkGrantsDamagePlusPctWhenOnFullLife),
                LifeLeechRate: VampiricLinkLifeRate(caster, link, source)),
            _ => default
        };
        PlayerLinkStats snapshot = baseSnapshot with { RedirectCurses = redirectCurses };
        if (PlayerLinkSnapshots.TryGetValue(link, out var previous))
        {
            if (previous.Stats == snapshot) return;
            previous.Stats = snapshot;
        }
        else
            PlayerLinkSnapshots.Add(link, new(snapshot));
        if (snapshot != default || previous is not null) PlayerStatBuffsChanged(peer);
    }

    static int VampiricLinkLifeRate(Player source, LinkSkills.Link link, IReadOnlyDictionary<uint, int> stats)
    {
        int Get(uint key) => stats.GetValueOrDefault(key);
        int Bonus(LinkSkills.Link active) => ScaledLinkStat(active, Stat.RemoraLinkGrantsMaximumLifeLeechRatePctPerMinute,
            LinkBuffEffectPercentForLink(source, active, Get));
        int bonus = Bonus(link);
        double now = ProjectileWorldTime(source);
        foreach (var active in source.Links.All)
            if (VampiricPlayerAt(source, active, now) is not null || VampiricMinionAt(source, active, now) is not null)
                bonus = Math.Max(bonus, Bonus(active));
        // Publish the caster's own cap. A chain of links must not feed a recipient's override back into its source.
        int Read(uint key) => key switch
        {
            Stat.MaximumLifeLeechRatePctPerMinute => ActorScale.Saturate((long)Get(key) + bonus),
            Stat.IsRemoraLinkTarget => 0,
            _ => Get(key),
        };
        var caps = LeechLimits.Resolve(Read, source.Pools.Life, source.Pools.Mana, source.Pools.EnergyShield,
            onLowLife: CriticalOnLowLife(source, stats));
        decimal rate = caps.Resources[0].RatePermyriadPerMinute;
        return (int)Math.Clamp(rate, 0, int.MaxValue);
    }

    static bool ActivePlayerLink(Player source, Player peer, LinkSkills.Link link, double now) =>
        source.PlayerLife > 0 && PlayerLinkRecipientPresent(source, peer, link, now);

    static bool PlayerLinkRecipientPresent(Player source, Player peer, LinkSkills.Link link, double now) =>
        !source.Closed && !source.LeavingArea && source.PendingTransfer is null
        && peer.PlayerLife > 0 && LinkPeerPresent(source, peer)
        && ReferenceEquals(peer.Links.Incoming?.Link, link) && now < LinkEndAt(link);

    sealed record LinkedDeathProtection(int Epoch, double From, double Until);
    static readonly RuleTable<Player, LinkedDeathProtection> LinkedDeathProtections = new();

    static void ProtectLinkedPlayersOnDeath(Player source)
    {
        if (source.Links.Count == 0) return;
        int seconds = PlayerStat(source, Stat.LinkSkillLinkTargetCannotDieForXSeconds);
        if (seconds <= 0) return;
        double deathAt = source.LastLifeEndedAt ?? AreaTime(source);
        foreach (var link in source.Links.All)
        {
            if (link.PlayerTarget is not { } peer || !PlayerLinkRecipientPresent(source, peer, link, deathAt)) continue;
            int epoch = peer.ProjectileEpoch;
            double from = deathAt, until = deathAt + seconds;
            if (LinkedDeathProtections.TryGetValue(peer, out var pending) && pending.Epoch == epoch
                && deathAt <= pending.Until)
            {
                from = Math.Min(from, pending.From);
                until = Math.Max(until, pending.Until);
            }
            LinkedDeathProtections.AddOrUpdate(peer, new(epoch, from, until));
        }
    }

    static bool LinkedDeathProtectionActive(Player peer, double at) =>
        LinkedDeathProtections.TryGetValue(peer, out var protection) && peer.ProjectileActive(protection.Epoch)
        && at >= protection.From && at < protection.Until;

    sealed record MercenaryFlameLink(GameArea Area, SpawnedMonster Source, double End, int Range, int FireMin, int FireMax, int Ignite);
    static readonly RuleTable<Player, MercenaryFlameLink> MercenaryFlameLinks = new();

    public static bool TryStartMercenaryFlameLinkLocked(Player peer, SpawnedMonster mercenary, double now, out double seconds)
    {
        seconds = 0;
        StepMercenaryFlameLinkLocked(peer, now);
        int range = LinkSkills.Range(mercenary.Effects[Stat.LinkSkillRangePlusPct]);
        if (peer.PlayerLife == 0 || peer.Closed || peer.LeavingArea || peer.Links.Incoming is not null
            || Dist(peer.Walk.Position(now), mercenary.Walk.Position(now)) > range
            || MercenaryFlameLinks.TryGetValue(peer, out _)
            || NativeMonsterSkillStats(SkillsFor(peer), 12136, mercenary.Level) is not { } flame) return false;
        seconds = SkillDurationModifiers.Seconds(flame.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            mercenary.Effects.Stats.GetValueOrDefault, flame.GetValueOrDefault);
        if (seconds <= 0) return false;
        long effect = Math.Max(0, 100L + mercenary.Effects[Stat.LinkSkillBuffEffectPlusPct]
            + PlayerStatValues(peer).GetValueOrDefault(Stat.LinkBuffEffectOnSelfPlusPct));
        long fromLife = (long)mercenary.MaxLife * flame.GetValueOrDefault(Stat.FlameLinkAddedFireDamageFromLifePct, 5) / 100;
        int Fire(uint key) => ActorScale.Saturate((fromLife + flame.GetValueOrDefault(key)) * effect / 100);
        int ignite = ActorScale.Saturate(flame.GetValueOrDefault(Stat.FlameLinkGrantsChanceToIgnitePct) * effect / 100);
        MercenaryFlameLinks.Add(peer, new(peer.Area, mercenary, now + seconds, range,
            Fire(Stat.FlameLinkMinimumFireDamage), Fire(Stat.FlameLinkMaximumFireDamage), ignite));
        peer.Area.Buffs.Set(peer.Id, BuffRows.Spec(1949, mercenary.ObjectId, new Dictionary<uint, int>(), seconds));
        PlayerStatBuffsChanged(peer);
        return true;
    }

    static bool MercenaryFlameLinkActive(Player peer, MercenaryFlameLink link, double now) =>
        now < link.End && peer.PlayerLife > 0 && !peer.Closed && !peer.LeavingArea && peer.PendingTransfer is null
        && peer.Links.Incoming is null && ReferenceEquals(peer.Area, link.Area)
        && peer.Companion?.EntityId == link.Source.ObjectId && !link.Source.Dead && link.Source.Life > 0
        && ReferenceEquals(peer.Area.Monsters.GetValueOrDefault(link.Source.ObjectId), link.Source)
        && Dist(peer.Walk.Position(now), link.Source.Walk.Position(now)) <= link.Range;

    static void StepMercenaryFlameLinkLocked(Player peer, double now)
    {
        if (!MercenaryFlameLinks.TryGetValue(peer, out var link) || MercenaryFlameLinkActive(peer, link, now)) return;
        MercenaryFlameLinks.Remove(peer);
        link.Area.Buffs.Clear(peer.Id, 1949, link.Source.ObjectId);
        PlayerStatBuffsChanged(peer);
    }

    static Dictionary<uint, int> WithPlayerLinkSources(Player peer, Dictionary<uint, int> sources)
    {
        if (MercenaryFlameLinks.TryGetValue(peer, out var link) && MercenaryFlameLinkActive(peer, link, AreaTime(peer)))
        {
            Add(Stat.GlobalMinimumAddedFireDamage, link.FireMin);
            Add(Stat.GlobalMaximumAddedFireDamage, link.FireMax);
            Add(Stat.BaseChanceToIgnitePct, link.Ignite);
        }
        if (peer.Links.Incoming is not { } incoming
            || !PlayerLinkSnapshots.TryGetValue(incoming.Link, out var snapshot)) return sources;
        var stats = snapshot.Stats;
        void Add(uint key, int value)
        {
            if (value != 0) sources[key] = ActorScale.Saturate((long)sources.GetValueOrDefault(key) + value);
        }
        Add(Stat.GlobalMinimumAddedFireDamage, stats.Offence.FireMin);
        Add(Stat.GlobalMaximumAddedFireDamage, stats.Offence.FireMax);
        Add(Stat.BaseChanceToIgnitePct, stats.Offence.Ignite);
        Add(Stat.BaseCriticalStrikeMultiplierPlus, stats.Offence.CritMultiplier);
        Add(Stat.AccuracyRatingPlusPct, stats.Offence.Accuracy);
        Add(Stat.RecoverXLifeOnBlock, stats.RecoverOnBlock);
        Add(Stat.StunThresholdPlusPct, stats.StunThreshold);
        Add(Stat.SoulLinkGrantsDamageTakenPlusPctFinal, stats.SoulTaken);
        Add(Stat.RemoraLinkGrantsDamagePlusPctWhenOnFullLife, stats.FullLifeDamage);
        if (stats.LifeLeechRate is int lifeLeechRate)
        {
            sources[Stat.IsRemoraLinkTarget] = 1;
            sources[Stat.OverrideMaximumLifeLeechRatePermyriadPerMinuteFromRemoraLink] = lifeLeechRate;
        }
        if (stats.AttackBlock is int block)
        {
            sources[Stat.DisplayBulwarkLinkOverridesAttackBlockAndMaximumAttackBlock] = 1;
            sources[Stat.OverrideAttackBlockPctFromBulwarkLink] = block;
            sources[Stat.OverrideMaximumAttackBlockPctFromBulwarkLink] = stats.BlockMax;
        }
        if (stats.Offence.MainHandCrit is int crit)
        {
            sources[Stat.DisplayCriticalLinkOverridesMainHandCriticalStrikeChance] = 1;
            sources[Stat.OverrideMainHandCriticalStrikeChancePctFromCriticalLink] = crit;
        }
        if (stats.RedirectCurses) sources[RedirectCursesToLinkSourceStat] = 1;
        return sources;
    }

    static Player? LinkedCurseRedirectTarget(Player peer, double now) =>
        peer.Links.Incoming is { } incoming
        && !ReferenceEquals(incoming.Source, peer)
        && ActivePlayerLink(incoming.Source, peer, incoming.Link, now)
        && PlayerLinkSnapshots.TryGetValue(incoming.Link, out var snapshot)
        && snapshot.Stats.RedirectCurses
            ? incoming.Source
            : null;

    static void ApplyLinkedPeerFlaskLocked(Player caster, Player peer, UtilityFlasks.Utility utility,
        IReadOnlyList<UtilityFlasks.Source> stats, double seconds, double now)
    {
        var list = LinkedPeerFlasks.GetOrCreateValue(peer);
        List<LinkedPeerFlask>? replaced = null;
        ushort buff = caster.NextBuff++;
        ushort? extra = utility.Extra is null ? null : caster.NextBuff++;
        uint duration = BitConverter.SingleToUInt32Bits((float)seconds);
        var area = peer.Area;
        lock (list)
        {
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var old = list[i];
                if (old.Row != utility.BuffRow) continue;
                list.RemoveAt(i);
                (replaced ??= []).Add(old);
            }
            list.Add(new(caster, area, buff, extra, now, now + seconds, stats, utility.BuffRow, utility.Extra?.BuffRow ?? 0));
        }
        if (replaced is not null)
        {
            var progress = peer.UtilityFlaskEffects.SelfDamage;
            double through = progress.Through;
            if (!double.IsNaN(through) && peer.PlayerLife > 0
                && PlayerStat(peer, Stat.ChaosDamagePerMinuteWhileAffectedByFlask) > 0)
            {
                foreach (var old in replaced)
                    if (ReferenceEquals(old.Area, peer.Area))
                        progress.CoverFlaskInterval(Math.Max(through, old.Started), Math.Min(now, old.Until));
            }
            foreach (var old in replaced)
            {
                old.Area.Buffs.Clear(peer.Id, old.Row, old.Caster.Id, tag: old.Buff);
                if (old.Extra is ushort oldExtra)
                    old.Area.Buffs.Clear(peer.Id, old.ExtraRow, old.Caster.Id, tag: oldExtra);
            }
        }
        area.Buffs.Set(peer.Id, new(utility.BuffRow, caster.Id, U68: duration, Tag: buff));
        if (utility.Extra is { } x && extra is ushort e)
            area.Buffs.Set(peer.Id, new(x.BuffRow, caster.Id, U68: duration, Tag: e));
        PlayerStatBuffsChanged(peer);
    }

    static void ExpireLinkedPeerFlasksLocked(Player peer, double now)
    {
        if (!LinkedPeerFlasks.TryGetValue(peer, out var list)) return;
        AccrueUtilityFlaskDamage(peer, now);
        List<LinkedPeerFlask>? expired = null;
        bool empty;
        lock (list)
        {
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var flask = list[i];
                if (now < flask.Until && peer.PlayerLife > 0 && ReferenceEquals(flask.Area, peer.Area)
                    && LinkPeerPresent(flask.Caster, peer)) continue;
                list.RemoveAt(i);
                (expired ??= []).Add(flask);
            }
            empty = list.Count == 0;
        }
        if (empty) LinkedPeerFlasks.Remove(peer);
        if (expired is null) return;
        foreach (var flask in expired)
        {
            flask.Area.Buffs.Clear(peer.Id, flask.Row, flask.Caster.Id, tag: flask.Buff);
            if (flask.Extra is ushort extra)
                flask.Area.Buffs.Clear(peer.Id, flask.ExtraRow, flask.Caster.Id, tag: extra);
        }
        PlayerStatBuffsChanged(peer);
    }

    static void ClearLinkedPeerFlasks(Player peer)
    {
        if (!LinkedPeerFlasks.TryGetValue(peer, out var list) || !LinkedPeerFlasks.Remove(peer)) return;
        LinkedPeerFlask[] snapshot;
        lock (list)
        {
            snapshot = [.. list];
            list.Clear();
        }
        foreach (var flask in snapshot)
        {
            flask.Area.Buffs.Clear(peer.Id, flask.Row, flask.Caster.Id, tag: flask.Buff);
            if (flask.Extra is ushort extra)
                flask.Area.Buffs.Clear(peer.Id, flask.ExtraRow, flask.Caster.Id, tag: extra);
        }
        if (snapshot.Length > 0) PlayerStatBuffsChanged(peer);
    }

    static bool HasLinkedPeerFlasks(Player peer) => LinkedPeerFlasks.TryGetValue(peer, out _);

    static void CoverLinkedPeerFlasks(Player peer, double from, double now, UtilityFlasks.Effects.DamageProgress progress)
    {
        if (peer.PlayerLife == 0 || !LinkedPeerFlasks.TryGetValue(peer, out var list)) return;
        lock (list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                var flask = list[i];
                if (ReferenceEquals(flask.Area, peer.Area))
                    progress.CoverFlaskInterval(Math.Max(from, flask.Started), Math.Min(now, flask.Until));
            }
        }
    }

    static IEnumerable<UtilityFlasks.Source> LinkedPeerFlaskSources(Player peer)
    {
        if (!LinkedPeerFlasks.TryGetValue(peer, out var list)) yield break;
        LinkedPeerFlask[] snapshot;
        lock (list)
        {
            if (list.Count == 0) yield break;
            snapshot = [.. list];
        }
        if (peer.PlayerLife == 0) yield break;
        double now = AreaTime(peer);
        foreach (var flask in snapshot)
            if (now < flask.Until && ReferenceEquals(flask.Area, peer.Area) && LinkPeerPresent(flask.Caster, peer))
                foreach (var src in flask.Stats)
                    yield return src;
    }

    static bool HasLinkedPeerOnslaught(Player peer)
    {
        if (peer.PlayerLife == 0 || !LinkedPeerFlasks.TryGetValue(peer, out var list)) return false;
        double now = AreaTime(peer);
        lock (list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                var f = list[i];
                if (now < f.Until && f.Extra is not null && ReferenceEquals(f.Area, peer.Area)
                    && LinkPeerPresent(f.Caster, peer)) return true;
            }
            return false;
        }
    }

    static Player? VampiricPlayerAt(Player source, LinkSkills.Link link, double now) =>
        link.EffectId == "VampiricLink" && link.PlayerTarget is { } peer && ActivePlayerLink(source, peer, link, now) ? peer : null;

    static void RecoverVampiricPlayer(Player peer, LinkSkills.Link link, double recovery, bool overTime)
    {
        var stats = PlayerStatValues(peer);
        if (stats.GetValueOrDefault(Stat.CannotRecoverLife) != 0
            || !PlayerLinkSnapshots.TryGetValue(link, out var state)) return;
        if (overTime) recovery *= Math.Max(0, 1 + stats.GetValueOrDefault(Stat.LifeRecoveryRatePlusPct) / 100d);
        uint before = peer.PlayerLife;
        peer.PlayerLife = PetrifiedBlood.RecoverLife(peer, before, recovery, ref state.LeechCarry, minimum: 1);
        if (peer.PlayerLife != before) TrimLeechLocked(peer);
    }

    static (int Physical, int Other, int Chaos) InterceptSoulLinkHit(Player peer, int physical, int other, int chaos, double now)
    {
        if (peer.Links.Incoming is not { } incoming || incoming.Link.EffectId != "SoulLink"
            || !ActivePlayerLink(incoming.Source, peer, incoming.Link, now)
            || incoming.Source.EnergyShield.Current == 0
            || !PlayerLinkSnapshots.TryGetValue(incoming.Link, out var snapshot) || snapshot.Stats.Intercept <= 0)
            return (physical, other, chaos);
        var shield = incoming.Source.EnergyShield;
        uint shieldBefore = shield.Current;
        long carry = 0;
        int AfterIntercept(int value)
        {
            long share = carry + (long)value * snapshot.Stats.Intercept;
            int intercept = (int)(share / 100);
            carry = share % 100;
            return value - intercept + shield.Damage(intercept, bypass: false, now);
        }
        var result = (AfterIntercept(physical), AfterIntercept(other), AfterIntercept(chaos));
        if (shield.Current != shieldBefore)
            incoming.Source.Frames.Area?.Life.ChangedEnergyShield(incoming.Source,
                GameServer.Core.Protocol.Instance.InstanceProtocol.LifeReasonHit);
        return result;
    }
}
