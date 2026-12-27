using GameServer.Core;

public static partial class Game
{
    // BuffDefinitions: innervate_support. Its two GrantedStats are flat global lightning damage.
    const ushort InnervationBuffRow = 901;

    sealed class Innervation(GameArea area, uint owner)
    {
        public GameArea Area { get; } = area;
        public uint Owner { get; } = owner;
        public double Until;
        public int Minimum, Maximum;
    }

    static readonly PlayerEffectTable<Innervation> InnervationBuffs = new();

    static void GainInnervationLocked(Player player, SpawnedMonster victim, IReadOnlyDictionary<uint, int>? skill,
        IReadOnlyDictionary<uint, int> playerStats, double now, int sourceEffect)
    {
        if (skill is null || skill.GetValueOrDefault(Stat.SupportInnervateGainBuffOnKillingShockedEnemy) == 0
            || !victim.Hostile || player.PlayerLife == 0 || !player.CanPublishToArea || !victim.Ailments.ShockedAtDeath(now)) return;

        int minimum = skill.GetValueOrDefault(Stat.SupportInnervateMinimumAddedLightningDamage);
        int maximum = skill.GetValueOrDefault(Stat.SupportInnervateMaximumAddedLightningDamage);
        int milliseconds = ActorScale.Saturate((long)skill.GetValueOrDefault(Stat.SupportInnervateBuffBaseDurationMs)
            + skill.GetValueOrDefault(Stat.SupportInnervateBuffDurationMs));
        double seconds = SkillDurationModifiers.Seconds(milliseconds, key => playerStats.GetValueOrDefault(key),
            key => skill.GetValueOrDefault(key), DurationKinds(player, sourceEffect) | SkillDurationModifiers.Kinds.Buff)
            / RecipientEffectTime.Rate(1, playerStats.GetValueOrDefault);
        if (seconds <= 0 || maximum <= 0) return;

        var area = player.Area;
        bool active = InnervationBuffs.TryGetValue(player, out var state) && ReferenceEquals(state.Area, area);
        if (!active)
        {
            state = new(area, player.Id);
            InnervationBuffs.AddOrUpdate(player, state);
        }
        bool schedule = !active || area.Time + seconds < state!.Until;
        state!.Until = area.Time + seconds;
        if (minimum != state.Minimum || maximum != state.Maximum)
        {
            state.Minimum = minimum;
            state.Maximum = maximum;
            area.SetStatBuff(new EntityId(player.Id), state, new Dictionary<uint, int>
            {
                [Stat.GlobalMinimumAddedLightningDamage] = minimum,
                [Stat.GlobalMaximumAddedLightningDamage] = maximum,
            });
        }

        area.Buffs.Set(player.Id, new(InnervationBuffRow, player.Id,
            Values: [(uint)minimum, (uint)maximum], U68: Buff.Seconds(seconds)));
        if (schedule) AfterSeconds(player, seconds, Expire);

        void Expire()
        {
            if (!ReferenceEquals(player.Area, area) || !InnervationBuffs.TryGetValue(player, out var current)
                || !ReferenceEquals(current, state)) return;
            double remaining = state.Until - area.Time;
            if (remaining > 0) AfterSeconds(player, remaining, Expire);
            else ClearInnervation(player);
        }
    }

    static void ClearInnervation(Player player)
    {
        if (!InnervationBuffs.TryGetValue(player, out var state) || !InnervationBuffs.Remove(player)) return;
        state.Area.RemoveStatBuff(new EntityId(state.Owner), state);
        state.Area.Buffs.Clear(state.Owner, InnervationBuffRow, state.Owner);
    }
}
