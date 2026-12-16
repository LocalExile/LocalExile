public static partial class Game
{
    const ushort GluttonyStacksBuffRow = 2692;
    const ushort DisgorgeBuffRow = 2693;

    static int DisgorgeProjectiles(Player player, IReadOnlyDictionary<uint, int> own)
    {
        int extra = own.GetValueOrDefault(Stat.SupportGluttonyFireXAdditionalProjectilesInNovaWhileAffectedByDisgorge);
        return extra > 0 && player.Area.Buffs.Has(player.Id, DisgorgeBuffRow, player.Id) ? extra : 0;
    }

    static void GainGluttonyOnCast(Player player, ushort skillId)
    {
        if (player.PlayerLife == 0 || player.Area.Buffs.Has(player.Id, DisgorgeBuffRow, player.Id)) return;
        var own = SupportedSkill(player, skillId).Stats;
        int gained = own.GetValueOrDefault(Stat.GainXWildshardStacksOnCast);
        int threshold = own.GetValueOrDefault(Stat.OnReachingXWildshardStacksGainDisgorge);
        if (gained <= 0 || threshold <= 0) return;

        var buffs = player.Area.Buffs;
        int stacks = (buffs.Get(player.Id, GluttonyStacksBuffRow, player.Id)?.Stacks ?? 0) + gained;
        if (stacks < threshold)
        {
            buffs.Set(player.Id, new(GluttonyStacksBuffRow, player.Id, Stacks: (ushort)Math.Min(stacks, ushort.MaxValue)));
            return;
        }

        buffs.Clear(player.Id, GluttonyStacksBuffRow, player.Id);
        var stats = CharacterPlayerStats(player);
        double duration = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.SupportGluttonyBaseDisgorgeBuffDurationMs),
            stats.GetValueOrDefault, own.GetValueOrDefault, SkillDurationModifiers.Kinds.Buff);
        if (duration > 0)
            buffs.Set(player.Id, new(DisgorgeBuffRow, player.Id, U68: Buff.Seconds(duration),
                F6c: (float)RecipientEffectTime.Rate(1, stats.GetValueOrDefault)));
    }

    static void ClearGluttonyOnDeath(Player player)
    {
        player.Area.Buffs.Clear(player.Id, GluttonyStacksBuffRow, player.Id);
        player.Area.Buffs.Clear(player.Id, DisgorgeBuffRow, player.Id);
    }
}
