using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    public sealed record Totem(uint Id, ushort Hash, double Next, bool Enemies = false, bool Casting = false);
    public sealed record TotemEffect(uint Target, uint Caster, ushort Hash, bool Enemies, double Until);
    readonly object totemEffectOwner = new();
    const string TotemSource = "Ultimatum/Totem/";

    async Task BuildTotems(Player p, Live live, Random rng)
    {
        lock (live.Checkpoint) live.Totems.Clear();
        foreach (ushort hash in live.Run.Active)
        {
            if (UltimatumTables.Totem(hash) is not { } config) continue;
            var at = p.Layout.Near((live.X + rng.Next(-25, 26), live.Y + rng.Next(-25, 26)));
            var kit = new[] { config.Allies, config.Enemies }.Select(grant =>
                new MonsterKitSkill(grant.Effect, TotemAttack(p, config, grant, live.Level), 0)).ToArray();
            uint id = await SpawnMonster(p, config.Variety, live.Level, MonsterRarity.Normal, at.X, at.Y,
                extraKit: kit, instanceOwned: true, scripted: true, nonBlocking: true,
                owned: (admitted, body) =>
                {
                    live.Members.TryAdd(admitted, 0); body.NoRewards = true; body.DamageImmune = true;
                });
            if (id == 0) throw new InvalidDataException($"Ultimatum totem {config.Variety.Id} could not be spawned");
            lock (live.Checkpoint)
            {
                live.Members.TryAdd(id, 0); live.Totems.Add(new(id, hash, AreaTime(p)));
            }
            Keep(p, live, defer: true);
        }
    }

    static MonsterAttack TotemAttack(Player p, UltimatumTables.TotemConfig config, UltimatumTables.TotemGrant grant, byte level) =>
        BossKits.AttackFor(p, config.Variety, level, grant.Effect, 0x4000) with
        { NoContact = true, Damage = DamagePacket.Empty, Effect = grant.Effect };

    async Task TickTotems(Player p, Live live, double now)
    {
        foreach (var expired in live.TotemEffects.Where(e => e.Until <= now).ToArray())
        {
            lock (live.Checkpoint) live.TotemEffects.Remove(expired);
            RemoveTotemEffect(p, live, expired);
            if (Clients(p).FirstOrDefault(c => c.Id == expired.Target) is { } peer)
                await ReleasePlayerDebuff(peer, TotemHolder(live, expired.Hash));
        }
        // Reclaims effects on module reload without restarting their original duration.
        foreach (var effect in live.TotemEffects) await ApplyTotemEffect(p, live, effect, now);
        for (int i = 0; i < live.Totems.Count; i++)
        {
            var totem = live.Totems[i];
            if (now < totem.Next || UltimatumTables.Totem(totem.Hash) is not { } config
                || !p.Area.Monsters.TryGetValue(totem.Id, out var body) || body.Dead) continue;
            var grant = totem.Enemies ? config.Enemies : config.Allies;
            var attack = body.Kit.FirstOrDefault(a => a.Effect == grant.Effect)?.Attack;
            if (attack is null) throw new InvalidDataException("Ultimatum totem has no native cast");
            if (totem.Casting)
            {
                var at = body.Walk.Position(now);
                // BuffTotemDaemon.act only has idle, run, emerge, taunt and death. The nova is
                // ExecuteGEAL art on a triggered pulse, never a SpellAreaOfEffect swing.
                await SendWorldRecord(p, totem.Id, InstanceProtocol.InstantAction(totem.Id,
                    attack.SkillId, at.X, at.Y, sequence: body.NextSequence(), triggered: true), "Ultimatum totem pulse");
                var targets = totem.Enemies
                    ? Challengers(p, live).SelectMany(peer => new[] { (peer.Id, At: peer.Walk.Position(now)) }
                        .Concat(Minions(peer).Select(g => (g.Id, At: g.Monster.Walk.Position(now)))))
                    : p.Area.MonstersNear(at, grant.Radius).Where(m => m.Value.Hostile && !m.Value.Dead && m.Value.Life > 0
                        && !live.Totems.Any(t => t.Id == m.Key) && !live.Hazards.Any(h => h.Id == m.Key))
                        .Select(m => (Id: m.Key, At: m.Value.Walk.Position(now)));
                foreach (var target in targets.Where(t => Distance(at, t.At) <= grant.Radius).ToArray())
                {
                    var effect = new TotemEffect(target.Id, totem.Id, totem.Hash, totem.Enemies, now + grant.Seconds);
                    lock (live.Checkpoint)
                    {
                        foreach (var old in live.TotemEffects.Where(e => e.Target == target.Id && e.Hash == totem.Hash).ToArray())
                            live.TotemEffects.Remove(old);
                        live.TotemEffects.Add(effect);
                    }
                    await ApplyTotemEffect(p, live, effect, now);
                }
                lock (live.Checkpoint) live.Totems[i] = totem with { Casting = false, Enemies = !totem.Enemies, Next = now };
                continue;
            }
            body.ActionGeneration++;
            body.BusyUntil = now + attack.Seconds;
            lock (live.Checkpoint) live.Totems[i] = totem with { Casting = true, Next = body.BusyUntil };
        }
    }

    static IEnumerable<GolemState.Golem> Minions(Player p) => p.Golems.All.Values.Concat(p.Reservations.Fighters.Values)
        .Concat(p.Summons.Fighters.Values).Where(g => !g.Monster.Dead && g.Monster.Life > 0);

    async Task ApplyTotemEffect(Player p, Live live, TotemEffect effect, double now)
    {
        if (UltimatumTables.Totem(effect.Hash) is not { } config || effect.Until <= now) return;
        var grant = effect.Enemies ? config.Enemies : config.Allies;
        foreach (var peer in Clients(p))
        {
            if (peer.Id == effect.Target)
            {
                // Holding avoids replacing the native instance every frame; the retained deadline releases it.
                await HoldPlayerDebuff(peer, TotemHolder(live, effect.Hash), grant.Row, effect.Caster, grant.Stats);
                return;
            }
            if (Minions(peer).FirstOrDefault(g => g.Id == effect.Target) is { } minion)
            {
                AddMinionStatBuff(peer, minion, totemEffectOwner, grant.Row, effect.Caster, grant.Stats, effect.Until - now);
                return;
            }
        }
        if (!effect.Enemies && p.Area.Monsters.TryGetValue(effect.Target, out var body) && !body.Dead)
        {
            string source = TotemSource + effect.Hash;
            if (p.Frames.Area is { } area)
            {
                var holder = TotemHolder(live, effect.Hash);
                if (area.StatBuff(new(effect.Target), holder) is null) area.SetStatBuff(new(effect.Target), holder, grant.Stats);
            }
            else if (!body.TemporaryStats.ContainsKey(source)) body.SetTemporaryStats(source, grant.Stats);
            p.Area.Buffs.Keep(effect.Target, BuffRows.Spec(grant.Row, effect.Caster, grant.Stats, effect.Until - now));
        }
    }

    readonly Dictionary<(Live Run, ushort Hash), object> totemHolders = [];
    object TotemHolder(Live live, ushort hash)
    {
        if (!totemHolders.TryGetValue((live, hash), out var holder)) totemHolders[(live, hash)] = holder = new();
        return holder;
    }

    void RemoveTotemEffect(Player p, Live live, TotemEffect effect)
    {
        if (UltimatumTables.Totem(effect.Hash) is not { } config) return;
        var grant = effect.Enemies ? config.Enemies : config.Allies;
        if (p.Area.Monsters.TryGetValue(effect.Target, out var body)) body.RemoveTemporaryStats(TotemSource + effect.Hash);
        p.Frames.Area?.RemoveStatBuff(new(effect.Target), TotemHolder(live, effect.Hash));
        p.Area.Buffs.Clear(effect.Target, grant.Row, effect.Caster);
    }

    void ClearTotemEffects(Player p, Live live)
    {
        foreach (var effect in live.TotemEffects) RemoveTotemEffect(p, live, effect);
        foreach (var peer in Clients(p))
        {
            foreach (var holder in totemHolders.Where(h => ReferenceEquals(h.Key.Run, live)).Select(h => h.Value))
                _ = ReleasePlayerDebuff(peer, holder);
            foreach (var minion in Minions(peer)) RemoveMinionStatBuffs(peer, minion, totemEffectOwner);
        }
        foreach (var key in totemHolders.Keys.Where(k => ReferenceEquals(k.Run, live)).ToArray()) totemHolders.Remove(key);
    }
}
