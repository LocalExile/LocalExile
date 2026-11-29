using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Ultimatum;

/// <summary>An instance-owned kill trial. The native choice packet is the only way to accept the next round.</summary>
public sealed class UltimatumModule : IModule
{
    const string StateKey = "Ultimatum/Trial";
    const uint PreviewInventory = 0x554c;
    readonly ConditionalWeakTable<InstanceState, Live> runs = new();
    readonly ConditionalWeakTable<Player, View> views = new();
    bool stopped;

    sealed class View { public uint Npc; public bool Preview; }
    sealed class Live(Kept saved, UltimatumRun run)
    {
        public readonly SemaphoreSlim Gate = new(1);
        public readonly UltimatumRun Run = run;
        public readonly string Owner = saved.Owner;
        public readonly int X = saved.X, Y = saved.Y;
        public readonly byte Level = saved.Level, Encounter = saved.Encounter;
        public CharacterSaves.SavedItem Preview = saved.Preview;
        public readonly ConcurrentDictionary<uint, byte> Members = new((saved.Members ?? [])
            .Select(id => new KeyValuePair<uint, byte>(id, 0)));
        public volatile Kept Snapshot = saved;
        public int Total = saved.Total;
        public double OutsideSince = -1;
    }
    sealed record Kept(string Owner, int X, int Y, byte Level, byte Encounter, int Total,
        CharacterSaves.SavedItem Preview, UltimatumRun.Snapshot Run, uint[]? Members = null);
    sealed class Cleanup(Action action) : IDisposable { public void Dispose() => action(); }

    public void Load(IModuleContext module)
    {
        UltimatumTables.LoadData();
        string id = module.Manifest.Id;
        module.Lifetime.Own(new Cleanup(() => { stopped = true; runs.Clear(); views.Clear(); }));
        GameEvents.AreaPopulated.Add(id, area => Place(module, area));
        GameEvents.PlayerEntered.Add(id, Enter);
        GameEvents.AreaTick.Add(id, p => Of(p) is not null ? (player, _) => Tick(player) : null);
        GameEvents.NpcTalk.Add(id, Talk);
        GameEvents.MonsterKilled.Add(id, Killed);
        GameEvents.Packet(InstanceUltimatum.ChoiceId).Add(id, Choose);
        GameEvents.Packet(InstanceUltimatum.WithdrawId).Add(id, Withdraw);
        GameEvents.Drops.Add(id, drop =>
        {
            if (Of(drop.Player) is { } live && live.Members.ContainsKey(drop.Monster.ObjectId))
            { drop.Cancel = true; drop.Gold = 0; }
        });
        module.Lifetime.Own(MonsterModEffects.HandOverMore(
            [Stat.Of("ultimatum_monster_life_+%_final")], [Stat.Of("ultimatum_monster_damage_+%_final")], []));
        GameEvents.PlayerDied.Add(id, async (p, _) => await Fail(p));
        GameEvents.PlayerLeaving.Add(id, async (p, _) => await Fail(p));
        GameEvents.StateBuilding.Add(id, Describe);
        GameEvents.MapOpening.Add(id, request =>
        {
            if (request.Opening is not { } opening || request.Campaign) return;
            // Unknown objective/reward executors remain visible rather than claiming full scarab support.
            if (opening.Mods.Get(Stat.Of("map_area_contains_ultimatum")) > 0)
                module.Log("Ultimatum: kill-trial route enabled; other objectives, daemon choices, reward weights and Inscription remain incomplete");
        });
    }

    Live? Of(Player p)
    {
        if (stopped || p.Instance is not { } instance) return null;
        if (runs.TryGetValue(instance, out var run)) return run;
        if (!instance.ContentState.TryGetValue(StateKey, out string? json)) return null;
        Kept? saved;
        try { saved = JsonSerializer.Deserialize<Kept>(json); }
        catch (JsonException) { return null; }
        if (saved is null || UltimatumRun.Restore(saved.Run) is not { } restored) return null;
        // A generation interrupted before its complete wave was recorded must never pay that wave.
        restored.CancelBuild();
        return runs.GetValue(instance, _ => new(saved, restored));
    }

    static IReadOnlyDictionary<uint, int> Stats(Player p) => p.Instance.KeptAreaStats ?? AreaLeagueStats(p);
    static int S(Player p, string id) => Stats(p).GetValueOrDefault(Stat.Of(id));
    static IEnumerable<Player> Clients(Player p) => InGame.Keys.Where(peer => ReferenceEquals(peer.Instance, p.Instance)
        && peer.HasClient && peer.Connection.PlayerSent && !peer.LeavingArea && !peer.Closed);
    static bool Owner(Player p, Live run) => p.Character.Name == run.Owner;

    async Task Place(IModuleContext module, AreaPopulated area)
    {
        var p = area.Player;
        if (stopped || !MapDevices.IsMapArea(p.Layout.Hash) || Of(p) is not null
            || S(p, "map_area_contains_ultimatum") <= 0 || S(p, "map_nuke_everything") != 0
            || S(p, "atlas_keystone_no_extra_content") != 0
            || (S(p, "map_disable_leagues") & (1 << 24)) != 0) return;
        var rng = new Random(area.Seed ^ 0x554c5449);
        if (Npcs.Find(UltimatumTables.Trialmaster) is not { Supported: true }
            || UltimatumTables.Monsters.Count == 0 || UltimatumTables.MonsterChoices.Count < 3) return;
        if (AreaPopulation.EncounterSpot(area, area.Taken, rng) is not { } at) return;
        var run = new UltimatumRun(area.Seed, S(p, "map_ultimatum_lasts_13_rounds") > 0 ? 13 : 10,
            S(p, "map_ultimatum_leads_to_boss") > 0 && S(p, "map_ultimatum_trialmaster_cannot_spawn") == 0);
        var preview = Reward(p, area.Level, 1, rng);
        if (preview is null) return;
        var saved = new Kept(CharacterName(p), at.X, at.Y, area.Level, 0, 0, CharacterSaves.ToSaved(preview), run.Save());
        var live = runs.GetValue(p.Instance, _ => new(saved, run));
        Keep(p, live);
        module.Log($"Ultimatum placed at ({live.X}, {live.Y}) in {p.Layout.Id}, owner={live.Owner}");
        await Task.CompletedTask;
    }

    static void Keep(Player p, Live live)
    {
        var saved = new Kept(live.Owner, live.X, live.Y, live.Level, live.Encounter, live.Total, live.Preview,
            live.Run.Save(), [.. live.Members.Keys]);
        p.Instance.ContentState[StateKey] = JsonSerializer.Serialize(saved);
        live.Snapshot = saved;
    }

    async Task Enter(Player p)
    {
        if (Of(p) is not { } live || Npcs.Find(UltimatumTables.Trialmaster) is not { Supported: true } npc) return;
        var view = views.GetValue(p, _ => new());
        // A new scene has a new inventory manager even if restored NPC ids happen to match the previous scene.
        view.Preview = false;
        lock (p.Npcs)
            view.Npc = p.Npcs.FirstOrDefault(e => e.Value.Npc.Id == UltimatumTables.Trialmaster).Key;
        if (view.Npc == 0) view.Npc = await SpawnNpc(p, npc, live.X, live.Y, 0);
        // Object construction supplies globals.ultimatum_npc before ClientUltimatum resolves its anchor.
        await PlayerOf(p).Send(InstanceRulesets.Attach(InstanceUltimatum.RulesetRow));
        await live.Gate.WaitAsync();
        try
        {
            if (live.Run.Current == UltimatumRun.Stage.Failed) await EndFight(p, live);
            if (live.Run.Current is UltimatumRun.Stage.Choosing or UltimatumRun.Stage.Building
                or UltimatumRun.Stage.Fighting or UltimatumRun.Stage.Complete) await Present(p, live);
        }
        finally { live.Gate.Release(); }
    }

    async Task<bool> Talk(Player p, uint id, SpawnedNpc npc)
    {
        if (npc.Npc.Id != UltimatumTables.Trialmaster || Of(p) is not { } live) return false;
        await live.Gate.WaitAsync();
        try
        {
            if (!Owner(p, live)) return true;
            if (live.Run.Current is UltimatumRun.Stage.Failed or UltimatumRun.Stage.Claimed) return true;
            if (live.Run.Open()) Keep(p, live);
            await Present(p, live);
            return true;
        }
        finally { live.Gate.Release(); }
    }

    async Task<bool> Choose(Player p, byte[] message)
    {
        if (!InstanceUltimatum.TryReadChoice(message, out var choice)) return true;
        return await Decide(p, choice);
    }

    async Task<bool> Withdraw(Player p, byte[] message) => !InstanceUltimatum.IsWithdraw(message)
        || await Decide(p, new(255, true));

    async Task<bool> Decide(Player p, InstanceUltimatum.Choice choice)
    {
        if (Of(p) is not { } live) return true;
        await live.Gate.WaitAsync();
        try
        {
            if (stopped || !Owner(p, live) || p.PlayerLife == 0 || !views.TryGetValue(p, out var view) || view.Npc == 0) return true;
            var pos = p.Walk.Position(AreaTime(p));
            if (Distance(((int)pos.X, (int)pos.Y), (live.X, live.Y)) > Radius(p, live)) return true;
            if (choice.Index == 255 && choice.Confirmed)
            {
                if (live.Run.Claim() is not { } rewards) return true;
                // The claim is committed before any network await; a replay cannot create another reward.
                var created = new List<(uint Id, WorldItemObject Ground)>();
                foreach (var saved in rewards)
                {
                    var ground = new WorldItemObject(live.X, live.Y, CharacterSaves.FromSaved(saved, ItemsFor(p)));
                    created.Add((p.Instance.Ground.Add(ground, p, shared: false), ground));
                }
                Keep(p, live);
                foreach (var (id, ground) in created)
                    await SendGroundItem(p, id, ground, "Ultimatum earned reward", justDropped: true);
                await Publish(p, live);
                return true;
            }
            if (live.Run.Accept(choice.Index, choice.Confirmed) is null) return true;
            Keep(p, live);
            await BuildWave(p, live);
            await Publish(p, live);
            return true;
        }
        finally { live.Gate.Release(); }
    }

    async Task BuildWave(Player p, Live live)
    {
        var rng = new Random(unchecked(live.Run.Seed ^ (live.Run.Completed + 1) * 7919));
        var spawned = new List<uint>();
        var mods = WaveModifiers(p, live);
        // Server population calibration; the original server's kill quota is not exported in client tables.
        int count = live.Run.BossRound ? 1 : Math.Clamp((int)(24L * Math.Max(0L, 100L + S(p, "map_ultimatum_exterminate_encounter_monsters_required_+%")) / 100), 1, 200);
        for (int i = 0; i < count && !stopped; i++)
        {
            var variety = live.Run.BossRound ? Monsters.Find(UltimatumTables.Boss) : UltimatumTables.Monsters[rng.Next(UltimatumTables.Monsters.Count)];
            if (variety is not { Supported: true }) break;
            var proposed = (live.X + rng.Next(-30, 31), live.Y + rng.Next(-30, 31));
            var at = p.Layout.Near(proposed);
            if (Distance(at, (live.X, live.Y)) > Radius(p, live) || !p.Layout.WalkableFor(at.Item1, at.Item2, Math.Clamp(variety.ObjectSize - 1, 0, 4))) continue;
            var rarity = live.Run.BossRound ? MonsterRarity.Unique : i % 8 == 0 ? MonsterRarity.Rare : MonsterRarity.Normal;
            var rareMods = rarity == MonsterRarity.Rare
                && live.Run.Active.Any(h => UltimatumTables.Find(h)?.Id == "MonsterExtraRareModifiers")
                ? LethalRareModifiers(variety, live.Level, rng.Next(), S(p, "map_rare_monster_num_additional_modifiers")) : null;
            uint id = await SpawnMonster(p, variety, live.Level, rarity,
                at.Item1, at.Item2, mods: rareMods, extraMods: mods, instanceOwned: true,
                owned: (_, body) => { body.EntranceGrace = true; });
            if (id != 0)
            {
                spawned.Add(id); live.Members.TryAdd(id, 0);
                Keep(p, live);
            }
        }
        if (spawned.Count == 0 || stopped)
        {
            await EndFight(p, live);
            Keep(p, live);
            return;
        }
        live.Total = spawned.Count;
        live.Run.Spawned(spawned);
        Keep(p, live);
        foreach (uint id in spawned)
            if (p.Area.Monsters.TryGetValue(id, out var monster)) monster.EntranceGrace = false;
    }

    /// <summary>Lethal Rare Monsters' client description adds two modifiers; the ordinary pool owns weights and caps.</summary>
    public static MonsterModSet LethalRareModifiers(MonsterCatalog.Variety variety, byte level, int seed, int mapExtra = 0)
    {
        var rng = new Random(seed);
        int count = MonsterModCatalog.AffixCount(MonsterRarity.Rare, level, rng) + 2 + Math.Max(0, mapExtra);
        return MonsterModRolls.Roll(variety, level, MonsterRarity.Rare, rng, alone: true, count: count);
    }

    static MonsterModSet WaveModifiers(Player p, Live live)
    {
        var rng = new Random(unchecked(live.Run.Seed ^ live.Run.Completed * 2017));
        var rows = live.Run.Active.SelectMany(h => UltimatumTables.Find(h)?.Mods ?? [])
            .Concat(UltimatumTables.WaveMods(live.Run.Completed + 1));
        var mods = new List<ItemMod>();
        var stats = new Dictionary<uint, int>();
        foreach (int row in rows)
        {
            if (ItemsFor(p).Mods.Row(row) is not { } mod) continue;
            var rolled = mod.Roll(ModSection.Explicit, rng);
            mods.Add(rolled);
            for (int i = 0; i < mod.Stats.Count && i < rolled.Values.Count; i++)
            {
                uint stat = mod.Stats[i].Id;
                stats[stat] = stats.GetValueOrDefault(stat) + rolled.Values[i];
                if (stat == Stat.Of("resist_all_%"))
                    stats[Stat.BaseResistAllElementsPct] = stats.GetValueOrDefault(Stat.BaseResistAllElementsPct) + rolled.Values[i];
            }
        }
        stats[Stat.MonsterSlainExperiencePlusPct] = S(p, "map_ultimatum_monster_experience_+%");
        return new(mods, [], new(stats));
    }

    static int Radius(Player p, Live live) => Math.Clamp(70 + S(p, "map_ultimatum_encounter_radius_+%_per_round") * live.Run.Completed * 70 / 100, 20, 150);

    static double Distance((int X, int Y) a, (int X, int Y) b) => Math.Sqrt((double)(a.X - b.X) * (a.X - b.X) + (double)(a.Y - b.Y) * (a.Y - b.Y));

    async Task Tick(Player p)
    {
        if (Of(p) is not { } live || !Owner(p, live) || !await live.Gate.WaitAsync(0)) return;
        try
        {
            if (live.Run.Current != UltimatumRun.Stage.Fighting) return;
            bool changed = false;
            foreach (uint id in live.Run.Living.ToArray())
                if (p.Area.Monsters.TryGetValue(id, out var monster) && (monster.Dead || monster.Life == 0))
                { live.Run.Killed(id); changed = true; }
            var at = p.Walk.Position(AreaTime(p));
            double now = AreaTime(p);
            if (Distance(((int)at.X, (int)at.Y), (live.X, live.Y)) > Radius(p, live))
            {
                if (live.OutsideSince < 0) live.OutsideSince = now;
                if (now - live.OutsideSince >= 5) { await EndFight(p, live); changed = true; }
            }
            else live.OutsideSince = -1;
            if (live.Run.Current == UltimatumRun.Stage.Fighting && live.Run.Living.Count == 0)
            {
                Finish(p, live);
                changed = true;
            }
            if (changed) { Keep(p, live); await Publish(p, live); }
        }
        finally { live.Gate.Release(); }
    }

    async Task Killed(MonsterKill kill)
    {
        if (Of(kill.Player) is not { } live) return;
        await live.Gate.WaitAsync();
        try
        {
            if (live.Run.Current != UltimatumRun.Stage.Fighting || !live.Run.Living.Contains(kill.Monster.ObjectId)) return;
            if (live.Run.Killed(kill.Monster.ObjectId)) Finish(kill.Player, live);
            Keep(kill.Player, live);
            await Publish(kill.Player, live);
        }
        finally { live.Gate.Release(); }
    }

    static void Finish(Player p, Live live)
    {
        if (!live.Run.Finish(live.Preview)) return;
        var rng = new Random(unchecked(live.Run.Seed ^ live.Run.Completed * 3571));
        if (Reward(p, live.Level, live.Run.Completed + 1, rng) is { } next) live.Preview = CharacterSaves.ToSaved(next);
    }

    static async Task EndFight(Player p, Live live)
    {
        var removed = new List<uint>();
        foreach (uint id in live.Members.Keys)
        {
            var body = p.Area.Monsters.GetValueOrDefault(id) ?? p.Area.DormantMonsters.GetValueOrDefault(id);
            if (body is null || body.Dead || body.Life == 0) continue;
            body.NoRewards = true; body.Dead = true; body.Life = 0; body.ActionGeneration++;
            p.Area.Monsters.Remove(id); p.Area.DormantMonsters.Remove(id);
            p.Instance.World.MonsterOrigins.TryRemove(id, out _);
            removed.Add(id);
        }
        live.Run.Fail(); Keep(p, live);
        if (removed.Count > 0) p.Area.MonstersVersion++;
        foreach (uint id in removed) await SendWorldRemoval(p, id, "Ultimatum ended");
    }

    async Task Fail(Player p)
    {
        if (Of(p) is not { } live || !Owner(p, live)) return;
        await live.Gate.WaitAsync();
        try
        {
            if (live.Run.Current is not (UltimatumRun.Stage.Choosing or UltimatumRun.Stage.Building or UltimatumRun.Stage.Fighting)) return;
            await EndFight(p, live); await Publish(p, live);
        }
        finally { live.Gate.Release(); }
    }

    static Item? Reward(Player p, byte level, int round, Random rng)
    {
        bool catalyst = S(p, "map_ultimatum_rewards_are_catalysts") > 0;
        var pool = ItemsFor(p).All.Where(t => t.Supported && t.Class == "StackableCurrency" && t.DropLevel <= level
            && (catalyst ? t.Id.Contains("/CurrencyJewelleryQuality", StringComparison.Ordinal)
                : t.Id is "Metadata/Items/Currency/CurrencyRerollRare" or "Metadata/Items/Currency/CurrencyUpgradeToRare"
                    or "Metadata/Items/Currency/CurrencyRerollMagic" or "Metadata/Items/Currency/CurrencyUpgradeMagicToRare")).ToArray();
        if (pool.Length == 0) return null;
        var type = pool[rng.Next(pool.Length)];
        return ItemCatalog.Create(type) with { ItemLevel = level,
            StackSize = (ushort)Math.Clamp(round + S(p, "map_ultimatum_reward_tiers_+"), 1, Math.Max(1, (int)type.MaxStack)) };
    }

    async Task Present(Player p, Live live)
    {
        var channel = PlayerOf(p);
        await channel.Send(InstanceUltimatum.Encounter(live.Encounter));
        var view = views.GetValue(p, _ => new());
        if (view.Preview) await channel.Send(InstanceInventories.RemoveInventory(PreviewInventory, manager: 1));
        var reward = CharacterSaves.FromSaved(live.Preview, ItemsFor(p));
        await channel.Send(InstanceInventories.AddInventory(PreviewInventory, new(66, 44, 2, 4), manager: 1,
            items: live.Run.Current is UltimatumRun.Stage.Claimed or UltimatumRun.Stage.Failed ? [] : [new(1, 0, 0, reward)]));
        view.Preview = true;
        await channel.Send(InstanceUltimatum.RewardInventory(PreviewInventory));
        uint npc;
        lock (p.Npcs) npc = p.Npcs.FirstOrDefault(e => e.Value.Npc.Id == UltimatumTables.Trialmaster).Key;
        if (npc != 0) await channel.Send(InstanceRulesets.Event("altar_wake", npc));
        uint stage = live.Run.Current switch
        {
            UltimatumRun.Stage.Waiting => 0, UltimatumRun.Stage.Choosing or UltimatumRun.Stage.Complete => 1,
            UltimatumRun.Stage.Building or UltimatumRun.Stage.Fighting => 2, _ => 0,
        };
        await channel.Send(InstanceUltimatum.Choices(stage, 0, (byte)live.Run.Completed, 0, 0,
            false, 255, live.Run.Active, live.Run.Offered));
        if (live.Total > 0)
            await channel.Send(InstanceUltimatum.Progress((uint)Math.Max(0, live.Total - live.Run.Living.Count), (uint)live.Total));
    }

    async Task Publish(Player p, Live live)
    {
        foreach (var peer in Clients(p)) await Present(peer, live);
    }

    void Describe(Player p, JsonObject state)
    {
        if (Of(p) is not { } live) return;
        var saved = live.Snapshot;
        state["ultimatum"] = JsonSerializer.SerializeToNode(new
        {
            owner = saved.Owner, x = saved.X, y = saved.Y, stage = saved.Run.Stage.ToString(),
            completed = saved.Run.Completed, limit = saved.Run.Limit, boss = saved.Run.Boss,
            living = saved.Run.Living, active = saved.Run.Active, offered = saved.Run.Offered,
            rewards = saved.Run.Rewards.Length, npc = views.TryGetValue(p, out var view) ? view.Npc : 0,
        });
    }
}
