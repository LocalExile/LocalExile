public static partial class Game
{
    readonly record struct ItemRegenerationAuras(int LifePerMinutePct, int ManaRatePct);

    static ItemRegenerationAuras NearbyItemRegeneration(Player player, (int X, int Y) at, double now, bool playerReceiver)
    {
        if (InTown(player)) return default;
        int seedLife = 0, seedMana = 0, soulwrestLife = 0, matuaLife = 0;
        Apply(player, self: playerReceiver);
        if (playerReceiver && !player.Pools.ImmuneToAllyBuffAuras) ApplyCompanion(player);
        var peers = player.Instance.PlayersSnapshot;
        for (int i = 0; i < peers.Length; i++)
        {
            var peer = peers[i];
            if (peer.Id == player.Id || !InstancePresence.IsInGame(peer)) continue;
            Apply(peer, self: false);
            if (playerReceiver && !player.Pools.ImmuneToAllyBuffAuras) ApplyCompanion(peer);
        }
        return new(ActorScale.Saturate((long)seedLife + soulwrestLife + matuaLife), seedMana);

        void ApplyCompanion(Player owner)
        {
            if (owner.Closed || owner.LeavingArea || !ReferenceEquals(owner.Area, player.Area)
                || owner.Companion is not { IsPermanent: true } companion || !CompanionAliveInArea(owner, companion)
                || Dist(at, companion.Monster.Walk.Position(now)) > AuraCatalog.BaseRadius) return;
            var effects = companion.Monster.Effects;
            if (effects[Stat.BuffAurasDontAffectAllies] != 0) return;
            seedLife = Math.Max(seedLife, effects[Stat.ShapersSeedUniqueAuraLifeRegenerationRatePerMinutePct]);
            seedMana = Math.Max(seedMana, effects[Stat.ShapersSeedUniqueAuraManaRegenerationRatePlusPct]);
        }

        void Apply(Player caster, bool self)
        {
            if (caster.Closed || caster.LeavingArea || caster.PlayerLife == 0
                || !self && (caster.Pools.BuffAurasDoNotReachAllies
                    || playerReceiver && player.Pools.ImmuneToAllyBuffAuras)) return;
            if (!self && Dist(at, caster.Walk.Position(now)) > AuraCatalog.BaseRadius) return;
            if (!self)
            {
                seedLife = Math.Max(seedLife,
                    SourceStat(caster, Stat.ShapersSeedUniqueAuraLifeRegenerationRatePerMinutePct));
                seedMana = Math.Max(seedMana,
                    SourceStat(caster, Stat.ShapersSeedUniqueAuraManaRegenerationRatePlusPct));
            }
            if (caster.RecentEvents.Happened(StatConditions.ConsumedCorpse, now))
            {
                int corpse = SourceStat(caster,
                    Stat.YouAndNearbyAlliesLifeRegenerationRatePerMinutePctIfCorpseConsumedRecently);
                if (corpse > 0) soulwrestLife = Math.Max(soulwrestLife, corpse);
            }
            if (!self && caster.RecentEvents.Happened(StatConditions.Blocked, now))
                matuaLife = Math.Max(matuaLife,
                    SourceStat(caster, Stat.YouAndNearbyAlliesLifeRegenerationRatePerMinutePctIfHaveBlockedRecently));
        }
    }
}
