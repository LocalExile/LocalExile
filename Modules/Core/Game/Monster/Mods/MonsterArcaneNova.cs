using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

// of Arcane Energy (MonsterModEnergyShieldStunNova): the shield running out sets off the nova of the mod's daemon
// (ArcaneEnchantedDaemon, GSArchnemesisEnergyShieldBurst). Its damage, always-stun, stun duration and knockback are
// that effect's own stats at the monster's level.
public static partial class Game
{
    const string ArcaneNovaModId = "MonsterModEnergyShieldStunNova";
    const int ArcaneNovaEffect = 7370; // GrantedEffects GSArchnemesisEnergyShieldBurst
    // Shared with the stolen mod (UniqueBelts).
    public const int ArcaneNovaRadius = 30; // GeometryAttack 891
    public const double ArcaneNovaCooldownSeconds = 2.5; // GrantedEffectsPerLevel 49255
    public const string ArcaneNovaAo =
        "Metadata/Effects/Spells/monsters_effects/League_Archnemesis/mechanics/arcane_guarded_es_burst.ao";

    sealed class ArcaneNovaQueue
    {
        public readonly List<SpawnedMonster> Pending = [];
        public readonly List<(uint Id, double Until)> Shown = [];
    }
    sealed class ArcaneNovaState { public double NextAt; }
    static readonly RuleTable<GameArea, ArcaneNovaQueue> ArcaneNovas = new();
    static readonly RuleTable<SpawnedMonster, ArcaneNovaState> ArcaneNovaCooldowns = new();

    // Runs inside the locked hit commit, so the nova itself waits for the runner's tick.
    static void QueueArcaneNovaLocked(GameArea area, SpawnedMonster monster)
    {
        if (!monster.Hostile || Items.Mods.ById(ArcaneNovaModId) is not { } mod) return;
        foreach (var applied in monster.Mods.Mods)
            if (applied.Hash == mod.Hash)
            {
                ArcaneNovas.GetOrCreateValue(area).Pending.Add(monster);
                return;
            }
    }

    static async Task TickArcaneNovas(Player player)
    {
        var area = player.Area;
        if (!ArcaneNovas.TryGetValue(area, out var queue)) return;
        // The area retires its effects: whoever set one off may have left before it ends.
        if (queue.Shown.Count > 0)
        {
            double time = AreaTime(player);
            uint[] ended = [.. queue.Shown.Where(fx => fx.Until <= time).Select(fx => fx.Id)];
            queue.Shown.RemoveAll(fx => fx.Until <= time);
            ArenaHazards.RetireObjects(area, ended);
        }
        if (queue.Pending.Count == 0 || player.Instance is not { } instance) return;
        SpawnedMonster[] due = [.. queue.Pending];
        queue.Pending.Clear();
        foreach (var monster in due)
        {
            uint id = monster.ObjectId;
            double now = AreaTime(player);
            // A shield emptied by the killing blow leaves no one to set the nova off.
            if (monster.Dead || monster.Life == 0
                || !ReferenceEquals(area.Monsters.GetValueOrDefault(id), monster)) continue;
            var state = ArcaneNovaCooldowns.GetOrCreateValue(monster);
            if (now < state.NextAt
                || NativeMonsterSkillStats(SkillsFor(player), ArcaneNovaEffect, monster.Level)
                    is not { } stats) continue;
            state.NextAt = now + ArcaneNovaCooldownSeconds;

            var at = monster.Walk.Position(now);
            int radius = SkillArea.Radius(ArcaneNovaRadius, k => monster.Effects[k], spell: true);
            var damage = monster.Mods.Effects.Hit(MonsterSpellBaseDamage(stats, 0, 0));
            var attack = new MonsterAttack(SkillCatalog.FirstSkillId, 0, radius, damage)
            {
                Spell = true,
                Effect = ArcaneNovaEffect,
                AlwaysStuns = NativeMonsterStat(stats, Stat.AlwaysStun) != 0,
                StunDurationIncrease = NativeMonsterStat(stats, Stat.BaseStunDurationPlusPct),
            };
            try
            {
                await ShowArcaneNova(player, queue, at, now + 1.0);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[monster] Arcane nova visual on {id} failed: {ex}");
            }
            foreach (var member in instance.PlayersExcept(player.Id).Prepend(player).Distinct().ToArray())
                try
                {
                    await ArenaHazards.Hit(member, id, monster, attack,
                        cell => Dist(cell, at) <= radius,
                        () => CurrentGameWork && ReferenceEquals(member.Area, area));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[monster] Arcane nova hit on {member.Id} failed: {ex}");
                }
        }
    }

    static async Task ShowArcaneNova(Player runner, ArcaneNovaQueue queue, (int X, int Y) at, double until)
    {
        uint fxId = runner.TakeObjectId();
        var blob = new EffectObject(at.X, at.Y, ArcaneNovaAo).Blob();
        if (await SendWorldCreate(runner, fxId,
            () => InstanceEntities.CreateObject(fxId, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), blob),
            null, wake: true, awaitBirth: false))
            queue.Shown.Add((fxId, until));
    }
}
