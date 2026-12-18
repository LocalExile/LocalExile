using GameServer.Core.World;


/// <summary>The supported spell hit before critical strikes and target mitigation, shared by combat and the panel.</summary>
public static class SpellHit
{
    public static DamagePacket Resolve(SkillHitPlan plan, StatCatalog catalog,
        IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int> own,
        DamageConversion conversion, double addedEffectiveness = 1) =>
        Resolve(plan, player, own, conversion, addedEffectiveness, default);

    internal static DamagePacket Resolve(SkillHitPlan plan, IReadOnlyDictionary<uint, int> player,
        IReadOnlyDictionary<uint, int> own, DamageConversion conversion, double addedEffectiveness, DamageRange addedPhysical)
    {
        // Added damage does not create a hit for a beam, aura or another spell without extracted hit damage.
        if (plan.Kind != SkillHitKind.Spell || !plan.CanHit) return DamagePacket.Empty;
        int Get(uint key) => own.TryGetValue(key, out int value) ? value : player.GetValueOrDefault(key);
        var spellBase = Game.AddRetyped(plan.SpellBaseWith(Get), DamageType.Physical, addedPhysical.Scale(addedEffectiveness), Get);
        var hit = SpellDamage.Packet(spellBase, Get, addedEffectiveness, conversion);
        return new SkillDamageContext(plan.Kind, player).Hit(hit);
    }
}
