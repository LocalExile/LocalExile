# Ingest report

* ledger: `Agents\docs\re\cloud-naming-2026-12-02-batch2`
* build: `3.29.3c`
* identity: code section matches 3.29.3c (Game.exe: whole file differs, .text is identical)
* records kept: 740, rejected: 0, copies of index names: 0
* ready to attach (the database has the address): 0
* waiting for their index row (the database has never seen the address): 740

## Rejected

* none

## Copies of names the index already owns

* none

## The rows the address index would gain

| address | kind | name |
|---|---|---|
| `0x14000ae70` | Fn | static initializer building the 'DeepwaterCraftingOneCopy'..'DeepwaterCraftingFourCopies' caption strings |
| `0x140035570` | Fn | console command registration: 'add_deepwater_hazard_belt_mod' with a 'deepwater_hazard_belt' argument |
| `0x140035e20` | Fn | cheat console command registration: 'ListFunctions', 'listcheats' and 'whatischeat' |
| `0x140052400` | Fn | MurmurHash2 of the 'projectile' literal cached into a global string id |
| `0x1400ecdb0` | Fn | std::_Generic_error_category vtable slot returning the 'generic' category text |
| `0x1400ece40` | Fn | std::_Iostream_error_category2 vtable slot returning the 'iostream' category text |
| `0x1400efa70` | Fn | error category name getter returning the 'future' text |
| `0x1401976e0` | Fn | UI option handler: the five 'show_*_chat' toggles forwarded to the chat panel |
| `0x1401e5fe0` | Fn | ctor for 'UI::Controls::InGame::ExertedAttackFrame' that throws the unimplemented-control-clone exception |
| `0x1401e61e0` | Fn | ctor for 'UI::Controls::InGame::ExertedAttackDisplay' that throws the unimplemented-control-clone exception |
| `0x1401e6c90` | Fn | option handler for 'experience_bar_mode': stores the integer mode and swaps the experience bar asset |
| `0x1401f02a0` | Fn | 'FourKeywordClick' sound submit and keyword entry re-layout |
| `0x1401fa890` | Fn | ctor for 'UI::Controls::InGame::GenericSearchBar' that throws the unimplemented-control-clone exception |
| `0x14020efb0` | Fn | 'SkillGem' table index lookup through a component's refreshed table cache |
| `0x1402225c0` | Fn | UI option handler: 'show_*_mini_life_bar(s)' and 'pulse_player_life_when_low' bit flags |
| `0x140223e50` | Fn | ctor for 'UI::Controls::InGame::MinionDisplay::FrostGlobeFrame' throwing the unimplemented-control-clone exception |
| `0x14022a680` | Fn | copy ctor for 'UI::Controls::InGame::MOTDDisplay' throwing the unimplemented-control-clone exception |
| `0x140230490` | Fn | ctor for 'UI::Controls::InGame::OrbInfoFrame' throwing the unimplemented-control-clone exception |
| `0x1402327d0` | Fn | ctor for 'UI::Controls::InGame::Orb' throwing the unimplemented-control-clone exception |
| `0x14023e370` | Fn | property handler for 'pbr_textures' on the PlayerShield control: hands the two texture names to the asset loader |
| `0x14023f970` | Fn | ctor for 'UI::Controls::InGame::PlayerShield' throwing the unimplemented-control-clone exception |
| `0x14023fb60` | Fn | property handler for 'shield_mode' on the PlayerShield control: stores the two bytes and refreshes the shield visuals |
| `0x1402498a0` | Fn | rage display request builder: hashes 'rage_tex' and 'rage_value' into the texture and text request lists |
| `0x140250cc0` | Fn | ctor for 'UI::Controls::InGame::SigilDisplay' throwing the unimplemented-control-clone exception |
| `0x140270750` | Fn | ctor for 'UI::Controls::InGame::BuffDisplay' throwing the unimplemented-control-clone exception |
| `0x140271790` | Fn | UI option handler for 'show_flask_buffs' and 'show_aura_icons' |
| `0x14029b860` | Fn | UI option handler for 'show_resistance_icons': calls the resistance icon visibility refresh |
| `0x14029e140` | Fn | ctor for 'UI::Controls::InGame::FlaskBar' throwing the unimplemented-control-clone exception |
| `0x1402a05b0` | Fn | ctor for 'UI::Controls::InGame::FlaskBar_Console' throwing the unimplemented-control-clone exception |
| `0x1402a5850` | Fn | 'MirageComplete' HUD notification: text from 'MirageCompleteHudNotificationText' and the MirageCompleteBacking sprite |
| `0x1402bb7b0` | Fn | 'Tincture' table index lookup through a component's refreshed table cache |
| `0x1402c4fc0` | Fn | ctor for 'UI::Controls::InGame::TrinitySupportHudDisplay' throwing the unimplemented-control-clone exception |
| `0x1402c63b0` | Fn | ctor for 'UI::Controls::InGame::UnholyTrinitySupportHudDisplay' throwing the unimplemented-control-clone exception |
| `0x1402cbf20` | Fn | ctor for 'ItemControls::InPlaceCraftingItemSlot' throwing the unimplemented-control-clone exception |
| `0x1402dffd0` | Fn | craft option handler for 'reroll_implicit_mod', 'reroll_mod_values' and 'reroll_mod_values_outside_ranges_hellscape' |
| `0x140321ab0` | Fn | Ritual row sprite selector: appends 'YellowRitualFrame' or 'RedRitualFrame' to the Ritual image path |
| `0x14035fa70` | Fn | stub for 'AncestralTrialRespawnTotemHealthDisplay::RespawnTotemFrame' that throws the unimplemented-clone exception |
| `0x1403ce220` | Fn | passive tree toggle: plays 'TreeOpen' or 'TreeClose' with the state text update |
| `0x1403e13c0` | Fn | ctor for 'Crucible::CombiningScreen' throwing the unimplemented-control-clone exception |
| `0x1403e6630` | Fn | Crucible weapon select row: submits 'CrucibleWeaponSelect' with the two dwords from +0x66c and +0x668 |
| `0x1403ed500` | Fn | Crucible popup fade toggle: submits 'CruciblePopup' or 'CruciblePopupFade' |
| `0x1403f29e0` | Fn | Crucible mouse-over toggle: submits 'CrucibleMouseOver' and the hover sound |
| `0x1403fc330` | Fn | Deepwater chart completion popup: 'ItemDisplayDeepwaterChartCharted' text with the DeepwaterCompletionPopup sprite |
| `0x1403fd280` | Fn | Deepwater voyage add-chart handler: plays 'DeepwaterVoyageAddChart' on add and forwards the second mode |
| `0x1403ff010` | Fn | Deepwater chart toggle: plays 'DeepwaterChartOpen' or 'DeepwaterChartClose' |
| `0x14040d4f0` | Fn | Crucible mouse-over enter: sets hover bit 11, notifies the owner and plays 'CrucibleMouseOver' |
| `0x14041c610` | Fn | Deepwater voyage chart-add: finds the first unclaimed chart row and plays 'DeepwaterVoyageAddChart' |
| `0x1404248c0` | Fn | Deepwater chart open-state sound: plays 'DeepwaterChartOpen' or 'DeepwaterChartClose' |
| `0x14044e010` | Fn | chart-add notification sound: plays 'DeepwaterVoyageAddChart' when the record mode is 1 |
| `0x140480250` | Fn | Faridun wish screen toggle: plays 'FaridunLeague_WishScreen_Open' or 'FaridunLeague_WishScreen_Close' |
| `0x140499590` | Fn | Heist Quikhand button builder: resolves 'QuikhandNormal' and appends the element through the UI factory |
| `0x1405acf80` | Fn | Mercenaries open-inventory: binds the mercenary observer, loads the inventory table and plays 'MercenariesOpenInventory' |
| `0x1405b25b0` | Fn | Mercenary reserve action: plays 'MercenariesReserve' and dispatches the 'merc_reserve_dialogue' UI function |
| `0x1405b26b0` | Fn | Mercenary invite action: plays 'MercenariesAddToParty' and dispatches the 'merc_invite_dialogue' UI function |
| `0x1405d6b30` | Fn | Necropolis ember place-lantern: plays 'NecropolisLeague_EmberPlaceLantern' and shows the lantern corpse icon |
| `0x1405eda20` | Fn | Necropolis grave corpse remove-up: sends the 0x2ca message and plays 'NecropolisLeague_GraveCorpseRemoveUp' |
| `0x140603cc0` | Fn | Sanctum relic confirm: finds the 0x8e relic entry and plays 'SanctumRelicConfirmButton' |
| `0x140636480` | Fn | Sanctum league hover UI: plays the 'SanctumLeagueHoverUI' sound unconditionally |
| `0x1406364d0` | Fn | Sanctum league map room select: plays 'SanctumLeagueMapRoomSelect' or the Final variant |
| `0x140640690` | Fn | Sanctum league hover UI: plays 'SanctumLeagueHoverUI' when the state byte at +0x2a4 is 1 |
| `0x14064a020` | Fn | Sanctum league merchant action: selects the offer-confirm, pact-accept or merchant-purchase sound and sends 0x2ca |
| `0x140670a70` | Fn | Recombinator mod-up check: binary-searches the mod vector and plays 'RecombinatorModUp' |
| `0x140670b70` | Fn | Recombinator mod-up hit: plays 'RecombinatorModUp' when the probe matches |
| `0x140673bd0` | Fn | Sentinel passive audio: plays 'SentinelPassiveSelect', 'SentinelPassiveWire' or 'SentinelPassiveDeselect' by state |
| `0x14067b5f0` | Fn | Sentinel passive tree gamepad navigation: plays the NavigateNode or NavigateWire sound |
| `0x14068cba0` | Fn | Ultimatum timer audio: plays 'UltimatumEndTimer' at zero and 'UltimatumTimerHeartbeat' per remaining count |
| `0x1406acc80` | Fn | Ultimatum choose-reward: grants the choice to the 0x72 row and plays 'UltimatumChooseReward' |
| `0x1406bf350` | Fn | Vault pass item hover: plays 'VaultPassItemHover' when the hover state turns on |
| `0x1406ca710` | Fn | microtransaction property handler for 'betrayal_board_hideout_decoration_collapsed_state' |
| `0x1406cbe40` | Fn | stub for 'BurrowingBrambleBashPointsDisplay' that throws the unimplemented-clone exception |
| `0x1406df740` | Fn | microtransaction property handler: forwards to the value dispatcher when the value equals the stored name at +0x90 |
| `0x1406e0f00` | Fn | control clone factory: binds 'item_view' and 'focused_border' and logs 'Incomplete control clone of "{:s}" detected' |
| `0x1406eae00` | Fn | stub for 'LeaderboardMapDeviceWorldDescription' that throws the unimplemented-clone exception |
| `0x1406eea70` | Fn | stub for 'MarakethSlaveDriverMapDeviceWorldDescription' that throws the unimplemented-clone exception |
| `0x1406f3cf0` | Fn | stub for 'MercilessTrarthanExecutionerMapDeviceWorldDescription' that throws the unimplemented-clone exception |
| `0x14070c9a0` | Fn | microtransaction property handler for 'sacred_archives_map_mevice_collapsed_state' |
| `0x1407192b0` | Fn | stub for 'MtxStopWatchMapDeviceTimerDisplay' that throws the unimplemented-clone exception |
| `0x14071ba10` | Fn | microtransaction property handler for 'trials_of_chaos_hideout_decoration_collapsed_state' |
| `0x140724650` | Fn | applies the 'LargeNormal' style to a newly created child: alignment mode 5, size mode 2, 20-unit extent |
| `0x140772330` | Fn | ctor for 'UI::Controls::InGame::Panel' throwing the unimplemented-control-clone exception |
| `0x1407725e0` | Fn | sound-name getter: fills the caller's buffer with the 'PanelOpen' SoundEffects record |
| `0x140772610` | Fn | sound-name getter: fills the caller's buffer with the 'PanelClose' SoundEffects record |
| `0x1407861b0` | Fn | atlas watchstone insert: hashes the node key and plays 'AtlasInsertWatchstoneTravel' |
| `0x1407871d0` | Fn | atlas destruction animation: records the node flags and plays 'AtlasDestructionAnimation' |
| `0x140795730` | Fn | UI option handler for 'expand_map_device_storage' |
| `0x1407a9720` | Fn | Atlas receptacle console layer: registers or removes the 'AtlasReceptacle_Console' UI context entry |
| `0x1407aecb0` | Fn | atlas map device place: looks up 'MapKey' and plays 'MapPlace' or 'TokenPlace' |
| `0x1407b7f00` | Fn | UI click-5: plays 'UIClick5Up' or 'UIClick5Down' and updates the click option |
| `0x1407b8690` | Fn | Maven unlock: tests the primordial boss bit and plays 'UnlockMaven' |
| `0x1407c0e10` | Fn | Zana memory travel loop: starts or stops the 'AtlasZanaMemory_Travel' sound with the memory list state |
| `0x1407c1c00` | Fn | atlas memory line node arrival: plays 'AtlasMemoryLineNodeAdded' or the End variant at the node |
| `0x1407c4260` | Fn | Zana memory line completion: copies the line entry and plays 'AtlasZanaMemory_CompleteFull' |
| `0x1407cecf0` | Fn | atlas passive point spend: plays 'AtlasPassivePoint' when the allocated count grows |
| `0x1407dec40` | Fn | atlas tree selector layer: registers the 'AtlasTreeSelector' UI context entry |
| `0x1407deee0` | Fn | atlas map slot close: plays 'MapSlotClose' and releases the slot handle |
| `0x140821850` | Fn | help info display: matches 'HelpInfoDisplay' and shows or hides the element |
| `0x14082b080` | Fn | console list scroll: moves the 'ConsoleScroll2' selection to the previous row |
| `0x14082b270` | Fn | console list scroll: moves the 'ConsoleScroll2' selection to the next row |
| `0x14084e830` | Fn | button control with a 'button_icon' child, built for the market-browser pages |
| `0x140854090` | Fn | locale singleton constructed from the 'en_US.UTF-8' name |
| `0x14086f220` | Fn | market-browser filter group: builds the 'foil_variation' option rows |
| `0x14088d170` | Fn | search query builder: writes the 'disabled' status option and the 'filters' object |
| `0x1408c09a0` | Fn | marketplace text input: plays the 'MarketplaceTextInput' sound and refreshes the text box |
| `0x1408c3b40` | Fn | ctor for the 'CrossPlatformSearchBar' market search-bar control |
| `0x1408ed0e0` | Fn | ctor for 'UI::Controls::InGame::CosmeticsPage' throwing the unimplemented-control-clone exception |
| `0x1408f3430` | Fn | sound-name getter: fills the caller's buffer with the 'BagClose' SoundEffects record |
| `0x140902290` | Fn | ctor for 'UI::Controls::InGame::MicrotransactionContextMenu' throwing the unimplemented-control-clone exception |
| `0x14093e330` | Fn | option-key predicate: matches the four 'chat_box_*' keys and their '.gamepad' variants |
| `0x14095e9e0` | Fn | online filter colour: applies the stored 'OnlineFilterColour' option to the filter |
| `0x140960ac0` | Fn | NOTIFICATIONS option handler for 'user_input_mode' |
| `0x140965150` | Fn | settings handler: accepts the six section names and applies the 'gamepad_prompt_art' value |
| `0x14096e160` | Fn | option setter for 'performance_metrics_graph_mode': stores the selected graph mode |
| `0x14096ef90` | Fn | SOUND option setter for 'channel_count': stores the selected channel count |
| `0x14097cee0` | Fn | pantheon soul slot selection: shows the slot and plays 'PantheonMajor' or 'PantheonMinor' |
| `0x14098bfa0` | Fn | pantheon soul slot arcs: places the three ring segments using the 'PSSCentreInnerRadius' value |
| `0x1409cceb0` | Fn | reads the UI 'chat_box_width' option and parses it as a number |
| `0x1409cd1e0` | Fn | mouse cursor refresh: applies the 'default_mouse_cursor' option to the current cursor entry |
| `0x1409ef760` | Fn | saved build loader: appends '/Builds' to the user directory and reads the 'loaded_build' option |
| `0x140a09400` | Fn | loading spinner: finds the 'loading_spinner' child and shows it |
| `0x140a23080` | Fn | shop tab row state: compares the row's 8-character state name with 'Unlocked' and shows or hides it |
| `0x140a32a80` | Fn | supporter pack ownership probe: tests the four 'FirstBloodPack*' aliases |
| `0x140a32b10` | Fn | supporter pack ownership probe: 'SurvivalPack'/'SurvivalPackConsole' then the FirstBlood packs |
| `0x140a4fd10` | Fn | UI option handler for 'guild_panel_hide_offline_guild_members' |
| `0x140a85ce0` | Fn | stash panel tab choice: switches between 'StashTabs', 'GuildStashTabs' and 'TradeTabs' |
| `0x140aa6e90` | Fn | waypoint travel: plays 'WaypointTravel' and resolves the clicked pin's act |
| `0x140ab11e0` | Fn | world map toggle: plays 'WorldMapOpen' or 'WorldMapClose' and refreshes the map state |
| `0x140ac5c30` | Fn | Royale announcer: plays the 'RoyaleAnnouncerFight' line through NPCTextAudio |
| `0x140ac5e60` | Fn | Royale announcer: plays the 'RoyaleAnnouncerDefeated' line when the killer matches |
| `0x140acdbb0` | Fn | stub for 'UI::Controls::InGame::SkillsBarBase' that throws the unimplemented-clone exception |
| `0x140ae5e50` | Fn | ctor for 'UI::Controls::InGame::SkillsList' throwing the unimplemented-control-clone exception |
| `0x140afa6e0` | Fn | league flag character bar row: picks 'LargeStandard', 'LargeHardcore' or 'Small' and the CharacterBarRightBlank image |
| `0x140b005f0` | Fn | async trade sale-history close: shows the 'AsyncTradeCloseSaleHistoryList' ClientStrings caption with the sale list |
| `0x140b11960` | Fn | marketplace text input click: plays 'MarketplaceTextInput' and forwards to the input handler |
| `0x140b11bc0` | Fn | marketplace set-currency: plays the 'MarketplaceSetCurrency' sound |
| `0x140b144c0` | Fn | item name colour: picks the 'uniquefoil' or 'uniqueitem' style key and applies it |
| `0x140b3eb00` | Fn | marketplace take-currency action: plays 'MarketplaceTakeCurrency' and sends the take message |
| `0x140b6f4f0` | Fn | ascendancy panel hide: plays 'DescendancyHide' when the descendancy view closes |
| `0x140b79b30` | Fn | bottled item reveal window: registers the 'BottledItemRevealWindow' UI context entry |
| `0x140b83920` | Fn | stash sort state setter for 'gem_stash_sort_state' |
| `0x140b83f80` | Fn | stash sort state setter for 'flask_stash_sort_state' |
| `0x140b93650` | Fn | currency exchange order close: sends message 0x2eb and plays 'CurrencyExchange_Order_Close' |
| `0x140bc62c0` | Fn | labyrinth divine font: changes the offered gem and plays 'LabyrinthDivineFontChangeGem' |
| `0x140bc9be0` | Fn | labyrinth divine font menu: opens the font menu and plays 'LabyrinthDivineFontMenu' |
| `0x140be79b0` | Fn | labyrinth divine font gem flash: flashes the gem and plays 'LabyrinthDivineFontGemFlash' |
| `0x140bf1380` | Fn | MysteryPack check: looks the 0xb-character 'MysteryPack' key up and reports whether it exists |
| `0x140c0ba80` | Fn | open mystery box: sends the open request and plays 'OpenMysteryBox' or the 'GenericFail' sound |
| `0x140c17860` | Fn | row builder for the 'Button' style: applies the shared 'Size' entry and one option byte |
| `0x140c17a30` | Fn | row builder for the 'Button' style: applies the wide label and the shared 'Size' entry |
| `0x140c17c30` | Fn | row builder for the 'Button' style: writes the formatted integer and the wide label into the two text cells |
| `0x140c1b980` | Fn | veiled crafting recipe hover: switches 'SelectedHover'/'Hover' and the VeiledCraftingRecipe image |
| `0x140c286f0` | Fn | settings handler for the 'ACTION_KEYS' section: calls the action-key rebind routine |
| `0x140c5cfd0` | Fn | receptacle additional-button press: resolves the 'FourRegularButtonPress' sound for the button |
| `0x140c6e8c0` | Fn | 'Monolith' component lookup: returns the object at the mapped table index |
| `0x140c73440` | Fn | UI option handler for 'advanced_mod_display' |
| `0x140c75d20` | Fn | ancestral planning removal: plays 'AncestralPlanningRemoveWarrior' or 'AncestralPlanningRemoveFieldItem' and sends 0x2ca |
| `0x140ca9c80` | Fn | 'royale_wins' world-object widget: builds the scoreboard element with the custom border frame |
| `0x140cbbe40` | Fn | cooldown radial fill: stores 1.0 minus the 'cooldown' value after the 'disabled' state check |
| `0x140cbbfd0` | Fn | disabled-state tint: sets or clears the 1.0 alpha pair when the state name is 'disabled' |
| `0x140cbd500` | Fn | world description key factory: 'ritual_shrine_world_description' |
| `0x140cbd540` | Fn | world description key factory: 'ultimatum_challenge_world_description' |
| `0x140cbd580` | Fn | 'Locators' component lookup: returns the object at the mapped table index |
| `0x140cbdec0` | Fn | world description key factory: 'affliction_endgame_initiator' |
| `0x140cbdfa0` | Fn | world description key factory: 'world_description_button' |
| `0x140cbdfe0` | Fn | 'WorldDescription' component lookup: returns the object at the mapped table index |
| `0x140cc5270` | Fn | Royale flask fountain cooldown: stores 1.0 minus the 'cooldown' value unless 'disabled' matched |
| `0x140cc5400` | Fn | disabled-state tint: sets or clears the 1.0 alpha pair at +0x68 when the state name is 'disabled' |
| `0x140cc7140` | Fn | migration queue position window: registers the 'MigrationQueuePositionWindow' UI context entry |
| `0x140cc86e0` | Fn | leagues with progress window: registers the 'LeaguesWithProgressWindow' UI context entry |
| `0x140d45230` | Fn | state-stack string slot: stores 'ProxyKey36' in the +0x860 field |
| `0x140d52c20` | Fn | Steam friends UI: finds or creates the 'SteamFriends017' user interface |
| `0x140d58180` | Fn | UI option setter for 'join_trade_channel' and 'join_global_channel' |
| `0x140d60680` | Fn | inventory-full event: plays the 'InvFull' character audio event |
| `0x140d60750` | Fn | race audio: plays 'RaceStart' or 'RaceEnd' according to the state |
| `0x140d96e20` | Fn | currency exchange complete-order notification: plays 'FourCurrencyExchangeCompleteOrder' |
| `0x140da1bb0` | Fn | item selector factory: builds the 'InventoryViewItemSelector' element |
| `0x140da1cc0` | Fn | item selector factory: builds the 'InPlaceCraftingItemSlotItemSelector' element |
| `0x140da6d00` | Fn | ctor for the 'display_case_window' element |
| `0x140dab100` | Fn | patch-notes window: finds the 'changes_note' child and shows or hides it |
| `0x140dcac00` | Fn | accept item action: plays the 'AcceptItem' sound and toggles the trade window elements |
| `0x140dcc9e0` | Fn | heist stash open: plays the 'HeistStashOpen' sound |
| `0x14191fb20` | Fn | re-applies the 'channel_count' and 'LANGUAGE' settings and dispatches their changed-value callback lists |
| `0x141925b80` | Fn | helper: matches the default-settings row whose key is 'ACTION_KEYS' and value is 'use_bound_skill' |
| `0x141926f90` | Fn | default settings: counts the 'ACTION_KEYS' rows bound to 'use_bound_skill6', 'use_bound_skill7' or 'use_bound_skill8' |
| `0x1419370d0` | Fn | item filter mode lookup: 'Normal' -> 1, 'Ruthless' -> 2, any other name -> 3 |
| `0x14196e930` | Fn | Registers the 'Puncture' ActionType code pair with the string-keyed registrar |
| `0x14196e960` | Fn | Registers the 'Puncture' ActionType code pair with the string-keyed registrar |
| `0x14196e990` | Fn | Registers the 'Frenzy' ActionType code pair with the string-keyed registrar |
| `0x14196e9c0` | Fn | Registers the 'Frenzy' ActionType code pair with the string-keyed registrar |
| `0x14196e9f0` | Fn | Registers the 'ExplosiveHit' ActionType code pair with the string-keyed registrar |
| `0x14196ea20` | Fn | Registers the 'ExplosiveHit' ActionType code pair with the string-keyed registrar |
| `0x14196eab0` | Fn | Registers the 'ElementalHit' ActionType code pair with the string-keyed registrar |
| `0x14196eae0` | Fn | Registers the 'ElementalHit' ActionType code pair with the string-keyed registrar |
| `0x14196eb10` | Fn | Registers the 'EmptyActionLoopAttack5' ActionType code pair with the string-keyed registrar |
| `0x14196eb40` | Fn | Registers the 'EmptyActionLoopAttack4' ActionType code pair with the string-keyed registrar |
| `0x14196eb70` | Fn | Registers the 'EmptyActionLoopAttack3' ActionType code pair with the string-keyed registrar |
| `0x14196eba0` | Fn | Registers the 'EmptyActionLoopAttack2' ActionType code pair with the string-keyed registrar |
| `0x14196ebd0` | Fn | Registers the 'EmptyActionAttackLoop' ActionType code pair with the string-keyed registrar |
| `0x14196ec00` | Fn | Registers the 'EmptyActionAttack5' ActionType code pair with the string-keyed registrar |
| `0x14196ec30` | Fn | Registers the 'EmptyActionAttack4' ActionType code pair with the string-keyed registrar |
| `0x14196ec60` | Fn | Registers the 'EmptyActionAttack3' ActionType code pair with the string-keyed registrar |
| `0x14196ec90` | Fn | Registers the 'EmptyActionAttack2' ActionType code pair with the string-keyed registrar |
| `0x14196ecc0` | Fn | Registers the 'EmptyActionAttack' ActionType code pair with the string-keyed registrar |
| `0x14196ecf0` | Fn | Registers the 'EmptyActionLoopSpell5' ActionType code pair with the string-keyed registrar |
| `0x14196ed20` | Fn | Registers the 'EmptyActionLoopSpell4' ActionType code pair with the string-keyed registrar |
| `0x14196ed50` | Fn | Registers the 'EmptyActionLoopSpell3' ActionType code pair with the string-keyed registrar |
| `0x14196ed80` | Fn | Registers the 'EmptyActionLoopSpell2' ActionType code pair with the string-keyed registrar |
| `0x14196edb0` | Fn | Registers the 'EmptyActionSpellLoop' ActionType code pair with the string-keyed registrar |
| `0x14196ede0` | Fn | Registers the 'EmptyActionSpell5' ActionType code pair with the string-keyed registrar |
| `0x14196ee10` | Fn | Registers the 'EmptyActionSpell4' ActionType code pair with the string-keyed registrar |
| `0x14196ee40` | Fn | Registers the 'EmptyActionSpell3' ActionType code pair with the string-keyed registrar |
| `0x14196ee70` | Fn | Registers the 'EmptyActionSpell2' ActionType code pair with the string-keyed registrar |
| `0x14196eea0` | Fn | Registers the 'EmptyActionSpell' ActionType code pair with the string-keyed registrar |
| `0x14196eed0` | Fn | Registers the 'BarnacleSnap' ActionType code pair with the string-keyed registrar |
| `0x14196ef00` | Fn | Registers the 'SweepAltX' ActionType code pair with the string-keyed registrar |
| `0x14196ef30` | Fn | Registers the 'RetaliationHolySpell' ActionType code pair with the string-keyed registrar |
| `0x14196ef60` | Fn | Registers the 'RetaliationRageWarcry' ActionType code pair with the string-keyed registrar |
| `0x14196ef90` | Fn | Registers the 'RetaliationLightningWave' ActionType code pair with the string-keyed registrar |
| `0x14196efc0` | Fn | Registers the 'RetaliationIceWave' ActionType code pair with the string-keyed registrar |
| `0x14196eff0` | Fn | Registers the 'RetaliationHandOfJustice' ActionType code pair with the string-keyed registrar |
| `0x14196f020` | Fn | Registers the 'RetaliationShieldEvisceration' ActionType code pair with the string-keyed registrar |
| `0x14196f050` | Fn | Registers the 'RetaliationWeaponStorm' ActionType code pair with the string-keyed registrar |
| `0x14196f080` | Fn | Registers the 'CallToArms' ActionType code pair with the string-keyed registrar |
| `0x14196f0b0` | Fn | Registers the 'Automation' ActionType code pair with the string-keyed registrar |
| `0x14196f0e0` | Fn | Registers the 'Barkskin' ActionType code pair with the string-keyed registrar |
| `0x14196f110` | Fn | Registers the 'SprayPaint' ActionType code pair with the string-keyed registrar |
| `0x14196f140` | Fn | Registers the 'InfernalBolt' ActionType code pair with the string-keyed registrar |
| `0x14196f170` | Fn | Registers the 'DirectLineOfAnts' ActionType code pair with the string-keyed registrar |
| `0x14196f1a0` | Fn | Registers the 'MTXQuicksilverBestiaryStampede' ActionType code pair with the string-keyed registrar |
| `0x14196f1d0` | Fn | Registers the 'MTXPolymorphPlayer' ActionType code pair with the string-keyed registrar |
| `0x14196f200` | Fn | Registers the 'BlackStarCometBarrage' ActionType code pair with the string-keyed registrar |
| `0x14196f230` | Fn | Registers the 'CleansingFireWall' ActionType code pair with the string-keyed registrar |
| `0x14196f260` | Fn | Registers the 'ReaperSlashDash' ActionType code pair with the string-keyed registrar |
| `0x14196f290` | Fn | Registers the 'FrozenSphere' ActionType code pair with the string-keyed registrar |
| `0x14196f2c0` | Fn | Registers the 'BlightTowerPetrify' ActionType code pair with the string-keyed registrar |
| `0x14196f2f0` | Fn | Registers the 'BlightTowerAura' ActionType code pair with the string-keyed registrar |
| `0x14196f320` | Fn | Registers the 'ZanaRetreat' ActionType code pair with the string-keyed registrar |
| `0x14196f350` | Fn | Registers the 'ZanaPlayerBubble' ActionType code pair with the string-keyed registrar |
| `0x14196f380` | Fn | Registers the 'ZanaExtendShield' ActionType code pair with the string-keyed registrar |
| `0x14196f3b0` | Fn | Registers the 'ZanaDisruptPortal' ActionType code pair with the string-keyed registrar |
| `0x14196f3e0` | Fn | Registers the 'YeenaFireBreath' ActionType code pair with the string-keyed registrar |
| `0x14196f410` | Fn | Registers the 'WitherChannelled' ActionType code pair with the string-keyed registrar |
| `0x14196f440` | Fn | Registers the 'Wither' ActionType code pair with the string-keyed registrar |
| `0x14196f470` | Fn | Registers the 'WhirlingLeap' ActionType code pair with the string-keyed registrar |
| `0x14196f4a0` | Fn | Registers the 'WhirlingCharge' ActionType code pair with the string-keyed registrar |
| `0x14196f4d0` | Fn | Registers the 'WandTeleport' ActionType code pair with the string-keyed registrar |
| `0x14196f500` | Fn | Registers the 'WandStrike' ActionType code pair with the string-keyed registrar |
| `0x14196f530` | Fn | Registers the 'WalkEmerge' ActionType code pair with the string-keyed registrar |
| `0x14196f590` | Fn | Registers the 'VultureTakeoff' ActionType code pair with the string-keyed registrar |
| `0x14196f5c0` | Fn | Registers the 'Vulnerable' ActionType code pair with the string-keyed registrar |
| `0x14196f5f0` | Fn | Registers the 'Vulnerability' ActionType code pair with the string-keyed registrar |
| `0x14196f620` | Fn | Registers the 'Vortex' ActionType code pair with the string-keyed registrar |
| `0x14196f650` | Fn | Registers the 'VollReviveUndead' ActionType code pair with the string-keyed registrar |
| `0x14196f680` | Fn | Registers the 'VollCharge' ActionType code pair with the string-keyed registrar |
| `0x14196f6b0` | Fn | Registers the 'VolatileWormholeSlam' ActionType code pair with the string-keyed registrar |
| `0x14196f6e0` | Fn | Registers the 'VoidGaze' ActionType code pair with the string-keyed registrar |
| `0x14196f710` | Fn | Registers the 'VinktarLightningBond' ActionType code pair with the string-keyed registrar |
| `0x14196f740` | Fn | Registers the 'VinktarHide' ActionType code pair with the string-keyed registrar |
| `0x14196f770` | Fn | Registers the 'VikingUpheaval' ActionType code pair with the string-keyed registrar |
| `0x14196f7a0` | Fn | Registers the 'VaalThrownWeapon' ActionType code pair with the string-keyed registrar |
| `0x14196f7d0` | Fn | Registers the 'VaalSummonSkeletons' ActionType code pair with the string-keyed registrar |
| `0x14196f800` | Fn | Registers the 'VaalStormCall' ActionType code pair with the string-keyed registrar |
| `0x14196f830` | Fn | Registers the 'VaalRighteousFireDuration' ActionType code pair with the string-keyed registrar |
| `0x14196f860` | Fn | Registers the 'VaalRighteousFire' ActionType code pair with the string-keyed registrar |
| `0x14196f890` | Fn | Registers the 'VaalOfferingOffensive' ActionType code pair with the string-keyed registrar |
| `0x14196f8c0` | Fn | Registers the 'VaalLightningWarp' ActionType code pair with the string-keyed registrar |
| `0x14196f8f0` | Fn | Registers the 'VaalLightningStrike' ActionType code pair with the string-keyed registrar |
| `0x14196f920` | Fn | Registers the 'VaalHeavyStrike' ActionType code pair with the string-keyed registrar |
| `0x14196f950` | Fn | Registers the 'VaalGroundSlam' ActionType code pair with the string-keyed registrar |
| `0x14196f980` | Fn | Registers the 'VaalGlacialHammer' ActionType code pair with the string-keyed registrar |
| `0x14196f9b0` | Fn | Registers the 'VaalDoubleStrikeTwo' ActionType code pair with the string-keyed registrar |
| `0x14196f9e0` | Fn | Registers the 'VaalDoubleStrike' ActionType code pair with the string-keyed registrar |
| `0x14196fa10` | Fn | Registers the 'VaalDistanceScaledGroundSlam' ActionType code pair with the string-keyed registrar |
| `0x14196fa40` | Fn | Registers the 'VaalCyclone' ActionType code pair with the string-keyed registrar |
| `0x14196fa70` | Fn | Registers the 'VaalColdSnap' ActionType code pair with the string-keyed registrar |
| `0x14196faa0` | Fn | Registers the 'VaalCloud' ActionType code pair with the string-keyed registrar |
| `0x14196fad0` | Fn | Registers the 'VaalChargedBlast' ActionType code pair with the string-keyed registrar |
| `0x14196fb00` | Fn | Registers the 'VaalBreach' ActionType code pair with the string-keyed registrar |
| `0x14196fb30` | Fn | Registers the 'VaalBlight' ActionType code pair with the string-keyed registrar |
| `0x14196fb60` | Fn | Registers the 'VaalAuraSpeed' ActionType code pair with the string-keyed registrar |
| `0x14196fb90` | Fn | Registers the 'VaalAuraNoManaCost' ActionType code pair with the string-keyed registrar |
| `0x14196fbc0` | Fn | Registers the 'VaalAuraLifeRegen' ActionType code pair with the string-keyed registrar |
| `0x14196fbf0` | Fn | Registers the 'VaalAuraEnergyShield' ActionType code pair with the string-keyed registrar |
| `0x14196fc20` | Fn | Registers the 'VaalAuraElementalDamageHealing' ActionType code pair with the string-keyed registrar |
| `0x14196fc50` | Fn | Registers the 'VaalAuraDodge' ActionType code pair with the string-keyed registrar |
| `0x14196fc80` | Fn | Registers the 'VaalAuraArmour' ActionType code pair with the string-keyed registrar |
| `0x14196fcb0` | Fn | Registers the 'UtulaRemoteSlam' ActionType code pair with the string-keyed registrar |
| `0x14196fce0` | Fn | Registers the 'UpheavalToTarget' ActionType code pair with the string-keyed registrar |
| `0x14196fd10` | Fn | Registers the 'Upheaval' ActionType code pair with the string-keyed registrar |
| `0x14196fd40` | Fn | Registers the 'UniqueAnimateWeapon' ActionType code pair with the string-keyed registrar |
| `0x14196fd70` | Fn | Registers the 'UnholyTrioHide' ActionType code pair with the string-keyed registrar |
| `0x14196fda0` | Fn | Registers the 'TukohamaTotemShield' ActionType code pair with the string-keyed registrar |
| `0x14196fdd0` | Fn | Registers the 'TukohamaSunder' ActionType code pair with the string-keyed registrar |
| `0x14196fe00` | Fn | Registers the 'TukohamaSlam' ActionType code pair with the string-keyed registrar |
| `0x14196fe30` | Fn | Registers the 'TrioAddDoedreStack' ActionType code pair with the string-keyed registrar |
| `0x14196fe60` | Fn | Registers the 'TriggeredThunderbolt' ActionType code pair with the string-keyed registrar |
| `0x14196fe90` | Fn | Registers the 'TriggeredLightningWeaponSpiral' ActionType code pair with the string-keyed registrar |
| `0x14196fec0` | Fn | Registers the 'TriggeredLightningCones' ActionType code pair with the string-keyed registrar |
| `0x14196fef0` | Fn | Registers the 'TriggeredExplosion' ActionType code pair with the string-keyed registrar |
| `0x14196ff20` | Fn | Registers the 'TriggeredConsecrate' ActionType code pair with the string-keyed registrar |
| `0x14196ff50` | Fn | Registers the 'TriggeredClone' ActionType code pair with the string-keyed registrar |
| `0x14196ff80` | Fn | Registers the 'TriggeredCleave' ActionType code pair with the string-keyed registrar |
| `0x14196ffb0` | Fn | Registers the 'TriggerSpawners' ActionType code pair with the string-keyed registrar |
| `0x14196ffe0` | Fn | Registers the 'TriggerProjectileSpell' ActionType code pair with the string-keyed registrar |
| `0x141970010` | Fn | Registers the 'TriggerKaomSkullSpawners' ActionType code pair with the string-keyed registrar |
| `0x141970040` | Fn | Registers the 'TriggerKaomArcherSpawners' ActionType code pair with the string-keyed registrar |
| `0x141970070` | Fn | Registers the 'TriggerCharge' ActionType code pair with the string-keyed registrar |
| `0x1419700a0` | Fn | Registers the 'TriggerCascade' ActionType code pair with the string-keyed registrar |
| `0x1419700d0` | Fn | Registers the 'TrapIceRune' ActionType code pair with the string-keyed registrar |
| `0x141970100` | Fn | Registers the 'TrapGroundSmoke' ActionType code pair with the string-keyed registrar |
| `0x141970130` | Fn | Registers the 'TrapGroundIce' ActionType code pair with the string-keyed registrar |
| `0x141970160` | Fn | Registers the 'TrapGroundFire' ActionType code pair with the string-keyed registrar |
| `0x141970190` | Fn | Registers the 'TrapGroundCausticCloud' ActionType code pair with the string-keyed registrar |
| `0x1419701c0` | Fn | Registers the 'TrapConvert' ActionType code pair with the string-keyed registrar |
| `0x1419701f0` | Fn | Registers the 'TrapBlade' ActionType code pair with the string-keyed registrar |
| `0x141970220` | Fn | Registers the 'TrapBreachPhysical' ActionType code pair with the string-keyed registrar |
| `0x141970250` | Fn | Registers the 'TrapBeartrap' ActionType code pair with the string-keyed registrar |
| `0x1419702b0` | Fn | Registers the 'TransitionObject' ActionType code pair with the string-keyed registrar |
| `0x1419702e0` | Fn | Registers the 'TownPortal' ActionType code pair with the string-keyed registrar |
| `0x141970310` | Fn | Registers the 'TotemTaunt' ActionType code pair with the string-keyed registrar |
| `0x141970340` | Fn | Registers the 'TotemSnipe' ActionType code pair with the string-keyed registrar |
| `0x141970370` | Fn | Registers the 'TotemFireSpray' ActionType code pair with the string-keyed registrar |
| `0x1419703a0` | Fn | Registers the 'TotemEarthquake' ActionType code pair with the string-keyed registrar |
| `0x1419703d0` | Fn | Registers the 'TotemConsumeCorpse' ActionType code pair with the string-keyed registrar |
| `0x141970400` | Fn | Registers the 'TotemAuraLifeRegen' ActionType code pair with the string-keyed registrar |
| `0x141970430` | Fn | Registers the 'TotemAncestorMelee' ActionType code pair with the string-keyed registrar |
| `0x141970460` | Fn | Registers the 'TornadoShot' ActionType code pair with the string-keyed registrar |
| `0x141970490` | Fn | Registers the 'TormentSpiritPause' ActionType code pair with the string-keyed registrar |
| `0x1419704c0` | Fn | Registers the 'TormentSpiritFlee' ActionType code pair with the string-keyed registrar |
| `0x1419704f0` | Fn | Registers the 'TituciusComboAttack' ActionType code pair with the string-keyed registrar |
| `0x141970520` | Fn | Registers the 'ThrownWeaponProjectile' ActionType code pair with the string-keyed registrar |
| `0x141970550` | Fn | Registers the 'ThrownShieldProjectile' ActionType code pair with the string-keyed registrar |
| `0x141970580` | Fn | Registers the 'ThrowRandomWeapon' ActionType code pair with the string-keyed registrar |
| `0x1419705b0` | Fn | Registers the 'TemporalChains' ActionType code pair with the string-keyed registrar |
| `0x1419705e0` | Fn | Registers the 'TeleportStrike' ActionType code pair with the string-keyed registrar |
| `0x141970610` | Fn | Registers the 'Teleport' ActionType code pair with the string-keyed registrar |
| `0x141970640` | Fn | Registers the 'TauntTarget' ActionType code pair with the string-keyed registrar |
| `0x1419706a0` | Fn | Registers the 'TalismanSummonLightningSpiral' ActionType code pair with the string-keyed registrar |
| `0x1419706d0` | Fn | Registers the 'TalismanDegen' ActionType code pair with the string-keyed registrar |
| `0x141970700` | Fn | Registers the 'TableCharge' ActionType code pair with the string-keyed registrar |
| `0x141970760` | Fn | Registers the 'SupportBluntShockwave' ActionType code pair with the string-keyed registrar |
| `0x141970790` | Fn | Registers the 'SuperGoatEmerge' ActionType code pair with the string-keyed registrar |
| `0x1419707c0` | Fn | Registers the 'SummoningArrow' ActionType code pair with the string-keyed registrar |
| `0x1419707f0` | Fn | Registers the 'SummonWaterElementals' ActionType code pair with the string-keyed registrar |
| `0x141970820` | Fn | Registers the 'SummonWarbandPack' ActionType code pair with the string-keyed registrar |
| `0x141970850` | Fn | Registers the 'SummonTaniwhaTail' ActionType code pair with the string-keyed registrar |
| `0x141970880` | Fn | Registers the 'SummonSpider' ActionType code pair with the string-keyed registrar |
| `0x1419708b0` | Fn | Registers the 'SummonSpecificMonstersInFront' ActionType code pair with the string-keyed registrar |
| `0x1419708e0` | Fn | Registers the 'SummonSpecificMonstersFromMortars' ActionType code pair with the string-keyed registrar |
| `0x141970910` | Fn | Registers the 'SummonSpecificMonstersCannotDie' ActionType code pair with the string-keyed registrar |
| `0x141970940` | Fn | Registers the 'SummonSpecificMonsters' ActionType code pair with the string-keyed registrar |
| `0x141970970` | Fn | Registers the 'SummonSpecificBarrelsInFront' ActionType code pair with the string-keyed registrar |
| `0x1419709a0` | Fn | Registers the 'SummonSpecificBarrelsFromMortar' ActionType code pair with the string-keyed registrar |
| `0x1419709d0` | Fn | Registers the 'SummonSpecificBarrels' ActionType code pair with the string-keyed registrar |
| `0x141970a00` | Fn | Registers the 'SummonSpawn' ActionType code pair with the string-keyed registrar |
| `0x141970a30` | Fn | Registers the 'SummonSandSpitters' ActionType code pair with the string-keyed registrar |
| `0x141970a60` | Fn | Registers the 'SummonRigwaldsPack' ActionType code pair with the string-keyed registrar |
| `0x141970a90` | Fn | Registers the 'SummonMonsters' ActionType code pair with the string-keyed registrar |
| `0x141970ac0` | Fn | Registers the 'CreateLesserShrine' ActionType code pair with the string-keyed registrar |
| `0x141970af0` | Fn | Registers the 'SummonKaomTotems' ActionType code pair with the string-keyed registrar |
| `0x141970b20` | Fn | Registers the 'SummonHarbinger' ActionType code pair with the string-keyed registrar |
| `0x141970b50` | Fn | Registers the 'SummonGoldAnimatedArmour' ActionType code pair with the string-keyed registrar |
| `0x141970b80` | Fn | Registers the 'SummonEye' ActionType code pair with the string-keyed registrar |
| `0x141970bb0` | Fn | Registers the 'SummonExplosiveIcyRagingSpirit' ActionType code pair with the string-keyed registrar |
| `0x141970be0` | Fn | Registers the 'SummonExile' ActionType code pair with the string-keyed registrar |
| `0x141970c10` | Fn | Registers the 'SummonEssenceSpirits' ActionType code pair with the string-keyed registrar |
| `0x141970c40` | Fn | Registers the 'SummonElemental' ActionType code pair with the string-keyed registrar |
| `0x141970c70` | Fn | Registers the 'SummonDaemonsAtLocators' ActionType code pair with the string-keyed registrar |
| `0x141970ca0` | Fn | Registers the 'SummonCritters' ActionType code pair with the string-keyed registrar |
| `0x141970cd0` | Fn | Registers the 'SummonBeastCompanion' ActionType code pair with the string-keyed registrar |
| `0x141970d00` | Fn | Registers the 'SuicideExplosionSelf' ActionType code pair with the string-keyed registrar |
| `0x141970d30` | Fn | Registers the 'SuicideExplosion' ActionType code pair with the string-keyed registrar |
| `0x141970d60` | Fn | Registers the 'StrongboxCorpseExplode' ActionType code pair with the string-keyed registrar |
| `0x141970d90` | Fn | Registers the 'StormflayLightningStrike' ActionType code pair with the string-keyed registrar |
| `0x141970dc0` | Fn | Registers the 'StormWhip' ActionType code pair with the string-keyed registrar |
| `0x141970df0` | Fn | Registers the 'StormCloudLightningWarp' ActionType code pair with the string-keyed registrar |
| `0x141970e20` | Fn | Registers the 'StormCloud' ActionType code pair with the string-keyed registrar |
| `0x141970e50` | Fn | Registers the 'StormCascade' ActionType code pair with the string-keyed registrar |
| `0x141970e80` | Fn | Registers the 'StormCall' ActionType code pair with the string-keyed registrar |
| `0x141970eb0` | Fn | Registers the 'StormBurst' ActionType code pair with the string-keyed registrar |
| `0x141970ee0` | Fn | Registers the 'StatueSpearThrow' ActionType code pair with the string-keyed registrar |
| `0x141970f10` | Fn | Registers the 'StaticTether' ActionType code pair with the string-keyed registrar |
| `0x141970f40` | Fn | Registers the 'SplitSpellProjectile' ActionType code pair with the string-keyed registrar |
| `0x141970f70` | Fn | Registers the 'SplitArrow' ActionType code pair with the string-keyed registrar |
| `0x141970fa0` | Fn | Registers the 'SpinningGroundLaser' ActionType code pair with the string-keyed registrar |
| `0x141970fd0` | Fn | Registers the 'SpinningEtherealBlades' ActionType code pair with the string-keyed registrar |
| `0x141971000` | Fn | Registers the 'SpiritBomb' ActionType code pair with the string-keyed registrar |
| `0x141971030` | Fn | Registers the 'SpikyDonut' ActionType code pair with the string-keyed registrar |
| `0x141971060` | Fn | Registers the 'SpiderGodWebZone' ActionType code pair with the string-keyed registrar |
| `0x141971090` | Fn | Registers the 'SpiderGodRiptide' ActionType code pair with the string-keyed registrar |
| `0x1419710c0` | Fn | Registers the 'SpiderGodLaserBarrage' ActionType code pair with the string-keyed registrar |
| `0x1419710f0` | Fn | Registers the 'SpikeSlam' ActionType code pair with the string-keyed registrar |
| `0x141971120` | Fn | Registers the 'SpiderGodComboAttack' ActionType code pair with the string-keyed registrar |
| `0x141971150` | Fn | Registers the 'SpiderGodActivateLaser' ActionType code pair with the string-keyed registrar |
| `0x141971180` | Fn | Registers the 'SpiderGodAcidLightning' ActionType code pair with the string-keyed registrar |
| `0x1419711b0` | Fn | Registers the 'SpellNova' ActionType code pair with the string-keyed registrar |
| `0x1419711e0` | Fn | Registers the 'SpectralSpinningWeapon' ActionType code pair with the string-keyed registrar |
| `0x141971210` | Fn | Registers the 'SpectralSawblade' ActionType code pair with the string-keyed registrar |
| `0x141971240` | Fn | Registers the 'SpecialBeamCannon' ActionType code pair with the string-keyed registrar |
| `0x141971270` | Fn | Registers the 'SpawnInsect' ActionType code pair with the string-keyed registrar |
| `0x1419712a0` | Fn | Registers the 'SpawnBloodMeteors' ActionType code pair with the string-keyed registrar |
| `0x1419712d0` | Fn | Registers the 'SpawnArakaaliHatchling' ActionType code pair with the string-keyed registrar |
| `0x141971330` | Fn | Registers the 'SolarisSuperSkyBeam' ActionType code pair with the string-keyed registrar |
| `0x141971360` | Fn | Registers the 'SolarisSolarFlare' ActionType code pair with the string-keyed registrar |
| `0x141971390` | Fn | Registers the 'SolarisSkyBeam' ActionType code pair with the string-keyed registrar |
| `0x1419713c0` | Fn | Registers the 'SolarisLunarisTransform' ActionType code pair with the string-keyed registrar |
| `0x1419713f0` | Fn | Registers the 'SolarisEnergyLance' ActionType code pair with the string-keyed registrar |
| `0x141971420` | Fn | Registers the 'SolarisBackflip' ActionType code pair with the string-keyed registrar |
| `0x141971450` | Fn | Registers the 'SmokeMine' ActionType code pair with the string-keyed registrar |
| `0x141971480` | Fn | Registers the 'SkeletonSoldierArrowSpray' ActionType code pair with the string-keyed registrar |
| `0x1419714b0` | Fn | Registers the 'SkeletonProjectileLightning' ActionType code pair with the string-keyed registrar |
| `0x1419714e0` | Fn | Registers the 'SkeletonProjectileFire' ActionType code pair with the string-keyed registrar |
| `0x141971510` | Fn | Registers the 'SkeletonProjectileCold' ActionType code pair with the string-keyed registrar |
| `0x141971540` | Fn | Registers the 'SkeletonExplosionSlam' ActionType code pair with the string-keyed registrar |
| `0x141971570` | Fn | Registers the 'SkeletalChains' ActionType code pair with the string-keyed registrar |
| `0x1419715a0` | Fn | Registers the 'Siphon' ActionType code pair with the string-keyed registrar |
| `0x1419715d0` | Fn | Registers the 'SinPickup' ActionType code pair with the string-keyed registrar |
| `0x141971600` | Fn | Registers the 'SingleGroundLaser' ActionType code pair with the string-keyed registrar |
| `0x141971630` | Fn | Registers the 'SimpleNovaSpell' ActionType code pair with the string-keyed registrar |
| `0x141971660` | Fn | Registers the 'Silence' ActionType code pair with the string-keyed registrar |
| `0x141971690` | Fn | Registers the 'SignWeakenKitava' ActionType code pair with the string-keyed registrar |
| `0x1419716c0` | Fn | Registers the 'Shrink' ActionType code pair with the string-keyed registrar |
| `0x1419716f0` | Fn | Registers the 'ShrineSmokeCloud' ActionType code pair with the string-keyed registrar |
| `0x141971720` | Fn | Registers the 'ShrinePlayerSmokeTrail' ActionType code pair with the string-keyed registrar |
| `0x141971750` | Fn | Registers the 'ShrapnelShot' ActionType code pair with the string-keyed registrar |
| `0x141971780` | Fn | Registers the 'ShockwaveSlam' ActionType code pair with the string-keyed registrar |
| `0x1419717b0` | Fn | Registers the 'ShieldCharge' ActionType code pair with the string-keyed registrar |
| `0x1419717e0` | Fn | Registers the 'ShavronneTeleport' ActionType code pair with the string-keyed registrar |
| `0x141971810` | Fn | Registers the 'ShavronneProjectileBarrage' ActionType code pair with the string-keyed registrar |
| `0x141971840` | Fn | Registers the 'ShavronnePossess' ActionType code pair with the string-keyed registrar |
| `0x141971870` | Fn | Registers the 'ShavronneLightningTouch' ActionType code pair with the string-keyed registrar |
| `0x1419718a0` | Fn | Registers the 'ShavronneLightningPulse' ActionType code pair with the string-keyed registrar |
| `0x1419718d0` | Fn | Registers the 'ShavronneLevitatingProjectile' ActionType code pair with the string-keyed registrar |
| `0x141971900` | Fn | Registers the 'ShavronneGhostBrutusSlam' ActionType code pair with the string-keyed registrar |
| `0x141971930` | Fn | Registers the 'ShavronneEmpowerBeam' ActionType code pair with the string-keyed registrar |
| `0x141971960` | Fn | Registers the 'ShavronneBallLightning' ActionType code pair with the string-keyed registrar |
| `0x141971990` | Fn | Registers the 'ShaperTeleportSlam' ActionType code pair with the string-keyed registrar |
| `0x1419719c0` | Fn | Registers the 'ShaperProjectile' ActionType code pair with the string-keyed registrar |
| `0x1419719f0` | Fn | Registers the 'ShaperOpenPortal' ActionType code pair with the string-keyed registrar |
| `0x141971a20` | Fn | Registers the 'ShaperBulletHell' ActionType code pair with the string-keyed registrar |
| `0x141971a50` | Fn | Registers the 'ShaperBeam' ActionType code pair with the string-keyed registrar |
| `0x141971a80` | Fn | Registers the 'ShaperBanishZana' ActionType code pair with the string-keyed registrar |
| `0x141971ab0` | Fn | Registers the 'ShaperBanishPlayer' ActionType code pair with the string-keyed registrar |
| `0x141971ae0` | Fn | Registers the 'ShadowProjectiles' ActionType code pair with the string-keyed registrar |
| `0x141971b10` | Fn | Registers the 'ShadowBlades' ActionType code pair with the string-keyed registrar |
| `0x141971b40` | Fn | Registers the 'SequentialWifiArcs' ActionType code pair with the string-keyed registrar |
| `0x141971b70` | Fn | Registers the 'SeawitchScreech' ActionType code pair with the string-keyed registrar |
| `0x141971ba0` | Fn | Registers the 'SeawitchLightningBeam' ActionType code pair with the string-keyed registrar |
| `0x141971bd0` | Fn | Registers the 'SearingBond' ActionType code pair with the string-keyed registrar |
| `0x141971c00` | Fn | Registers the 'ScavengerThrowFire' ActionType code pair with the string-keyed registrar |
| `0x141971c30` | Fn | Registers the 'SandSpitterSpray' ActionType code pair with the string-keyed registrar |
| `0x141971c60` | Fn | Registers the 'RyslathaSlide' ActionType code pair with the string-keyed registrar |
| `0x141971c90` | Fn | Registers the 'RootSpiderEmerge' ActionType code pair with the string-keyed registrar |
| `0x141971cc0` | Fn | Registers the 'RootSpiderBurrow' ActionType code pair with the string-keyed registrar |
| `0x141971cf0` | Fn | Registers the 'RootSpiderAmbush' ActionType code pair with the string-keyed registrar |
| `0x141971d20` | Fn | Registers the 'Riptide' ActionType code pair with the string-keyed registrar |
| `0x141971d50` | Fn | Registers the 'RigwaldWolfForm' ActionType code pair with the string-keyed registrar |
| `0x141971d80` | Fn | Registers the 'RigwaldWolfBarrage' ActionType code pair with the string-keyed registrar |
| `0x141971db0` | Fn | Registers the 'RighteousLightning' ActionType code pair with the string-keyed registrar |
| `0x141971de0` | Fn | Registers the 'RighteousFireSacrifice' ActionType code pair with the string-keyed registrar |
| `0x141971e10` | Fn | Registers the 'ReviveMonstersInCone' ActionType code pair with the string-keyed registrar |
| `0x141971e40` | Fn | Registers the 'ReviveSpecificMonsters' ActionType code pair with the string-keyed registrar |
| `0x141971e70` | Fn | Registers the 'ReviveAllWithOnslaught' ActionType code pair with the string-keyed registrar |
| `0x141971ea0` | Fn | Registers the 'ReviveAfterDuration' ActionType code pair with the string-keyed registrar |
| `0x141971ed0` | Fn | Registers the 'Revive' ActionType code pair with the string-keyed registrar |
| `0x141971f00` | Fn | Registers the 'ReverseExpandingRing' ActionType code pair with the string-keyed registrar |
| `0x141971f30` | Fn | Registers the 'Restore' ActionType code pair with the string-keyed registrar |
| `0x141971f60` | Fn | Registers the 'RepeatingShockwave' ActionType code pair with the string-keyed registrar |
| `0x141971f90` | Fn | Registers the 'RepeatedPulse' ActionType code pair with the string-keyed registrar |
| `0x141971fc0` | Fn | Registers the 'RepeatableWave' ActionType code pair with the string-keyed registrar |
| `0x141971ff0` | Fn | Registers the 'RectangleMortarWithRotatingOrbs' ActionType code pair with the string-keyed registrar |
| `0x141972050` | Fn | Registers the 'RapidSlam' ActionType code pair with the string-keyed registrar |
| `0x141972080` | Fn | Registers the 'RangedDemonFemaleProjectile' ActionType code pair with the string-keyed registrar |
| `0x1419720b0` | Fn | Registers the 'RangeFinder' ActionType code pair with the string-keyed registrar |
| `0x1419720e0` | Fn | Registers the 'RampageSummonAnimatedWeapon' ActionType code pair with the string-keyed registrar |
| `0x141972110` | Fn | Registers the 'RalakeshBlessing' ActionType code pair with the string-keyed registrar |
| `0x141972140` | Fn | Registers the 'RaiseSpectre' ActionType code pair with the string-keyed registrar |
| `0x141972170` | Fn | Registers the 'RaiseSpawnLegion' ActionType code pair with the string-keyed registrar |
| `0x1419721a0` | Fn | Registers the 'RaiseSkeletonChannelled' ActionType code pair with the string-keyed registrar |
| `0x1419721d0` | Fn | Registers the 'RaiseSkeleton' ActionType code pair with the string-keyed registrar |
| `0x141972200` | Fn | Registers the 'RaiseRestlessDead' ActionType code pair with the string-keyed registrar |
| `0x141972230` | Fn | Registers the 'RainOfBlades' ActionType code pair with the string-keyed registrar |
| `0x141972260` | Fn | Registers the 'QuakeSlam' ActionType code pair with the string-keyed registrar |
| `0x141972290` | Fn | Registers the 'PurgeHoundWhirlingBlades' ActionType code pair with the string-keyed registrar |
| `0x1419722c0` | Fn | Registers the 'Punishment' ActionType code pair with the string-keyed registrar |
| `0x1419722f0` | Fn | Registers the 'ProximityShield' ActionType code pair with the string-keyed registrar |
| `0x141972320` | Fn | Registers the 'ProjectileWeakness' ActionType code pair with the string-keyed registrar |
| `0x141972350` | Fn | Registers the 'PrismaticBurst' ActionType code pair with the string-keyed registrar |
| `0x141972380` | Fn | Registers the 'PowerShot' ActionType code pair with the string-keyed registrar |
| `0x1419723b0` | Fn | Registers the 'PoachersMark' ActionType code pair with the string-keyed registrar |
| `0x1419723e0` | Fn | Registers the 'PlayerProjectileSpell' ActionType code pair with the string-keyed registrar |
| `0x141972410` | Fn | Registers the 'Plague' ActionType code pair with the string-keyed registrar |
| `0x141972440` | Fn | Registers the 'PlaceObjectsAlongPath' ActionType code pair with the string-keyed registrar |
| `0x141972470` | Fn | Registers the 'PirateBossBreakChest' ActionType code pair with the string-keyed registrar |
| `0x1419724a0` | Fn | Registers the 'PietyTransformToCorruptPiety' ActionType code pair with the string-keyed registrar |
| `0x1419724d0` | Fn | Registers the 'PietyTransformEnd' ActionType code pair with the string-keyed registrar |
| `0x141972500` | Fn | Registers the 'PietySummonBloodElementals' ActionType code pair with the string-keyed registrar |
| `0x141972530` | Fn | Registers the 'PietyReverseCleave' ActionType code pair with the string-keyed registrar |
| `0x141972560` | Fn | Registers the 'PortalEscape' ActionType code pair with the string-keyed registrar |
| `0x141972590` | Fn | Registers the 'PietyIceForm' ActionType code pair with the string-keyed registrar |
| `0x1419725c0` | Fn | Registers the 'PietyFireForm' ActionType code pair with the string-keyed registrar |
| `0x1419725f0` | Fn | Registers the 'PietyCorruptedLightningBeam' ActionType code pair with the string-keyed registrar |
| `0x141972620` | Fn | Registers the 'PietyCorruptedBallLightning' ActionType code pair with the string-keyed registrar |
| `0x141972650` | Fn | Registers the 'PietyAllyBeam' ActionType code pair with the string-keyed registrar |
| `0x141972680` | Fn | Registers the 'PietyActivateEyeSpawner' ActionType code pair with the string-keyed registrar |
| `0x1419726b0` | Fn | Registers the 'PhysicalProjectileRetaliation' ActionType code pair with the string-keyed registrar |
| `0x1419726e0` | Fn | Registers the 'PhoenixFirebomb' ActionType code pair with the string-keyed registrar |
| `0x141972710` | Fn | Registers the 'PerandusRevive' ActionType code pair with the string-keyed registrar |
| `0x141972740` | Fn | Registers the 'OfferingSpirit' ActionType code pair with the string-keyed registrar |
| `0x141972770` | Fn | Registers the 'OfferingOffensive' ActionType code pair with the string-keyed registrar |
| `0x1419727a0` | Fn | Registers the 'OfferingOfJudgement' ActionType code pair with the string-keyed registrar |
| `0x1419727d0` | Fn | Registers the 'OfferingDefensive' ActionType code pair with the string-keyed registrar |
| `0x141972800` | Fn | Registers the 'OfferingBlood' ActionType code pair with the string-keyed registrar |
| `0x141972830` | Fn | Registers the 'OffHandAttack' ActionType code pair with the string-keyed registrar |
| `0x141972860` | Fn | Registers the 'NovaProjectileSpell' ActionType code pair with the string-keyed registrar |
| `0x141972890` | Fn | Registers the 'NewSunder' ActionType code pair with the string-keyed registrar |
| `0x1419728c0` | Fn | Registers the 'NewShockNova' ActionType code pair with the string-keyed registrar |
| `0x1419728f0` | Fn | Registers the 'NewShieldCharge' ActionType code pair with the string-keyed registrar |
| `0x141972920` | Fn | Registers the 'NewPunishment' ActionType code pair with the string-keyed registrar |
| `0x141972950` | Fn | Registers the 'NewPhaseRun' ActionType code pair with the string-keyed registrar |
| `0x141972980` | Fn | Registers the 'NewColdSnap' ActionType code pair with the string-keyed registrar |
| `0x1419729b0` | Fn | Registers the 'NewBladeVortex' ActionType code pair with the string-keyed registrar |
| `0x1419729e0` | Fn | Registers the 'NewArcticArmour' ActionType code pair with the string-keyed registrar |
| `0x141972a10` | Fn | Registers the 'NapalmArrows' ActionType code pair with the string-keyed registrar |
| `0x141972a40` | Fn | Registers the 'ReviveSkeleton' ActionType code pair with the string-keyed registrar |
| `0x141972a70` | Fn | Registers the 'MultiTeleportBlackholeProjectile' ActionType code pair with the string-keyed registrar |
| `0x141972aa0` | Fn | Registers the 'MultiReflectionBeam' ActionType code pair with the string-keyed registrar |
| `0x141972ad0` | Fn | Registers the 'MossMonsterSlam' ActionType code pair with the string-keyed registrar |
| `0x141972b00` | Fn | Registers the 'MortarWithGroundEffects' ActionType code pair with the string-keyed registrar |
| `0x141972b30` | Fn | Registers the 'MortarInRectangle' ActionType code pair with the string-keyed registrar |
| `0x141972b60` | Fn | Registers the 'MortarInCone' ActionType code pair with the string-keyed registrar |
| `0x141972b90` | Fn | Registers the 'Mortar' ActionType code pair with the string-keyed registrar |
| `0x141972bc0` | Fn | Registers the 'MonsterUseFlask' ActionType code pair with the string-keyed registrar |
| `0x141972bf0` | Fn | Registers the 'MonsterSummonAnimatedWeapon' ActionType code pair with the string-keyed registrar |
| `0x141972c20` | Fn | Registers the 'MonsterSubmergeDelete' ActionType code pair with the string-keyed registrar |
| `0x141972c50` | Fn | Registers the 'MonsterStormBurst' ActionType code pair with the string-keyed registrar |
| `0x141972c80` | Fn | Registers the 'MonsterSnipe' ActionType code pair with the string-keyed registrar |
| `0x141972cb0` | Fn | Registers the 'MonsterSlam' ActionType code pair with the string-keyed registrar |
| `0x141972ce0` | Fn | Registers the 'MonsterSelfSlam' ActionType code pair with the string-keyed registrar |
| `0x141972d10` | Fn | Registers the 'MonsterProjectileWeapon' ActionType code pair with the string-keyed registrar |
| `0x141972d40` | Fn | Registers the 'MonsterProjectileSpell' ActionType code pair with the string-keyed registrar |
| `0x141972d70` | Fn | Registers the 'MonsterProjectileEquippedWeapon' ActionType code pair with the string-keyed registrar |
| `0x141972da0` | Fn | Registers the 'MonsterPickup' ActionType code pair with the string-keyed registrar |
| `0x141972dd0` | Fn | Registers the 'MonsterMortarAroundCaster' ActionType code pair with the string-keyed registrar |
| `0x141972e00` | Fn | Registers the 'MonsterGroundEffectRing' ActionType code pair with the string-keyed registrar |
| `0x141972e30` | Fn | Registers the 'FireNova' ActionType code pair with the string-keyed registrar |
| `0x141972e60` | Fn | Registers the 'MonsterDodge' ActionType code pair with the string-keyed registrar |
| `0x141972e90` | Fn | Registers the 'MonsterConsume' ActionType code pair with the string-keyed registrar |
| `0x141972ec0` | Fn | Registers the 'MonsterChargedDash' ActionType code pair with the string-keyed registrar |
| `0x141972ef0` | Fn | Registers the 'MonsterAreaOfEffectSpell' ActionType code pair with the string-keyed registrar |
| `0x141972f20` | Fn | Registers the 'MonkeyThrow' ActionType code pair with the string-keyed registrar |
| `0x141972f50` | Fn | Registers the 'MoltenStrike' ActionType code pair with the string-keyed registrar |
| `0x141972f80` | Fn | Registers the 'MoltenBurst' ActionType code pair with the string-keyed registrar |
| `0x141972fb0` | Fn | Registers the 'MinotaurSweep' ActionType code pair with the string-keyed registrar |
| `0x141972fe0` | Fn | Registers the 'MinotaurSlam' ActionType code pair with the string-keyed registrar |
| `0x141973010` | Fn | Registers the 'MinotaurBurrow' ActionType code pair with the string-keyed registrar |
| `0x141973040` | Fn | Registers the 'MinotaurArcTrap' ActionType code pair with the string-keyed registrar |
| `0x141973070` | Fn | Registers the 'MinionTaunt' ActionType code pair with the string-keyed registrar |
| `0x1419730a0` | Fn | Registers the 'MinerThrowSpawn' ActionType code pair with the string-keyed registrar |
| `0x1419730d0` | Fn | Registers the 'MinerThrowFire' ActionType code pair with the string-keyed registrar |
| `0x141973100` | Fn | Registers the 'MinerExcavateElemental' ActionType code pair with the string-keyed registrar |
| `0x141973130` | Fn | Registers the 'MinerBeacon' ActionType code pair with the string-keyed registrar |
| `0x141973160` | Fn | Registers the 'MineFreeze' ActionType code pair with the string-keyed registrar |
| `0x141973190` | Fn | Registers the 'MerveilWarp' ActionType code pair with the string-keyed registrar |
| `0x1419731c0` | Fn | Registers the 'MerveilTeleport' ActionType code pair with the string-keyed registrar |
| `0x1419731f0` | Fn | Registers the 'MerveilSummonStatue' ActionType code pair with the string-keyed registrar |
| `0x141973220` | Fn | Registers the 'MerveilSummonSpawn' ActionType code pair with the string-keyed registrar |
| `0x141973250` | Fn | Registers the 'MerveilSummonDaughters' ActionType code pair with the string-keyed registrar |
| `0x141973280` | Fn | Registers the 'MerveilMultiGeyser' ActionType code pair with the string-keyed registrar |
| `0x1419732b0` | Fn | Registers the 'MerveilIceSpear' ActionType code pair with the string-keyed registrar |
| `0x1419732e0` | Fn | Registers the 'MerveilGeyser' ActionType code pair with the string-keyed registrar |
| `0x141973310` | Fn | Registers the 'MerveilAnimateWeapon' ActionType code pair with the string-keyed registrar |
| `0x141973340` | Fn | Registers the 'MeleeThrustAttack' ActionType code pair with the string-keyed registrar |
| `0x141973370` | Fn | Registers the 'MatriachFireMortar' ActionType code pair with the string-keyed registrar |
| `0x1419733a0` | Fn | Registers the 'MasterPortalEscape' ActionType code pair with the string-keyed registrar |
| `0x1419733d0` | Fn | Registers the 'MasterOpenChest' ActionType code pair with the string-keyed registrar |
| `0x141973400` | Fn | Registers the 'MassSummonBloodRaven' ActionType code pair with the string-keyed registrar |
| `0x141973430` | Fn | Registers the 'MassReviveUndead' ActionType code pair with the string-keyed registrar |
| `0x141973460` | Fn | Registers the 'MassPower' ActionType code pair with the string-keyed registrar |
| `0x141973490` | Fn | Registers the 'MassFrenzy' ActionType code pair with the string-keyed registrar |
| `0x1419734c0` | Fn | Registers the 'MassEndurance' ActionType code pair with the string-keyed registrar |
| `0x1419734f0` | Fn | Registers the 'MassCharge' ActionType code pair with the string-keyed registrar |
| `0x141973520` | Fn | Registers the 'MassBeamBarrage' ActionType code pair with the string-keyed registrar |
| `0x141973550` | Fn | Registers the 'MarkerWarp' ActionType code pair with the string-keyed registrar |
| `0x141973580` | Fn | Registers the 'MaligaroVanish' ActionType code pair with the string-keyed registrar |
| `0x1419735b0` | Fn | Registers the 'MaligaroTeleportSlam' ActionType code pair with the string-keyed registrar |
| `0x1419735e0` | Fn | Registers the 'MaligaroTelekineticBlades' ActionType code pair with the string-keyed registrar |
| `0x141973610` | Fn | Registers the 'MaligaroSoulComboAttack' ActionType code pair with the string-keyed registrar |
| `0x141973640` | Fn | Registers the 'MaligaroComboAttack' ActionType code pair with the string-keyed registrar |
| `0x141973670` | Fn | Registers the 'MaligaroBladeFlurry' ActionType code pair with the string-keyed registrar |
| `0x1419736a0` | Fn | Registers the 'MaligaroBarrage' ActionType code pair with the string-keyed registrar |
| `0x1419736d0` | Fn | Registers the 'MalachaiTransformPiety' ActionType code pair with the string-keyed registrar |
| `0x141973700` | Fn | Registers the 'MalachaiTeleportSlam' ActionType code pair with the string-keyed registrar |
| `0x141973730` | Fn | Registers the 'MalachaiTeleport' ActionType code pair with the string-keyed registrar |
| `0x141973760` | Fn | Registers the 'MalachaiSpawnTriBomb' ActionType code pair with the string-keyed registrar |
| `0x141973790` | Fn | Registers the 'MalachaiShield' ActionType code pair with the string-keyed registrar |
| `0x1419737c0` | Fn | Registers the 'MalachaiShadowBarrage' ActionType code pair with the string-keyed registrar |
| `0x1419737f0` | Fn | Registers the 'MalachaiOpenHeart' ActionType code pair with the string-keyed registrar |
| `0x141973820` | Fn | Registers the 'MalachaiImpale' ActionType code pair with the string-keyed registrar |
| `0x141973850` | Fn | Registers the 'MalachaiElementalCone' ActionType code pair with the string-keyed registrar |
| `0x141973880` | Fn | Registers the 'MainHandAttack' ActionType code pair with the string-keyed registrar |
| `0x1419738b0` | Fn | Registers the 'LunarisSuperDarkProjectile' ActionType code pair with the string-keyed registrar |
| `0x1419738e0` | Fn | Registers the 'LunarisSpellBarrage' ActionType code pair with the string-keyed registrar |
| `0x141973910` | Fn | Registers the 'LunarisGlaiveProjectile' ActionType code pair with the string-keyed registrar |
| `0x141973940` | Fn | Registers the 'LunarisDarkProjectile' ActionType code pair with the string-keyed registrar |
| `0x141973970` | Fn | Registers the 'LunarisComboAttack' ActionType code pair with the string-keyed registrar |
| `0x1419739a0` | Fn | Registers the 'LightningWeakness' ActionType code pair with the string-keyed registrar |
| `0x1419739d0` | Fn | Registers the 'LightningWarp' ActionType code pair with the string-keyed registrar |
| `0x141973a00` | Fn | Registers the 'LightningTouch' ActionType code pair with the string-keyed registrar |
| `0x141973a30` | Fn | Registers the 'LightningThorns' ActionType code pair with the string-keyed registrar |
| `0x141973a60` | Fn | Registers the 'LightningTendrilsChannelled' ActionType code pair with the string-keyed registrar |
| `0x141973a90` | Fn | Registers the 'LightningStrike' ActionType code pair with the string-keyed registrar |
| `0x141973ac0` | Fn | Registers the 'LightningSpell' ActionType code pair with the string-keyed registrar |
| `0x141973af0` | Fn | Registers the 'LightningSlam' ActionType code pair with the string-keyed registrar |
| `0x141973b20` | Fn | Registers the 'LightningProjectileTrap' ActionType code pair with the string-keyed registrar |
| `0x141973b50` | Fn | Registers the 'LightningOrbs' ActionType code pair with the string-keyed registrar |
| `0x141973b80` | Fn | Registers the 'LightningGolemWrath' ActionType code pair with the string-keyed registrar |
| `0x141973bb0` | Fn | Registers the 'LightningGolemArc' ActionType code pair with the string-keyed registrar |
| `0x141973be0` | Fn | Registers the 'LightningCloneRetaliation' ActionType code pair with the string-keyed registrar |
| `0x141973c10` | Fn | Registers the 'LightningCircle' ActionType code pair with the string-keyed registrar |
| `0x141973c40` | Fn | Registers the 'LightningChannel' ActionType code pair with the string-keyed registrar |
| `0x141973c70` | Fn | Registers the 'LavaHoundCharge' ActionType code pair with the string-keyed registrar |
| `0x141973ca0` | Fn | Registers the 'LbRetractableTrap' ActionType code pair with the string-keyed registrar |
| `0x141973d00` | Fn | Registers the 'LbBeamTrap' ActionType code pair with the string-keyed registrar |
| `0x141973d30` | Fn | Registers the 'LbArrowTrap' ActionType code pair with the string-keyed registrar |
| `0x141973d60` | Fn | Registers the 'KiteWestBossUsePortal' ActionType code pair with the string-keyed registrar |
| `0x141973d90` | Fn | Registers the 'KitavaXNuke' ActionType code pair with the string-keyed registrar |
| `0x141973dc0` | Fn | Registers the 'KitavaXBlast' ActionType code pair with the string-keyed registrar |
| `0x141973df0` | Fn | Registers the 'KitavaUltimateDeathBreath' ActionType code pair with the string-keyed registrar |
| `0x141973e20` | Fn | Registers the 'KitavaThrowDebris' ActionType code pair with the string-keyed registrar |
| `0x141973e50` | Fn | Registers the 'KitavaSwipe' ActionType code pair with the string-keyed registrar |
| `0x141973e80` | Fn | Registers the 'KitavaSlam' ActionType code pair with the string-keyed registrar |
| `0x141973eb0` | Fn | Registers the 'KitavaRelease' ActionType code pair with the string-keyed registrar |
| `0x141973ee0` | Fn | Registers the 'KitavaHeartSummon' ActionType code pair with the string-keyed registrar |
| `0x141973f10` | Fn | Registers the 'KitavaGrabSin' ActionType code pair with the string-keyed registrar |
| `0x141973f40` | Fn | Registers the 'KitavaGrabInnocence' ActionType code pair with the string-keyed registrar |
| `0x141973f70` | Fn | Registers the 'KitavaDevouringDarkness' ActionType code pair with the string-keyed registrar |
| `0x141973fa0` | Fn | Registers the 'KitavaDestroySign' ActionType code pair with the string-keyed registrar |
| `0x141973fd0` | Fn | Registers the 'KitavaDeathBreath' ActionType code pair with the string-keyed registrar |
| `0x141974000` | Fn | Registers the 'KitavaBeamSweep' ActionType code pair with the string-keyed registrar |
| `0x141974030` | Fn | Registers the 'KitavaBeamOrb' ActionType code pair with the string-keyed registrar |
| `0x141974060` | Fn | Registers the 'KineticRain' ActionType code pair with the string-keyed registrar |
| `0x141974090` | Fn | Registers the 'KineticInstability_' ActionType code pair with the string-keyed registrar |
| `0x1419740f0` | Fn | Registers the 'KaruiElderDropArrow' ActionType code pair with the string-keyed registrar |
| `0x141974120` | Fn | Registers the 'KaomVolcanoMortar' ActionType code pair with the string-keyed registrar |
| `0x141974150` | Fn | Registers the 'KaomFireChasm' ActionType code pair with the string-keyed registrar |
| `0x141974180` | Fn | Registers the 'IzaroWarp' ActionType code pair with the string-keyed registrar |
| `0x1419741b0` | Fn | Registers the 'IzaroTaunt' ActionType code pair with the string-keyed registrar |
| `0x1419741e0` | Fn | Registers the 'LbBossSummonLieutenants' ActionType code pair with the string-keyed registrar |
| `0x141974210` | Fn | Registers the 'LbBossSpiritMortar' ActionType code pair with the string-keyed registrar |
| `0x141974240` | Fn | Registers the 'LbBossShield' ActionType code pair with the string-keyed registrar |
| `0x141974270` | Fn | Registers the 'IzaroReave' ActionType code pair with the string-keyed registrar |
| `0x1419742a0` | Fn | Registers the 'IzaroPedestalBuff' ActionType code pair with the string-keyed registrar |
| `0x1419742d0` | Fn | Registers the 'LbBossFlee' ActionType code pair with the string-keyed registrar |
| `0x141974300` | Fn | Registers the 'IzaroAbsorbElemental' ActionType code pair with the string-keyed registrar |
| `0x141974330` | Fn | Registers the 'InspiringCry' ActionType code pair with the string-keyed registrar |
| `0x141974360` | Fn | Registers the 'InsectSpawnerSpit' ActionType code pair with the string-keyed registrar |
| `0x141974390` | Fn | Registers the 'InfernalSweep' ActionType code pair with the string-keyed registrar |
| `0x1419743c0` | Fn | Registers the 'InfernalSwarm' ActionType code pair with the string-keyed registrar |
| `0x1419743f0` | Fn | Registers the 'InfernalBlow' ActionType code pair with the string-keyed registrar |
| `0x141974420` | Fn | Registers the 'IncaMinionProjectile' ActionType code pair with the string-keyed registrar |
| `0x141974450` | Fn | Registers the 'IncaBossTravel' ActionType code pair with the string-keyed registrar |
| `0x141974480` | Fn | Registers the 'IncaBossSummon' ActionType code pair with the string-keyed registrar |
| `0x1419744b0` | Fn | Registers the 'IncaBossSpray' ActionType code pair with the string-keyed registrar |
| `0x1419744e0` | Fn | Registers the 'IncaBossIcestorm' ActionType code pair with the string-keyed registrar |
| `0x141974510` | Fn | Registers the 'IncaBossFreezingPulse' ActionType code pair with the string-keyed registrar |
| `0x141974540` | Fn | Registers the 'IncaBossBallLightning' ActionType code pair with the string-keyed registrar |
| `0x141974570` | Fn | Registers the 'ImmortalCall' ActionType code pair with the string-keyed registrar |
| `0x1419745a0` | Fn | Registers the 'Ignite' ActionType code pair with the string-keyed registrar |
| `0x1419745d0` | Fn | Registers the 'Icefire' ActionType code pair with the string-keyed registrar |
| `0x141974600` | Fn | Registers the 'IceWarp' ActionType code pair with the string-keyed registrar |
| `0x141974630` | Fn | Registers the 'IceStrike' ActionType code pair with the string-keyed registrar |
| `0x141974660` | Fn | Registers the 'IceSpear' ActionType code pair with the string-keyed registrar |
| `0x141974690` | Fn | Registers the 'IceShield' ActionType code pair with the string-keyed registrar |
| `0x1419746c0` | Fn | Registers the 'IceNova' ActionType code pair with the string-keyed registrar |
| `0x1419746f0` | Fn | Registers the 'IceElementalSpear' ActionType code pair with the string-keyed registrar |
| `0x141974720` | Fn | Registers the 'IceCrash_' ActionType code pair with the string-keyed registrar |
| `0x141974750` | Fn | Registers the 'HydraTurretProjectile' ActionType code pair with the string-keyed registrar |
| `0x141974780` | Fn | Registers the 'HydraTeleportShot' ActionType code pair with the string-keyed registrar |
| `0x1419747b0` | Fn | Registers the 'HydraForkArrow' ActionType code pair with the string-keyed registrar |
| `0x1419747e0` | Fn | Registers the 'HydraDoomArrow' ActionType code pair with the string-keyed registrar |
| `0x141974810` | Fn | Registers the 'HydraBarrage' ActionType code pair with the string-keyed registrar |
| `0x141974840` | Fn | Registers the 'HolyStrike' ActionType code pair with the string-keyed registrar |
| `0x141974870` | Fn | Registers the 'HolyHammers' ActionType code pair with the string-keyed registrar |
| `0x1419748a0` | Fn | Registers the 'HotdogUpheaval' ActionType code pair with the string-keyed registrar |
| `0x141974900` | Fn | Registers the 'HeraldOfTheBreach' ActionType code pair with the string-keyed registrar |
| `0x141974930` | Fn | Registers the 'HeraldOfThunder' ActionType code pair with the string-keyed registrar |
| `0x141974960` | Fn | Registers the 'HeraldOfIce' ActionType code pair with the string-keyed registrar |
| `0x141974990` | Fn | Registers the 'HeraldOfAsh' ActionType code pair with the string-keyed registrar |
| `0x1419749c0` | Fn | Registers the 'HellscapeDemonBossFissureSlam' ActionType code pair with the string-keyed registrar |
| `0x1419749f0` | Fn | Registers the 'HellscapeDemonBossBloodDrain' ActionType code pair with the string-keyed registrar |
| `0x141974a20` | Fn | Registers the 'HellfireBarrage' ActionType code pair with the string-keyed registrar |
| `0x141974a50` | Fn | Registers the 'HeartGrantShield' ActionType code pair with the string-keyed registrar |
| `0x141974ae0` | Fn | Registers the 'HarbingerWarp' ActionType code pair with the string-keyed registrar |
| `0x141974b10` | Fn | Registers the 'HarbingerSummonMonsters' ActionType code pair with the string-keyed registrar |
| `0x141974b40` | Fn | Registers the 'HarbingerAilmentArc' ActionType code pair with the string-keyed registrar |
| `0x141974b70` | Fn | Registers the 'HandfingerHammerThrow' ActionType code pair with the string-keyed registrar |
| `0x141974ba0` | Fn | Registers the 'GroundEffectSlam' ActionType code pair with the string-keyed registrar |
| `0x141974bd0` | Fn | Registers the 'GraspingOrnaments' ActionType code pair with the string-keyed registrar |
| `0x141974c00` | Fn | Registers the 'GoddessWarp' ActionType code pair with the string-keyed registrar |
| `0x141974c30` | Fn | Registers the 'GoddessBeam' ActionType code pair with the string-keyed registrar |
| `0x141974c60` | Fn | Registers the 'GladiatorSwordThrow' ActionType code pair with the string-keyed registrar |
| `0x141974c90` | Fn | Registers the 'GlacialHammer' ActionType code pair with the string-keyed registrar |
| `0x141974cc0` | Fn | Registers the 'GarukhanTornado' ActionType code pair with the string-keyed registrar |
| `0x141974cf0` | Fn | Registers the 'GarukhanComboAttack' ActionType code pair with the string-keyed registrar |
| `0x141974d20` | Fn | Registers the 'GainCharges' ActionType code pair with the string-keyed registrar |
| `0x141974d50` | Fn | Registers the 'FrostWall' ActionType code pair with the string-keyed registrar |
| `0x141dce450` | Fn | Object shape property setter: 'radius', 'width' and 'angle' write the geometry extents |
| `0x141dce570` | Fn | 'random_orientation' property setter: writes the orientation-random flag |
| `0x141dcfdc0` | Fn | Component name getter: returns the 'Locators' string |
| `0x141de8d00` | Fn | Component name getter: returns the 'Context' wide string |
| `0x141de8d10` | Fn | Component name getter: returns the 'Locals' wide string |
| `0x141e069a0` | Fn | 'disable_rotation' property setter: writes the rotation-disable flag |
| `0x141e08810` | Fn | Melee damage statset index setter: warns when 'damage_statset_index' names an invalid statset |
| `0x141e08920` | Fn | Melee damage flags setter: 'increment_damage_stage', 'defer_damage_prediction', 'update_target_direction' |
| `0x141e15bf0` | Fn | 'force_path_orientation' property setter: writes the path-orientation flag |
| `0x141e16280` | Fn | 'drop_slots' and 'max_quality' property setter: writes the drop count and quality cap |
| `0x141e16810` | Fn | 'on_open' handler-record setter: appends a 0x60-byte callback entry |
| `0x141e16880` | Fn | 'long_opening_time' and 'item_drop_delay' property setter: writes the chest timing fields |
| `0x141e199f0` | Fn | Trigger condition property setter: matches 'condition' and 'local_player' |
| `0x141e19ae0` | Fn | 'radius' property setter: writes the trigger radius |
| `0x141e1b2f0` | Fn | Light flags property setter: 'is_art_light', 'emp_immune', 'always_powered', 'ignore_line_of_sight', 'is_flare' |
| `0x141e1b4d0` | Fn | Powered-light handler setter: 'create_powered', 'on_powered', 'create_unpowered', 'on_unpowered' |
| `0x141e1b5f0` | Fn | Light radius property setter: 'light_radius' and 'maximum_light_radius_override' |
| `0x141e1c1f0` | Fn | Activation handler setter: 'create_activated', 'on_activated', 'create_deactivated', 'on_deactivated' |
| `0x141e1c650` | Fn | 'delete_on_sleep' property setter: writes the sleep-deletion flags |
| `0x141e1ed60` | Fn | Variation property setter: 'hide_variation_number' and 'prevent_manual_variation_changing' |
| `0x141e1f170` | Fn | Gamepad movement handler setter: 'on_gamepad_start_moving_object' and 'on_gamepad_stop_moving_object' |
| `0x141e25ea0` | Fn | LabyrinthTrigger component ctor: registers the 'LabyrinthTrigger' key and sets its vtable |
| `0x141e25f70` | Fn | Component name getter: returns the 'LabyrinthTrigger' string |
| `0x141e28530` | Fn | Component name getter: returns the 'Movement' string |
| `0x141e294a0` | Fn | Component name getter: returns the 'Animated' string |
| `0x141e2b440` | Fn | Brackets component accessor: resolves the 'Brackets' keyed entry and returns its 8-byte slot |
| `0x141e2f770` | Fn | Visibility handler setter: 'on_hidden' and 'on_shown' append their callback records |
| `0x141e2f820` | Fn | 'client_driven' property setter: writes the client-driven flag |
| `0x141e30a30` | Fn | Object size property setter: 'scale', 'secondary_object_size' and 'object_size' |
| `0x141e30b40` | Fn | 'rotation_lock' property setter: writes the rotation lock and marks the object rotated |
| `0x141e319b0` | Fn | Movement handler setter: 'on_initial_position_set', 'on_movement_started', 'on_movement_finished', 'on_position_set' |
| `0x141e3b740` | Fn | Trigger condition property setter: matches 'condition', 'local_player' and 'ap_owner' |
| `0x141e3b860` | Fn | Trigger flags property setter: 'multi_trigger', 'once_per_player' and 'trigger_all' |
| `0x141e3c510` | Fn | Sector environment property setter: validates 'height' and 'env_margin' and writes the sector extents |
