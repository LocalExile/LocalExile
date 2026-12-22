using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const int SpectreSpiderMortar = 5566;

    sealed record SpectreChildPlan(string Family, string Variety, int Count, int Limit, double Lifetime);
    sealed record SpectreChildSummon(GolemState.Golem Parent, SpectreChildPlan Plan, (int X, int Y) Aim);
    const int SpectreScorchingRay = 6062;
    const string SpectreRayTotem = "SpectreRayTotem";
    sealed class SpectreRayCast { public uint Target; public double PulseAt; public bool SkillShown; }
    static readonly RuleTable<GolemState.Golem, SpectreRayCast> SpectreRayCasts = new();
    static Dictionary<int, SpectreChildPlan> SpectreChildPlans = [];
    static readonly RuleTable<Player, Queue<SpectreChildSummon>> PendingSpectreChildren = new();
    static readonly RuleTable<GolemState.Golem, GolemState.Golem> SpectreChildParents = new();

    static void LoadSpectreChildrenData()
    {
        SpectreChildPlans = [];
        if (MonsterTotemOf(Skills, SpectreScorchingRay, 1) is { } totem
            && Monsters.Find(totem.Variety.ToString()) is { Supported: true } body)
            SpectreChildPlans.Add(SpectreScorchingRay, new(SpectreRayTotem, body.Id, totem.Count, totem.Limit, totem.Lifetime));
        foreach (var (name, family) in new[]
        {
            ("AzmeriGoddessSummonSkeletonGhostflame", "SpectreSkeleton"),
            ("SSMFaridunWarlockBloodLocust", "SpectreIchorousPest"),
            ("SSMAzmeriRobotArgusItsRainingMannequins", "SpectreConstruct"),
            ("AzmeriSpiderLeaderMortar", "SpectreWidowHatchling"),
            ("AzmeriWanderingEnfeebleGeofriHexproof", "SpectreEnfeebleGround"),
            ("AzmeriWanderingVulnerabilityGeofriHexproof", "SpectreVulnerabilityGround"),
            ("AzmeriWanderingTemporalChainsGeofriHexproof", "SpectreTemporalChainsGround"),
            ("AzmeriWanderingEnfeebleGeofri", "SpectreEnfeebleGround"),
            ("AzmeriWanderingVulnerabilityGeofri", "SpectreVulnerabilityGround"),
            ("AzmeriWanderingTemporalChainsGeofri", "SpectreTemporalChainsGround"),
        })
        {
            int effect = Skills.EffectRow(name);
            if (effect < 0 || Skills.MonsterSummon(effect, 1) is not { } summon
                || Monsters.Find(summon.Variety.ToString()) is not { Supported: true } variety) continue;
            int repeats = Skills.EffectStats(effect, 1).FirstOrDefault(stat => stat.Item1 == Stat.SkillRepeatCount).Item2;
            int count = (int)Math.Clamp((long)summon.Count * (1L + Math.Max(0, repeats)), 1, 200);
            // A new brood replaces the oldest of this parent's children once the native cast batch is full.
            int limit = summon.Limit > 0 ? summon.Limit : count;
            double lifetime = summon.Lifetime;
            if (effect == SpectreSpiderMortar)
            {
                limit = count * (1 + Skills.EffectStats(effect, 1).FirstOrDefault(stat => stat.Item1 == Stat.NumberOfAdditionalProjectiles).Item2);
                lifetime = 14; // Widow's Hatchling uses SpiderDisappear14sec.
            }
            SpectreChildPlans.Add(effect, new(family, variety.Id, count, limit, lifetime));
        }
    }

    static bool CanUseSpectreSummon(Player player, GolemState.Golem parent, GolemState.Ability ability,
        double distance, double now)
    {
        if (!SpectreChildPlans.TryGetValue(ability.Effect, out var plan)
            || !GolemReady(parent, ability, now) || distance > ability.Attack.Range) return false;
        return player.Summons.Fighters.Values.Count(child => child.Monster.SummonerId == parent.Id
            && child.Definition.Kind == plan.Family && !child.Monster.Dead && child.Monster.Life > 0) < plan.Limit;
    }

    static void QueueSpectreChildrenLocked(Player player, GolemState.Golem parent, int effect, (int X, int Y) at)
    {
        if (SpectreChildPlans.TryGetValue(effect, out var plan)
            && GolemCurrent(player, parent) && !parent.Monster.Dead && parent.Monster.Life > 0)
            PendingSpectreChildren.GetOrCreateValue(player).Enqueue(new(parent, plan,
                plan.Family == SpectreRayTotem ? parent.Monster.Walk.Position(AreaTime(player)) : at));
    }

    static Task SpectreChildrenTick(Player player)
    {
        if (!PendingSpectreChildren.TryGetValue(player, out var queue)) return Task.CompletedTask;
        SpectreChildSummon[] pending;
        using (ProjectileMutation(player, advance: false))
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || queue.Count == 0) return Task.CompletedTask;
            pending = [.. queue];
            queue.Clear();
        }
        return SummonSpectreChildren(player, pending);
    }

    static async Task SummonSpectreChildren(Player player, SpectreChildSummon[] pending)
    {
        foreach (var request in pending)
        {
            var (parent, plan, aim) = request;
            bool ParentCurrent() => GolemCurrent(player, parent) && !parent.Monster.Dead && parent.Monster.Life > 0;
            if (!ParentCurrent()) continue;
            bool curseGround = SpectreGroundHex(plan.Family) is not null;
            var definition = new SummonCatalog.Definition(parent.Definition.Id, plan.Family, plan.Variety, 0, 0,
                Follows: !curseGround && plan.Family != SpectreRayTotem, Targetable: !curseGround);
            for (int index = 0; index < Math.Min(plan.Count, plan.Limit); index++)
                if (await SummonFighterCore(player, parent.Source, definition, aim, restoredVariety: plan.Variety,
                    current: ParentCurrent, remaining: plan.Lifetime, triggered: true, spectreChild: request) == 0) break;
        }
    }

    static void TickSpectreRayTotem(Player player, GolemState.Golem totem, double now)
    {
        if (now >= player.Summons.Until.GetValueOrDefault(totem.Id)
            || !SpectreChildParents.TryGetValue(totem, out var parent)
            || parent.Abilities.FirstOrDefault(a => a.Effect == SpectreScorchingRay) is not { } beam) return;
        var origin = totem.Monster.Walk.Position(now);
        var caster = parent.Monster.Effects.Stats;
        double length = RayBaseLength * Math.Max(0, 1 + (caster.GetValueOrDefault(Stat.FireBeamLengthPlusPct)
            + beam.Stats.GetValueOrDefault(Stat.FireBeamLengthPlusPct)) / 100d);
        var state = SpectreRayCasts.GetOrCreateValue(totem);
        double rate = MonsterActionFactor(totem.Monster, now);
        var target = rate == 0 ? default : player.Area.MonstersNear(origin, length)
            .Where(pair => pair.Value is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, OwnerId: null, WorldHidden: false }
                && !ArenaHazards.Untargetable(player, pair.Value)
                && MinionHasClearShot(player, origin, pair.Value.Walk.Position(now), LivingCollision.Size(pair.Value)))
            .OrderBy(pair => pair.Key == state.Target ? 0 : 1)
            .ThenBy(pair => Dist(origin, pair.Value.Walk.Position(now))).FirstOrDefault();
        if (target.Value is null)
        {
            if (state.Target != 0)
                player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionEnded(totem.Id), null, totem.Id, totem.Monster, WorldId: totem.Id));
            state.Target = 0;
            return;
        }
        var aim = target.Value.Walk.Position(now);
        double interval = Math.Max(.03, beam.Attack.Seconds / rate);
        if (state.Target != target.Key)
        {
            if (!state.SkillShown)
            {
                var skills = GolemNativeSkills(player, parent.Monster.Level, [beam]);
                PublishedMinionSkillSignatures.Remove(totem);
                player.Minions.OutputQueue.Add(new(InstanceEntities.PlayerSkillsChange(totem.Id, skills, []), null,
                    totem.Id, totem.Monster, WorldId: totem.Id));
                state.SkillShown = true;
            }
            player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionStarted(totem.Id, origin.X, origin.Y, aim.X, aim.Y,
                beam.Skill, NextMonsterMoveSequence(player, totem.Monster), player.MonsterOrderFlags, targetObjectId: target.Key),
                null, totem.Id, totem.Monster, WorldId: totem.Id));
            if (state.Target == 0) state.PulseAt = now + interval;
            state.Target = target.Key;
        }
        if (now < state.PulseAt) return;
        state.PulseAt = now + interval;
        var own = new Dictionary<uint, int>(beam.Stats);
        // The older monster effect omits the UI's stack cap. It shares the Scorching Ray action's standard cap.
        own.TryAdd(Stat.DisplayMaxFireBeamStacks, 8);
        int activeTotems = Math.Max(1, player.Summons.Fighters.Values.Count(child => child.Monster.SummonerId == parent.Id
            && child.Definition.Kind == SpectreRayTotem && !child.Monster.Dead && child.Monster.Life > 0));
        var (_, parentMinionMore, _) = MinionHazardDamage(player, parent, now, 1, area: false);
        double minionMore = Math.Max(0, 1 + (long)activeTotems * own.GetValueOrDefault(Stat.TotemDamagePlusPctFinalPerActiveTotem) / 100d)
            * parentMinionMore * MapMinionDamageFactor(player) * DoedreSewers.MinionDamageFactor(player);
        PulseTotemScorchingRayLocked(player, totem.Id, origin, own, caster, aim, now, minionMore);
    }

    static bool SpectreChildStillOwned(Player player, GolemState.Golem fighter) =>
        !SpectreChildParents.TryGetValue(fighter, out var parent)
        || GolemCurrent(player, parent) && !parent.Monster.Dead && parent.Monster.Life > 0;
}
