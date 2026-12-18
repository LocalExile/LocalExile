using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static Game;

/// <summary>
/// Divination Scarab of Pilfering: divination cards dropped in a map are taken by its default map bosses instead of
/// lying on the ground. Each card grants every default map boss 5% increased Toughness and 1% increased damage and heals
/// them to full. The final default map boss returns the stolen cards when killed, duplicated by the scarab.
/// </summary>
public static class MapPilfering
{
    public const string AppliedSource = "DivinationPilfering";
    const string SaveKey = "MapPilfering/cards";

    sealed class State
    {
        public List<CharacterSaves.SavedItem> Cards { get; set; } = [];
        public long Stolen { get; set; }
        public bool PendingForms { get; set; }
        public bool Released { get; set; }
        [JsonIgnore] public ConcurrentDictionary<uint, SpawnedMonster> TrackedBosses { get; } = new();
        [JsonIgnore] public bool BossesObserved;
        [JsonIgnore] public bool LiveSyncQueued;
    }

    sealed class MonsterPilferState
    {
        public long AppliedStolen;
        public bool BaseCaptured;
        public int BaseDamagePct;
        public MonsterAttack? BaseAttack;
        public MonsterKitSkill[]? BaseKit;
    }

    static readonly Store<InstanceState, State> States = new();
    static readonly ConditionalWeakTable<SpawnedMonster, MonsterPilferState> MonsterStates = new();

    static State StateOf(InstanceState instance) => States.GetValue(instance, _ => Load(instance));

    static State Load(InstanceState instance)
    {
        if (!instance.ContentState.TryGetValue(SaveKey, out string? saved)) return new();
        try { return JsonSerializer.Deserialize<State>(saved) ?? new(); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            Console.WriteLine($"[map-pilfering] could not read stolen cards: {ex.Message}");
            return new();
        }
    }

    static void Save(InstanceState instance, State state)
    {
        string saved;
        lock (state) saved = JsonSerializer.Serialize(state);
        instance.ContentState[SaveKey] = saved;
    }

    static bool Active(Player player) =>
        player.Instance is not null
        && MapRunOf(player) is not null
        && (MapModsOf(player)?.Get(Stat.MapDivinationCardsSentToBoss) ?? 0) > 0;

    static bool ContainsRow(IReadOnlyList<int> rows, int row)
    {
        for (int i = 0; i < rows.Count; i++)
            if (rows[i] == row) return true;
        return false;
    }

    static bool IsDefaultMapBoss(Player player, MonsterCatalog.Variety? variety) =>
        variety is not null && MapRunOf(player) is not null
        && Packs.For(player.Layout.Id)?.Bosses is { Count: > 0 } bosses && ContainsRow(bosses, variety.Row);

    static bool IsLivingDefaultBoss(SpawnedMonster monster, IReadOnlyList<int> bosses, SpawnedMonster? except)
    {
        if (except is not null && (ReferenceEquals(monster, except) || except.ObjectId != 0 && monster.ObjectId == except.ObjectId))
            return false;
        return monster.Hostile && !monster.Dead && monster.Life > 0
            && monster.SummonerId is null && monster.OwnerId is null
            && monster.Variety is { } variety && ContainsRow(bosses, variety.Row);
    }

    static bool AnyDefaultBossAliveOnFrame(Player player, GameArea world, State state, IReadOnlyList<int> bosses, SpawnedMonster? except)
    {
        bool alive = false;
        foreach (var (id, monster) in world.Monsters)
        {
            if (IsLivingDefaultBoss(monster, bosses, except))
            {
                state.TrackedBosses[id] = monster;
                alive = true;
            }
        }
        foreach (var (id, monster) in world.DormantMonsters)
        {
            if (IsLivingDefaultBoss(monster, bosses, except))
            {
                state.TrackedBosses[id] = monster;
                alive = true;
            }
        }
        state.BossesObserved = true;
        if (alive) return true;
        foreach (var saved in player.Instance.World.HeldBackMonsters)
            if (saved.Hostile && saved.Life > 0 && ContainsRow(bosses, saved.Variety)) return true;
        return false;
    }

    static bool AnyDefaultBossAlive(Player player, State state, IReadOnlyList<int> bosses, SpawnedMonster? except)
    {
        var world = player.Area;
        if (!world.Driven || world.Owned)
            return AnyDefaultBossAliveOnFrame(player, world, state, bosses, except);
        foreach (var (id, monster) in state.TrackedBosses)
        {
            if (IsLivingDefaultBoss(monster, bosses, except)) return true;
            if (monster.Dead || monster.Life == 0) state.TrackedBosses.TryRemove(id, out _);
        }
        return false;
    }

    static bool AnyDefaultBossRemaining(Player player, State state)
    {
        if (MapRunOf(player) is null || CurrentMapBossesKilled(player)) return false;
        if (Packs.For(player.Layout.Id)?.Bosses is not { Count: > 0 } bosses) return false;
        lock (state)
        {
            if (state.Released) return false;
            if (state.PendingForms) return true;
        }
        if (AnyDefaultBossAlive(player, state, bosses, except: null)) return true;
        // Immediately after a hot-reload, an off-frame claim may arrive before SeedOpenAreas' deferred scan finishes.
        if (player.Area.Driven && !player.Area.Owned && !state.BossesObserved)
        {
            ScheduleLiveSync(player, state);
            return !CurrentMapBossesKilled(player);
        }
        return false;
    }

    static bool AnyLivingVariety(Player player, State state, string varietyId)
    {
        var world = player.Area;
        if (!world.Driven || world.Owned)
            return world.Monsters.Values.Any(m => m.Variety?.Id == varietyId && !m.Dead && m.Life > 0)
                || world.DormantMonsters.Values.Any(m => m.Variety?.Id == varietyId && !m.Dead && m.Life > 0);
        foreach (var monster in state.TrackedBosses.Values)
            if (monster.Variety?.Id == varietyId && !monster.Dead && monster.Life > 0) return true;
        return false;
    }

    // A later form or phase the fight brings after this death; the kill waits for it before returning the cards.
    static bool HasPendingFollowUp(Player player, State state, MonsterCatalog.Variety variety)
    {
        string area = player.Layout.Id;
        if (MalachaiEncounter.IsCoreMapArea(area) && variety.Id == MalachaiEncounter.MalachaiMapP1) return true;
        if (area == BossForms.MaelstromArea && variety.Id == BossForms.MaelstromFirst) return true;
        foreach (var rule in QuestsOf(player).FormsAfter(area, variety.Id))
            if (Monsters.Find(rule.Next) is { Supported: true } boss && boss.Id == rule.Next) return true;
        string? next = QuestsOf(player).SecondForm(area, variety.Id);
        if (next is not null && Monsters.Find(next) is { Supported: true } form && form.Id == next) return true;
        return MapBossFights.Current.FormsAfter(area, variety.Id, id => AnyLivingVariety(player, state, id)) is not null;
    }

    static int Scale(long cards, int perCard)
    {
        if (cards <= 0 || perCard <= 0) return 0;
        return cards > int.MaxValue / perCard ? int.MaxValue : (int)(cards * perCard);
    }

    static void RunOnAreaFrame(Player player, Action<GameArea> work)
    {
        if (player.Frames.Area is { Owned: true } owned) work(owned);
        else if (player.Frames.Area is { } area) area.Defer(work);
        else _ = player.Frames.AreaReady.ContinueWith(t => t.Result.Defer(work),
            TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously);
    }

    /// <summary>Hot-reload recovery: queues an on-frame scan of active Pilfering maps to repopulate <see cref="State.TrackedBosses"/>.</summary>
    public static void SeedOpenAreas()
    {
        HashSet<InstanceState>? seen = null;
        foreach (var player in InGame.Keys)
        {
            if (player.Closed || player.LeavingArea || !Active(player)) continue;
            var instance = player.Instance;
            if (instance is null || !(seen ??= []).Add(instance)) continue;
            var state = StateOf(instance);
            long snapshot;
            lock (state) snapshot = state.Stolen;
            RunOnAreaFrame(player, area => SeedTrackedBossesLocked(player, instance, area, state, snapshot));
        }
    }

    static void SeedTrackedBossesLocked(Player player, InstanceState instance, GameArea world, State state, long preReloadStolen)
    {
        var actor = ReferenceEquals(player.Area, world) ? player
            : instance.PlayersSnapshot.FirstOrDefault(p => ReferenceEquals(p.Area, world) && !p.Closed && !p.LeavingArea);
        if (actor is null || !Active(actor)) return;
        if (Packs.For(actor.Layout.Id)?.Bosses is not { Count: > 0 } bosses) return;
        lock (state)
        {
            if (state.Released) { state.BossesObserved = true; return; }
        }
        foreach (var (id, monster) in world.Monsters)
            SeedOneBoss(monster, id, bosses, state, preReloadStolen);
        foreach (var (id, monster) in world.DormantMonsters)
            SeedOneBoss(monster, id, bosses, state, preReloadStolen);
        state.BossesObserved = true;
    }

    static void SeedOneBoss(SpawnedMonster monster, uint id, IReadOnlyList<int> bosses, State state, long stolen)
    {
        if (!IsLivingDefaultBoss(monster, bosses, except: null)) return;
        state.TrackedBosses[id] = monster;
        if (monster.Mods.AppliedSources.Contains(AppliedSource, StringComparer.Ordinal))
            MonsterStates.GetOrCreateValue(monster).AppliedStolen = stolen;
    }

    public static IReadOnlyDictionary<uint, int>? SpawnEffects(Player player, MonsterCatalog.Variety variety, out long appliedStolen)
    {
        appliedStolen = 0;
        if (!Active(player) || !IsDefaultMapBoss(player, variety)) return null;
        long stolen;
        var state = StateOf(player.Instance);
        lock (state)
        {
            if (state.Released) return null;
            stolen = state.Stolen;
        }
        if (stolen <= 0) return null;
        var mods = MapModsOf(player)!;
        int toughness = Scale(stolen, mods.Get(Stat.MapBossTankinessPlusPctPerDivinationCard));
        int damage = Scale(stolen, mods.Get(Stat.MapBossDamagePlusPctPerDivinationCard));
        var effects = new Dictionary<uint, int>();
        if (toughness > 0) effects[MonsterToughness] = toughness;
        if (damage > 0) effects[Stat.DamagePlusPct] = damage;
        if (effects.Count == 0) return null;
        appliedStolen = stolen;
        return effects;
    }

    /// <summary>Registers a freshly spawned or restored default map boss for thread-safe tracking and exact delta scaling.
    /// <paramref name="pilferedStolen"/> is the stolen count applied by <see cref="SpawnEffects"/>, or <c>-1</c> when the
    /// monster was restored with <see cref="AppliedSource"/> already present.</summary>
    public static void TrackBoss(Player player, uint id, SpawnedMonster monster, long pilferedStolen)
    {
        if (!Active(player) || !monster.Hostile || monster.SummonerId is not null || monster.OwnerId is not null
            || !IsDefaultMapBoss(player, monster.Variety)) return;
        var instance = player.Instance;
        var state = StateOf(instance);
        long currentStolen;
        bool pendingChanged = false;
        lock (state)
        {
            if (state.Released) return;
            currentStolen = state.Stolen;
            if (state.PendingForms)
            {
                state.PendingForms = false;
                pendingChanged = true;
            }
        }
        state.TrackedBosses[id] = monster;
        state.BossesObserved = true;
        var mState = MonsterStates.GetOrCreateValue(monster);
        mState.AppliedStolen = pilferedStolen < 0 ? currentStolen : pilferedStolen;
        if (pendingChanged) Save(instance, state);
        if (currentStolen > mState.AppliedStolen) ScheduleLiveSync(player, state);
    }

    public static bool Claim(Player player, WorldItemObject ground)
    {
        if (ground.PlayerDropped) return false;
        if (!Active(player)) return false;
        var item = ground.Item;
        var catalog = ItemsFor(player);
        if (catalog.ByHash(item.TypeHash) is not { Class: "DivinationCard" } type) return false;
        var instance = player.Instance;
        var state = StateOf(instance);
        if (!AnyDefaultBossRemaining(player, state)) return false;
        int stack = Math.Max(1, (int)item.StackSize);
        string saved;
        long stolen;
        lock (state)
        {
            if (state.Released) return false;
            state.Cards.Add(CharacterSaves.ToSaved(item, catalog.Mods));
            state.Stolen += stack;
            stolen = state.Stolen;
            saved = JsonSerializer.Serialize(state);
        }
        instance.ContentState[SaveKey] = saved;
        ScheduleLiveSync(player, state);
        Console.WriteLine($"[map-pilfering] {CharacterName(player)}: pilfered {type.Name} x{stack} ({stolen} stolen)");
        return true;
    }

    public static void ReleaseOnKill(Player player, SpawnedMonster monster, List<ItemDrops.Drop> drops)
    {
        if (!Active(player) || monster.Rarity != MonsterRarity.Unique
            || monster.SummonerId is not null || monster.OwnerId is not null
            || !IsDefaultMapBoss(player, monster.Variety))
            return;
        if (Packs.For(player.Layout.Id)?.Bosses is not { Count: > 0 } bosses) return;
        var instance = player.Instance;
        var state = StateOf(instance);
        if (monster.ObjectId != 0) state.TrackedBosses.TryRemove(monster.ObjectId, out _);
        lock (state)
        {
            if (state.Released) return;
        }
        if (AnyDefaultBossAlive(player, state, bosses, monster)) return;
        if (HasPendingFollowUp(player, state, monster.Variety!))
        {
            bool changed;
            lock (state)
            {
                if (state.Released) return;
                changed = !state.PendingForms;
                state.PendingForms = true;
            }
            if (changed) Save(instance, state);
            return;
        }
        List<CharacterSaves.SavedItem> saved;
        string releasedJson;
        lock (state)
        {
            if (state.Released) return;
            state.Released = true;
            saved = [.. state.Cards];
            state.Cards.Clear();
            state.Stolen = 0;
            state.PendingForms = false;
            releasedJson = JsonSerializer.Serialize(state);
        }
        state.TrackedBosses.Clear();
        instance.ContentState[SaveKey] = releasedJson;
        if (saved.Count == 0) return;
        var catalog = ItemsFor(player);
        bool duplicate = (MapModsOf(player)?.Get(Stat.MapBossDivinationCardsDuplicated) ?? 0) > 0;
        int copies = duplicate ? 2 : 1;
        int released = 0;
        foreach (var savedCard in saved)
        {
            Item item;
            try { item = CharacterSaves.FromSaved(savedCard, catalog); }
            catch (Exception ex)
            {
                Console.WriteLine($"[map-pilfering] could not restore a stolen card: {ex.Message}");
                continue;
            }
            if (catalog.ByHash(item.TypeHash) is not { } type) continue;
            for (int i = 0; i < copies; i++)
            {
                drops.Add(new ItemDrops.Drop(i == 0 ? item : item with { }, type));
                released++;
            }
        }
        Console.WriteLine($"[map-pilfering] {CharacterName(player)}: final map boss {monster.Label} returned " +
            $"{saved.Count} stolen card stack(s), {released} card item(s) (x{copies})");
    }

    static void ScheduleLiveSync(Player player, State state)
    {
        var instance = player.Instance;
        var world = player.Area;
        if (!world.Driven || world.Owned)
        {
            SyncLiveBonusesLocked(player, instance, world, state);
            return;
        }
        lock (state)
        {
            if (state.LiveSyncQueued) return;
            state.LiveSyncQueued = true;
        }
        RunOnAreaFrame(player, area => SyncLiveBonusesLocked(player, instance, area, state));
    }

    static void SyncLiveBonusesLocked(Player player, InstanceState instance, GameArea world, State state)
    {
        long stolen;
        bool released;
        lock (state)
        {
            state.LiveSyncQueued = false;
            stolen = state.Stolen;
            released = state.Released;
        }
        if (released) return;
        var actor = ReferenceEquals(player.Area, world) ? player
            : instance.PlayersSnapshot.FirstOrDefault(p => ReferenceEquals(p.Area, world) && !p.Closed && !p.LeavingArea);
        if (actor is null || !Active(actor)) return;
        if (Packs.For(actor.Layout.Id)?.Bosses is not { Count: > 0 } bosses) return;
        var mods = MapModsOf(actor)!;
        int toughnessPerCard = mods.Get(Stat.MapBossTankinessPlusPctPerDivinationCard);
        int damagePerCard = mods.Get(Stat.MapBossDamagePlusPctPerDivinationCard);

        foreach (var (id, monster) in state.TrackedBosses)
            if (monster.Dead || monster.Life == 0) state.TrackedBosses.TryRemove(id, out _);

        foreach (var (id, monster) in world.Monsters)
        {
            if (!IsLivingDefaultBoss(monster, bosses, except: null)) continue;
            state.TrackedBosses[id] = monster;
            if (stolen > 0) Apply(actor, world, id, monster, stolen, toughnessPerCard, damagePerCard);
        }
        foreach (var (id, monster) in world.DormantMonsters)
        {
            if (!IsLivingDefaultBoss(monster, bosses, except: null)) continue;
            state.TrackedBosses[id] = monster;
            if (stolen > 0) Apply(actor, world, id, monster, stolen, toughnessPerCard, damagePerCard);
        }
        state.BossesObserved = true;
    }

    static void Apply(Player player, GameArea world, uint id, SpawnedMonster monster,
        long targetStolen, int toughnessPerCard, int damagePerCard)
    {
        var mState = MonsterStates.GetOrCreateValue(monster);
        long applied = mState.AppliedStolen;
        if (targetStolen <= applied) return;

        int addToughness = Scale(targetStolen, toughnessPerCard) - Scale(applied, toughnessPerCard);
        int addDamage = Scale(targetStolen, damagePerCard) - Scale(applied, damagePerCard);
        if (!mState.BaseCaptured)
        {
            mState.BaseCaptured = true;
            mState.BaseDamagePct = monster.Mods.Effects[Stat.DamagePlusPct];
            mState.BaseAttack = monster.Attack;
            mState.BaseKit = monster.Kit.Count > 0 ? [.. monster.Kit] : null;
        }
        var delta = new Dictionary<uint, int>();
        if (addToughness > 0) delta[MonsterToughness] = addToughness;
        if (addDamage > 0) delta[Stat.DamagePlusPct] = addDamage;
        if (delta.Count > 0)
        {
            monster.Mods = monster.Mods with { Effects = monster.Mods.Effects.Combine(delta) };
            if (!monster.Mods.AppliedSources.Contains(AppliedSource, StringComparer.Ordinal))
                monster.Mods = monster.Mods with { AppliedSources = [.. monster.Mods.AppliedSources, AppliedSource] };
            monster.RebuildStats();
        }
        player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin);
        var skills = TormentSkills(player, monster, origin?.Object.Skills, delta.Count > 0, addDamage > 0 ? ScaleDamage : null);

        void ScaleDamage()
        {
            int currentDamagePct = monster.Mods.Effects[Stat.DamagePlusPct];
            double baseFactor = Math.Max(0.0, 1 + mState.BaseDamagePct / 100.0);
            double newFactor = Math.Max(0.0, 1 + currentDamagePct / 100.0);
            if (baseFactor > 0 && newFactor != baseFactor)
                ScaleFromBase(monster, mState, newFactor / baseFactor);
        }
        mState.AppliedStolen = targetStolen;
        monster.Life = monster.MaxLife;
        bool shown = world.Monsters.TryGetValue(id, out var active) && ReferenceEquals(active, monster);
        if (shown)
        {
            world.Life.Set(id, AreaLife.LifePool, monster.Life);
            if (monster.Attack is { } attack) SetStats(player, id, attack.Stats());
        }
        if (origin is not null) SyncOrigin(player, world, id, monster, shown, origin, skills);
    }

    static void ScaleFromBase(SpawnedMonster monster, MonsterPilferState mState, double ratio)
    {
        MonsterAttack Scale(MonsterAttack attack) => attack with
        {
            Damage = attack.Damage.Scale(ratio).Round(),
            ComboSteps = attack.ComboSteps?.Select(step => step with
            {
                ChildAttack = step.ChildAttack with { Damage = step.ChildAttack.Damage.Scale(ratio).Round() },
            }).ToImmutableArray(),
        };

        if (mState.BaseKit is { Length: > 0 } baseKit)
        {
            ushort? activeSkillId = monster.Attack?.SkillId;
            var nextKit = new MonsterKitSkill[baseKit.Length];
            MonsterAttack? activeAttack = null;
            for (int i = 0; i < baseKit.Length; i++)
            {
                var scaled = Scale(baseKit[i].Attack);
                nextKit[i] = baseKit[i] with { Attack = scaled };
                if (activeSkillId is ushort sid && scaled.SkillId == sid) activeAttack = scaled;
            }
            var cooldowns = monster.KitReadyAtSlot;
            monster.SetKit(nextKit, activeAttack ?? (mState.BaseAttack is { } baseAttack ? Scale(baseAttack) : null));
            ClearMonsterKitState(monster);
            monster.KitReadyAtSlot = cooldowns;
        }
        else if (mState.BaseAttack is { } baseAttack)
            monster.Attack = Scale(baseAttack);
    }

    static void SyncOrigin(Player player, GameArea world, uint id, SpawnedMonster monster, bool shown,
        SharedMonsterOrigin origin, IReadOnlyList<GrantedSkill>? skills)
    {
        var client = new List<(uint Key, int Value)>();
        if (monster.Attack is { } attack) client.AddRange(attack.Stats());
        var keys = client.Count == 0 ? null : client.Select(c => c.Key).ToHashSet();
        var obj = origin.Object with { Mods = monster.Mods.Mods, Life = monster.Life, Skills = skills };
        if (keys is not null)
            obj = obj with { Stats = [.. (origin.Object.Stats ?? []).Where(s => !keys.Contains(s.Key)), .. client] };
        player.Instance.World.MonsterOrigins[id] = origin with { Object = obj };
        if (!shown || !world.Owned) return;
        var magic = new BlobWriter();
        MagicProperties.Write(magic, (byte)monster.Rarity, identified: true, monster.Mods.Mods, monster.Mods.NameWords, origin.Object.Name);
        magic.U8(0);
        world.Delta.Add(id, InstanceEntities.ComponentUpdate(id, 2, magic.ToArray()),
            $"map pilfering boss 0x{id:x} mods");
        if (skills is { Count: > 0 })
        {
            var removed = (origin.Object.Skills ?? []).Select(s => s.Id).Except(skills.Select(s => s.Id)).ToArray();
            foreach (var batch in InstanceEntities.PlayerSkillsChangeBatches(id, skills, removed))
                world.Delta.Add(id, batch, $"map pilfering boss 0x{id:x} skills");
        }
    }
}
