using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Delve;

public sealed partial class DelveModule
{
    // Verified 3.29 BuffDefinitions 0-based rows and retail aura parameters (3.30 Delve capture, conn 24–29):
    // delve_immunity (1166, "Light") radius 30 (0x1e) filter 0x8802; delve_degen_buff (1167, "Darkness") stacks every 0.25 s;
    // delve_monster_light_weakness_aura (1169) radius 53 (0x35) filter 0x8002; delve_monster_light_weakness_buff (1170).
    const ushort DelveImmunityBuff = 1166;
    const ushort DelveDegenBuff = 1167;
    const ushort DelveMonsterLightWeaknessAura = 1169;
    const ushort DelveMonsterLightWeaknessBuff = 1170;
    const byte BaseLightRadius = 30;
    const byte MonsterLightWeaknessRadius = 53;
    const uint PlayerLightAuraFilter = 0x00008802;
    const uint MonsterLightAuraFilter = 0x00008002;
    const double DarknessStackIntervalSeconds = 0.25;
    const int MaxDarknessStacks = 5000;
    const int MaxDarknessResistancePct = 75;
    static readonly string[] DelveLightRadiusInputs = ["base_radius", "scale_radius", "bonus_pct"];
    static readonly string[] DelveDarknessDpsInputs = ["pool", "stacks", "dark_resist"];

    static (int CrawlerRadius, int FlareRadius, int DarknessResistancePct) DelveLightStats(Player player, IPlayer modPlayer, State state)
    {
        // Equipment upgrades are bought in the hub. A new in-place trip can change the depth.
        int version = Quantities.Version;
        if (state.LightStats is { } cached && state.LightDepth == state.Journey?.Depth && state.LightVersion == version)
            return cached;
        state.LightDepth = state.Journey?.Depth;
        int depth = state.LightDepth ?? Math.Max(1, DelveMine.Load(WorldOf(modPlayer).AccountData).Current.Depth);
        var scale = DelveMine.Scaling(depth);
        int lightPlusPct = 0, flarePlusPct = 0, darkResist = 0;
        foreach (var (key, value) in DelveEquipment.Stats(Equipment(WorldOf(modPlayer).AccountData)))
        {
            if (key == Stat.DelveLightRadiusPlusPct) lightPlusPct += value;
            else if (key == Stat.DelveFlareRadiusPlusPct) flarePlusPct += value;
            else if (key == Stat.DelveDarknessResistancePct) darkResist += value;
        }
        int crawlerRadius = Math.Clamp((int)Math.Round(BaseLightRadius * Math.Max(10, 100 + scale.LightRadius + lightPlusPct) / 100.0), 10, 80);
        int flareRadius = Math.Clamp((int)Math.Round(BaseLightRadius * Math.Max(10, 100 + scale.LightRadius + flarePlusPct) / 100.0), 10, 80);
        if (Quantities.HasOverrides)
        {
            crawlerRadius = (int)Math.Clamp(Quantities.Of("delve_light_radius", crawlerRadius,
                DelveLightRadiusInputs, [BaseLightRadius, scale.LightRadius, lightPlusPct], LeagueFor(player)), 10, 80);
            flareRadius = (int)Math.Clamp(Quantities.Of("delve_light_radius", flareRadius,
                DelveLightRadiusInputs, [BaseLightRadius, scale.LightRadius, flarePlusPct], LeagueFor(player)), 10, 80);
        }
        int netDarkResist = Math.Clamp(darkResist + scale.DarknessResistance, -1000, MaxDarknessResistancePct);
        if (state.LightStats is { } previous && (previous.CrawlerRadius != crawlerRadius || previous.FlareRadius != flareRadius))
        {
            AttachLightSourceAuras(player, state.CrawlerLight, (byte)crawlerRadius);
            uint[] trails, flares;
            lock (state.LightLock)
            {
                trails = [.. state.TrailLights.Keys];
                flares = [.. state.FlareLights.Keys];
            }
            foreach (uint id in trails) AttachLightSourceAuras(player, id, (byte)crawlerRadius);
            foreach (uint id in flares) AttachLightSourceAuras(player, id, (byte)flareRadius);
        }
        state.LightVersion = version;
        state.LightStats = (crawlerRadius, flareRadius, netDarkResist);
        return state.LightStats.Value;
    }

    static void AttachLightSourceAuras(Player player, uint entityId, byte lightRadius)
    {
        if (entityId == 0) return;
        player.Area.Buffs.Set(entityId, new(DelveImmunityBuff, entityId, AuraSource: true)
        {
            AuraRadius = lightRadius,
            AuraFilter = PlayerLightAuraFilter,
        });
        player.Area.Buffs.Set(entityId, new(DelveMonsterLightWeaknessAura, entityId, AuraSource: true)
        {
            AuraRadius = MonsterLightWeaknessRadius,
            AuraFilter = MonsterLightAuraFilter,
        });
    }

    static void ClearLightSourceAuras(Player player, uint entityId)
    {
        if (entityId == 0) return;
        player.Area.Buffs.Clear(entityId, DelveImmunityBuff, entityId, auraSource: true);
        player.Area.Buffs.Clear(entityId, DelveMonsterLightWeaknessAura, entityId, auraSource: true);
    }

    static void RegisterTrailLight(Player player, State state, uint entityId, (int X, int Y) at)
    {
        lock (state.LightLock) state.TrailLights[entityId] = at;
        var (radius, _, _) = DelveLightStats(player, PlayerOf(player), state);
        AttachLightSourceAuras(player, entityId, (byte)Math.Clamp(radius, 1, byte.MaxValue));
    }

    static void ClearAllTrailLights(Player player, State state)
    {
        uint[] ids;
        lock (state.LightLock)
        {
            ids = [.. state.TrailLights.Keys];
            state.TrailLights.Clear();
        }
        foreach (uint id in ids) ClearLightSourceAuras(player, id);
    }

    static void RegisterFlareLight(Player player, State state, uint entityId, (int X, int Y) at)
    {
        lock (state.LightLock) state.FlareLights[entityId] = at;
        var (_, flareRadius, _) = DelveLightStats(player, PlayerOf(player), state);
        AttachLightSourceAuras(player, entityId, (byte)Math.Clamp(flareRadius, 1, byte.MaxValue));
    }

    static void UnregisterFlareLight(Player player, State state, uint entityId)
    {
        lock (state.LightLock) state.FlareLights.Remove(entityId);
        ClearLightSourceAuras(player, entityId);
    }

    static void ResetDarknessState(Player player, State state, bool clearBuffs)
    {
        if (clearBuffs)
        {
            if (state.PlayerLightSource != 0) player.Area.Buffs.Clear(player.Id, DelveImmunityBuff, state.PlayerLightSource);
            if (state.DarknessStacks > 0) player.Area.Buffs.Clear(player.Id, DelveDegenBuff, 0);
            foreach (var (mid, src) in state.LitMonsters)
                player.Area.Buffs.Clear(mid, DelveMonsterLightWeaknessBuff, src);
        }
        foreach (uint mid in state.DarkImmuneMonsters)
            if (player.Area.Monsters.TryGetValue(mid, out var m) && !m.Dead) m.DamageImmune = false;
        state.LightStats = null;
        state.PlayerLightSource = 0;
        state.DarknessStacks = 0;
        state.DarknessClock = 0;
        state.DarknessCarry = 0;
        state.LitMonsters.Clear();
        state.DarkImmuneMonsters.Clear();
    }

    sealed class DarknessCleanup(Action run) : IDisposable
    {
        public void Dispose() => run();
    }

    static void ClearDarkness(Player player, State state)
    {
        ClearLightSourceAuras(player, state.CrawlerLight);
        state.CrawlerLight = 0;
        ClearAllTrailLights(player, state);
        lock (state.LightLock)
        {
            foreach (uint id in state.FlareLights.Keys) ClearLightSourceAuras(player, id);
            state.FlareLights.Clear();
        }
        ResetDarknessState(player, state, clearBuffs: true);
    }

    void ClearDarknessOnUnload()
    {
        foreach (var (modPlayer, state) in _states)
        {
            var player = PlayerOf(modPlayer);
            if (player.Area is not { } area || player.Layout.Id != MineId) continue;
            if (area.Driven && !area.Owned)
                area.Defer(_ => { if (player.Area == area) ClearDarkness(player, state); });
            else ClearDarkness(player, state);
        }
    }

    async Task StepDarkness(Player player, double seconds)
    {
        if (player.Layout.Id != MineId || !player.Connection.PlayerSent || player.Closed || player.LeavingArea
            || player.Paused || seconds <= 0) return;
        var modPlayer = PlayerOf(player);
        if (!_states.TryGetValue(modPlayer, out var state)) return;

        double now = AreaTime(player);
        var playerAt = player.Walk.Position(now);
        if (InDelveHubSubArea(player, playerAt))
        {
            if (state.DarknessStacks > 0)
            {
                player.Area.Buffs.Clear(player.Id, DelveDegenBuff, 0);
                state.DarknessStacks = 0;
                state.DarknessClock = 0;
                state.DarknessCarry = 0;
            }
            SyncPlayerLightBuff(player, state, 0);
            return;
        }
        if (state.CrawlerLight == 0) return;

        var (crawlerRadius, flareRadius, darkResist) = DelveLightStats(player, modPlayer, state);
        (uint Id, int X, int Y, int Radius)[] sources;
        lock (state.LightLock)
        {
            sources = new (uint, int, int, int)[1 + state.TrailLights.Count + state.FlareLights.Count];
            int k = 0;
            sources[k++] = (state.CrawlerLight, state.CrawlerCell.X, state.CrawlerCell.Y, crawlerRadius);
            foreach (var (id, at) in state.TrailLights) sources[k++] = (id, at.X, at.Y, crawlerRadius);
            foreach (var (id, at) in state.FlareLights) sources[k++] = (id, at.X, at.Y, flareRadius);
        }

        uint litBy = FindLightSource(sources, playerAt, useMonsterRadius: false);

        if (player.PlayerLife == 0 || InGracePeriod(player) || litBy != 0)
        {
            if (state.DarknessStacks > 0)
            {
                player.Area.Buffs.Clear(player.Id, DelveDegenBuff, 0);
                state.DarknessStacks = 0;
                state.DarknessClock = 0;
                state.DarknessCarry = 0;
            }
            SyncPlayerLightBuff(player, state, litBy);
        }
        else
        {
            SyncPlayerLightBuff(player, state, 0);
            state.DarknessClock += seconds;
            int prevStacks = state.DarknessStacks;
            if (state.DarknessStacks == 0)
            {
                state.DarknessStacks = 1;
                state.DarknessClock = 0;
            }
            else if (state.DarknessClock >= DarknessStackIntervalSeconds)
            {
                int gained = (int)(state.DarknessClock / DarknessStackIntervalSeconds);
                state.DarknessClock -= gained * DarknessStackIntervalSeconds;
                state.DarknessStacks = Math.Min(MaxDarknessStacks, state.DarknessStacks + gained);
            }
            if (state.DarknessStacks != prevStacks)
                player.Area.Buffs.Set(player.Id, new(DelveDegenBuff, 0,
                    Stacks: state.DarknessStacks > 1 ? (ushort)Math.Min(ushort.MaxValue, state.DarknessStacks) : null));

            if (!player.Immune && CharacterPlayerStats(player).GetValueOrDefault(Stat.BaseUnaffectedByDelveDegeneration) == 0)
            {
                double pool = (double)player.Pools.Life + player.EnergyShield.Maximum;
                double dps = pool * 0.02 * state.DarknessStacks * (100 - darkResist) / 100.0;
                if (Quantities.HasOverrides)
                    dps = Quantities.OfDouble("delve_darkness_dps", dps, DelveDarknessDpsInputs,
                        [pool, state.DarknessStacks, darkResist], LeagueFor(player));
                if (dps > 0)
                {
                    state.DarknessCarry += dps * seconds;
                    int whole = (int)Math.Floor(state.DarknessCarry);
                    if (whole > 0)
                    {
                        state.DarknessCarry -= whole;
                        int toLife = player.EnergyShield.Damage(whole, bypass: player.EnergyShield.ProtectsMana, now);
                        if (toLife > 0)
                        {
                            uint nextLife = player.PlayerLife > (uint)toLife ? player.PlayerLife - (uint)toLife : 0u;
                            player.PlayerLife = nextLife;
                            player.Frames.Area?.Life.Changed(player);
                            if (nextLife == 0)
                            {
                                player.Area.Buffs.Clear(player.Id, DelveDegenBuff, 0);
                                state.DarknessStacks = 0;
                                state.DarknessClock = 0;
                                state.DarknessCarry = 0;
                                await global::Game.SendWorldRecord(player, player.Id,
                                    PlayerLifeUpdate(player),
                                    "Delve darkness death");
                                await PlayerDied(player, "succumbed to the Delve darkness",
                                    cause: DeathCause.DelveDarkness);
                            }
                        }
                    }
                }
            }
        }

        // Monster light weakness aura (53-cell radius): monsters in darkness are invulnerable until lit.
        if (!player.Closed && !player.LeavingArea && IsMonsterRunner(player)) StepMonsterLightWeakness(player, state, sources, now);
    }

    static void SyncPlayerLightBuff(Player player, State state, uint lightSource)
    {
        if (state.PlayerLightSource == lightSource) return;
        if (state.PlayerLightSource != 0)
            player.Area.Buffs.Clear(player.Id, DelveImmunityBuff, state.PlayerLightSource);
        state.PlayerLightSource = lightSource;
        if (lightSource != 0)
            player.Area.Buffs.Set(player.Id, new(DelveImmunityBuff, lightSource));
    }

    static void StepMonsterLightWeakness(Player player, State state, (uint Id, int X, int Y, int Radius)[] sources, double now)
    {
        List<uint>? stale = null;
        foreach (var (mid, src) in state.LitMonsters)
            if (!player.Area.Monsters.TryGetValue(mid, out var m) || m.Dead || m.Life == 0)
            {
                player.Area.Buffs.Clear(mid, DelveMonsterLightWeaknessBuff, src);
                (stale ??= []).Add(mid);
                state.DarkImmuneMonsters.Remove(mid);
            }
        if (stale is not null) foreach (uint mid in stale) state.LitMonsters.Remove(mid);

        foreach (var (mid, m) in player.Area.Monsters)
        {
            if (!m.Hostile || m.Dead || m.Life == 0) continue;
            uint light = FindLightSource(sources, m.Walk.Position(now), useMonsterRadius: true);
            if (light != 0)
            {
                if (state.DarkImmuneMonsters.Remove(mid)) m.DamageImmune = false;
                if (!state.LitMonsters.TryGetValue(mid, out uint prev) || prev != light)
                {
                    if (prev != 0) player.Area.Buffs.Clear(mid, DelveMonsterLightWeaknessBuff, prev);
                    state.LitMonsters[mid] = light;
                    player.Area.Buffs.Set(mid, new(DelveMonsterLightWeaknessBuff, light));
                }
            }
            else
            {
                if (state.LitMonsters.Remove(mid, out uint prev))
                    player.Area.Buffs.Clear(mid, DelveMonsterLightWeaknessBuff, prev);
                if (!m.DamageImmune)
                {
                    m.DamageImmune = true;
                    NotifyConduitTargetChanged(m, now);
                    state.DarkImmuneMonsters.Add(mid);
                }
            }
        }
    }

    static uint FindLightSource((uint Id, int X, int Y, int Radius)[] sources, (int X, int Y) at, bool useMonsterRadius)
    {
        for (int i = 0; i < sources.Length; i++)
        {
            var (id, sx, sy, radius) = sources[i];
            int r = useMonsterRadius ? Math.Max(radius, MonsterLightWeaknessRadius) : radius;
            long dx = at.X - sx, dy = at.Y - sy;
            if (dx * dx + dy * dy <= (long)r * r) return id;
        }
        return 0;
    }
}
