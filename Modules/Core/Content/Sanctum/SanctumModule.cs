using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Sanctum;

/// <summary>
/// The Forbidden Sanctum (Path of Exile 3.29):
/// - Retail <c>SanctumFoyer_Fellshrine</c> hub with Divinia at the door, Relic Altar (<c>0x7b 0x44</c>),
///   Relic Locker (<c>0x7b 0x46</c>), and Entrance Door opening the native Sanctum Map UI (<c>0x7b 0x45</c>).
/// - 4 Floors × 8 Stages (32 rooms) with <c>SanctumPlugin</c> room layouts, exact <c>.arm</c> spawner &amp; reward placements,
///   and native 3.29 <c>SanctumMapWindow</c> room selection (<c>S->C 0x02c9</c> / <c>C->S 0x02ca</c>).
/// - Live-accurate Resolve, Inspiration, Armour Resolve Mitigation, Evasion Resolve Avoidance, and ES Resolve Aegis,
///   synced in real time to the native Sanctum HUD with 0-Resolve defeat handling.
/// - All 129 3.29 Boons, Afflictions, and Pacts; Healing / Afflicted / Benevolent / Radiant Fountains; Merchant;
///   Accursed Pact; Deferred Currency Offers; Major &amp; Minor Treasure.
/// - Floor Bosses (Varakath, Braom &amp; Uzar, Xenathar, Lycia) + Beyond (<c>Lycia, Herald of the Scourge</c>)
///   with rolled Relic drops, Unique Relics including <c>The Original Scripture</c>, and <c>Original Sin</c> on no-hit completion.
/// </summary>
public sealed class SanctumModule : IModule
{
    readonly SanctumEncounter _encounter = new();
    SanctumHub _hub = default!;
    SanctumAirlock _airlock = default!;

    // GrantedFlags of BuffDefinitions[2119], sanctum_failure.
    static readonly uint[] FailureFlags = [Stat.BaseCannotBeDamaged, Stat.IsHiddenMonster, Stat.MinionsTakeNoActions,
        Stat.InGracePeriod, Stat.BaseDealNoDamage, Stat.MinionsDealNoDamage, Stat.MinionsCannotBeDamaged];

    public static void LoadData() => SanctumTables.LoadGameData();

    public void Load(IModuleContext module)
    {
        LoadData();
        _hub = new SanctumHub(_encounter);
        SanctumHub.RegisterFellshrineOverlays(module);
        _airlock = new SanctumAirlock(_encounter);
        _encounter.Airlock = _airlock;
        string id = module.Manifest.Id;

        InstanceEvents.TerrainPluginStates.Add(id, _encounter.PlanTerrain);

        // Attach SanctumAirlockRules (134) + SanctumHubRules (142) in Foyer, and SanctumRules (133) in Sanctum floors,
        // before 0x21 so SanctumMapWindow and SanctumHUD attach cleanly on area open.
        GameEvents.AreaRuleset.Add(id, player =>
        {
            if (SanctumTables.UsesAirlockRules(player.Layout.Hash) && SanctumTables.SanctumAirlockRulesRow is { } airlockRow)
                return (airlockRow, null);
            if (SanctumTables.IsSanctumFloorArea(player.Layout.Hash) && SanctumTables.SanctumRulesRow is { } runRow)
                return (runRow, null);
            return null;
        });
        GameEvents.AreaRuleset.Add(id, player =>
        {
            if (SanctumTables.IsSanctumFoyerArea(player.Layout.Hash) && SanctumTables.SanctumHubRulesRow is { } hubRow)
                return (hubRow, null);
            return null;
        });

        // C→S 0x0106: Ctrl+click Forbidden Tome / Relics between player inventory and Relic Altar / Relic Locker.
        GameEvents.Packet(SanctumWire.RelicAltarQuickMoveId).Add(id, _hub.OnRelicAltarMove);
        // Guard manual 0x0028 pick, 0x002a place, and 0x004a swap/action on Relic Altar grid (76), Special Relic slot (78), and Tome slot (82).
        GameEvents.InventoryPick.Add(id, (player, pick) => Task.FromResult(_hub.RefusedAltarPick(player, pick)));
        GameEvents.InventoryPlace.Add(id, (player, place) => Task.FromResult(_hub.RefusedAltarPlace(player, place)));
        GameEvents.InventoryItemAction.Add(id, (player, action) => Task.FromResult(_hub.RefusedAltarItemAction(player, action)));

        // Native C->S 0x02ca ruleset actions (SanctumMapWindow room choice, StartFloor, Leave/Abandon, ExitAfterDefeat).
        if (SanctumTables.SanctumRulesRow is { } rRun)
            GameEvents.RulesetAction(rRun).Add(id, (player, payload) => _encounter.OnRulesetAction(player, rRun, payload, _hub));
        if (SanctumTables.SanctumAirlockRulesRow is { } rAirlock)
            GameEvents.RulesetAction(rAirlock).Add(id, (player, payload) => _encounter.OnRulesetAction(player, rAirlock, payload, _hub));
        if (SanctumTables.SanctumHubRulesRow is { } rHub)
            GameEvents.RulesetAction(rHub).Add(id, (player, payload) => _encounter.OnRulesetAction(player, rHub, payload, _hub));

        GameEvents.AreaQuestFlags.Add(id, _encounter.AreaQuestFlagsFor);
        GameEvents.AreaPopulated.Add(id, async area =>
        {
            await _hub.OnAreaPopulated(area);
            await _encounter.OnAreaPopulated(area);
        });
        GameEvents.PlayerEntered.Add(id, async player =>
        {
            // Every Sanctum area entry writes the run to its tome and refreshes the tome's tooltip.
            if (SanctumTables.IsSanctumFoyerArea(player.Layout.Hash) || SanctumTables.IsSanctumAirlockArea(player.Layout.Hash)
                || SanctumTables.IsSanctumCombatArea(player.Layout.Hash))
                _encounter.FlushRun(player, notify: true);
            await _hub.OnPlayerEntered(player);
            await _encounter.OnPlayerEntered(player);
            await _airlock.OnPlayerEntered(player);
        });
        GameEvents.AreaTick.Add(id, player =>
        {
            if (player.Layout.Id == SanctumHub.FellshrineAreaId) return (p, _) => _hub.SyncFellshrineEntranceAsync(p);
            if (SanctumTables.IsSanctumFoyerArea(player.Layout.Hash)) return (p, _) => _hub.OnTick(p);
            if (SanctumTables.IsSanctumCombatArea(player.Layout.Hash)) return _encounter.OnTick;
            return null;
        });
        GameEvents.HitReceived.Add(id, _encounter.OnHitReceived);
        // The Sanctum Run Failed panel's buttons (C->S 0x54): ours while the player is defeated, the Gateway's otherwise.
        GameEvents.Packet(InstanceProtocol.ResurrectId).Add(id, (player, bytes) =>
            _encounter.IsDefeated(player) ? _encounter.LeaveDefeated(player, InstanceProtocol.ReadResurrectInTown(bytes))
                : Task.FromResult(false));
        GameEvents.PlayerDeath.Add(id, _encounter.OnPlayerDeath);
        GameEvents.PlayerLeaving.Add(id, async (player, why) =>
        {
            _hub.OnPlayerLeaving(player);
            await _encounter.OnPlayerLeaving(player, why);
        });
        GameEvents.TransferResolved.Add(id, (player, _, result) =>
        {
            _hub.OnTransferResolved(player, result.Ok);
            return Task.CompletedTask;
        });
        GameEvents.CharacterAtRest.Add(id, _encounter.OnCharacterAtRest);
        GameEvents.Resurrected.Add(id, _encounter.OnResurrected);
        GameEvents.Kill.Add(id, kill => SanctumTasks.Observe(_encounter.OnKill(kill), "OnKill"));
        GameEvents.ObjectUse.Add(id, async (player, use, requestedAt) =>
        {
            if (await _hub.OnObjectUse(player, use, requestedAt)) return true;
            if (await _airlock.OnObjectUse(player, use, requestedAt)) return true;
            return await _encounter.OnObjectUse(player, use, requestedAt);
        });
        GameEvents.NpcOption.Add(id, _hub.OnNpcOption);
        GameEvents.NpcTalk.Add(id, _encounter.OnNpcTalk);
        // Every Sanctum NPC, not just the airlock Divinia: the town Divinias (SanctumNPCTown in Oriath Docks and
        // SanctumNPCTownAct7 in the Bridge Encampment) and the merchant's rows read and write league quest flags
        // (NPCTalk 2885 "Introduction" sets 410, 2886–2892 require 410/414/417), which the server drops without this.
        GameEvents.NpcUsesLeagueFlags.Add(id, (_, npc) => npc.Id.StartsWith("Metadata/NPC/League/Sanctum/", StringComparison.Ordinal));
        // Town Divinias from broken_bridge_town.arm L224 (Act 7) and dock_town.arm L272 (Act 10).
        const string diviniaModel = "Metadata/NPC/League/Sanctum/Valencienne/Valencienne.ao";
        GameEvents.ExtraTownNpcs.Add(id, player => player.Layout.Hash switch
        {
            0x2a6d => TownNpcs.PlacementsFor(player, new TownNpcs.Line("Metadata/NPC/League/Sanctum/SanctumNPCTownAct7", 76, 413, 0.386481f, Model: diviniaModel)),
            StashCatalog.OriathDocks => TownNpcs.PlacementsFor(player, new TownNpcs.Line("Metadata/NPC/League/Sanctum/SanctumNPCTown", 520, 275, -3.14159f, Model: diviniaModel)),
            _ => [],
        });
        GameEvents.PlayerStatSources.Add(id, (player, sources) =>
        {
            // Hot path (every stat build): the run is read only inside the Sanctum.
            if (!SanctumTables.IsSanctumCombatArea(player.Layout.Hash)) return sources;
            // Keep a living player safe while the Run Failed panel waits for a destination.
            if (_encounter.IsDefeated(player))
                foreach (uint flag in FailureFlags) sources[flag] = 1;
            var run = _encounter.LoadRun(player);
            foreach (var (key, val) in SanctumCombat.PlayerStatContributions(player, run))
                sources[key] = sources.GetValueOrDefault(key) + val;
            // "You and your Minions": the minions' share of Blunt Sword / Ornate Dagger, through the player's "minions deal
            // more Damage" (necromancer_minion_damage_+%_final, which every minion's damage reads), multiplied in.
            if (run is { Active: true } && SanctumCombat.PlayerDamageMore(run) is var more && more != 1)
            {
                long own = 100 + sources.GetValueOrDefault(Stat.NecromancerMinionDamagePlusPctFinal);
                sources[Stat.NecromancerMinionDamagePlusPctFinal] = (int)Math.Round(own * more) - 100;
            }
            return sources;
        });
        // The player's Hits: Blunt Sword's less and Ornate Dagger's more Damage, Assassin's Blade on Guards.
        GameEvents.OutgoingDamage.Add(id, (player, _, target, rolled) =>
        {
            if (!SanctumTables.IsSanctumCombatArea(player.Layout.Hash) || _encounter.LoadRun(player) is not { Active: true } run) return rolled;
            double more = SanctumCombat.PlayerDamageMore(run);
            if (more != 1) rolled = rolled.Scale(more);
            return _encounter.OnOutgoingHit(player, target, rolled);
        });

        // Unique Relics: "The Herald of the Scourge deals % more / takes % less Damage".
        module.Lifetime.Own(MonsterModEffects.HandOverMore([], [Stat.MapLycia2DamagePlusPctFinal], [Stat.MapLycia2DamageTakenPlusPctFinal]));

        module.Lifetime.Own(new Cleanup(() =>
        {
            _encounter.Clear();
            _hub.Clear();
            _airlock.Clear();
        }));
    }

    sealed class Cleanup(Action clean) : IDisposable
    {
        public void Dispose() => clean();
    }
}
