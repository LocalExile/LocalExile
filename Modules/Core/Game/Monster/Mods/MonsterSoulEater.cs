using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

// The rare monster mod Soul Eater (MonsterModSoulEater, buff template MonsterArchnemesisSoulEater). The carrier eats a
// soul when a hostile monster dies within the template's aura, each soul giving the mod's own
// grant_*_to_aura_owner_on_death
// stats (souls cap at 45 and are lost as on every non-player: SoulEaterState), and while it is engaged its daemon
// (GrantedEffects SSMArchnemesisSoulEaterPhantasm) brings one Shackled Phantasm each cooldown, up to the server's
// MaxSummoned alive per carrier (the tables give the skill no limit).
public static partial class Game
{
    const string MonsterSoulEaterMod = "MonsterModSoulEater";
    const int MonsterSoulEaterRadius = 70; // BuffTemplates MonsterArchnemesisSoulEater AuraRadius
    const int SoulEaterPhantasmEffect = 3627; // its alternate_minion 609 is the variety below; cooldown 4000 ms
    const string SoulEaterPhantasmVariety = "Metadata/Monsters/LeagueArchnemesis/SoulEaterPhantasm";
    const string MonsterSoulStats = "monster_soul_eater";

    sealed class MonsterSoulEaterState
    {
        public readonly SoulEaterState Souls = new(nonPlayer: true);
        // -1 until first applied: a module reload keeps the monster's temporary stats but not this state.
        public int Stacks = -1;
        public bool Aura;
        public double NextSummonAt;
    }

    sealed record SoulEaterSummon(uint ParentId, WeakReference<SpawnedMonster> Parent, double At);

    static readonly RuleTable<SpawnedMonster, MonsterSoulEaterState> MonsterSoulEaters = new();
    static readonly RuleTable<GameArea, List<SoulEaterSummon>> SoulEaterSummons = new();
    // Carrier ids only: the live monster is re-read from area.Monsters, so no value holds a SpawnedMonster.
    static readonly RuleTable<GameArea, List<uint>> SoulEaterCarriers = new();

    // A carrier turned ally for a time keeps its step, so the souls it holds are still lost.
    static bool IsMonsterSoulEater(SpawnedMonster m, ushort mod) =>
        m.OriginallyHostile && m.Mods.Mods.Count != 0 && HasMod(m.Mods, mod);

    // Read when the step asks for a phantasm and again when the runner brings it: the carrier may have changed between.
    static bool SoulEaterMaySummon(SpawnedMonster m) =>
        m is { Hostile: true, Aggro: true, Asleep: false, EntranceGrace: false, WorldHidden: false };

    // Reported by kills (MonsterKits.GrantKinDeathChargesLocked), the shared death cleanup (CleanupDeadMonsterLocked)
    // and direct calls for deaths that run neither, such as a summon ending with its parent or Kitava's dying body.
    // A Bestiary capture and Catarina's Volatile Skeleton (detonating or expiring) come through the cleanup and give a
    // soul. A removal that does not report here gives none: a monster skill's summon that expires or makes room for a
    // newer one (RetireSummonedMonsters), a summon still buried when its parent ends, a module unload, and scripted
    // removals such as a Delirium pod or vanishing monster or the Depraved Trinity's dismissed children. Each death
    // gives its soul once, also when a second path reports it after a carrier has come, and a dead carrier, whatever
    // its side, leaves the area's list.
    public static void MonsterSoulEaterDeathLocked(GameArea area, uint deadId, SpawnedMonster dead, double now)
    {
        // Every monster's death comes through here, so no lambda over a parameter; the area's carrier list is
        // built once, when its entry is missing. Asked of the mod, not of the state table: a module reload empties
        // the table and leaves the body's rows, so the entry is seeded here, before the first step can run.
        var mod = Items?.Mods.ById(MonsterSoulEaterMod);
        List<uint>? carriers = mod is null
            ? SoulEaterCarriers.TryGetValue(area, out var existing) ? existing : null
            : SeedSoulEaterCarriersLocked(area, mod.Hash);
        if (mod is not null && IsMonsterSoulEater(dead, mod.Hash))
        {
            area.Buffs.Clear(deadId, SoulEaterAuraRow, deadId, auraSource: true);
            area.Buffs.Clear(deadId, MinionSoulEaterBuffRow, deadId);
            if (MonsterSoulEaters.TryGetValue(dead, out var own)) own.Aura = false;
            carriers?.Remove(deadId);
        }
        if (!dead.Hostile || dead.SoulCounted) return;
        dead.SoulCounted = true;
        if (carriers is not { Count: > 0 } || dead.Effects[Stat.MonsterDoNotGiveSoulToSoulEater] != 0) return;
        var at = dead.Walk.Position(now);
        foreach (var id in carriers)
        {
            var m = area.Monsters.GetValueOrDefault(id);
            if (id == deadId || m is null || m.Dead || m.Life == 0 || !m.Hostile ||
                Dist(at, m.Walk.Position(now)) > MonsterSoulEaterRadius
                || !MonsterSoulEaters.TryGetValue(m, out var state)) continue;
            state.Souls.Soul(now);
            ApplyMonsterSoulsLocked(area, id, m, state, now);
        }
    }

    // Only when the entry is missing (first death, or after a module reload emptied the tables): scan the
    // area's living monsters once, listing carriers and their state, so a death before the first step counts.
    static List<uint> SeedSoulEaterCarriersLocked(GameArea area, ushort modHash)
    {
        if (SoulEaterCarriers.TryGetValue(area, out var carriers)) return carriers;
        carriers = SoulEaterCarriers.GetValue(area, static _ => []);
        foreach (var (id, m) in area.Monsters.Concat(area.DormantRoster))
            if (!m.Dead && m.Life > 0 && IsMonsterSoulEater(m, modHash))
            {
                carriers.Add(id);
                MonsterSoulEaters.GetValue(m, static _ => new());
            }
        return carriers;
    }

    // The area's recovery step: the aura, the souls lost since the last one, and the phantasm cooldown.
    internal static void StepMonsterSoulEatersLocked(GameArea area,
        IReadOnlyList<(uint Id, SpawnedMonster Monster)> living,
        double now, Player[] players)
    {
        if (players.Length == 0 || Items?.Mods.ById(MonsterSoulEaterMod) is not { } mod) return;
        // By index, and the carriers are listed in a method of their own: a step over monsters without the mod
        // allocates nothing.
        for (int i = 0; i < living.Count; i++)
        {
            var (id, m) = living[i];
            if (m.Dead || m.Life == 0 || !IsMonsterSoulEater(m, mod.Hash)) continue;
            var state = MonsterSoulEaters.GetValue(m, static _ => new());
            if (!state.Aura)
            {
                ListSoulEaterCarrierLocked(area, id, m);
                area.Buffs.Set(id, new(SoulEaterAuraRow, id, AuraSource: true));
                state.Aura = true;
            }
            ApplyMonsterSoulsLocked(area, id, m, state, now);
            if (!SoulEaterMaySummon(m) || now < state.NextSummonAt) continue;
            state.NextSummonAt = now + SkillsFor(players[0]).CooldownMs(SoulEaterPhantasmEffect, 1) / 1000d;
            SoulEaterSummons.GetValue(area, static _ => []).Add(new(id, new WeakReference<SpawnedMonster>(m), now));
        }
    }

    // At admission, under the admission lock: a carrier admitted after SeedSoulEaterCarriersLocked
    // ran is listed with its state, so a death right after counts. The seed stays for a module reload.
    public static void AdmitSoulEaterCarrierLocked(GameArea area, uint id, SpawnedMonster m)
    {
        if (Items?.Mods.ById(MonsterSoulEaterMod) is not { } mod || m.Dead || m.Life == 0
            || !IsMonsterSoulEater(m, mod.Hash)) return;
        MonsterSoulEaters.GetValue(m, static _ => new());
        SeedSoulEaterCarriersLocked(area, mod.Hash);
        ListSoulEaterCarrierLocked(area, id, m);
    }

    static void ListSoulEaterCarrierLocked(GameArea area, uint id, SpawnedMonster m)
    {
        var carriers = SoulEaterCarriers.GetValue(area, static _ => []);
        carriers.RemoveAll(c => c == id || (area.Monsters.GetValueOrDefault(c)
            ?? area.DormantRoster.GetValueOrDefault(c)) is not { } live || live.Dead);
        if (!carriers.Contains(id)) carriers.Add(id);
    }

    static void ApplyMonsterSoulsLocked(GameArea area, uint id, SpawnedMonster m, MonsterSoulEaterState state,
        double now)
    {
        int stacks = state.Souls.Stacks(now);
        bool changed = stacks != state.Stacks;
        if (!changed && stacks == 0) return;
        state.Stacks = stacks;
        var granted = m.Mods.Effects;
        int scale = stacks * granted[Stat.GrantActorScalePlusPctToAuraOwnerOnDeath];
        if (changed)
        {
            int movement = m.Effects.MovementPct;
            if (stacks == 0)
            {
                m.RemoveTemporaryStats(MonsterSoulStats);
                area.Buffs.Clear(id, MinionSoulEaterBuffRow, id);
            }
            else
            {
                m.SetTemporaryStats(MonsterSoulStats, new Dictionary<uint, int>
                {
                    [Stat.AttackSpeedPlusPct] = stacks * granted[Stat.GrantAttackSpeedPlusPctToAuraOwnerOnDeath],
                    [Stat.BaseCastSpeedPlusPct] = stacks * granted[Stat.GrantCastSpeedPlusPctToAuraOwnerOnDeath],
                    [Stat.CappedActorScalePlusPct] = scale,
                    // The mod's value is negative (-2 per soul); the less damage taken stops at 90%.
                    [Stat.DamageTakenPlusPctFinalFromSoulEaterIfNotPlayer] =
                        Math.Max(-90, stacks * granted[Stat.GrantDamageReductionPctToAuraOwnerOnDeath]),
                });
                area.Buffs.Set(id, new(MinionSoulEaterBuffRow, id, Stacks: (ushort)stacks));
            }
            m.AfterStatsRebuild((_, after) =>
            {
                if (m.Dead || !ReferenceEquals(area.Monsters.GetValueOrDefault(id), m)) return;
                SyncMonsterStatEffectsChange(area, null, id, m, movement, after);
            });
        }
        // The client applies no size modifier of its own. Said again while souls are held: Union of Souls and a
        // shrine aura
        // write the size without them through the area's stats. An unchanged value sends nothing.
        area.Stats.Set(id, Stat.ActorScalePlusPct, MonsterSoulSize(m, stacks));
    }

    static int MonsterSoulSize(SpawnedMonster m, int stacks)
    {
        var granted = m.Mods.Effects;
        return ActorScale.Derive(m.Effects.ActorScalePct,
            granted[Stat.CappedActorScalePlusPct] + stacks * granted[Stat.GrantActorScalePlusPctToAuraOwnerOnDeath],
            m.Effects[Stat.MetamorphosisBossActorScalePlusPctPermyriad], limit: m.Effects[Stat.ActorScalePlusPctLimit]);
    }

    // A possession by a Tormented Spirit takes the eaten souls (MapTorment.Apply, grip only): the
    // temporary stats, the buff row and the size go back, then the grip's own stats are built on them.
    internal static void LoseSoulsOnPossession(GameArea area, uint id, SpawnedMonster m, double now)
    {
        if (!MonsterSoulEaters.TryGetValue(m, out var state)) return;
        state.Souls.LoseSouls();
        ApplyMonsterSoulsLocked(area, id, m, state, now);
    }

    // The size of a monster with the mod, for a writer that sends its own stats record (MapTorment.Show): a size
    // in such
    // a record is not seen by the area's stats, which would then take the client to hold the size it last published.
    internal static int? MonsterSoulEaterSize(SpawnedMonster m) =>
        Items?.Mods.ById(MonsterSoulEaterMod) is { } mod && IsMonsterSoulEater(m, mod.Hash)
            ? MonsterSoulSize(m, MonsterSoulEaters.TryGetValue(m, out var state) ? Math.Max(0, state.Stacks) : 0)
            : null;

    // The runner brings the phantasms the step asked for; they are the carrier's minions and die with it.
    // Every player's tick comes through here: with nothing asked for it allocates nothing (no closure).
    public static Task TickMonsterSoulEaterPhantasms(Player player) =>
        SoulEaterRunnerServes(player) && SoulEaterSummons.TryGetValue(player.Area, out var queued) && queued.Count > 0
            ? BringSoulEaterPhantasms(player, player.Area, queued) : Task.CompletedTask;

    // Asked at the start and again after each spawn's await: the player may have paused, left or moved in between.
    static bool SoulEaterRunnerServes(Player player) =>
        CurrentGameWork && !player.Closed && !player.LeavingArea && !player.Paused && IsMonsterRunner(player);

    static async Task BringSoulEaterPhantasms(Player player, GameArea area, List<SoulEaterSummon> queued)
    {
        if (Monsters.Find(SoulEaterPhantasmVariety) is not { Supported: true } variety) { queued.Clear(); return; }
        var summon = new SkillCatalog.MonsterSummonInfo(variety.Row, 1, 0, true, 0, 0)
        {
            DiesWithParent = true,
            DiesWhenParentDeleted = true,
        };
        // A co-op runner who has moved to another area leaves this area's requests to its next runner.
        bool Here() => SoulEaterRunnerServes(player) && ReferenceEquals(player.Area, area);
        // Taken one at a time, each with its own try: a spawn that throws costs only its own request.
        while (queued.Count > 0 && Here())
        {
            var (parentId, parentRef, asked) = queued[0];
            queued.RemoveAt(0);
            // A request no runner served before the area's next step (the runner was leaving) is dropped.
            if (AreaTime(player) - asked > MonsterRegeneration.IntervalSeconds) continue;
            if (!parentRef.TryGetTarget(out var parent)
                || !ReferenceEquals(area.Monsters.GetValueOrDefault(parentId), parent)) continue;
            bool Current() => Here() && SoulEaterMaySummon(parent)
                && MonsterSummonerCurrentLocked(player, parentId, parent);
            try
            {
                if (!Current()) continue;
                // Asked before the phantasm is built, and again where it is admitted.
                using (ProjectileMutation(player, advance: false))
                    if (!SoulEaterPhantasmRoomLocked(area, parentId, summon)) continue;
                var at = parent.Walk.Position(AreaTime(player));
                await SpawnMonster(player, variety, parent.Level, MonsterRarity.Normal, at.X, at.Y, alone: true,
                    unrisen: false,
                    ownedAdmission: () => Current() && SoulEaterPhantasmRoomLocked(area, parentId, summon),
                    owned: (_, phantasm) =>
                    {
                        RegisterMonsterSummonLocked(phantasm, parentId, parent, summon);
                        phantasm.Aggro = true;
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Console.WriteLine($"[map-content] soul eater phantasm source=0x{parentId:x} failed: "
                    + GameServer.Core.Diagnostics.ServerLog.Describe(ex));
            }
        }
    }

    // As SummonReadyLocked for a skill with no limit of its own: fewer than MaxSummoned of this carrier's alive.
    static bool SoulEaterPhantasmRoomLocked(GameArea area, uint parentId, SkillCatalog.MonsterSummonInfo summon)
    {
        area.SyncLivingMonsters();
        var summons = area.LivingSummons;
        int count = 0;
        for (int i = 0; i < summons.Count; i++)
        {
            var s = summons[i].Monster;
            if (s.SummonerId == parentId && !s.Dead && s.Life > 0 && IsSummonedVariety(s, summon) &&
                ++count >= MaxSummoned)
                return false;
        }
        return true;
    }
}
