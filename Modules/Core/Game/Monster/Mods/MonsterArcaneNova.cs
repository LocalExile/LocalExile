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

    // Runs every tick in every driven area, so its idle paths allocate nothing: no lambda or async state belongs here.
    static Task TickArcaneNovas(Player player)
    {
        if (!ArcaneNovas.TryGetValue(player.Area, out var queue)) return Task.CompletedTask;
        RetireEndedArcaneNovas(player, queue);
        return queue.Pending.Count == 0 || player.Instance is not { } instance
            ? Task.CompletedTask : SetOffArcaneNovas(player, player.Area, instance, queue);
    }

    // The area retires its effects: whoever set one off may have left before it ends.
    static void RetireEndedArcaneNovas(Player player, ArcaneNovaQueue queue)
    {
        if (queue.Shown.Count == 0) return;
        double time = AreaTime(player);
        List<uint>? ended = null;
        for (int i = queue.Shown.Count - 1; i >= 0; i--)
        {
            if (queue.Shown[i].Until > time) continue;
            (ended ??= []).Add(queue.Shown[i].Id);
            queue.Shown.RemoveAt(i);
        }
        if (ended is not null) ArenaHazards.RetireObjects(player.Area, [.. ended]);
    }

    static async Task SetOffArcaneNovas(Player player, GameArea area, InstanceState instance, ArcaneNovaQueue queue)
    {
        SpawnedMonster[] due = [.. queue.Pending];
        queue.Pending.Clear();
        foreach (var monster in due)
        {
            // The first monster's awaits may have ended the work or moved the player out of the area.
            if (!CurrentGameWork || player.Closed || player.LeavingArea
                || !ReferenceEquals(player.Area, area) || !ReferenceEquals(player.Instance, instance))
            {
                // Put the monsters not yet set off back, so the area's next tick can still set them off.
                for (int j = Array.IndexOf(due, monster); j < due.Length; j++)
                    queue.Pending.Add(due[j]);
                return;
            }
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
                Console.Error.WriteLine($"[monster] nova visual on {id} failed: {ex}");
            }
            foreach (var member in instance.PlayersExcept(player.Id).Prepend(player).Distinct().ToArray())
                try
                {
                    await ArenaHazards.Hit(member, id, monster, attack,
                        cell => Dist(cell, at) <= radius,
                        () => CurrentGameWork && ReferenceEquals(member.Area, area)
                            && !monster.Dead && monster.Life > 0
                            && ReferenceEquals(area.Monsters.GetValueOrDefault(id), monster));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[monster] Arcane nova hit on {member.Id} failed: {ex}");
                }
        }
    }

    // A nova shown less than a second before a module reload would otherwise stay in the area: the next
    // tick never comes after the rule tables empty. Retire every shown effect on unload, as the
    // neighbouring CleanupOnUnload entries do.
    internal static void RemoveArcaneNovaEffectsOnUnload()
    {
        foreach (var (area, queue) in ArcaneNovas)
            if (queue.Shown.Count > 0)
                ArenaHazards.RetireObjects(area, [.. queue.Shown.Select(fx => fx.Id)]);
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
