using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Heist;

static partial class HeistWingGuards
{
    sealed record EquipmentAura(PlayerMinions.Aura? Allies, int Radius, int Min, int Max);
    sealed record CombatReady(int Effect, BuffSpec Buff, double Duration, double Delay, double Cooldown);
    sealed record Support(byte Rogue, EquipmentAura? Aura, CombatReady? Huck)
    {
        public double CastAt;
    }

    // The weapon suffix is exclusive. Resolve the signed crew's level, not the
    // level a monster of this area would have chosen for its innate abilities.
    static EquipmentAura? Equipment(Player p, Func<uint, int> bonus)
    {
        foreach (var row in ClientTables.Table("HeistNPCAuras"))
        {
            int level = bonus((uint)row.Int("Stat") + 1);
            if (level <= 0) continue;
            int effect = row.Int("GrantedEffect");
            var skills = SkillsFor(p);
            if (skills.EffectId(effect) is not { } name || !AuraCatalog.Supported(name)) continue;
            ushort buff = AuraCatalog.BuffRow(name);
            var aura = new AuraCatalog.Aura(0, effect, name, name, 0, buff, 0, 0, Level: level);
            int radius = AuraRadius.Of(aura, 0, skills, Program.Stats);
            if (name == "Pride")
            {
                var (min, max) = AuraCatalog.PridePhysicalDamageTaken(aura, 0, skills, Program.Stats);
                return new(null, radius, min, max);
            }
            var stats = AuraCatalog.RawStats([aura], 0, skills, Program.Stats).ToArray();
            var allies = new PlayerMinions.Aura(name, buff, radius, stats)
            {
                SharesWithAllies = true,
                PoolBonus = AuraCatalog.Bonus([aura], 0, skills, Program.Stats),
            };
            return new(allies, radius, 0, 0);
        }
        return null;
    }

    static bool IsHuckCry(Player p, int effect) => SkillsFor(p).EffectId(effect) == "HeistHuckGrantBuff";

    static CombatReady Huck(Player p)
    {
        var skills = SkillsFor(p);
        int effect = skills.EffectRow("HeistHuckGrantBuff");
        int duration = skills.EffectStats(effect, 1).FirstOrDefault(s => s.Item1 == Stat.BaseSkillEffectDuration).Item2;
        // The row names damage, attack, cast and movement speed but has no
        // BuffTemplates values, so the magnitudes are server-side. Estimated
        // from poewiki ("Huck, the Soldier", "The Dutiful Soldier"): 100% damage,
        // 25% attack and cast speed, 15% movement speed.
        return new(effect, BuffWithValues("master_buff_huck", [100, 25, 25, 15]), duration / 1000d,
            skills.CastTimeMs(effect) / 1000d, skills.CooldownMs(effect, 1) / 1000d);
    }

    static void SupportCrew(Player player, HeistContractPlan plan, Duty duty, double dt)
    {
        if ((duty.Refresh -= dt) > 0) return;
        duty.Refresh = 0.25;
        duty.Crew ??= duty.Hired.Select(hired => new Support(hired,
            Equipment(player, stat => HeistCrew.Bonus(player, plan, stat, hired)),
            HeistCrew.Bonus(player, plan, Stat.HeistNpcDisplayHuckCombat, hired) != 0 ? Huck(player) : null))
            .Where(s => s.Aura != null || s.Huck != null).ToArray();
        foreach (var support in duty.Crew)
            SupportRogue(player, CompanionId(player, plan, support.Rogue), support, plan.WingIndex);
    }

    static void SupportRogue(Player player, uint id, Support support, int? wing)
    {
        if (!player.Area.Monsters.TryGetValue(id, out var ally) || ally.Dead) return;
        double now = AreaTime(player);
        if (support.Aura is { Allies: { } allies }) SyncAllyNpcAura(player, id, ally, allies, now);
        else if (support.Aura is { } aura) SyncAllyNpcPride(player, id, ally, aura.Radius, aura.Min, aura.Max, now);

        // Huck plays his warcry (HeistHuckGrantBuff, a MasterGrantBuff action)
        // and the buff lands at the end of its cast time. Keep the cooldown on
        // the actor so a module reload cannot grant a free cast.
        if (support.Huck is not { } ready) return;
        if (support.CastAt > 0)
        {
            if (now < support.CastAt) return;
            support.CastAt = 0;
            GrantCombatReady(player, ally.Walk.Position(now), ready, wing, now);
            return;
        }
        if (now < ally.KitReadyAt.GetValueOrDefault(ready.Effect) || now < ally.BusyUntil || !ally.Aggro
            || player.Minions.Attacks.ContainsKey(id)) return;
        ally.KitReadyAt[ready.Effect] = now + ready.Cooldown;
        support.CastAt = now + ready.Delay;
        ally.BusyUntil = support.CastAt;
        var at = ally.Walk.Position(now);
        ally.Walk.Order(at.X, at.Y, now);
        // A rogue spawned before the skill was granted still gets the buff.
        if (ally.SkillIds.FirstOrDefault(s => s.Effect == ready.Effect).Id is not (> 0 and var skill)) return;
        _ = SendWorldRecord(player, id, InstanceProtocol.ActionStarted(id, at.X, at.Y, at.X, at.Y, skill,
            ally.NextSequence(), player.MonsterOrderFlags), $"Heist Huck 0x{id:x} casts Combat-Ready with skill 0x{skill:x}");
    }

    // Radius: the skill's stat set has none (Estimated: the aura base radius).
    // Players only: allied monsters' hits do not read buff stats yet.
    static void GrantCombatReady(Player player, (int X, int Y) at, CombatReady ready, int? wing, double now)
    {
        foreach (var peer in player.Frames.Players())
        {
            if (peer.Closed || peer.LeavingArea || peer.PlayerLife == 0
                || wing.HasValue && HeistTrip.WingAt(peer)?.WingIndex != wing) continue;
            var pos = peer.Walk.Position(now);
            int dx = pos.X - at.X, dy = pos.Y - at.Y;
            if (dx * dx + dy * dy <= AuraCatalog.BaseRadius * AuraCatalog.BaseRadius)
                GainTimedBuff(peer, ready.Buff, ready.Duration);
        }
    }
}
