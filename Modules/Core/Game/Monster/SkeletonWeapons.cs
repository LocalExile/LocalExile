using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    sealed record SkeletonWeaponSlot(Item? MainHand, Item? Equipped, SkillCatalog.Unarmed? Weapon, Dictionary<uint, int> Gear);
    sealed class SkeletonWeaponHit
    {
        public double At = double.NegativeInfinity;
        public double CriticalAt = double.NegativeInfinity;
        public int CriticalEpoch;
    }
    static readonly RuleTable<Player, SkeletonWeaponSlot> SkeletonWeaponSlots = new();
    static readonly RuleTable<Player, System.Runtime.CompilerServices.ConditionalWeakTable<Item, SkeletonWeaponHit>> SkeletonWeaponHits = new();

    static void CopySkeletonWeapon(Player player, GolemState.Golem fighter, MonsterCatalog.Variety variety)
    {
        bool warrior = fighter.Definition.Kind == "Skeleton" && fighter.Definition.Id == "SummonSkeletons"
            || fighter.Definition.Kind == "VaalSkeleton" && variety.Id.Contains("Melee", StringComparison.Ordinal);
        if (!warrior) return;
        var hand = ActiveMainHand(player);
        var item = hand?.Item;
        if (!SkeletonWeaponSlots.TryGetValue(player, out var slot) || !ReferenceEquals(slot.MainHand, item))
        {
            var catalog = ItemsFor(player);
            bool qualifies = item is not null
                && ItemModStats.Local(item, catalog.Mods).GetValueOrDefault(Stat.SummonedSkeletonWarriorsGetWeaponStatsInMainHand) != 0;
            var weapon = qualifies ? WeaponIn(player, hand) : null;
            slot = weapon is not null && item is not null
                ? new(item, item, weapon, ItemModStats.Sum([item], catalog.Mods))
                : new(item, null, null, []);
            SkeletonWeaponSlots.AddOrUpdate(player, slot);
        }
        fighter.SkeletonWeapon = slot.Equipped;
        fighter.Weapon = slot.Weapon;
        fighter.Gear = slot.Gear;
    }

    static Item? SkeletonWeaponContactSource(Player player, AttackHand hand, IReadOnlyDictionary<uint, int>? local) =>
        (local?.GetValueOrDefault(Stat.LocalGrantSkeletonWarriorsTripleDamageOnHit) > 0
            || local?.GetValueOrDefault(Stat.LocalUseSkillOnCritPct) > 0
            || local?.GetValueOrDefault(Stat.LocalEnergyShieldRegenerationPerMinutePctIfCritRecently) > 0)
            ? (hand == AttackHand.Off ? ActiveOffHand(player) : ActiveMainHand(player))?.Item : null;

    static void RecordWeaponContactLocked(Player player, double now, Item? source, bool critical, Item? second = null, bool secondCritical = false)
    {
        player.RecentEvents.Record(StatConditions.HitEnemyWithWeapon, now);
        if (source is not null) Record(source, critical);
        if (second is not null && !ReferenceEquals(source, second)) Record(second, secondCritical);

        void Record(Item weapon, bool confirmed)
        {
            var contact = SkeletonWeaponHits.GetOrCreateValue(player).GetValue(weapon, static _ => new());
            contact.At = now;
            if (!confirmed || player.PlayerLife == 0 || ItemModStats.LocalValue(weapon, ItemsFor(player).Mods,
                Stat.LocalEnergyShieldRegenerationPerMinutePctIfCritRecently) <= 0) return;
            contact.CriticalAt = now;
            contact.CriticalEpoch = player.IncomingHitEpoch;
            MarkPlayerStats(player, PlayerStatStep.Sources);
        }
    }

    static int WeaponCriticalShieldRegeneration(Player player, double now)
    {
        if (player.PlayerLife == 0 || !SkeletonWeaponHits.TryGetValue(player, out var history)) return 0;
        int main = From(ActiveMainHand(player)?.Item, player, history, now);
        int off = From(ActiveOffHand(player)?.Item, player, history, now);
        return ActorScale.Saturate((long)main + off);

        static int From(Item? weapon, Player player,
            System.Runtime.CompilerServices.ConditionalWeakTable<Item, SkeletonWeaponHit> history, double now)
        {
            if (weapon is null || !history.TryGetValue(weapon, out var contact)
                || contact.CriticalEpoch != player.IncomingHitEpoch || now < contact.CriticalAt) return 0;
            double remaining = contact.CriticalAt + RecentEvents.WindowSeconds - now;
            if (remaining <= 0) return 0;
            int regen = ItemModStats.LocalValue(weapon, ItemsFor(player).Mods,
                Stat.LocalEnergyShieldRegenerationPerMinutePctIfCritRecently);
            if (regen > 0) StatsChangeIn(remaining);
            return regen;
        }
    }

    static void RecordWeaponHitEventsLocked(Player player, double now, AttackHand hand, string? weaponClass,
        IReadOnlyDictionary<uint, int>? local, bool critical, string? secondWeaponClass = null,
        IReadOnlyDictionary<uint, int>? secondLocal = null)
    {
        if (string.IsNullOrEmpty(weaponClass)) return;
        if (hand == AttackHand.Off)
            player.RecentEvents.Record(StatConditions.HitWithOffHandWeapon, now);
        else
        {
            player.RecentEvents.Record(StatConditions.HitWithMainHandWeapon, now);
            if (hand == AttackHand.Both && !string.IsNullOrEmpty(secondWeaponClass))
                player.RecentEvents.Record(StatConditions.HitWithOffHandWeapon, now);
        }
        if (WeaponIdentity.CountsAs(weaponClass, local, "Claw")
            || hand == AttackHand.Both && WeaponIdentity.CountsAs(secondWeaponClass, secondLocal, "Claw"))
            player.RecentEvents.Record(StatConditions.HitWithClaw, now);
        if (critical && (IsTwoHandMeleeClass(weaponClass) || IsTwoHandMeleeClass(secondWeaponClass)))
            player.RecentEvents.Record(StatConditions.CritWithTwoHandedMeleeWeapon, now);
    }

    static bool SkeletonWeaponTripleDamage(Player player, GolemState.Golem fighter, GolemState.Ability attack, double now) =>
        !attack.Attack.Spell && !attack.Attack.Secondary && fighter.SkeletonWeapon is { } weapon
        && SkeletonWeaponHits.TryGetValue(player, out var history) && history.TryGetValue(weapon, out var contact)
        && now >= contact.At && now < contact.At + 4;
}
