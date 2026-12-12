using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;

static partial class QuestobjectsRules
{
    const string IzaroElemental = "Elemental";
    const int IzaroAbsorbEssence = 5879;

    sealed class EssenceSlot(IzaroEffects.Effect effect, uint id, SpawnedMonster monster, string? carried)
    {
        public readonly IzaroEffects.Effect Effect = effect;
        public readonly uint Id = id;
        public readonly SpawnedMonster Monster = monster;
        public readonly string? Carried = carried;
        public (uint Id, AreaPopulation.RoomObject At)? Lift;
        public uint? Railing;
        public bool Released, Bonded, ReturnedActive;
        public double BondAt;
    }

    static bool EssenceDead(Player player, EssenceSlot essence) =>
        essence.Monster.Dead || essence.Monster.Life == 0
        || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(essence.Id), essence.Monster);

    static async Task PlaceIzaroEssences(Player player, IzaroArena arena)
    {
        var effects = IzaroEffects.Of(IzaroElemental, arena.Trial.Tier, returning: false);
        for (int i = 0; i < Math.Min(effects.Count, arena.Lifts.Count); i++)
        {
            var lift = arena.Lifts[i];
            if (await SpawnIzaroEssence(player, effects[i], FacingCentre(arena, lift.At), null) is not { } essence)
                continue;
            essence.Lift = lift;
            arena.Essences.Add(essence);
        }
    }

    static async Task<EssenceSlot?> SpawnIzaroEssence(Player player, IzaroEffects.Effect effect,
        AreaPopulation.RoomObject at, string? carried)
    {
        if (Monsters.Find(effect.Variety) is not { Supported: true } variety) return null;
        byte level = (byte)Math.Clamp(ServerLevels.AreaLevel(player.Layout.Id), 1, 100);
        IReadOnlyList<MonsterKitSkill>? extraKit = null;
        if (carried is null)
        {
            var absorb = BossKits.AttackFor(player, variety, level, IzaroAbsorbEssence, 0x4000);
            extraKit = [new(IzaroAbsorbEssence, absorb, 0) { ContinuationOnly = true }];
        }
        uint id = await SpawnMonster(player, variety, level, MonsterRarity.Unique, at.X, at.Y,
            rotation: at.Angle, placement: MonsterPlacement.Established, extraKit: extraKit, scripted: carried is null,
            owned: (_, actor) =>
            {
                if (carried is not null) actor.BusyUntil = double.PositiveInfinity;
                actor.ScriptHeld = true;
                actor.EntranceGrace = true;
                actor.Aggro = false;
                actor.NoRewards = true;
            });
        return player.Area.Monsters.GetValueOrDefault(id) is { } monster ? new(effect, id, monster, carried) : null;
    }

    static async Task RunIzaroEssences(Player player, IzaroArena arena, Func<bool> here)
    {
        try
        {
            bool Current() => !arena.Over && here() && arena.Boss is { Dead: false };
            if (!Current() || arena.Boss is not { } boss) return;
            var returning = arena.Essences.Where(e => e.Carried is not null).ToArray();
            foreach (uint railing in returning.Select(e => e.Railing).OfType<uint>().Distinct())
            {
                if (!Current()) return;
                await LowerIzaroRailing(player, railing);
            }
            foreach (var essence in returning)
            {
                if (!Current()) return;
                if (EssenceDead(player, essence)) continue;
                essence.Released = essence.ReturnedActive = true;
                essence.Monster.EntranceGrace = essence.Monster.ScriptHeld = false;
                essence.Monster.BusyUntil = AreaTime(player);
                essence.Monster.Aggro = true;
                player.Area.Buffs.Set(arena.Izaro, new(essence.Effect.Buff, essence.Id));
            }
            UpdateIzaroStats(arena);
            var own = arena.Essences.Where(e => e.Carried is null).ToArray();
            double started = AreaTime(player);
            while (Current() && ReferenceEquals(arena.Boss, boss))
            {
                double now = AreaTime(player);
                for (int i = 0; i < own.Length && Current(); i++)
                {
                    var essence = own[i];
                    if (essence.Bonded || EssenceDead(player, essence)) continue;
                    if (!essence.Released)
                    {
                        if (now < started + 2 + i * 5) continue;
                        essence.Released = true;
                        essence.Monster.EntranceGrace = false;
                        if (essence.Lift is { } lift)
                            await BroadcastIzaro(player, LiftState(player, lift.Id, lift.At, IzaroFights.Raised),
                                $"0x02bc {essence.Effect.Id} rises");
                    }
                    var goal = boss.Walk.Position(now);
                    if (Dist(essence.Monster.Walk.Position(now), goal) > 6)
                    {
                        essence.BondAt = 0;
                        await Act6To8Driver.MoveToward(player, essence.Id, essence.Monster, goal, now, stopRange: 6);
                        continue;
                    }
                    if (essence.BondAt == 0)
                    {
                        var cast = await Act6To8Driver.CastAction(player, essence.Id, essence.Monster,
                            IzaroAbsorbEssence, goal, .6, now, targetObjectId: arena.Izaro);
                        if (cast is not null) essence.BondAt = now + .6;
                        continue;
                    }
                    if (now < essence.BondAt || !Current() || EssenceDead(player, essence)) continue;
                    essence.Bonded = true;
                    player.Area.Buffs.Set(arena.Izaro, new(essence.Effect.Buff, arena.Izaro));
                    UpdateIzaroStats(arena);
                    await CampaignBossHelpers.RetireMonsters(player, [essence.Id]);
                }
                bool watching = false;
                foreach (var essence in returning)
                {
                    if (!essence.ReturnedActive) continue;
                    if (!EssenceDead(player, essence))
                    {
                        watching = true;
                        continue;
                    }
                    essence.ReturnedActive = false;
                    player.Area.Buffs.Clear(arena.Izaro, essence.Effect.Buff, essence.Id);
                    UpdateIzaroStats(arena);
                }
                if (!watching && own.All(e => e.Bonded || EssenceDead(player, e))) return;
                if (Current()) await AreaDelay(player, .2);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            if (!player.Closed) Console.WriteLine($"[gateway] Izaro essences stopped: {ServerLog.Describe(ex)}");
        }
    }
}
