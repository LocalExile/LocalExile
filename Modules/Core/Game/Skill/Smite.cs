using System.Net.Sockets;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenarySmite = 9633;

    static async Task MercenarySmiteContact(Player player, uint id, SpawnedMonster source, MonsterAttack attack,
        int action, ushort sequence)
    {
        var area = player.Area;
        var peers = AreaPlayers(player).Where(peer => !peer.Paused && peer.Connection.PlayerSent).ToArray();
        var stats = GolemData.Skill(SkillsFor(player), MercenarySmite, source.Level).Stats;
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        int addedMin = Math.Max(0, Get(Stat.MinimumAddedLightningDamageFromSkill));
        int addedMax = Math.Max(addedMin, Get(Stat.MaximumAddedLightningDamageFromSkill));
        var addedLightning = addedMax > 0 || addedMin > 0
            ? source.Mods.Effects.Hit(DamagePacket.Of(DamageType.Lightning, addedMin, addedMax), source.Level) : DamagePacket.Empty;
        DamagePacket WithAddedLightning(DamagePacket packet)
        {
            if (addedLightning.IsZero) return packet;
            foreach (var (type, range) in addedLightning.Components) packet = packet.Add(type, range);
            return packet;
        }
        var melee = attack with
        {
            Range = (source.Variety?.AttackRange ?? 0) + Get(Stat.MeleeWeaponRangePlus),
            Damage = WithAddedLightning(attack.Damage),
        };
        bool hitLanded = false;
        var lightning = attack with
        {
            Damage = WithAddedLightning(attack.Damage).Scale(DamageFactor(Get(Stat.ActiveSkillAreaDamagePlusPctFinal))),
            AreaHitConfirmed = () => hitLanded = true,
        };
        double lightningRange = Math.Max(1, Get(Stat.SmiteLightningTargetRange));
        double radius = SkillArea.Radius(Get(Stat.ActiveSkillBaseAreaOfEffectRadius), Get, spell: false)
            * source.Effects.AreaScaleFactor;
        (int X, int Y)? centre = null;
        HashSet<uint>? targets = null;
        MonsterHitOutcome? direct = null;
        MeleeSplashStrike? splash = null;
        bool sent = false;
        try
        {
            sent = await SendMonsterAction(player, id, source, action, () =>
            {
                double now = Math.Max(ProjectileWorldTime(player), AreaTime(player));
                if (!ReferenceEquals(player.Area, area) || MonsterActionFactor(source, now) == 0) return null;
                var from = source.Walk.Position(now);
                var aim = player.Walk.Position(now);
                var candidates = MercenaryCombatTargets(peers, area, source, now).ToArray();
                var selected = candidates.Where(target => Dist(from, target.Position) <= lightningRange
                    && MeleeArcSight(player, from, target.Position))
                    .OrderBy(target => target.Id == player.Id ? 0 : 1)
                    .ThenBy(target => Dist(aim, target.Position)).ThenBy(target => target.Id).FirstOrDefault();
                if (selected.Id != 0)
                {
                    centre = selected.Position;
                    targets = candidates.Select(target => target.Id).ToHashSet();
                }
                if (player.PlayerLife > 0 && !InGracePeriod(player) && Dist(from, aim) <= melee.Range + 2)
                {
                    direct = CommitMonsterMeleeContact(player, id, source, melee, now, aim, aim, sequence, out splash);
                    if (direct is { Blocked: false }) hitLanded = true;
                }
                return direct?.HitPacket;
            });
            if (sent && direct is not null)
            {
                await PresentMonsterHit(player, id, direct);
                MapEssences.MiseryOnAttack(player, source, player);
            }
            if (centre is { } at && targets is not null)
            {
                var struck = new HashSet<uint>();
                if (direct is not null) struck.Add(player.Id);
                foreach (var peer in peers)
                    await MonsterPeerAreaHit(peer, area, id, source, lightning, at, radius, sequence, hitOnce: struck,
                        current: () => MonsterAreaAlive(area, id, source)
                            && !MonsterDamageSuppressed(source, AreaTime(peer)),
                        targets: targets);
            }
        }
        finally
        {
            // After the lightning: thorns answering the splash can kill the attacker, which would drop the lightning.
            if (direct is not null) await MonsterMeleeSplash(player, splash);
        }
        if (hitLanded) StartMercenarySmiteAuraLocked(player, id, source);
    }

    static void StartMercenarySmiteAuraLocked(Player player, uint id, SpawnedMonster source)
    {
        var stats = GolemData.Skill(SkillsFor(player), MercenarySmite, source.Level).Stats;
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        double seconds = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration),
            key => source.Effects[key], Get, SkillDurationModifiers.Kinds.Buff);
        if (seconds <= 0) return;
        int min = Math.Max(0, Get(Stat.MinimumAddedLightningDamageFromSkill));
        int max = Math.Max(min, Get(Stat.MaximumAddedLightningDamageFromSkill));
        int shock = Math.Max(0, Get(Stat.BaseChanceToShockPctFromSkill));
        var auraStats = new Dictionary<uint, int>
        {
            [Stat.AttackMinimumAddedLightningDamage] = min,
            [Stat.AttackMaximumAddedLightningDamage] = max,
            [Stat.SpellMinimumAddedLightningDamage] = min,
            [Stat.SpellMaximumAddedLightningDamage] = max,
            [Stat.BaseChanceToShockPct] = shock,
        };
        int AuraRadius(uint stat) => ActorScale.Saturate((long)Get(stat) + source.Effects[stat]);
        double radius = SkillArea.Radius(Get(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius), AuraRadius, spell: false);
        var centre = source.Walk.Position(AreaTime(player));
        if (MonsterPresent(player, id, source))
            SetMonsterTemporaryStats(player, id, source, "mercenary_smite_aura", auraStats,
                visualBuffRow: SmiteBuffRow, buffDurationSeconds: seconds);
        foreach (var (allyId, ally) in player.Area.Monsters.ToArray())
        {
            if (allyId == id || !MercenaryAllyInParty(source, id, ally, allyId)
                || Dist(centre, ally.Walk.Position(AreaTime(player))) > radius) continue;
            SetMonsterTemporaryStats(player, allyId, ally, "mercenary_smite_aura", auraStats,
                visualBuffRow: SmiteBuffRow, buffDurationSeconds: seconds);
        }
    }

    internal static bool IsSmite(int effect) => Skills.EffectId(effect) is "Smite" or "SmiteAltX" or "VaalSmite";

    const string SmiteStrikeArt = "Metadata/Effects/Spells/smite/impact/impact.ao";

    // The strike the server draws at each centre, in the worn skin (MiscAnimatedArtVariations by skill_art_variation;
    // SkillArtVariations smite: Default, Valkyrie, Unholy, Annihilation): smite_lightning, scaled to the area, and the
    // Valkyrie's spear (smite_unscaled_lightning), drawn at its own size.
    static (string Strike, string? Spear) SmiteArt(int variation) =>
        (variation == 0 ? SmiteStrikeArt : Art.Animated("smite_lightning", variation) ?? SmiteStrikeArt,
         variation == 0 ? null : Art.Animated("smite_unscaled_lightning", variation));

    static Task ScheduleSmite(Player player,
        ushort id, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) from, (int X, int Y) aim, uint target, int recovery,
        CooldownUseTicket? ticket, SkillCriticalRoll critical, ushort sequence, double? swingAt, bool cryExerted = false, int ancestralTargets = 0, int? rallyingDamage = null,
        TraumaUse? traumaUse = null, double useDamageMore = 1)
    {
        var session = ProjectilesFor(player);
        session.Advance();
        double acceptedAt = swingAt ?? ProjectileWorldTime(player);
        double duration = SupportedAttackSeconds(player, id, sequence);
        double contact = GemAttackContactDelay(player, gem.Effect, duration, out _, out _);
        int action = player.ActionCount;
        var source = SupportedSkill(player, id);
        int repeats = SkillsFor(player).IsVaal(gem.Effect) ? 0 : MeleeAttackRepeats(player, id);
        var repeatTargets = CaptureMeleeRepeatTargets(player, id, source, repeats, sequence, target, aim);
        RuthlessUse ruthless = CaptureRuthlessUse(player, id, n => GolemStat(source.Stats, n));
        for (int repeat = 0; repeat <= repeats; repeat++)
        {
            int index = repeat;
            double start = acceptedAt + repeat * duration;
            bool Valid() => session.Active && player.ActionInterruptionGeneration == recovery && PlayerStateAllowsAction(player)
                && (index == 0 || player.ActionCount == action) && (ticket?.Current(player) ?? true)
                && SameTriggerSource(source, SupportedSkill(player, id));
            ScheduleMeleeRepeatTarget(session, repeatTargets, index, start, Valid);
            session.Runtime.Schedule(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(start + contact)), () =>
            {
                if (!Valid()) return;
                var hit = index > 0 && repeatTargets is not null
                    ? repeatTargets.Select(index, ProjectileWorldTime(player)) : new(target, aim);
                ReleaseSmite(player, session, id, gem, from, hit.At, hit.Target,
                    critical, sequence, index, ruthless, cryExerted, ancestralTargets, rallyingDamage, traumaUse, useDamageMore);
            });
        }
        return Task.CompletedTask;
    }

    internal static void ReleaseSmite(Player player,
        ProjectileSession session, ushort id, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) from, (int X, int Y) aim, uint target, SkillCriticalRoll critical, ushort sequence,
        int repeat, RuthlessUse ruthless, bool cryExerted = false, int ancestralTargets = 0, int? rallyingDamage = null,
        TraumaUse? traumaUse = null, double useDamageMore = 1, RetainedAreaAttack? proxy = null)
    {
        var skill = proxy?.Gem ?? SupportedSkill(player, id);
        bool vaal = SkillsFor(player).IsVaal(gem.Effect);
        var weapon = HandWeapon(player, AttackHandFor(player, id, sequence));
        int strikeReach = MeleeSkillReach(player, weapon, gem.Effect, skill.Stats);
        double now = ProjectileWorldTime(player);
        int range = Math.Max(1, GolemStat(skill.Stats, Stat.SmiteLightningTargetRange));
        var stats = CharacterPlayerStats(player);
        long count = Math.Max(1, GolemStat(skill.Stats, Stat.BaseSmiteNumberOfTargets));
        if (!vaal) count += GolemStat(stats, Stat.BaseSmiteNumberOfTargets);
        int chance = GolemStat(skill.Stats, Stat.SmiteChanceForLightingToStrikeExtraTargetPct);
        if (GameServer.Core.World.RandomRolls.Chance(chance, 100, AreaRng(player))) count++;
        var centres = player.Area.Monsters.Where(p => p.Value.Hostile && !p.Value.Dead && p.Value.Life > 0 && p.Value.OwnerId is null)
            .Select(p => (Id: p.Key, At: p.Value.Walk.Position(now)))
            .Where(p => Dist(from, p.At) <= range)
            .OrderBy(p => p.Id == target ? 0 : 1).ThenBy(p => Dist(p.At, aim)).ThenBy(p => p.Id)
            .Take((int)Math.Clamp(count, 1, 100)).Select(p => p.At).ToList();
        // A ground use still draws the strike; hitting empty ground grants no aura.
        if (centres.Count == 0)
        {
            double distance = Dist(from, aim), factor = distance > range ? range / distance : 1;
            centres.Add(((int)Math.Round(from.X + (aim.X - from.X) * factor),
                (int)Math.Round(from.Y + (aim.Y - from.Y) * factor)));
        }
        bool hit = false;
        var once = vaal ? null : new HashSet<uint>();
        double areaMore = Math.Max(0, 1 + GolemStat(skill.Stats, Stat.ActiveSkillAreaDamagePlusPctFinal) / 100d);
        void Hit((int X, int Y) at, uint? single = null, (int X, int Y)? origin = null)
        {
            var task = AreaSkillHitForUse(ruthless, player, id, gem, origin ?? from, at,
                immediate: true, sequence: sequence, criticalRoll: critical, targetId: single ?? 0,
                radiusOverride: single is null ? SkillRadius(player, skill.Stats, false, gem.Effect)
                    : strikeReach + Math.Max(4, player.Area.Monsters.GetValueOrDefault(single.Value)?.StopRange ?? 0),
                damageMore: MeleeRepeatDamageMore(player, id, repeat) * (single is null ? areaMore : 1), singleStrikeTarget: single,
                once: once, onHit: victim => { hit = true; once?.Add(victim); }, scheduledSession: session, repeat: repeat, cryExerted: cryExerted,
                allowMeleeSplash: single is not null, ancestralTargets: ancestralTargets, rallyingDamage: rallyingDamage, traumaUse: traumaUse,
                retainedAttack: proxy, hitAndAilmentMore: useDamageMore);
            if (!task.IsCompleted) throw new InvalidOperationException("Scheduled Smite contact must not yield.");
            task.GetAwaiter().GetResult();
        }
        uint primary = LightningStrikeTarget(player, from, aim, target, now, contactReach: strikeReach);
        if (primary != 0 && player.Area.Monsters.TryGetValue(primary, out var enemy)) Hit(enemy.Walk.Position(now), primary);
        bool primaryHit = hit;
        var (spirits, echo, _) = StrikeExtrasLocked(player, id, gem.Effect, skill.Stats, from, aim, sequence, primary, now,
            exertedTargets: ancestralTargets, recordLocation: repeat == 0);
        if (echo is { } previous)
        {
            uint oldTarget = LightningStrikeTarget(player, previous.Player, previous.Centre, 0, now, contactReach: strikeReach);
            if (oldTarget != 0 && oldTarget != primary && player.Area.Monsters.TryGetValue(oldTarget, out var oldEnemy))
            {
                var at = oldEnemy.Walk.Position(now);
                Hit(at, oldTarget, previous.Player);
                if (!centres.Contains(at)) centres.Add(at);
            }
        }
        var beforeSpirits = !primaryHit && spirits.Count > 0 ? once?.ToHashSet() : null;
        if (spirits.Count > 0)
        {
            foreach (uint extra in spirits)
                if (player.Area.Monsters.TryGetValue(extra, out var monster))
                {
                    var at = monster.Walk.Position(now);
                    Hit(at, extra);
                    if (!centres.Contains(at)) centres.Add(at);
                }
        }
        if (!primaryHit && spirits.Count > 0 && once is not null)
            once.ExceptWith(spirits.Where(id => !beforeSpirits!.Contains(id)));
        int radius = SkillRadius(player, skill.Stats, false, gem.Effect);
        var (strike, spear) = SmiteArt(SkillArtVariation(player, gem.Gem));
        foreach (var at in centres)
        {
            session.Enqueue(() => PresentMeleeImpact(player, strike, from, at, Math.Max(.1f, radius / 15f)));
            if (spear is not null) session.Enqueue(() => PresentMeleeImpact(player, spear, from, at));
            Hit(at);
        }
        if (!hit || proxy is not null) return;
        double seconds = TemporaryAuraSeconds(GolemStat(skill.Stats, Stat.BaseSkillEffectDuration), stats, skill.Stats, vaal);
        if (seconds <= 0) return;
        // Normal and Vaal Smite grant one family of buff: keep the stronger live version.
        var state = TemporaryAuraStates.GetOrCreateValue(player);
        if (!vaal && state.Active.Values.Any(a => a.Aura.EffectId == "Smite" && a.Until > now
            && SkillsFor(player).IsVaal(a.Aura.Effect))) return;
        // A repeat still renews the buff and its duration. Only the same live source and effect
        // may omit the forced skill-list resend when the client already has the current records.
        var before = state.Active.GetValueOrDefault(id);
        bool wasCurrent = before is not null && before.Until > now && !before.Blessing && !state.StatsPending
            && !player.AuraStatsDirty && ReferenceEquals(player.Auras.GetValueOrDefault(id), before.Aura)
            && SameTriggerSource(before.Source, skill);
        var aura = StartTemporaryAuraLocked(player, id, "Smite", SmiteBuffRow, seconds, blessing: false);
        bool renewed = wasCurrent && SameAuraEffect(before!.Aura, aura);
        session.Enqueue(async () =>
        {
            await SendOwnAuraChanges(player);
            await SendCharacterStats(player, PlayerStatChange.Auras, renewedAura: renewed);
        });
    }
}
