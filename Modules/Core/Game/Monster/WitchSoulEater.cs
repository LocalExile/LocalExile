/// <summary>The Burial Chambers boss's native Soul Eater aura and the stats granted by consumed souls.</summary>
static class WitchSoulEater
{
    internal const string Area = "MapWorldsBurialChambers";
    internal const string Variety = "Metadata/Monsters/BanditLeaderInt/MapBanditLeaderAlira2";
    const int AuraRadius = 150; // BuffTemplates[148].AuraRadius.
    const ushort MonsterSoulEaterBuffRow = 278;
    const string StatSource = "burial_chambers_soul_eater";

    sealed class Eater(SpawnedMonster monster)
    {
        public SpawnedMonster Monster { get; } = monster;
        public SoulEaterState Souls { get; } = new(nonPlayer: true);
        public AreaTimer? Decay { get; set; }
    }

    static readonly RuleTable<GameArea, Dictionary<uint, Eater>> Eaters = new();

    internal static void Restore(GameArea area, Player player)
    {
        if (player.Layout.Id != Area) return;
        foreach (var (id, monster) in area.Monsters) Register(area, id, monster);
    }

    internal sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var (area, eaters) in Eaters)
            {
                void Clear(GameArea world)
                {
                    foreach (var (id, eater) in eaters)
                    {
                        eater.Decay?.Cancel();
                        if (!ReferenceEquals(world.Monsters.GetValueOrDefault(id), eater.Monster)) continue;
                        Publish(world, id, eater, 0);
                        world.Buffs.Clear(id, Game.SoulEaterAuraRow, id, auraSource: true);
                    }
                }
                if (area.Driven && !area.Owned) area.Defer(Clear);
                else Clear(area);
            }
        }
    }

    internal static void Register(GameArea area, uint id, SpawnedMonster monster)
    {
        if (!monster.Hostile || monster.Dead || monster.Life == 0 || monster.Variety?.Id != Variety
            || monster.Mods.Effects[Stat.SoulIsConsumedOnDeath] <= 0)
            return;
        var eaters = Eaters.GetOrCreateValue(area);
        if (!eaters.TryAdd(id, new(monster))) return;
        area.Buffs.Set(id, new(Game.SoulEaterAuraRow, id, AuraSource: true, DisplayState: 0));
    }

    internal static void OnDeath(GameArea area, uint deadId, SpawnedMonster victim, (int X, int Y) origin, double now)
    {
        if (!Eaters.TryGetValue(area, out var eaters)) return;
        if (eaters.TryGetValue(deadId, out var deceased) && ReferenceEquals(deceased.Monster, victim))
        {
            eaters.Remove(deadId);
            deceased.Decay?.Cancel();
            area.Buffs.Clear(deadId, Game.SoulEaterAuraRow, deadId, auraSource: true);
            area.Buffs.Clear(deadId, MonsterSoulEaterBuffRow, deadId);
        }
        if (victim.Effects[Stat.MonsterDoNotGiveSoulToSoulEater] != 0) return;

        Eater? closest = null;
        uint recipient = 0;
        double bestDistance = AuraRadius * AuraRadius;
        foreach (var (id, eater) in eaters)
        {
            var monster = eater.Monster;
            if (monster.Dead || monster.Life == 0 || !ReferenceEquals(area.Monsters.GetValueOrDefault(id), monster)) continue;
            var at = monster.Walk.Position(now);
            double dx = at.X - origin.X, dy = at.Y - origin.Y;
            double distance = dx * dx + dy * dy;
            if (distance > bestDistance || (distance == bestDistance && closest is not null && id >= recipient)) continue;
            (closest, recipient, bestDistance) = (eater, id, distance);
        }
        if (closest is null) return;

        Publish(area, recipient, closest, closest.Souls.Soul(now));
        ScheduleDecay(area, recipient, closest, now);
    }

    static void ScheduleDecay(GameArea area, uint id, Eater eater, double now)
    {
        eater.Decay?.Cancel();
        if (eater.Souls.NextLossAt is not double next) return;
        long frames = Math.Max(1, (long)Math.Ceiling((next - now) * 1000 / Program.FrameMs));
        eater.Decay = area.Timers.After(area.Frame, frames, _ =>
        {
            var monster = eater.Monster;
            if (monster.Dead || monster.Life == 0 || !ReferenceEquals(area.Monsters.GetValueOrDefault(id), monster)) return;
            double at = area.Time;
            Publish(area, id, eater, eater.Souls.Stacks(at));
            ScheduleDecay(area, id, eater, at);
        }, source: Game.CombatLifetime);
    }

    static void Publish(GameArea area, uint id, Eater eater, int stacks)
    {
        var monster = eater.Monster;
        var source = monster.Mods.Effects;
        int scale = stacks * source[Stat.GrantActorScalePlusPctToAuraOwnerOnDeath];
        if (stacks == 0)
        {
            monster.RemoveTemporaryStats(StatSource);
            area.Buffs.Clear(id, MonsterSoulEaterBuffRow, id);
        }
        else
        {
            monster.SetTemporaryStats(StatSource, new Dictionary<uint, int>
            {
                [Stat.BaseActorScalePlusPct] = scale,
                [Stat.AttackSpeedPlusPct] = stacks * source[Stat.GrantAttackSpeedPlusPctToAuraOwnerOnDeath],
                [Stat.BaseCastSpeedPlusPct] = stacks * source[Stat.GrantCastSpeedPlusPctToAuraOwnerOnDeath],
                [Stat.DamageTakenPlusPctFinalFromSoulEaterIfNotPlayer] =
                    stacks * source[Stat.GrantDamageReductionPctToAuraOwnerOnDeath]
            });
            area.Buffs.Keep(id, new(MonsterSoulEaterBuffRow, id, Stacks: (ushort)stacks));
        }
        monster.AfterStatsRebuild((_, effects) => area.Stats.Set(id, Stat.ActorScalePlusPct, effects.ActorScalePct));
    }
}
