using System.Runtime.CompilerServices;

public static partial class Game
{
    const string CrucibleChannelSupport = "SupportCastWhileChannelingBladeFlurryOrChargedDash";
    const uint CrucibleChannelSpell = Stat.SupportTriggerOnChannelingBladeFlurryOrChargedDash;

    sealed class ChannelTrigger(LinkedTriggerSource source, double interval, double at, string family,
        uint spellFlag, uint? itemHost = null)
    {
        public readonly LinkedTriggerSource Source = source;
        public readonly double Interval = interval;
        public readonly string Family = family;
        public readonly uint SpellFlag = spellFlag;
        public readonly uint? ItemHost = itemHost;
        public double NextAt = at + interval;
    }

    sealed class ChannelTriggerUse(int action, int generation, (int X, int Y) aim, List<ChannelTrigger> triggers)
    {
        public readonly int Action = action, Generation = generation;
        public readonly List<ChannelTrigger> Triggers = triggers;
        public (int X, int Y) Aim = aim;
    }

    static readonly Store<Player, ChannelTriggerUse> ChannelTriggers = new();

    public static void BeginChannelTriggers(Player player, ProjectileSession session, ushort skill,
        int action, int generation, (int X, int Y) aim, double at)
    {
        ChannelTriggers.Remove(player);
        var gem = SupportedSkill(player, skill);
        if (!session.Active || Supports.Of(gem.Effect)?.Types.Contains(47) != true
            || PlacedKind(gem) is not (false, false) || GolemStat(gem.Stats, Stat.IsTotem) != 0) return;

        List<ChannelTrigger>? triggers = null;
        int milliseconds = GolemStat(gem.Stats, Stat.CastWhileChannellingTimeMs);
        if (milliseconds > 0)
        {
            var spells = CaptureLinkedSpells(player, gem, Stat.CastWhileChannellingTimeMs, Stat.CastSpellWhileLinkedSkillChannelling);
            if (spells.Length > 0)
                (triggers ??= []).Add(new(new(skill, gem, spells, player.ProjectileEpoch, CombatLifetime),
                    milliseconds / 1000d, at, "CwC", Stat.CastSpellWhileLinkedSkillChannelling));
        }

        if (IsBladeFlurry(player, gem.Effect) || IsChargedDash(player, gem.Effect))
            foreach (uint host in AllWornGrantedSkillsOf(player)
                .Where(grant => grant.Support && grant.EffectId == CrucibleChannelSupport && !IsInactive(player, grant.Host))
                .Select(grant => grant.Host).Distinct())
            {
                var spells = CaptureItemTriggeredSpells(player, host, CrucibleChannelSpell);
                if (spells.Length == 0) continue;
                // The item releases one socketed spell per second. The support's 500 ms is the payload cooldown.
                (triggers ??= []).Add(new(new(skill, gem, spells, player.ProjectileEpoch, CombatLifetime),
                    1, at, "Crucible channel", CrucibleChannelSpell, host));
            }

        if (triggers is not null) ChannelTriggers.Add(player, new(action, generation, aim, triggers));
    }

    public static void AimChannelTriggers(Player player, (int X, int Y) aim)
    {
        if (ChannelTriggers.TryGetValue(player, out var state)) state.Aim = aim;
    }

    // Runs on the existing projectile pump, independently of channel attack/cast speed and monster contact.
    public static void TickChannelTriggers(Player player, ProjectileSession session, double at)
    {
        if (!ChannelTriggers.TryGetValue(player, out var state) || player.Paused) return;
        var driver = state.Triggers[0].Source;
        if (!LinkedSourceCurrent(player, driver) || !session.Active
            || !ChannelCurrent(player, driver.Skill, state.Action, state.Generation)
            || player.PaidChannel is not { } paid || !PaidChannelCurrent(player, paid))
        { ChannelTriggers.Remove(player); return; }
        foreach (var trigger in state.Triggers)
        {
            if (at < trigger.NextAt) continue;
            // Skip missed ticks without bursting or shifting the phase of the channel.
            trigger.NextAt += (Math.Floor((at - trigger.NextAt) / trigger.Interval) + 1) * trigger.Interval;
            ReleaseLinkedSpell(player, session, trigger.Source, trigger.Family, state.Aim, at, trigger.SpellFlag,
                rotation: trigger.ItemHost is uint host ? (host, -1) : null, announce: trigger.ItemHost is not null);
        }
    }
}
