using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    sealed record BurningTotem(int Radius);
    static readonly RuleTable<TotemState.Totem, BurningTotem> RighteousFireTotems = new();

    static bool IsRighteousFireTotem(string? effect) => effect == "RighteousFire";

    static (DamageOverTime Damage, IReadOnlyDictionary<uint, int> Caster) RighteousFireTotemDamage(
        IReadOnlyDictionary<uint, int> owner, IReadOnlyDictionary<uint, int> own, uint maxLife, uint maxShield, double seconds)
    {
        var caster = TotemCasterStats(owner);
        caster[Stat.DamagePlusPct] = ActorScale.Saturate((long)caster.GetValueOrDefault(Stat.DamagePlusPct)
            + caster.GetValueOrDefault(Stat.TotemDamagePlusPct));
        int lifePct = own.GetValueOrDefault(Stat.BaseRighteousFirePctOfMaxLifeToDealToNearbyPerMinute, 4200);
        int shieldPct = own.GetValueOrDefault(Stat.BaseRighteousFirePctOfMaxEnergyShieldToDealToNearbyPerMinute, 4200);
        double basis = (maxLife * (double)lifePct + maxShield * (double)shieldPct) / 6000d;
        double dps = ScaleRighteousFireDps(basis, caster, own) * TotemDotSupportMore(own);
        var damage = new SkillDamageContext(SkillHitKind.Spell, caster).OverTime(new(DamageType.Fire, dps, seconds));
        return (damage, caster);
    }

    static int RighteousFireTotemRadius(Player player, SupportedGem gem)
    {
        var area = SkillAreaStats(player, gem.Stats, gem.Effect, CharacterPlayerStats(player));
        return SkillArea.Radius(area.GetValueOrDefault(Stat.ActiveSkillBaseAreaOfEffectRadius, 18),
            area.GetValueOrDefault, spell: true);
    }

    static void TryStartRighteousFireTotem(Player player, TotemState.Totem totem, SupportedGem gem, int radius,
        WorldRecordBuilder bytes)
    {
        if (totem.Life <= 1 || RighteousFireTotems.TryGetValue(totem, out _)) return;
        RighteousFireTotems.Add(totem, new(radius));
        bytes.World(totem.Id, InstanceProtocol.ActionStarted(totem.Id, totem.At.X, totem.At.Y,
            totem.At.X, totem.At.Y, 0x4000, ++totem.Sequence, player.MonsterOrderFlags));
        var area = player.Area;
        area.Buffs.Set(totem.Id, new(RighteousFireBuffRow, totem.Id, 0x4000));
        Action? removeRing = null;
        ProjectilesFor(player).PresentTotemRighteousFireRing(totem, radius, remove => removeRing = remove);

        var shield = TotemVitality.GetOrCreateValue(totem).Shield;
        bool burning = true;
        bool Current() => burning && ReferenceEquals(player.Area, area) && totem.Life > 1 && SpellTotemCurrent(player, totem);
        double selfCarry = 0;
        StartDamageAura(player, new DamageAura
        {
            Name = "Righteous Fire totem",
            Totem = totem,
            AppliesBurning = true,
            IndependentCarry = [],
            Radius = () => radius,
            Skill = 0x4000,
            BuffRow = RighteousFireAuraBuffRow,
            Marks = [],
            Running = Current,
            SourceCurrent = Current,
            Stopped = () =>
            {
                RighteousFireTotems.Remove(totem);
                area.Buffs.Clear(totem.Id, RighteousFireBuffRow, totem.Id);
                removeRing?.Invoke();
            },
            Valid = () =>
            {
                if (!Current()) return false;
                var variety = Monsters.Find(totem.VarietyId);
                int baseResistance = variety is null ? 0 : Monsters.BaseResistance(variety, totem.Level, DamageType.Fire) ?? 0;
                int resistance = DamageModel.Capped(ActorScale.Saturate((long)baseResistance
                    + TotemElementalResistanceBonus(CharacterPlayerStats(player)) + totem.SkillElementalResistancePct));
                int lifeBurn = gem.Stats.GetValueOrDefault(Stat.BaseNonlethalFireDamagePctOfMaximumLifeTakenPerMinute, 5400);
                int shieldBurn = gem.Stats.GetValueOrDefault(Stat.BaseNonlethalFireDamagePctOfMaximumEnergyShieldTakenPerMinute, 4200);
                double burnPerSecond = (totem.MaxLife * (double)lifeBurn + shield.Maximum * (double)shieldBurn) / 6000d;
                if (burnPerSecond <= 0) return true;
                selfCarry += burnPerSecond * (1 - resistance / 100d) * FrameSeconds;
                double time = AreaTime(player);
                int loss = (int)Math.Min(Math.Floor(selfCarry), int.MaxValue);
                if (loss == 0)
                {
                    shield.Interrupt(time);
                    return true;
                }
                selfCarry -= loss;
                int lifeLoss = shield.Damage(loss, bypass: false, time);
                totem.Life -= Math.Min((uint)lifeLoss, totem.Life - 1);
                return burning = totem.Life > 1;
            },
            Damage = seconds =>
            {
                var live = SupportedSkill(player, totem.SkillId);
                var (damage, caster) = RighteousFireTotemDamage(CharacterPlayerStats(player), live.Stats,
                    totem.MaxLife, shield.Maximum, seconds);
                return (damage, caster, KillLootSupport.Read(live.Stats));
            },
        });
    }

    public sealed partial class ProjectileSession
    {
        internal void PresentTotemRighteousFireRing(TotemState.Totem totem, int radius, Action<Action> captureRemoval)
        {
            var at = totem.At;
            Effect(at.X, at.Y, RighteousFireRingAo, lifetime: null, radius: radius, parent: totem.Id,
                artRadius: 400, captureRemoval: captureRemoval);
        }
    }
}
