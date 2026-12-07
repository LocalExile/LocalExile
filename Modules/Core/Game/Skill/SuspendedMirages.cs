using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const string SuspendedMirageEffect = "SuspendInTime";

    sealed record SuspendedMirage(uint Actor, ushort Skill, SupportedGem Source, (int X, int Y) From,
        (int X, int Y) Aim, uint Target);

    sealed class SuspendedMirageGroup(ProjectileSession session)
    {
        public ProjectileSession Session { get; } = session;
        public List<SuspendedMirage> Mirages { get; } = [];
    }

    static readonly RuleTable<Player, SuspendedMirageGroup> SuspendedMirages = new();

    internal static bool CanSuspendSpell(SkillCatalog skills, int effect) => effect >= 0 && skills.IsSpell(effect)
        && !skills.IsAttack(effect) && !skills.IsVaal(effect) && !skills.IsChannelled(effect)
        && !skills.IsInstant(effect) && !skills.HasType(effect, "Minion");

    static void ScheduleSuspendedMirage(Player player, ushort skill, int effect, (int X, int Y) aim,
        uint target, int castMs, double started, Func<bool> current)
    {
        var skills = SkillsFor(player);
        if (!CanSuspendSpell(skills, effect) || IsTotemSkill(player, skill)) return;
        var stats = CharacterPlayerStats(player);
        if (stats.GetValueOrDefault(Stat.CreateSandMirageOnContactForDamagingNonChannelSpells) <= 0) return;
        var source = SupportedSkill(player, skill);
        string? payload = skills.EffectId(effect);
        if (PlacedKind(source) != (false, false) || !TriggerPayloadAvailable(player, source)
            || !(UsesProjectileRuntime(effect) || SpatialSpellEffect(payload) || TimedAreaSpellEffect(payload)
                || PlacedArcPayload(payload) || IsStormCall(payload) || IsFallingStorm(player, effect) || TriggerAreaSpell(player, source))
            || payload != FlameWallEffect && !SkillHitPlan.ForSkill(skills, effect, source.Level, source.Quality).CanHit) return;
        int mirageEffect = skills.EffectRow(SuspendedMirageEffect);
        if (mirageEffect < 0) return;
        const int grantedLevel = 20;
        var native = skills.EffectStats(mirageEffect, grantedLevel).ToDictionary(stat => stat.Item1, stat => stat.Item2);
        double duration = native.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000.0;
        double damageMore = Math.Max(0, 1 + native.GetValueOrDefault(Stat.SandMirageTriggeredSkillDamagePlusPctFinal) / 100.0);
        int cap = Math.Max(1, stats.GetValueOrDefault(Stat.MaximumActiveSandMirageCount, 3));
        if (duration <= 0) return;
        var session = ProjectilesFor(player);
        double contact = started + castMs / 1000.0 * Animations.SpellAreaRelease(skills.ClassFor(player.Character.ClassRow).AnimatedObject);
        session.ScheduleContact(ProjectileRuntime.Time(contact), current, () =>
        {
            var from = player.Walk.Position(ProjectileWorldTime(player));
            session.Enqueue(() => CreateSuspendedMirage(player, session, skill, source, from, aim, target, duration, cap, damageMore));
        });
    }

    static async Task CreateSuspendedMirage(Player player, ProjectileSession session, ushort skill, SupportedGem source,
        (int X, int Y) from, (int X, int Y) aim, uint target, double duration, int cap, double damageMore)
    {
        bool Active() => session.Active && !player.Closed && !player.LeavingArea && player.PlayerLife > 0
            && CharacterPlayerStats(player).GetValueOrDefault(Stat.CreateSandMirageOnContactForDamagingNonChannelSpells) > 0;
        if (!Active() || MirageWarriorVariety(player) is not { Supported: true } variety) return;
        if (!SuspendedMirages.TryGetValue(player, out var group) || !ReferenceEquals(group.Session, session))
        {
            group = new(session);
            SuspendedMirages.AddOrUpdate(player, group);
        }
        var area = player.Area;
        var looks = Looks(player, ItemsOf(player));
        uint id = await SpawnMonster(player, variety, (byte)Math.Clamp(player.Pools.Level, 1, 100), MonsterRarity.Normal,
            from.X, from.Y, name: "Suspended Mirage", friendly: true, log: false, scripted: true, nonBlocking: true,
            placement: MonsterPlacement.Established, ownedLooks: looks, extraStats: [(Stat.HideMiniLifeBar, 1)],
            ownedSkills: BuildMirageWarriorSkill(player, skill, source) is { } skillView ? [skillView] : [],
            ownedCurrent: Active, owned: (actorId, actor) =>
            {
                actor.NoRewards = true;
                actor.EntranceGrace = true;
                actor.Attack = null;
                var mirage = new SuspendedMirage(actorId, skill, source, from, aim, target);
                group.Mirages.Add(mirage);
                if (group.Mirages.Count >= cap)
                {
                    var release = group.Mirages.ToArray();
                    group.Mirages.Clear();
                    session.Enqueue(async () =>
                    {
                        using (ProjectileMutation(player, advance: false))
                            foreach (var image in release)
                                if (Active() && SameTriggerSource(image.Source, SupportedSkill(player, image.Skill)))
                                    PrepareTriggeredPayload(player, session, image.Skill, image.Aim, Active,
                                        brandOrigin: image.From, triggerTarget: image.Target, payloadDamageMore: damageMore)?.Invoke();
                        foreach (var image in release) await RemoveSuspendedMirage(player, area, image.Actor);
                    });
                }
                else session.ScheduleContact(session.Runtime.Now + ProjectileRuntime.Time(duration), () => true, () =>
                {
                    if (group.Mirages.Remove(mirage)) session.Enqueue(() => RemoveSuspendedMirage(player, area, actorId));
                });
            });
        if (id != 0 && player.Area.Monsters.ContainsKey(id))
            await SendWorldRecord(player, id, MirageWarriorDisplay(id), $"0x01c1 suspended mirage 0x{id:x}", still: Active);
    }

    static async Task RemoveSuspendedMirage(Player player, GameArea area, uint actor)
    {
        if (!ReferenceEquals(player.Area, area)) return;
        bool removed;
        using (ProjectileMutation(player, advance: false)) removed = player.Area.Monsters.Remove(actor);
        if (removed) await SendWorldRemoval(player, actor, $"0x02bd suspended mirage 0x{actor:x}");
    }

    static void RetireSuspendedMirages(Player player)
    {
        if (!SuspendedMirages.TryGetValue(player, out var group)) return;
        foreach (var image in group.Mirages)
        {
            player.Area.Monsters.Remove(image.Actor);
            player.RetiredCombatObjects.Add(image.Actor);
        }
        group.Mirages.Clear();
        SuspendedMirages.Remove(player);
    }
}
