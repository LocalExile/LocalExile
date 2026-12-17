using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    public const string VaalReapEffect = "VaalReap";
    internal const int MercenaryVaalReapEffect = 12338;

    static MonsterGroundSpec? MercenaryVaalReapGround(Player player, SpawnedMonster monster, double radius)
    {
        if (MercenaryBloodSpellDebuff(player, monster, MercenaryVaalReapEffect) is not { } blood) return null;
        var own = NativeMonsterSkillStats(SkillsFor(player), MercenaryVaalReapEffect, monster.Level);
        double linger = NativeMonsterStat(own, Stat.BloodGroundLeavingAreaLastsForMs) / 1000d;
        System.Diagnostics.Debug.Assert(linger > 0);
        return new("Blood", VaalReapGroundVariation, blood.Stats, radius, blood.Seconds) { LingerSeconds = linger };
    }
    const ushort VaalReapCapacityRow = 2194;
    const int VaalReapGroundVariation = 4;

    // The expiration belongs to this cast, so an overlapping use can refresh without the first timeout clearing it.
    sealed record VaalReapCapacity(int BaseMaximum, long Expires, double ExpiryRate, ushort Skill);
    static readonly RuleTable<Player, VaalReapCapacity> VaalReapCapacities = new();

    static void ReleasePlayerVaalReapLocked(Player player, SupportedGem gem, ushort skill,
        (int X, int Y) centre, int radius, double more, double now, bool firstUse)
    {
        var session = ProjectilesFor(player);
        using var stats = new PlayerStatScope(player, fresh: true);
        var caster = CharacterPlayerStats(player);
        int Own(uint stat) => gem.Stats.GetValueOrDefault(stat);
        if (firstUse) ApplyVaalReapCapacityLocked(player, session, skill, caster, Own);
        PlaceVaalReapGround(player, session, gem, skill, caster, centre, radius,
            more * BloodChargeDamageMore(player, Own), now);
    }

    static void ApplyVaalReapCapacityLocked(Player player, ProjectileSession session, ushort skill,
        IReadOnlyDictionary<uint, int> caster, Func<uint, int> Own)
    {
        int bonus = Math.Max(0, Own(Stat.VaalReapAdditionalMaximumBloodCharges));
        double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSecondarySkillEffectDuration),
            caster.GetValueOrDefault, Own, SkillDurationModifiers.Kinds.Vaal | SkillDurationModifiers.Kinds.Secondary);
        int baseCapacity = Math.Max(0, BloodChargeMaximum(caster) - player.BloodChargeCapacityBonus);
        if (bonus > 0 && duration > 0)
        {
            double rate = RecipientEffectTime.Rate(1, caster.GetValueOrDefault);
            long at = session.Runtime.Now;
            var capacity = new VaalReapCapacity(baseCapacity, at + ProjectileRuntime.Time(duration / rate), rate, skill);
            player.BloodChargeCapacityBonus = bonus;
            MarkPlayerStats(player, PlayerStatStep.TailPanels);
            ScheduleVaalReapCapacity(player, session, capacity, at);
        }
        if (Own(Stat.VaalReapGainMaximumBloodChargesToOnUse) != 0)
        {
            player.BloodCharges = ActorScale.Saturate((long)baseCapacity + player.BloodChargeCapacityBonus);
            SkillDynamic.MarkChanged(player, SkillDynamicKey.BloodCharges);
        }
        session.Enqueue(() => SendBloodCharges(player, "Vaal Reap", capacityChanged: bonus > 0 && duration > 0));
    }

    static void RetimeVaalReapCapacity(Player player, double now, double rate)
    {
        if (!VaalReapCapacities.TryGetValue(player, out var existing) || existing.ExpiryRate == rate) return;
        using (ProjectileMutation(player, advance: false))
        {
            if (!VaalReapCapacities.TryGetValue(player, out var capacity) || capacity.ExpiryRate == rate) return;
            var session = ProjectilesFor(player);
            if (!session.Active) return;
            long at = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(now));
            if (capacity.Expires <= at) return;
            long expiry = Math.Max(at + 1, (long)Math.Round(
                RecipientEffectTime.RetimedDeadline(capacity.Expires, at, capacity.ExpiryRate, rate)));
            ScheduleVaalReapCapacity(player, session, capacity with { Expires = expiry, ExpiryRate = rate }, at);
        }
    }

    static void ScheduleVaalReapCapacity(Player player, ProjectileSession session, VaalReapCapacity capacity, long at)
    {
        VaalReapCapacities.AddOrUpdate(player, capacity);
        double seconds = (capacity.Expires - at) / (double)ProjectileRuntime.QuantaPerSecond;
        player.Area.Buffs.Set(player.Id, new(VaalReapCapacityRow, player.Id, capacity.Skill,
            Values: [(uint)player.BloodChargeCapacityBonus], U68: Buff.Seconds(seconds), KeepInstance: true));
        session.ScheduleContact(capacity.Expires, () => session.Active && VaalReapCapacities.TryGetValue(player, out var current)
            && ReferenceEquals(current, capacity), () =>
        {
            using var expiryStats = new PlayerStatScope(player, fresh: true);
            int maximum = Math.Max(0, BloodChargeMaximum(CharacterPlayerStats(player)) - player.BloodChargeCapacityBonus);
            ResetVaalReapCapacity(player);
            player.BloodCharges = Math.Min(player.BloodCharges, maximum);
            SkillDynamic.MarkChanged(player, SkillDynamicKey.BloodCharges);
            session.Enqueue(() => SendBloodCharges(player, "Vaal Reap expired", capacityChanged: true));
        });
    }

    static void ResetVaalReapCapacity(Player player)
    {
        if (!VaalReapCapacities.Remove(player)) return;
        player.BloodChargeCapacityBonus = 0;
        MarkPlayerStats(player, PlayerStatStep.TailPanels);
        player.Area.Buffs.Clear(player.Id, VaalReapCapacityRow, player.Id);
    }

    static void RetireVaalReapCapacity(Player player)
    {
        if (player.BloodChargeCapacityBonus == 0 || !VaalReapCapacities.TryGetValue(player, out var capacity)) return;
        ResetVaalReapCapacity(player);
        player.BloodCharges = Math.Min(player.BloodCharges, capacity.BaseMaximum);
        SkillDynamic.MarkChanged(player, SkillDynamicKey.BloodCharges);
    }

    static void PlaceVaalReapGround(Player player, ProjectileSession session, SupportedGem gem, ushort skill,
        IReadOnlyDictionary<uint, int> caster, (int X, int Y) centre, int radius, double more, double now,
        bool totem = false, bool? mine = null)
    {
        if (CaptureBloodSpell(player, skill, reap: true, caster, gem.Stats, more, now,
                totem, mine, SkillDurationModifiers.Kinds.Vaal) is not { } blood) return;
        double linger = Math.Max(0, gem.Stats.GetValueOrDefault(Stat.BloodGroundLeavingAreaLastsForMs)) / 1000d;
        int variation = gem.Stats.GetValueOrDefault(Stat.GroundBloodArtVariation);
        session.PlaceDamageGround(ProjectileSession.Vector(centre), radius, blood.Seconds, DamageType.Physical,
            blood.Dps, session.Runtime.Now, variation > 0 ? variation : VaalReapGroundVariation, linger: linger,
            loot: KillLootSupport.Read(gem.Stats));
    }
}
