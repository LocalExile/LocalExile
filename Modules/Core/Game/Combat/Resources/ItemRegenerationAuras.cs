public static partial class Game
{
    readonly record struct ItemRegenerationAuras(int LifePerMinutePct, int ManaRatePct);

    static ItemRegenerationAuras NearbyItemRegeneration(Player player, (int X, int Y) at, double now, bool playerReceiver)
    {
        if (InTown(player)) return default;
        int seedLife = 0, seedMana = 0, soulwrestLife = 0, matuaLife = 0;
        Apply(player, self: playerReceiver);
        foreach (var peer in player.Instance.PlayersExcept(player.Id))
            Apply(peer, self: false);
        return new(ActorScale.Saturate((long)seedLife + soulwrestLife + matuaLife), seedMana);

        void Apply(Player caster, bool self)
        {
            if (caster.Closed || caster.LeavingArea || caster.PlayerLife == 0
                || !self && (caster.Pools.BuffAurasDoNotReachAllies
                    || playerReceiver && player.Pools.ImmuneToAllyBuffAuras)) return;
            if (!self && Dist(at, caster.Walk.Position(now)) > AuraCatalog.BaseRadius) return;
            int life = self ? 0 : SourceStat(caster, Stat.ShapersSeedUniqueAuraLifeRegenerationRatePerMinutePct);
            int mana = self ? 0 : SourceStat(caster, Stat.ShapersSeedUniqueAuraManaRegenerationRatePlusPct);
            int corpse = SourceStat(caster, Stat.YouAndNearbyAlliesLifeRegenerationRatePerMinutePctIfCorpseConsumedRecently);
            int matua = self ? 0 : SourceStat(caster, Stat.YouAndNearbyAlliesLifeRegenerationRatePerMinutePctIfHaveBlockedRecently);

            seedLife = Math.Max(seedLife, life);
            seedMana = Math.Max(seedMana, mana);
            if (corpse > 0 && caster.RecentEvents.Happened(StatConditions.ConsumedCorpse, now))
                soulwrestLife = Math.Max(soulwrestLife, corpse);
            if (matua > 0 && caster.RecentEvents.Happened(StatConditions.Blocked, now))
                matuaLife = Math.Max(matuaLife, matua);
        }
    }
}
