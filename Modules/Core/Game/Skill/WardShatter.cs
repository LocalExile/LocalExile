using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string WardShatterEffect = "WardShatter";
    const ushort VolatileRunesNode = 10916;
    const ushort EnervationBuffRow = 1911;
    const double EnervationSeconds = 4;
    const double RecentWardBreakSeconds = 2;

    sealed class WardShatterHistory { public double LastBreakAt = double.NegativeInfinity; }
    static readonly RuleTable<Player, WardShatterHistory> WardShatterBreaks = new();

    sealed record EnervationWindow(double Started, double Until);
    static readonly RuleTable<SpawnedMonster, EnervationWindow> Enervations = new();

    static void WardShatterOnBreakLocked(Player player, uint ward, double now)
    {
        if (ward == 0 || !player.Character.DescendancyNodes.Contains(VolatileRunesNode)) return;
        var history = WardShatterBreaks.GetOrCreateValue(player);
        bool recent = now - history.LastBreakAt < RecentWardBreakSeconds;
        history.LastBreakAt = now;
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0
            || player.PendingTransfer is not null || InTown(player)) return;

        var skills = SkillsFor(player);
        var skill = GemSkillEffects(player).FirstOrDefault(s => skills.EffectId(s.Effect) == WardShatterEffect);
        if (skill.Id == 0 || GemSkillInstanceDisabled(player, skill.Effect, skill.Id, triggered: true) is not null) return;
        var gem = SupportedSkill(player, skill.Id);
        if (!gem.Granted || !gem.RequirementsMet || CooldownForSkill(player, skill.Id) is not { } plan) return;
        int Own(uint key) => gem.Stats.GetValueOrDefault(key);
        if (!RandomRolls.Chance(Own(Stat.TriggerOnWardBreakPctChance), 100, AreaRng(player))) return;

        var session = ProjectilesFor(player);
        if (!session.Active) return;
        int key = CooldownKey(player, gem.Effect, skill.Id);
        var cooldown = CooldownStateLocked(player, key, plan, now);
        if (!cooldown.TryUse(now, plan)) return;
        player.CooldownSources[gem.Effect] = skill.Id;
        player.SkillReadyAt[key] = now + cooldown.RemainingSeconds;
        bool lockstep = player.Connection.LockstepClient;
        cooldown.ConfirmNativeUse(cooldown.UseVersion, skill.Id, synchronizeProgress: !lockstep);

        var origin = player.Walk.Position(now);
        double min = ward * (double)Own(Stat.SpellMinimumBasePhysicalDamagePctOfWard) / 100;
        double max = ward * (double)Own(Stat.SpellMaximumBasePhysicalDamagePctOfWard) / 100;
        var source = gem with { CapturedSpellBase = DamagePacket.Of(DamageType.Physical, min, max) };
        double more = recent ? 1 : 1 + Own(Stat.ActiveSkillDamagePlusPctFinalIfWardHasNotBrokenInThePast2Seconds) / 100d;
        ushort sequence = NextLockstepSequence(player);
        if (!lockstep) sequence &= 0x7fff;
        int epoch = player.ProjectileEpoch;
        bool Current() => session.Active && player.ProjectileActive(epoch) && player.PlayerLife > 0 && CurrentGameWork
            && !player.Paused && !player.LeavingArea && player.PendingTransfer is null
            && player.Character.DescendancyNodes.Contains(VolatileRunesNode) && SameTriggerSource(gem, SupportedSkill(player, skill.Id));
        session.World(player.Id, InstanceProtocol.InstantAction(player.Id, skill.Id, origin.X, origin.Y, sequence: sequence,
            flags: lockstep ? (ushort)0x101 : (ushort)0, triggered: true), $"0x01ce Ward Shatter at {origin}, Ward {ward}, recent {recent}");
        session.Enqueue(async () =>
        {
            if (!Current()) return;
            if (!lockstep) await SendNativeCooldownRefresh(player);
            await AreaSkillHitForUse(null, player, skill.Id, skill, origin, origin, immediate: true, sequence: sequence,
                triggeredCurrent: Current, nearbyOnly: true, triggeredSpellSource: source, hitAndAilmentMore: more,
                ailmentMore: Math.Max(0, 1 + Own(Stat.FromCodeActiveSkillAilmentDamagePlusPctFinal) / 100d),
                onHit: id => ApplyEnervationLocked(player, id, ProjectileWorldTime(player)));
        });
    }

    static void ApplyEnervationLocked(Player player, uint id, double now)
    {
        if (player.Area.Monsters.GetValueOrDefault(id) is not { Hostile: true, Dead: false, Life: > 0, OwnerId: null } monster)
            return;
        double duration = EnervationSeconds / monster.RecipientDebuffRate;
        double until = now + duration;
        bool active = Enervations.TryGetValue(monster, out var old) && old.Until > now;
        if (active && old!.Until >= until) return;
        Enervations.AddOrUpdate(monster, new(active ? old!.Started : now, until));
        // BuffDefinitions 1911 is timed and not a recovery-format buff.
        player.Area.Buffs.Set(id, new(EnervationBuffRow, U68: Buff.Seconds(duration)));
        monster.PresentationChanged?.Invoke();
    }

    internal static bool Enervated(SpawnedMonster monster, double now) =>
        Enervations.TryGetValue(monster, out var window) && now < window.Until;

    static double EnervationOverlap(SpawnedMonster monster, double from, double to) =>
        Enervations.TryGetValue(monster, out var window) ? Math.Max(0, Math.Min(to, window.Until) - Math.Max(from, window.Started)) : 0;
}
