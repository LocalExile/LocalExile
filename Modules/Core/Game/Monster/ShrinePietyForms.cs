using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static CampaignBossHelpers;

public static partial class Game
{
    internal const string ShrinePietyArea = "MapWorldsShrine";
    const int ShrinePiety = 2597, FireForm = 2505, IceForm = 2506;
    internal const int ShrinePietyIceShot = 2267;
    const string FormStatsKey = "shrine_piety_form";
    const string ModelPath = "Metadata/Monsters/Axis/Piety/Piety";
    static readonly RuleTable<SpawnedMonster, ShrineForms> ShrinePietyForms = new();

    sealed class ShrineForms
    {
        public bool Fire = true;
        public uint Portal;
        public double Contact, Ends, Next, SpeedFactor = 1;
        public MonsterAttack? Attack;
        public string? OriginalModel;
    }

    internal static bool ShrinePietyContinuation(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == ShrinePiety && effect is FireForm or IceForm or ShrinePietyIceShot;

    internal static MonsterAttack? ShrinePietyAttack(SpawnedMonster boss) =>
        ShrinePietyForms.TryGetValue(boss, out var state) ? state.Attack : null;

    static bool ShrinePietyStationary(SpawnedMonster boss) =>
        ShrinePietyForms.TryGetValue(boss, out var state) && state.Attack is not null && !state.Fire;

    internal static async Task TickShrinePiety(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || !IsMonsterRunner(player)) return;
        var found = player.Area.Monsters.FirstOrDefault(entry => entry.Value.Variety?.Row == ShrinePiety);
        if (found.Value is not { } boss) return;
        uint id = found.Key;
        var state = ShrinePietyForms.GetValue(boss, _ => new());
        if (!MonsterPresent(player, id, boss))
        {
            if (state.Portal != 0) await RetireMonsters(player, [state.Portal]);
            state.Portal = 0;
            return;
        }
        if (!boss.Aggro) return;
        double now = AreaTime(player);
        if (state.Attack is not null)
        {
            if (now < state.Ends) return;
            using (ProjectileMutation(player))
            {
                ResetOrders(boss, now);
                boss.Walk.SetSpeed(boss.Walk.Speed / state.SpeedFactor, now);
                boss.RemoveTemporaryStats(FormStatsKey);
                boss.RebuildStats();
                player.Area.Buffs.Clear(id, state.Fire ? (ushort)193 : (ushort)194, id);
                state.Attack = null;
                state.Fire = !state.Fire;
                state.Next = now + 8;
            }
            await PublishModel(player, id, boss, state.OriginalModel);
            return;
        }
        if (state.Portal != 0)
        {
            if (now < state.Contact) return;
            uint portal = state.Portal;
            state.Portal = 0;
            state.Next = now + 5;
            if (player.Area.Monsters.GetValueOrDefault(portal) is not { Dead: false, Life: > 0 } source) return;
            await EnterForm(player, id, boss, source.Walk.Position(now), portal, state, now);
            return;
        }
        if (state.Next == 0) state.Next = now + 7;
        if (now < state.Next || now < boss.BusyUntil || boss.ClientSwingAt is not null) return;
        if (boss.Kit.FirstOrDefault(entry => entry.Effect == (state.Fire ? FireForm : IceForm)) is not { } cast) return;
        var from = boss.Walk.Position(now);
        var marker = AreaPlacements(player).Of("Metadata/QuestObjects/Piety/PietyTransformMarker")
            .OrderBy(mark => Dist((mark.X, mark.Y), from)).FirstOrDefault();
        var target = marker is null ? RingSpot(player, from, state.Fire ? 0 : Math.PI, 12)
            : WalkableNear(player, (marker.X, marker.Y));
        uint portalId = await SpawnAdd(player, state.Fire ? PietyLunarisEncounter.FirePortal : PietyLunarisEncounter.IcePortal,
            boss.Level, target, id, ownedCurrent: () => MonsterPresent(player, id, boss));
        if (portalId == 0) { state.Next = now + 3; return; }
        var at = player.Area.Monsters.GetValueOrDefault(portalId)?.Walk.Position(now) ?? target;
        using (ProjectileMutation(player))
        {
            state.Portal = portalId;
            state.Contact = now + SkillsFor(player).CastTimeMs(cast.Effect) / 1000d;
            ResetOrders(boss, state.Contact);
            boss.Walk.Teleport(from.X, from.Y, now);
        }
        await SendWorldRecord(player, id, InstanceProtocol.ActionStartedNow(id, from.X, from.Y, at.X, at.Y,
            cast.Attack.SkillId, player.NextActionSequence(), player.MonsterOrderFlags, portalId),
            "[Shrine] Piety uses a transformation portal", () => MonsterPresent(player, id, boss));
    }

    static async Task EnterForm(Player player, uint id, SpawnedMonster boss, (int X, int Y) at,
        uint portal, ShrineForms state, double now)
    {
        await RetireMonsters(player, [portal]);
        var stats = GolemData.Skill(SkillsFor(player), state.Fire ? FireForm : IceForm, boss.Level).Stats;
        if (boss.Kit.FirstOrDefault(entry => entry.Effect == (state.Fire ? 406 : ShrinePietyIceShot)) is not { } skill
            || !MonsterPresent(player, id, boss)) return;
        double duration = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        if (duration <= 0) return;
        var attack = skill.Attack;
        int conversion = stats.GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToFire);
        if (conversion > 0)
            attack = attack with { Damage = attack.Damage.Convert(new DamageConversion()
                .AddSkill(DamageType.Physical, DamageType.Fire, conversion)).Round() };
        using (ProjectileMutation(player))
        {
            state.OriginalModel = player.Instance.World.MonsterOrigins.GetValueOrDefault(id)?.Object.AnimatedObject;
            state.SpeedFactor = Math.Max(.01, 1 + stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct) / 100d);
            state.Attack = attack;
            state.Ends = now + duration;
            ResetOrders(boss, now);
            boss.Walk.Teleport(at.X, at.Y, now);
            boss.Walk.SetSpeed(boss.Walk.Speed * state.SpeedFactor, now);
            boss.SetTemporaryStats(FormStatsKey, new Dictionary<uint, int>
            {
                [Stat.AttackSpeedPlusPct] = stats.GetValueOrDefault(Stat.AttackSpeedPlusPct),
            });
            boss.RebuildStats();
            boss.Attack = attack;
        }
        await PublishModel(player, id, boss, ModelPath + (state.Fire ? "_fire.ao" : "_ice.ao"));
        using (ProjectileMutation(player))
        {
            if (MonsterPresent(player, id, boss))
                player.Area.Buffs.Set(id, new(state.Fire ? (ushort)193 : (ushort)194, id, U68: Buff.Seconds(duration)));
        }
    }

    static void ResetOrders(SpawnedMonster boss, double ready)
    {
        boss.ActionGeneration++;
        boss.ClientSwingAt = null;
        boss.BusyUntil = ready;
        boss.LastTarget = null;
    }

    static async Task PublishModel(Player player, uint id, SpawnedMonster boss, string? model)
    {
        if (!player.Instance.World.MonsterOrigins.ContainsKey(id)) return;
        await SetWorldHidden(player, id, boss, true);
        Task reveal;
        using (ProjectileMutation(player))
        {
            if (!MonsterPresent(player, id, boss) || !player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin)) return;
            player.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { AnimatedObject = model } };
            reveal = SetWorldHidden(player, id, boss, false);
        }
        await reveal;
    }
}
