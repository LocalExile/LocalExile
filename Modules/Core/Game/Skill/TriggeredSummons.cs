static partial class Game
{
    static bool TriggerSummonSpell(Player player, SupportedGem gem)
    {
        string? effect = SkillsFor(player).EffectId(gem.Effect);
        return IsDesecrateEffect(effect) || GolemData.Find(effect) is not null || SummonData.Find(effect) is not null;
    }

    internal static async Task<bool> ReleaseTriggeredSummon(Player player, ProjectileSession session, ushort source,
        (int X, int Y) aim, Func<bool> current, bool useProxyOrigin = false, bool allowDead = false)
    {
        var gem = SupportedSkill(player, source);
        var lifetime = CombatLifetime;
        bool Current() => current() && session.Active && CurrentGameWork && ReferenceEquals(lifetime, CombatLifetime)
            && !player.Closed && !player.LeavingArea && player.PendingTransfer is null && !player.Paused && (allowDead || player.PlayerLife > 0)
            && SameTriggerSource(gem, SupportedSkill(player, source));
        if (!Current() || !gem.RequirementsMet) return false;
        string? effect = SkillsFor(player).EffectId(gem.Effect);
        if (IsVaalMinion(effect))
            return await ReleaseVaalMinions(player, source, aim, Current);
        if (IsDesecrateEffect(effect))
            return await Desecrate(player, source, aim, Current, triggered: true);
        if (GolemData.Find(effect) is { } golem)
            return await CastGolem(player, source, golem, aim,
                player.ActionInterruptionGeneration, Current, triggered: true, atProxy: useProxyOrigin);
        if (SummonData.Find(effect) is { } summon)
            return await CastSummon(player, source, summon, aim, 0,
                player.ActionInterruptionGeneration, Current, triggered: true, playerConsumesCorpse: !useProxyOrigin);
        return false;
    }
}
