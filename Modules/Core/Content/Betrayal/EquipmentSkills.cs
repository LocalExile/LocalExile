using GameServer.Core.Protocol.Instance;
using static GameServer.Modules.Betrayal.BetrayalTables;
using GearCast = GameServer.Modules.Betrayal.BetrayalRun.GearCast;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    // Run the upgrade's daemon on its wearer. Only the area's monster runner advances it, on the same
    // clock as the fight. Use the skill's cast delay and cooldown. Search and gaze radii are estimates.
    internal static GearCast[] GearCasts(Upgrade[] upgrades, SkillCatalog catalog, double now)
    {
        // Corpse skills acquire their target first. Their wind-up runs between acquisition
        // and impact below, so do not add a second cast time before the first search.
        double First(int effect) => catalog.EffectId(effect) is "BetrayalModUpgradeVinesExplode"
            or "MonsterDetonateDeadBetrayalUpgrade" or "BetrayalModUpgradeDevour"
            ? now : now + catalog.CastTimeMs(effect) / 1000d;
        return [.. upgrades.Select(u => u.Skill).OfType<int>().Select(effect => new GearCast(effect, First(effect), []))];
    }

    // Translate the character-style stats on these attachments to the monster combat readers.
    internal static MonsterModEffects GearEffects(Upgrade[] upgrades, Random rng)
    {
        var effects = MonsterModRolls.SpeciesEffects(upgrades.Where(u => u.Skill == null)
            .SelectMany(u => u.Mods).ToArray(), rng);
        if (effects[Stat.GlobalMaimOnHit] != 0) effects = effects.Plus(Stat.MaimOnHitPct, 100);
        if (effects[Stat.BaseAvoidChillPct] is int avoidance and > 0)
            effects = effects.Plus(Stat.AvoidAllElementalStatusPct, avoidance)
                .Plus(Stat.BaseAvoidIgnitePct, -effects[Stat.BaseAvoidIgnitePct])
                .Plus(Stat.AvoidBleedPct, effects[Stat.BaseAvoidBleedPct])
                .Plus(Stat.AvoidPoisonPct, effects[Stat.BaseAvoidPoisonPct]);
        return effects.Plus(Stat.MonsterBaseBlockPct, effects[Stat.AdditionalBlockPct]);
    }

    static async Task Retire(Player player, BetrayalRun run, GearCast cast)
    {
        foreach (uint id in cast.Summons)
        {
            using (ProjectileMutation(player))
            {
                if (!player.Area.Monsters.TryGetValue(id, out var child) || child.SummonerId != run.Member
                    || child.Dead || !player.Area.Monsters.Remove(id)) continue;
                player.Area.MonstersVersion++;
                child.Dead = true;
                child.Life = 0;
                child.ActionGeneration++;
                player.Instance.World.MonsterOrigins.TryRemove(id, out _);
            }
            await SendWorldRemoval(player, id, "Betrayal equipment summon expired");
        }
    }

    static async Task DismissGear(Player player, BetrayalRun run)
    {
        foreach (var cast in run.Casts) await Retire(player, run, cast);
        run.Casts = [];
    }

    async Task AdvanceGear(Player player, Live live, SpawnedMonster body)
    {
        var run = live.Run;
        double now = AreaTime(player);
        for (int i = 0; i < run.Casts.Length; i++)
        {
            var cast = run.Casts[i];
            if (cast.Ready > now || body.Dead || body.Life == 0 || body.ScriptHeld) continue;
            run.Casts[i] = await CastGear(player, run, body, cast, now);
            Persist(player, live);
        }
    }

    // As for SummonPetrificationStatue, a target can break the gaze by stepping out before the third pulse.
    internal static bool InGaze((int X, int Y) origin, (int X, int Y) aim, (int X, int Y) target)
    {
        double distance = Distance(origin, target);
        if (distance > PetrificationStatueRange) return false;
        double dot = (double)(target.X - origin.X) * (aim.X - origin.X) + (double)(target.Y - origin.Y) * (aim.Y - origin.Y);
        return distance <= 2 || dot >= .35 * distance * Distance(origin, aim);
    }

    static readonly Dictionary<uint, int> Petrified = new()
    {
        [Stat.IsPetrified] = 1, [Stat.ActionSpeedMinusPct] = 100,
    };

    static Task Devour(Player player, uint id, SpawnedMonster body, int amount)
    {
        // Only the wearer heals. Never revive it or heal through the kneel gate if a hit won the race.
        uint life;
        using (ProjectileMutation(player))
        {
            if (body.Dead || body.Life == 0 || body.ScriptHeld || body.LifePhases?.Active == true
                || amount <= 0 || body.Life >= body.MaxLife) return Task.CompletedTask;
            life = body.Life = (uint)Math.Min(body.MaxLife, body.Life + (long)amount);
        }
        return SendWorldRecord(player, id, InstanceProtocol.LifeUpdate(id, life), "Betrayal devour",
            still: () => !body.Dead && body.Life == life);
    }

    static async Task<GearCast> CastGear(Player player, BetrayalRun run, SpawnedMonster body, GearCast cast, double now)
    {
        var catalog = SkillsFor(player);
        int effect = cast.Effect;
        int level = catalog.MaxLevelAt(effect, run.Level);
        double cooldown = Math.Max(1, catalog.CooldownMs(effect, level) / 1000.0);
        var next = new GearCast(effect, now + cooldown, []);
        var here = body.Walk.Position(now);
        var skill = catalog.EffectId(effect);
        var instance = player.Instance;
        int Value(uint key) => catalog.EffectStats(effect, level).FirstOrDefault(s => s.Item1 == key).Item2;
        bool Near(Player c, (int X, int Y) at, double radius) => c.Instance == instance && c.PlayerLife > 0
            && !InGracePeriod(c) && Distance(c.Walk.Position(now), at) <= radius;
        bool Floor(int x, int y) => (uint)x < player.Layout.GridW && (uint)y < player.Layout.GridH
            && player.Layout.WalkableFor(x, y, 0) && !player.Barrier.Contains((x, y));
        if (catalog.MonsterSummon(effect, level) is { } summon && Monsters.Find(summon.Variety) is { Supported: true } minion)
        {
            bool relic = skill == "BetrayalModSummonUnholyRelic";
            if (relic && cast.Summons.Length != 0)
                return await AdvanceRelics(player, run, minion, cast, now);
            // A living sentinel occupies its slot.
            var ids = cast.Summons.Where(id => player.Area.Monsters.GetValueOrDefault(id) is { Dead: false } m
                && m.SummonerId == run.Member).ToList();
            double radius = summon.Count > 1 && summon.PlacementRadiusPercent is int pct ? 20 * (1 + pct / 100d) : 8;
            double start = summon.Count > 1 ? AreaRng(player).NextDouble() * Math.Tau : 0;
            for (int i = ids.Count; i < summon.Count; i++)
            {
                double angle = start + Math.Tau * i / summon.Count;
                var target = (here.X + (int)Math.Round(Math.Cos(angle) * radius), here.Y + (int)Math.Round(Math.Sin(angle) * radius));
                var at = BetrayalPlan.Snap(Floor, target, 6) ?? here;
                uint id = await SpawnMonster(player, minion, run.Level, MonsterRarity.Normal, at.X, at.Y,
                    scripted: relic, nonBlocking: relic, extraMods: relic ? RelicMods : null,
                    placement: relic ? MonsterPlacement.Established : MonsterPlacement.Proposed,
                    extraKit: relic ? null : BossKits.SummonKit(player, minion, run.Level), owned: (_, m) =>
                    {
                        m.SummonerId = run.Member;
                        m.NoRewards = true;
                        m.ExcludedFromRemaining = true;
                        m.Aggro = true;
                    });
                if (id == 0) continue;
                ids.Add(id);
                if (relic) await PlayEmerge(player, id, minion);
            }
            if (relic && ids.Count != 0)
                return new(effect, now + Emerges.Seconds(minion), [.. ids], Expires: now + cooldown);
            return next with { Summons = [.. ids] };
        }

        if (skill == "BetrayalUpgradeModPetrificationStatue")
        {
            double duration = Value(Stat.BaseSkillEffectDuration) / 1000.0;
            if (cast.Pending)
            {
                if (now >= cast.Expires || cast.Summons.Length == 0
                    || player.Area.Monsters.GetValueOrDefault(cast.Summons[0]) is not { Dead: false } active
                    || active.SummonerId != run.Member)
                {
                    await Retire(player, run, cast);
                    return next with { Ready = now + Math.Max(1, cooldown - duration) };
                }
                var origin = active.Walk.Position(now);
                var gaze = new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = Value(Stat.PetrificationStatueTargetActionSpeedMinusPct) };
                var pulses = new Dictionary<uint, int>();
                foreach (var c in Clients(player))
                {
                    if (!Near(c, origin, PetrificationStatueRange) || !InGaze(origin, (cast.X, cast.Y), c.Walk.Position(now))
                        || c.Immune || CharacterPlayerStats(c).GetValueOrDefault(Stat.ImmuneToPetrification) > 0
                        || HasPlayerDebuff(c, PetrificationStatuePetrifiedBuffRow)) continue;
                    int count = 1 + (cast.Gaze?.GetValueOrDefault(c.Id) ?? 0);
                    if (count >= 3)
                        await AddPlayerDebuff(c, PetrificationStatuePetrifiedBuffRow, cast.Summons[0], Petrified,
                            Value(Stat.PetrificationStatuePertrifyDurationMs) / 1000d);
                    else
                    {
                        pulses[c.Id] = count;
                        await AddPlayerDebuff(c, PetrificationStatueGazeBuffRow, cast.Summons[0], gaze, .65);
                    }
                }
                return cast with { Ready = Math.Min(cast.Expires, now + .5), Gaze = pulses };
            }
            if (Monsters.Find("Metadata/Monsters/Statue/PetrificationStatue") is not { Supported: true } statue) return next;
            var at = BetrayalPlan.Snap(Floor, (here.X + 6, here.Y), 6) ?? here;
            if (Clients(player).Where(c => Near(c, at, PetrificationStatueRange))
                .MinBy(c => Distance(c.Walk.Position(now), at)) is not { } victim) return next with { Ready = now + .5 };
            var aim = victim.Walk.Position(now);
            if (at == aim) aim = (at.X + 1, at.Y);
            uint id = await SpawnMonster(player, statue, run.Level, MonsterRarity.Normal, at.X, at.Y,
                scripted: true, nonBlocking: true, rotation: MathF.Atan2(aim.X - at.X, at.Y - aim.Y),
                placement: MonsterPlacement.Established, ownedMaximumLife: 1, owned: (_, m) =>
                {
                    m.SummonerId = run.Member;
                    m.NoRewards = true;
                    m.ExcludedFromRemaining = true;
                    m.DamageImmune = true;
                });
            if (id == 0) return next;
            double firstPulse = .5;
            // PetrificationStatue.ot grants EmptyActionSpellPetrificationStatue on the
            // actor. The SpellBuff clip's start event is the first visible gaze.
            if (catalog.MonsterContactPool(statue.Id, "SpellBuff")?.FirstOrDefault() is { } gazeClip)
            {
                if (gazeClip.Events.FirstOrDefault(e => e.Name == "start") is { } start)
                    firstPulse = start.Ms / 1000d;
                await SendWorldRecord(player, id, InstanceProtocol.AnimationUpdate(id, 0, gazeClip.Index),
                    $"0x01b2 Betrayal petrification gaze 0x{id:x}");
            }
            return new(effect, now + firstPulse, [id], true, aim.X, aim.Y, now + duration);
        }

        double delay = catalog.CastTimeMs(effect) / 1000d;
        if (cast.Pending)
        {
            var target = (cast.X, cast.Y);
            if (skill == "BetrayalModUpgradeVinesExplode")
            {
                // Grasping Vines break on movement and share the player's ten-stack cap.
                // The corpse skill supplies neither a stack count nor a radius. Both are estimates.
                foreach (var c in Clients(player))
                    if (!c.Immune && Near(c, target, 18))
                        using (ProjectileMutation(c)) AddHitGraspingVinesLocked(c, 3, now);
            }
            else if (skill == "BetrayalModUpgradeDevour")
                await Devour(player, run.Member, body, Value(Stat.CorpseConsumptionLifeToGain));
            else if (skill == "MonsterDetonateDeadBetrayalUpgrade")
            {
                var hit = BossKits.AttackFor(player, body.Variety!, body.Level, effect, 0);
                hit = hit with
                {
                    Damage = MonsterSkills.CorpseExplosionDamage(catalog, effect, body.Level, body.Effects,
                        cast.CorpseLife, hit.Damage, hit.SkillPhysicalToCold),
                    Secondary = true,
                };
                double radius = BossKits.AreaRadius(catalog, effect, body.Level) ?? 16;
                foreach (var c in Clients(player))
                    await ArenaHazards.Hit(c, run.Member, body, hit, pos => Distance(pos, target) <= radius,
                        () => !body.Dead && c.Instance == instance);
            }
            return next with { Ready = now + Math.Max(1, cooldown - delay) };
        }

        // Waiting for an eligible corpse or missing life is not a successful cast.
        var retry = cast with { Ready = now + Math.Max(.5, delay) };
        if (skill == "BetrayalModUpgradeDevour" && body.Life >= body.MaxLife) return retry;
        uint consumed = 0, corpseLife = 0;
        (int X, int Y) spot = default;
        using (ProjectileMutation(player))
        {
            foreach (var (id, corpse) in player.Area.SyncDeadMonsters())
            {
                if (!corpse.Hostile || !corpse.Dead || corpse.Life > 0 || corpse.CorpseConsumed || corpse.CreatedAsCorpse
                    || corpse.Ailments.Shattered || corpse.OwnerId != null || corpse.Rarity == MonsterRarity.Unique
                    || corpse.Effects[Stat.CorpseCannotBeDestroyed] != 0 || corpse.Effects[Stat.IsSpectreCorpse] != 0
                    || corpse.Variety?.LifeData.IsUsableAsCorpse(corpse.Life) != true) continue;
                spot = corpse.Walk.Position(now);
                if (Distance(spot, here) > 45) continue;
                corpse.CorpseConsumed = true;
                consumed = id;
                corpseLife = corpse.MaxLife;
                break;
            }
        }
        if (consumed == 0) return retry;
        await SendWorldRemoval(player, consumed, $"Betrayal {skill} consumed corpse");
        return new(effect, now + delay, [], true, spot.X, spot.Y, CorpseLife: corpseLife);
    }
}
