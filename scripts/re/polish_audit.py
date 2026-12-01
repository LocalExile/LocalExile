#!/usr/bin/env python3
"""
Deterministic 3.29.3d Retail-Polish Parity Audit Script for LocalExile.

Measures and regenerates:
  1. 121-table data/client.db polish coverage matrix (100% classified with
     Client/Game.exe 3.29.3d VA proofs; asserts 0 unclassified tables).
  2. S->C presentation / audio / VFX / animation / transition / UI-refresh
     opcode census (live-parsed from Client/Game.exe when present, plus live
     call-site counts across all 36 Modules/Core modules + src/GameServer.Gateway).
  3. Automated sibling-defect pattern scanners for:
       - Class 1: Missing audio/VFX feedback (PlaySoundEffect 0x01c9, ItemUsed 0x0263,
                  AwardDisplay 0x01d5, ClientStringNotice 0x02cc, MiscObjectSpawn 0x01ca)
       - Class 2: Stale open-dialogue refresh anti-pattern (InstanceNpcs.Talk(player.TalkingTo))
       - Class 3: Hard-cut transitions (ChangeArea TransitionType=0, FadeMove 0x00cb,
                  FreezeActions 0x00bb, ActionLockout 0x00bc, raw InstanceEnvironments.Data
                  clobbers bypassing AreaEnvironments)

Stdlib only. Read-only on repository code and databases.

Usage:
  python3 scripts/re/polish_audit.py
  python3 scripts/re/polish_audit.py --markdown /tmp/polish_report.md
  python3 scripts/re/polish_audit.py --json /tmp/polish_report.json
  python3 scripts/re/polish_audit.py --fail-on-unclassified
"""

import os
import sys

# scripts/re/dis.py shadows stdlib `dis`; remove script dir from sys.path before stdlib imports.
_SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))
sys.path = [p for p in sys.path if os.path.abspath(p or ".") != _SCRIPT_DIR]

import argparse
import collections
import json
import re
import sqlite3
import struct
from typing import Any

REPO = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
CLIENT_DB = os.path.join(REPO, "data", "client.db")
CLIENT_EXE = os.path.join(REPO, "Client", "Game.exe")
PROTOCOL_DIR = os.path.join(REPO, "src", "GameServer.Core", "Protocol", "Instance")
GATEWAY_DIR = os.path.join(REPO, "src", "GameServer.Gateway")
MODULES_CORE_DIR = os.path.join(REPO, "Modules", "Core")

POLISH_TABLE_KEYWORDS = (
    "Sound", "Audio", "Effect", "Transition", "Anim", "Dialogue",
    "Talk", "Music", "Environment", "Fade", "Video", "Visual",
)

# ---------------------------------------------------------------------------
# Binary-verified 3.29.3d classification of all 121 client.db polish tables.
# Format: table_name -> (bucket, client_va_or_proof, summary)
# Buckets:
#   CLIENT-AUTONOMOUS
#   SERVER-DRIVEN: IMPLEMENTED
#   SERVER-DRIVEN: PARTIAL
#   SERVER-DRIVEN: MISSING
#   CLIENT-UNPROVABLE / SERVER-ONLY-TRIGGER
#   LEGACY / UNUSED-IN-3.29
# ---------------------------------------------------------------------------
TABLE_CLASSIFICATION: dict[str, tuple[str, str, str]] = {
    # --- CLIENT-AUTONOMOUS (64) ---
    "AfflictionRewardTypeVisuals": ("CLIENT-AUTONOMOUS", "0x140361700", "Delirium reward UI icon lookup"),
    "AnimateWeaponUniques": ("CLIENT-AUTONOMOUS", "0x141aff8e0", "Client minion model lookup for unique Animate Weapon"),
    "AnimatedGuardianInventories": ("CLIENT-AUTONOMOUS", "0x14071c640", "Animated Guardian gear-slot UI layout"),
    "AnimatedObjectFlags": ("CLIENT-AUTONOMOUS", "0x141dab410", ".ao Metadata/AnimatedObjectRegister parser flags"),
    "AreaTransitionAnimationTypes": ("CLIENT-AUTONOMOUS", "0x142358900", "FK of AreaTransitionInfo (Entry/Exit)"),
    "AreaTransitionAnimations": ("CLIENT-AUTONOMOUS", "0x142358900", "FK of AreaTransitionInfo (Act 5 Slave Pens transition)"),
    "AreaTransitionInfo": ("CLIENT-AUTONOMOUS", "0x14133f390", "1 row: Act 5 Slave Pens -> Overseer's Tower class climb"),
    "BuffVisualOrbArt": ("CLIENT-AUTONOMOUS", "0x14164b7f0", "Client orbiting charge/buff sphere art"),
    "BuffVisualOrbTypes": ("CLIENT-AUTONOMOUS", "0x14164b7f0", "Orb trajectory/type config for BuffVisualOrbs"),
    "BuffVisualOrbs": ("CLIENT-AUTONOMOUS", "0x1422f8620", "Rendered locally from active BuffVisuals"),
    "BuffVisualSetEntries": ("CLIENT-AUTONOMOUS", "0x1415a88b0", "Client staged buff visual sets from active buffs"),
    "CharacterTextAudio": ("CLIENT-AUTONOMOUS", "0x1422cbd10", "FK of CharacterAudioEvents; CharacterAudioController plays locally"),
    "CurrencyUseEffects": ("CLIENT-AUTONOMOUS", "0x1402df2d0", "Plays .bk2 video overlay locally on currency use"),
    "DamageEffectVariations": ("CLIENT-AUTONOMOUS", "0x1415fd1d0", "Selects particle/mesh hit FX variation on damage"),
    "DamageHitEffects": ("CLIENT-AUTONOMOUS", "0x1415a9800", "Selects hit effect pack by damage type/flags"),
    "DamageWhenHitEffects": ("CLIENT-AUTONOMOUS", "0x141602cd0", "Plays defender on-hit effect pack from equipped armour"),
    "DropEffects": ("CLIENT-AUTONOMOUS", "0x140cbc990", "Client item-filter beam colors (redItemFilter.ao etc.)"),
    "EffectDrivenSkill": ("CLIENT-AUTONOMOUS", "0x141a54850", "Client skill execution m_Effects/m_HitEffects driver"),
    "EffectivenessCostConstants": ("CLIENT-AUTONOMOUS", "0x1423201e0", "FK of GrantedEffectStatSetsPerLevel (tooltip/cost)"),
    "EnvironmentTransitions": ("CLIENT-AUTONOMOUS", "0x141655fb0", "Spatial environment blending between tile markers"),
    "FootstepAudio": ("CLIENT-AUTONOMOUS", "0x14118e220", "Animation-driven footstep SoundEvents by terrain surface"),
    "GenericLeagueRewardTypeVisuals": ("CLIENT-AUTONOMOUS", "0x1403875b0", "Reward chest/map-icon UI visuals"),
    "HideoutCraftingBenchInterfaceVisuals": ("CLIENT-AUTONOMOUS", "0x140c45a00", "Crafting Bench UI chrome by doodad"),
    "HudEnergyShieldVisuals": ("CLIENT-AUTONOMOUS", "0x140240f90", "ES HUD orb art selected via HudVisualsFromStat"),
    "HudLifeVisuals": ("CLIENT-AUTONOMOUS", "0x141586540", "Life HUD orb art selected via HudVisualsFromStat"),
    "HudManaVisuals": ("CLIENT-AUTONOMOUS", "0x141586840", "Mana HUD orb art selected via HudVisualsFromStat"),
    "HudVisualsFromStat": ("CLIENT-AUTONOMOUS", "0x14158a8e0", "Maps player stats to Life/Mana/ES orb visuals"),
    "ImpactSoundData": ("CLIENT-AUTONOMOUS", "0x1415a9170", "Melee/projectile impact sound bank"),
    "ItemClassVisualReplacement": ("CLIENT-AUTONOMOUS", "0x141d6bc10", "3D mesh override by item class & rig"),
    "ItemVisualHeldBodyModel": ("CLIENT-AUTONOMOUS", "0x141663700", "L_Weapon/R_Weapon held body model lookup"),
    "ItemVisualHeldModelOverrideByItemAffiliatedAttributes": ("CLIENT-AUTONOMOUS", "0x141663700", ".fmt held-model override by item attributes"),
    "ItemVisualReplacement": ("CLIENT-AUTONOMOUS", "0x141d6bc10", "Per-class 3D item visual replacement table"),
    "ItemVisualShaderEffect": ("CLIENT-AUTONOMOUS", "0x14227de10", "FK of ItemVisualIdentity (render shader effect)"),
    "ItemisedVisualEffectExclusiveTypes": ("CLIENT-AUTONOMOUS", "0x1422f9e90", "FK of ItemisedVisualEffect (MTX slot exclusivity)"),
    "LevelUpSoundEffect": ("CLIENT-AUTONOMOUS", "0x1416004b0", "Plays level-up SoundEvents on player level change"),
    "MicrotransactionLevelUpEffects": ("CLIENT-AUTONOMOUS", "0x141600bc0", "Plays equipped level-up MTX FX on level change"),
    "MicrotransactionObjectEffects": ("CLIENT-AUTONOMOUS", "0x1422537c0", "FK of MicrotransactionOnKillEffects/Counters"),
    "MicrotransactionOnKillEffects": ("CLIENT-AUTONOMOUS", "0x1415e18c0", "Plays equipped on-kill MTX FX on monster death"),
    "MicrotransactionOnOpenChestEffects": ("CLIENT-AUTONOMOUS", "0x141e17620", "Plays equipped chest-open MTX animation on open"),
    "MicrotransactionPeriodicCharacterEffectVariations": ("CLIENT-AUTONOMOUS", "0x141e562d0", "Periodic character MTX FX driven by stats"),
    "MicrotransactionReviveEffects": ("CLIENT-AUTONOMOUS", "0x14225a1f0", "FK of Pet; revive MTX FX from equipped pet"),
    "MiscEffectPacks": ("CLIENT-AUTONOMOUS", "0x141431dd0", "Client EPK/particle resolver (173 callers)"),
    "MiscEffectPacksArtVariations": ("CLIENT-AUTONOMOUS", "0x141e57380", "Client MTX art variations for MiscEffectPacks"),
    "MissionTransitionTiles": ("CLIENT-AUTONOMOUS", "0x142044a40", "Deterministic client levelgen subgraph tile matcher"),
    "MonsterConditionalEffectPacks": ("CLIENT-AUTONOMOUS", "0x142290400", "FK of MonsterVarieties (conditional blood/death EPKs)"),
    "MusicCategories": ("CLIENT-AUTONOMOUS", "0x140bb7650", "Hideout Music Player UI category list"),
    "NPCDialogueStyles": ("CLIENT-AUTONOMOUS", "0x14072caa0", "NPCDialogueWindow visual style chrome"),
    "NPCTalkConsoleQuickActions": ("CLIENT-AUTONOMOUS", "0x142392280", "FK of NPCTalk (gamepad quick-action buttons)"),
    "NPCVendorDialogueConditions": ("CLIENT-AUTONOMOUS", "0x142259690", "FK of NPCVendorDialogue (client condition evaluator)"),
    "PassiveSkillTreeNodeSounds": ("CLIENT-AUTONOMOUS", "0x1422bf6c0", "FK of AlternatePassiveSkills (click sound)"),
    "ShrineSounds": ("CLIENT-AUTONOMOUS", "Shrine bit7", "Client Shrine component plays locally when bit 7 flips 0->1"),
    "SkillGemLevelUpEffects": ("CLIENT-AUTONOMOUS", "0x141600ec0", "Plays SkillGemLevelUp FX on gem level-up"),
    "SkillSurgeEffects": ("CLIENT-AUTONOMOUS", "0x141944680", "Renders skill surge FX from active skill/stats"),
    "SkillWeaponEffects": ("CLIENT-AUTONOMOUS", "0x1423d7d70", "FK of BuffVisuals (attaches weapon glow FX)"),
    "StatVisuals": ("CLIENT-AUTONOMOUS", "0x1415ff950", "Attaches EPK/SoundEvents locally when player stat is active"),
    "SurgeEffects": ("CLIENT-AUTONOMOUS", "0x142331310", "FK of SurgeTypes (renders surge particles)"),
    "TalkingPetAudioEvents": ("CLIENT-AUTONOMOUS", "0x1400f3d60", "Fires talking-pet audio locally on gameplay events"),
    "TalkingPetNPCAudio": ("CLIENT-AUTONOMOUS", "0x14010e410", "InGameAudioManager TalkingPetAudio queue"),
    "TalkingPets": ("CLIENT-AUTONOMOUS", "0x14010f790", "Maps equipped Pet MTX to TalkingPetAudioEvents"),
    "TieredMicrotransactionsVisuals": ("CLIENT-AUTONOMOUS", "0x140924180", "MTX wardrobe/shop tiered preview visuals"),
    "TriggeredAudioEventVolumeOverrides": ("CLIENT-AUTONOMOUS", "0x142968770", "ClientAnimationController audio volume scaling"),
    "UITalkText": ("CLIENT-AUTONOMOUS", "0x1405511d0", "Client UI-panel greeting voice lines on panel open"),
    "VillageAssignWorkerTextAudio": ("CLIENT-AUTONOMOUS", "0x1416275a0", "Settlers/Kingsmarch worker-assignment UI voice playback"),
    "WeaponImpactSoundData": ("CLIENT-AUTONOMOUS", "0x1415a9020", "Weapon-class impact sound bank on weapon hit"),

    # --- SERVER-DRIVEN: IMPLEMENTED (31) ---
    "Animation": ("SERVER-DRIVEN: IMPLEMENTED", "0x01b2/0x01d1", "ActorAnimation / AnimationUpdate clip rows"),
    "BuffVisuals": ("SERVER-DRIVEN: IMPLEMENTED", "0x01c1/0x01c2", "AddBuff / RemoveBuff visual rows"),
    "BuffVisualsArtVariations": ("SERVER-DRIVEN: IMPLEMENTED", "0x01c1", "MTX buff art variation rows"),
    "CharacterAudioEvents": ("SERVER-DRIVEN: IMPLEMENTED", "0x02bc/0x14010bd30", "QuestFlags diff triggers CharacterAudioController"),
    "CharacterEventTextAudio": ("SERVER-DRIVEN: IMPLEMENTED", "CharacterAudioCatalog", "Voice-line lookup for character audio events"),
    "ChestEffects": ("SERVER-DRIVEN: IMPLEMENTED", "MapStrongboxes", "Strongbox chest mod visual/effect rows"),
    "DamageParticleEffects": ("SERVER-DRIVEN: IMPLEMENTED", "0x01af", "Combat.cs encodes hit-size variation in ActionHit bits 3..4"),
    "DeepwaterCraftingDialogueByClass": ("SERVER-DRIVEN: IMPLEMENTED", "0x01c7", "DeepwaterSpeech.Hub.cs class-specific crafting lines"),
    "GemEffects": ("SERVER-DRIVEN: IMPLEMENTED", "Items/Skills", "Skill gem granted effect definitions"),
    "GrantedEffectQualityStats": ("SERVER-DRIVEN: IMPLEMENTED", "SkillCatalog", "Skill gem quality stat scaling"),
    "GrantedEffectStatSets": ("SERVER-DRIVEN: IMPLEMENTED", "Skills/Monsters", "Skill stat sets"),
    "GrantedEffectStatSetsPerLevel": ("SERVER-DRIVEN: IMPLEMENTED", "Skills/Monsters", "Per-level skill stat sets"),
    "GrantedEffects": ("SERVER-DRIVEN: IMPLEMENTED", "Skills/Combat", "Active/support granted effects"),
    "GrantedEffectsPerLevel": ("SERVER-DRIVEN: IMPLEMENTED", "Skills/BossKits", "Per-level granted effects"),
    "GroundEffectTypes": ("SERVER-DRIVEN: IMPLEMENTED", "GroundEffects", "Ground effect type definitions"),
    "GroundEffects": ("SERVER-DRIVEN: IMPLEMENTED", "GroundEffects", "Ground effect entity definitions"),
    "ItemVisualEffect": ("SERVER-DRIVEN: IMPLEMENTED", "Microtransactions", "MTX item visual effect rows"),
    "ItemVisualIdentity": ("SERVER-DRIVEN: IMPLEMENTED", "InstanceItems", "Base/unique item 2D/3D visual identity"),
    "ItemisedVisualEffect": ("SERVER-DRIVEN: IMPLEMENTED", "Microtransactions", "MTX itemised visual effect rows"),
    "LabyrinthSecretEffects": ("SERVER-DRIVEN: IMPLEMENTED", "Izaro*", "Labyrinth Izaro mechanic effects"),
    "LegionRewardTypeVisuals": ("SERVER-DRIVEN: IMPLEMENTED", "Legion*", "Legion reward icon visuals"),
    "MercenaryBuildVisualOverrides": ("SERVER-DRIVEN: IMPLEMENTED", "MercenaryGear", "Mercenary gear visual overrides"),
    "MicrotransactionSkillGemEffectSlotTypes": ("SERVER-DRIVEN: IMPLEMENTED", "InstanceMicrotransactions", "MTX skill gem effect slots"),
    "MiscAnimated": ("SERVER-DRIVEN: IMPLEMENTED", "0x02bb", "MiscAnimated world VFX entities"),
    "MiscAnimatedArtVariations": ("SERVER-DRIVEN: IMPLEMENTED", "Microtransactions", "MTX MiscAnimated art variations"),
    "ModEffectStats": ("SERVER-DRIVEN: IMPLEMENTED", "CatalystQuality", "Catalyst mod-effect stat scaling"),
    "NPCTalk": ("SERVER-DRIVEN: IMPLEMENTED", "0x0084/0x008c", "NPC dialogue options and scripts"),
    "NPCTalkCategory": ("SERVER-DRIVEN: IMPLEMENTED", "NpcCatalog", "NPC dialogue menu categories"),
    "PassiveSkillMasteryEffects": ("SERVER-DRIVEN: IMPLEMENTED", "PassiveTree", "Passive mastery effects"),
    "RelicItemEffectVariations": ("SERVER-DRIVEN: IMPLEMENTED", "VoidbornReliquary", "Foil item visual byte 1..6"),
    "ShrineVisualArtVariations": ("SERVER-DRIVEN: IMPLEMENTED", "ShrineCatalog", "Shrine visual art variations"),

    # --- SERVER-DRIVEN: PARTIAL (4) ---
    "Environments": ("SERVER-DRIVEN: PARTIAL", "0x00df (0x1421551b1)", "Only 4/36 modules send 0x00df; missing 32 modules & boss/Deepwater/Act2 envs"),
    "Music": ("SERVER-DRIVEN: PARTIAL", "HideoutEditing", "Hideout music player only; no dynamic boss/encounter music swaps"),
    "NPCAudio": ("SERVER-DRIVEN: PARTIAL", "0x01c7", "Only Deepwater reads NPCAudio; ~240 town/vendor/encounter rows unused"),
    "NPCTextAudio": ("SERVER-DRIVEN: PARTIAL", "0x01c7 (0x14218e0ad)", "108 call sites; large gaps in campaign/Delirium/Betrayal/Heist/0x01c8 banter"),

    # --- SERVER-DRIVEN: MISSING (5 remaining; 6 wired in retail-polish-parity!) ---
    "AfflictionStartDialogue": ("SERVER-DRIVEN: IMPLEMENTED", "0x01c7", "Delirium mirror-start Strange Voice lines wired in AfflictionRuleset/DeliriumMirrorEncounter"),
    "BetrayalDialogue": ("SERVER-DRIVEN: IMPLEMENTED", "0x1415a8d10 / 0x01c7", "Syndicate start/reinforcement/defeat/interrogation dialogue wired in BetrayalTables/BetrayalEncounter"),
    "DialogueEvent": ("SERVER-DRIVEN: MISSING", "0x141eb31a0 / 0x01c8", "FK of NPCConversations (builder 0x01c8 implemented; multi-NPC scripted conversations pending)"),
    "DivinationWindowVisuals": ("SERVER-DRIVEN: IMPLEMENTED", "0x140bb1970 / 0x007b", "Resolved via NPCDivinationWindowVisuals in DivinationFeature"),
    "HeistNPCDialogue": ("SERVER-DRIVEN: MISSING", "0x1415a8450 / 0x01c8", "Heist rogue dialogue events pending Heist missions"),
    "NPCDivinationWindowVisuals": ("SERVER-DRIVEN: IMPLEMENTED", "0x007b", "Hideout MTX well NPCs 777/778 mapped to DivinationWindowVisuals in DivinationFeature"),
    "NPCVendorDialogue": ("SERVER-DRIVEN: MISSING", "0x1416654c0 / 0x02af", "Vendor greeting/ProximityTrigger lines (builder 0x02af implemented; proximity trigger pending)"),
    "SanctumPersistentEffectCategories": ("SERVER-DRIVEN: MISSING", "0x140628230", "Sanctum Boon/Affliction HUD categories (module not in Core)"),
    "SanctumPersistentEffects": ("SERVER-DRIVEN: MISSING", "0x14062c2f0", "Sanctum Boons/Afflictions (module not in Core)"),
    "TradeWindowVisuals": ("SERVER-DRIVEN: IMPLEMENTED", "0x00b8", "Resolved default / Krampus visuals row passed to InstanceNpcs.TradeOpen in VendorsFeature"),
    "UltimatumTrialMasterAudio": ("SERVER-DRIVEN: IMPLEMENTED", "0x01c7", "All 30 Trialmaster approach/victory/defeat + round-start voice lines wired in UltimatumTables/UltimatumModule"),

    # --- CLIENT-UNPROVABLE / SERVER-ONLY-TRIGGER (6) ---
    "SoundEffects": ("CLIENT-UNPROVABLE / SERVER-ONLY-TRIGGER", "0x142152628 (0x01c9)", "Generic PlaySoundEffect 0x01c9; 864 rows, only 2 called (BreachFortress); retail server triggers unprovable statically"),
    "ItemClassPickupEffect": ("CLIENT-UNPROVABLE / SERVER-ONLY-TRIGGER", "0x01ca (server-only)", "0 Game.exe refs; server-only MTX pickup-effect mapping"),
    "ItemPickupEffect": ("CLIENT-UNPROVABLE / SERVER-ONLY-TRIGGER", "0x01ca (server-only)", "0 Game.exe refs; server-only MTX item-pickup effect mapping"),
    "MicrotransactionAfkEffects": ("CLIENT-UNPROVABLE / SERVER-ONLY-TRIGGER", "server-only", "0 Game.exe refs; server-only AFK timeout -> effect mapping"),
    "PortalAudio": ("CLIENT-UNPROVABLE / SERVER-ONLY-TRIGGER", "0x01c7 (server-only)", "0 Game.exe refs; server-only talking-portal audio mapping"),
    "PortalAudioEvents": ("CLIENT-UNPROVABLE / SERVER-ONLY-TRIGGER", "server-only", "0 Game.exe refs; FK enum for PortalAudio"),

    # --- LEGACY / UNUSED-IN-3.29 (5) ---
    "AncestralTrialDialogue": ("LEGACY / UNUSED-IN-3.29", "0x141748520", "Trial of the Ancestors (3.22 past league, inactive in 3.29)"),
    "AncestralTrialDialogueEvents": ("LEGACY / UNUSED-IN-3.29", "0x141748520", "Trial of the Ancestors (3.22 past league, inactive in 3.29)"),
    "ArchnemesisModVisuals": ("LEGACY / UNUSED-IN-3.29", "0x14221db40", "Archnemesis (3.17 league, retired in 3.20)"),
    "GlobalAudioConfig": ("LEGACY / UNUSED-IN-3.29", "0 Game.exe refs", "All 8 rows zeroed; obsolete FMOD config table"),
    "SynthesisFragmentDialogue": ("LEGACY / UNUSED-IN-3.29", "0 Game.exe refs", "Synthesis (3.6 Memory Fragment Cavas dialogue, retired)"),
}

# ---------------------------------------------------------------------------
# Tracked S->C presentation / audio / VFX / animation / transition / UI-refresh
# opcodes (implemented + unimplemented in LocalExile).
# Format: (opcode, group, client_va, implemented_in_repo, symbol_regex_or_None, description)
# ---------------------------------------------------------------------------
TRACKED_S2C_OPCODES: list[tuple[int, str, str, bool, str | None, str]] = [
    # Implemented (under-used & active)
    (0x000d, "Instance", "0x1421573e4", True, r"\bInstanceChat\.MessageBox\b", "Modal MessageBox dialog"),
    (0x0017, "Instance", "0x142151996", True, r"\bInstanceChat\.ChatLine\b", "Chat line / system text"),
    (0x0018, "Instance", "0x142151abb", True, r"\bInstanceProtocol\.GameMessage\b", "BackendErrorId game message toast"),
    (0x0019, "Instance", "0x14215205a", True, r"\bInstanceChat\.ServerBroadcast\b", "Server broadcast banner"),
    (0x001e, "Instance", "0x1421514af", True, r"\bInstanceRulesets\.Event\b|\bRulesetEventId\b", "Ruleset visual/encounter event"),
    (0x0055, "Instance", "0x1421521a0", True, r"\bInstanceProtocol\.DeathScreen\b", "Death screen UI overlay"),
    (0x007b, "Instance", "0x142150ca5", True, r"\bInstanceWaypoints\.OpenUi\b", "Open UI panel"),
    (0x0084, "World",    "0x14218e573", True, r"\bInstanceNpcs\.Talk\b", "NPC dialogue open/close"),
    (0x0087, "Instance", "0x14215373d", True, r"\bInstanceNpcs\.OpenQuestReward\b", "NPC quest reward window"),
    (0x008c, "Instance", "0x14215376c", True, r"\bInstanceNpcs\.Dialogue\b", "NPC dialogue lines + choices"),
    (0x008e, "Instance", "0x1421538e5", True, r"\bInstanceAsyncTrade\.EncodeTargetHighlight\b", "Async trade target highlight"),
    (0x008f, "Instance", "0x1421535e9", True, r"\bInstanceMapDevice\.Portals\b|\bInstanceHideouts\.Portals\b", "Map Device portals open/close VFX"),
    (0x00bb, "Instance", "0x142154994", True, r"\bInstanceProtocol\.FreezeActions\b", "Freeze player actions during transition"),
    (0x00bc, "Instance", "0x1421549c2", True, r"\bInstanceProtocol\.ActionLockout\b", "Action lockout during transition"),
    (0x00cb, "Instance", "0x142154e4b", True, r"\bInstanceProtocol\.FadeMove\b", "Screen fade + camera/player move"),
    (0x00df, "Instance", "0x1421551b1", True, r"\bInstanceEnvironments\.Data\b", "Environment/lighting/fog override"),
    (0x015f, "Instance", "0x142156b70", True, r"\bInstanceTimers\.NonQuestTrackerRecord\b", "Non-quest HUD tracker record"),
    (0x0162, "Instance", "0x142156bfa", True, r"\bInstanceTimers\.CountdownTimer\b", "HUD countdown timer"),
    (0x0163, "Instance", "0x142156ba8", True, r"\bInstanceTimers\.MissionTimer\b", "HUD mission timer"),
    (0x0164, "Instance", "0x142156c87", True, r"\bInstanceHeist\.HudGauge\b|\bInstanceHeist\.AlertLevel\b", "HUD alert gauge"),
    (0x0174, "Instance", "0x1421550c5", True, r"\bInstanceItems\.ItemUseResult\b", "Item use result FX/audio trigger"),
    (0x01b0, "World",    "0x14219bc1a", True, r"\bInstanceProtocol\.ActionResultFlag\b", "Actor action hit result flag"),
    (0x01b2, "World",    "0x141e5d7b5", True, r"\bInstanceProtocol\.AnimationUpdate\b", "Animated clip/time/speed update"),
    (0x01c7, "World",    "0x14218e0ad", True, r"\bInstanceNpcs\.TextAudio\b", "NPC voice line + subtitle"),
    (0x01c9, "Instance", "0x142152628", True, r"\bInstanceProtocol\.PlaySoundEffect\b", "Play SoundEffects.dat (2D/3D)"),
    (0x01ca, "Instance", "0x1421527eb", True, r"\bInstanceEntities\.MiscObjectSpawn\b", "Spawn MiscAnimated/MiscEffectPack VFX"),
    (0x01d1, "World",    "0x14219b333", True, r"\bInstanceProtocol\.ActorAnimation\b", "Actor play Animation.dat"),
    (0x01d5, "Instance", "0x142157206", True, r"\bInstanceProtocol\.AwardDisplay\b", "AwardDisplay toast banner"),
    (0x01d6, "Instance", "0x142157278", True, r"\bInstanceProtocol\.CraftAward\b", "CraftAward toast banner"),
    (0x0263, "Instance", "0x14215a26b", True, r"\bInstanceItems\.ItemUsed\b", "ItemUsed audio / flask drink trigger"),
    (0x0278, "Instance", "0x14215a675", True, r"\bInstanceEntities\.WorldPopupIcon\b", "World popup floating icon"),
    (0x0285, "World",    "0x14218eeb6", True, r"\bInstanceEntities\.CallFunction\b", "Entity Functions scripted visual trigger"),
    (0x02cc, "Instance", "0x14215af5b", True, r"\bInstanceProtocol\.ClientStringNotice\b", "ClientStrings banner/notice toast"),
    (0x02d9, "Instance", "0x142156f4e", True, r"\bInstanceEntities\.EntityVariantDelta\b", "Entity visual variant delta"),
    # Unimplemented in LocalExile (verified in Client/Game.exe 3.29.3d)
    (0x00a4, "Instance", "0x142152c5d", False, None, "HUD Notification toast (Notifications.dat)"),
    (0x011c, "Instance", "0x1421556c7", False, None, "PvP challenge notification (Notifications.dat)"),
    (0x011f, "Instance", "0x142155723", False, None, "PvP announcer countdown audio/banner"),
    (0x015b, "Instance", "0x142156b2c", True, r"\bInstanceProtocol\.MapOverlayNotice\b", "Map Overlay / area stats notice"),
    (0x015c, "Instance", "0x142156b54", True, r"\bInstanceDivination\.TurnInEffect\b", "Divination turn-in UI reveal/animation"),
    (0x0166, "Instance", "0x142156ee8", True, r"\bInstanceRulesets\.RitualHudStatus\b", "Ritual HUD tribute/completed counter"),
    (0x0175, "Instance", "0x1421550ea", True, r"\bInstanceVillage\.RunesmithCraftCue\b", "Runesmith craft audio/voice cue"),
    (0x0188, "Instance", "0x142156fb5", False, None, "Social HUD notification (Notifications.dat)"),
    (0x018c, "Instance", "0x14215702c", False, None, "System dismissible notification popup"),
    (0x019c, "Instance", "0x142157049", False, None, "World Panel / quest map refresh"),
    (0x019d, "Instance", "0x142157066", True, r"\bInstanceProtocol\.AreaStats\b", "Dynamic Area / Map Overlay mod list refresh"),
    (0x019e, "Instance", "0x142157110", True, r"\bInstanceProtocol\.AreaStatUpdate\b", "Dynamic Area primary stat update"),
    (0x019f, "Instance", "0x14215715b", True, r"\bInstanceProtocol\.AreaSecondaryStatUpdate\b", "Dynamic Area secondary stat update"),
    (0x01b5, "World",    "0x14219bc30", False, None, "Actor skill/cooldown UI state refresh"),
    (0x01b8, "World",    "0x141e3401e", False, None, "Positioned instant relocate + facing/scale"),
    (0x01bb, "World",    "0x141e341dd", False, None, "Positioned cancel glide / stop motion"),
    (0x01bc, "World",    "0x141e34207", False, None, "Positioned target/orbit position update"),
    (0x01bf, "World",    "0x141e34338", False, None, "Positioned flags/knockback state"),
    (0x01c0, "World",    "0x141e34359", False, None, "Positioned facing/flags update"),
    (0x01c3, "World",    "0x14218ec30", False, None, "Movement component dash/glide"),
    (0x01c4, "World",    "0x14218ec30", False, None, "Movement component glide stop"),
    (0x01c5, "World",    "0x14218ec30", False, None, "Movement component velocity/path update"),
    (0x01c8, "World",    "0x14218df09", True, r"\bInstanceNpcs\.Conversation\b", "NPCConversations multi-NPC scripted dialogue"),
    (0x01cc, "Instance", "0x1421571e5", False, None, "Atlas / Memory Line UI refresh"),
    (0x01cd, "World",    "0x14218ee40", False, None, "Monolith component crack/release visual update"),
    (0x01cf, "World",    "0x14219b4d2", False, None, "Actor triggered action with animation event"),
    (0x01d0, "World",    "0x14219b7c7", False, None, "Actor clone detached action VFX"),
    (0x01d2, "World",    "0x14219b352", False, None, "Actor instant/triggered action variant"),
    (0x01f0, "World",    "0x14219bd22", False, None, "Actor player visual/state notification"),
    (0x0220, "Instance", "0x142158f3a", False, None, "Bestiary Altar crafting visual refresh"),
    (0x0225, "Instance", "0x1421591b6", True, r"\bInstanceItems\.CurrencyUseEffect\b", "CurrencyUseEffects.dat sound and .bk2 overlay"),
    (0x0261, "World",    "0x14219ad7c", False, None, "Actor targeted skill/effect update"),
    (0x026c, "Instance", "0x14215a4e1", False, None, "AchievementSetRewards reward notification"),
    (0x026f, "World",    "0x141e5d687", True, r"\bInstanceProtocol\.AnimatedSwapRow\b", "Animated runtime model/AO swap by hash"),
    (0x0270, "World",    "0x141e5d4b7", True, r"\bInstanceProtocol\.AnimatedSwapPath\b", "Animated runtime .ao path swap"),
    (0x0271, "World",    "0x141e5d492", True, r"\bInstanceProtocol\.AnimatedSpeed\b", "Animated speed / blend scale"),
    (0x0286, "Instance", "0x14215a719", False, None, "Kill tracker banner toast"),
    (0x0287, "Instance", "0x14215a743", False, None, "Ornate banner toast"),
    (0x02a9, "Instance", "0x14215afde", False, None, "Transitionable / encounter instruction banner"),
    (0x02af, "Instance", "0x14215b0b3", True, r"\bInstanceNpcs\.VendorDialogueState\b", "NPCVendorDialogue / ProximityTrigger refresh"),
    (0x02d2, "Instance", "0x1421546e6", False, None, "Breach/Brequel juice bar HUD refresh"),
    (0x02d8, "Instance", "0x142154709", True, r"\bInstanceProtocol\.CompletionNotification\b", "CompletionNotification toast/banner"),
]


def iter_cs_files(*roots: str) -> list[tuple[str, str]]:
    """Return list of (relpath, content) for all .cs files excluding obj/bin."""
    out: list[tuple[str, str]] = []
    for root in roots:
        if not os.path.isdir(root):
            continue
        for dp, dns, fns in os.walk(root):
            dns[:] = [d for d in sorted(dns) if d not in ("obj", "bin", ".git")]
            for fn in sorted(fns):
                if fn.endswith(".cs"):
                    full = os.path.join(dp, fn)
                    rel = os.path.relpath(full, REPO).replace("\\", "/")
                    with open(full, "r", encoding="utf-8", errors="ignore") as f:
                        out.append((rel, f.read()))
    return out


def strip_cs_comments(src: str) -> str:
    """Remove // and /* */ comments while preserving line count."""
    def _blank(m: re.Match[str]) -> str:
        s = m.group(0)
        return "\n" * s.count("\n")
    return re.sub(r"//[^\n]*|/\*.*?\*/", _blank, src, flags=re.DOTALL)


def unit_of(relpath: str) -> str:
    """Map a C# relative path to one of the 36 Modules/Core modules or Gateway/Core."""
    parts = relpath.split("/")
    if parts[0] == "Modules" and len(parts) >= 4 and parts[1] == "Core":
        if parts[2] in ("Game", "Ruthless"):
            return f"Modules/Core/{parts[2]}"
        return f"Modules/Core/{parts[2]}/{parts[3]}"
    if parts[0] == "src" and len(parts) >= 2:
        return f"src/{parts[1]}"
    return parts[0]


def parse_pe_sections(exe_path: str) -> tuple[int, list[tuple[str, int, int, int, int]]] | None:
    """Return (image_base, [(name, va, vsize, roff, rsize), ...]) for a PE64 binary."""
    if not os.path.isfile(exe_path):
        return None
    with open(exe_path, "rb") as f:
        hdr = f.read(0x1000)
    if hdr[:2] != b"MZ":
        return None
    pe_off = struct.unpack_from("<I", hdr, 0x3C)[0]
    if hdr[pe_off:pe_off + 4] != b"PE\x00\x00":
        return None
    num_sec = struct.unpack_from("<H", hdr, pe_off + 6)[0]
    opt_sz = struct.unpack_from("<H", hdr, pe_off + 20)[0]
    image_base = struct.unpack_from("<Q", hdr, pe_off + 24 + 24)[0]
    sec_off = pe_off + 24 + opt_sz
    sections = []
    for i in range(num_sec):
        s = sec_off + i * 40
        name = hdr[s:s + 8].rstrip(b"\x00").decode("ascii", "ignore")
        vsize, va, rsize, roff = struct.unpack_from("<IIII", hdr, s + 8)
        sections.append((name, image_base + va, vsize, roff, rsize))
    return image_base, sections


def scan_client_exe_tables(exe_path: str, table_names: list[str]) -> dict[str, bool]:
    """Check whether UTF-16LE 'Data/<TableName>.dat' exists in Client/Game.exe .rdata."""
    parsed = parse_pe_sections(exe_path)
    if parsed is None:
        return {}
    _, sections = parsed
    rdata = next((s for s in sections if s[0] == ".rdata"), None)
    if rdata is None:
        return {}
    with open(exe_path, "rb") as f:
        f.seek(rdata[3])
        buf = f.read(rdata[4])
    return {name: f"Data/{name}.dat".encode("utf-16le") in buf for name in table_names}


def scan_client_exe_dispatchers(exe_path: str) -> dict[str, Any] | None:
    """Parse 3.29.3d PE sections and read the Instance S->C dispatcher switch table."""
    parsed = parse_pe_sections(exe_path)
    if parsed is None:
        return None
    image_base, sections = parsed

    def va_to_off(va: int) -> int | None:
        for _, sva, svsize, sroff, srsize in sections:
            if sva <= va < sva + max(svsize, srsize):
                return sroff + (va - sva)
        return None

    # Instance dispatcher switch byte table at 0x14215b764 (0x2ef entries, indexed by id - 0x0d)
    tbl_off = va_to_off(0x14215b764)
    if tbl_off is None:
        return None
    with open(exe_path, "rb") as f:
        f.seek(tbl_off)
        tbl = f.read(0x2EF)
    default_case = max(set(tbl), key=tbl.count)
    instance_dispatch_ids = [i + 0x0D for i, c in enumerate(tbl) if c != default_case]
    return {
        "image_base": hex(image_base),
        "instance_dispatcher_table_va": "0x14215b764",
        "instance_dispatcher_non_default_count": len(instance_dispatch_ids),
        "instance_dispatcher_ids": [f"0x{x:04x}" for x in instance_dispatch_ids],
    }


def audit_tables(all_cs_stripped: list[tuple[str, str, str]]) -> dict[str, Any]:
    con = sqlite3.connect(CLIENT_DB)
    all_tables = [
        r[0] for r in con.execute(
            "SELECT name FROM sqlite_master WHERE type='table' ORDER BY name"
        )
    ]
    polish_tables = [
        t for t in all_tables
        if any(kw in t for kw in POLISH_TABLE_KEYWORDS)
    ]

    exe_hits = scan_client_exe_tables(CLIENT_EXE, polish_tables)

    # Single combined regex pass across all C# files for fast (<1s) table counting
    combined_pat = re.compile(
        r"\b(" + "|".join(re.escape(t) for t in sorted(polish_tables, key=len, reverse=True)) + r")\b"
    )
    code_hits: dict[str, set[str]] = {t: set() for t in polish_tables}
    raw_hits: dict[str, set[str]] = {t: set() for t in polish_tables}
    for rel, raw, code in all_cs_stripped:
        for m in combined_pat.finditer(code):
            code_hits[m.group(1)].add(rel)
        for m in combined_pat.finditer(raw):
            raw_hits[m.group(1)].add(rel)

    rows_out = []
    bucket_counts: dict[str, int] = collections.Counter()
    unclassified: list[str] = []

    for tbl in polish_tables:
        row_count = con.execute(f'SELECT count(*) FROM "{tbl}"').fetchone()[0]
        code_files = code_hits[tbl]
        comment_only_files = sorted(raw_hits[tbl] - code_files)

        if tbl in TABLE_CLASSIFICATION:
            bucket, proof, summary = TABLE_CLASSIFICATION[tbl]
        else:
            bucket, proof, summary = ("UNCLASSIFIED", "MISSING", "Needs 3.29.3d binary classification")
            unclassified.append(tbl)
        bucket_counts[bucket] += 1

        rows_out.append({
            "table": tbl,
            "rows": row_count,
            "bucket": bucket,
            "proof": proof,
            "summary": summary,
            "cs_code_files": len(code_files),
            "cs_comment_only_files": len(comment_only_files),
            "in_client_exe": exe_hits.get(tbl),
        })

    return {
        "total_client_db_tables": len(all_tables),
        "total_polish_tables": len(polish_tables),
        "unclassified_count": len(unclassified),
        "unclassified": unclassified,
        "bucket_counts": dict(sorted(bucket_counts.items())),
        "tables": rows_out,
    }


def audit_opcodes(mod_gw_stripped: list[tuple[str, str, str]]) -> dict[str, Any]:
    results = []
    for opcode, group, va, implemented, regex, desc in TRACKED_S2C_OPCODES:
        call_sites = 0
        units: dict[str, int] = collections.Counter()
        if regex:
            pat = re.compile(regex)
            for rel, _, code in mod_gw_stripped:
                n = len(pat.findall(code))
                if n:
                    call_sites += n
                    units[unit_of(rel)] += n
        status = (
            "MISSING (unimplemented)" if not implemented
            else "UNDER-USED (0 calls)" if call_sites == 0
            else "UNDER-USED" if call_sites <= 10
            else "ACTIVE"
        )
        results.append({
            "opcode": f"0x{opcode:04x}",
            "group": group,
            "client_va": va,
            "implemented": implemented,
            "call_sites": call_sites,
            "modules_using": len(units),
            "top_units": dict(units.most_common(5)),
            "status": status,
            "description": desc,
        })

    return {
        "tracked_count": len(results),
        "implemented_tracked": sum(1 for r in results if r["implemented"]),
        "unimplemented_tracked": sum(1 for r in results if not r["implemented"]),
        "zero_call_implemented": [r["opcode"] for r in results if r["implemented"] and r["call_sites"] == 0],
        "client_exe_dispatcher": scan_client_exe_dispatchers(CLIENT_EXE),
        "opcodes": results,
    }


def audit_sibling_patterns(mod_gw_stripped: list[tuple[str, str, str]]) -> dict[str, Any]:
    # Seed #2 structural check: is InstanceNpcs.TalkId (0x0084) ordered with EntityMessage / AreaDelta?
    talk_in_entity_message = False
    # Pattern A: 1-arg InstanceNpcs.Talk(player.TalkingTo) live-refresh sites (Class 2A)
    talk_refresh_sites = []
    # Pattern B: ChangeArea call sites (with vs without explicit TransitionType) (Class 3)
    change_area_sites = []
    # Pattern C: Direct InstanceEnvironments.Data(...) calls outside AreaEnvironments.cs (Class 3 clobber)
    env_clobber_sites = []
    # Pattern D: Raw Teleport vs FadeMove counts (Class 3)
    teleport_calls = 0
    fademove_calls = 0
    freeze_calls = 0
    lockout_calls = 0

    for rel, _, code in mod_gw_stripped:
        if rel.endswith("Program.Connection.cs"):
            m = re.search(r"static bool\?\s+PlayerWorldMessage\b[^;]+;", code, flags=re.DOTALL)
            if m and ("TalkId" in m.group(0) or "0x84" in m.group(0) or "0x0084" in m.group(0)):
                talk_in_entity_message = True
        lines = code.splitlines()
        for idx, line in enumerate(lines, 1):
            if re.search(r"InstanceNpcs\.Talk\s*\(\s*[^,\)\s]*TalkingTo[^,\)\s]*\s*\)", line):
                talk_refresh_sites.append({"file": rel, "line": idx, "code": line.strip()})
            if re.search(r"\bChangeArea\s*\(", line) and "Task ChangeArea" not in line and "void ChangeArea" not in line:
                snippet = " ".join(l.strip() for l in lines[idx - 1:min(len(lines), idx + 3)])
                has_type = bool(re.search(r"transition\s*:|Transition(?:TownPortal|MapPortal|Waypoint|Exit)", snippet))
                change_area_sites.append({"file": rel, "line": idx, "explicit_transition_type": has_type, "code": line.strip()})
            if "InstanceEnvironments.Data" in line and not rel.endswith("AreaEnvironments.cs"):
                env_clobber_sites.append({"file": rel, "line": idx, "code": line.strip()})
            if re.search(r"\bInstanceProtocol\.Teleport\b", line):
                teleport_calls += 1
            if re.search(r"\bInstanceProtocol\.FadeMove\b", line):
                fademove_calls += 1
            if re.search(r"\bInstanceProtocol\.FreezeActions\b", line):
                freeze_calls += 1
            if re.search(r"\bInstanceProtocol\.ActionLockout\b", line):
                lockout_calls += 1

    return {
        "class2_talk_ordered_in_entity_message": talk_in_entity_message,
        "class2_talk_talkingto_refresh_sites": talk_refresh_sites,
        "class3_change_area_total": len(change_area_sites),
        "class3_change_area_default_type_0": sum(1 for s in change_area_sites if not s["explicit_transition_type"]),
        "class3_change_area_sites": change_area_sites,
        "class3_env_direct_clobber_sites": env_clobber_sites,
        "class3_teleport_calls": teleport_calls,
        "class3_fademove_calls": fademove_calls,
        "class3_freeze_actions_calls": freeze_calls,
        "class3_action_lockout_calls": lockout_calls,
    }


def render_markdown(report: dict[str, Any]) -> str:
    t = report["tables"]
    o = report["opcodes"]
    p = report["patterns"]
    lines = [
        "# LocalExile Retail-Polish Parity Coverage Report (Auto-Generated)",
        "",
        "## 1. `data/client.db` Polish Table Coverage (121 Tables)",
        f"- Total `client.db` tables: **{t['total_client_db_tables']}**",
        f"- Polish tables audited: **{t['total_polish_tables']}** (unclassified: **{t['unclassified_count']}**)",
        "",
        "| Bucket | Count |",
        "|---|---:|",
    ]
    for k, v in t["bucket_counts"].items():
        lines.append(f"| `{k}` | {v} |")

    lines += [
        "",
        "### Server-Driven Gaps (`SERVER-DRIVEN: MISSING` & `SERVER-DRIVEN: PARTIAL`)",
        "| Table | Rows | Bucket | Proof | Summary | C# Code Files |",
        "|---|---:|---|---|---|---:|",
    ]
    for r in t["tables"]:
        if r["bucket"] in ("SERVER-DRIVEN: MISSING", "SERVER-DRIVEN: PARTIAL"):
            lines.append(f"| `{r['table']}` | {r['rows']} | `{r['bucket']}` | `{r['proof']}` | {r['summary']} | {r['cs_code_files']} |")

    lines += [
        "",
        "## 2. Tracked S->C Presentation & UI-Refresh Opcodes",
        f"- Tracked presentation opcodes: **{o['tracked_count']}** (implemented: **{o['implemented_tracked']}**, unimplemented: **{o['unimplemented_tracked']}**)",
        f"- Implemented with **0** call sites in `Modules/Core` + `Gateway`: `{', '.join(o['zero_call_implemented'])}`",
        "",
        "| Opcode | Group | Client VA | Status | Call Sites | Modules | Description |",
        "|---|---|---|---|---:|---:|---|",
    ]
    for r in o["opcodes"]:
        lines.append(f"| `{r['opcode']}` | {r['group']} | `{r['client_va']}` | {r['status']} | {r['call_sites']} | {r['modules_using']} | {r['description']} |")

    lines += [
        "",
        "## 3. Automated Sibling-Pattern Counters (`Modules/Core` + `Gateway`)",
        f"- Class 2 Dual-transport check (`InstanceNpcs.TalkId` 0x0084 in `Program.EntityMessage`): **{p['class2_talk_ordered_in_entity_message']}**",
        f"- Class 2A `InstanceNpcs.Talk(player.TalkingTo)` live-refresh sites: **{len(p['class2_talk_talkingto_refresh_sites'])}**",
        f"- Class 3 `ChangeArea` calls: **{p['class3_change_area_total']}** (default `TransitionType=0`: **{p['class3_change_area_default_type_0']}**)",
        f"- Class 3 `InstanceProtocol.Teleport` vs `FadeMove`: **{p['class3_teleport_calls']}** vs **{p['class3_fademove_calls']}**",
        f"- Class 3 `FreezeActions` (`0x00bb`) / `ActionLockout` (`0x00bc`) calls: **{p['class3_freeze_actions_calls']}** / **{p['class3_action_lockout_calls']}**",
        f"- Class 3 Direct `InstanceEnvironments.Data(...)` clobber sites (bypassing `AreaEnvironments`): **{len(p['class3_env_direct_clobber_sites'])}**",
        "",
    ]
    return "\n".join(lines)


def main() -> int:
    ap = argparse.ArgumentParser(description="LocalExile 3.29.3d Retail-Polish Parity Audit")
    ap.add_argument("--json", metavar="PATH", help="Write full JSON report to PATH")
    ap.add_argument("--markdown", metavar="PATH", help="Write Markdown summary to PATH")
    ap.add_argument("--fail-on-unclassified", action="store_true", help="Exit non-zero if any polish table is unclassified")
    args = ap.parse_args()

    all_cs_raw = iter_cs_files(os.path.join(REPO, "src"), MODULES_CORE_DIR)
    all_cs_stripped = [(rel, raw, strip_cs_comments(raw)) for rel, raw in all_cs_raw]
    mod_gw_stripped = [
        t for t in all_cs_stripped
        if t[0].startswith("Modules/Core/") or t[0].startswith("src/GameServer.Gateway/")
    ]

    report = {
        "tables": audit_tables(all_cs_stripped),
        "opcodes": audit_opcodes(mod_gw_stripped),
        "patterns": audit_sibling_patterns(mod_gw_stripped),
    }

    if args.json:
        with open(args.json, "w", encoding="utf-8") as f:
            json.dump(report, f, indent=2)
    md = render_markdown(report)
    if args.markdown:
        with open(args.markdown, "w", encoding="utf-8") as f:
            f.write(md)

    t = report["tables"]
    o = report["opcodes"]
    p = report["patterns"]
    print(f"client.db polish tables: {t['total_polish_tables']}/{t['total_client_db_tables']} (unclassified: {t['unclassified_count']})")
    for k, v in t["bucket_counts"].items():
        print(f"  {k}: {v}")
    print(f"Tracked S->C presentation opcodes: {o['tracked_count']} (implemented: {o['implemented_tracked']}, unimplemented: {o['unimplemented_tracked']})")
    print(f"  Implemented with 0 calls: {o['zero_call_implemented']}")
    if o["client_exe_dispatcher"]:
        d = o["client_exe_dispatcher"]
        print(f"  Client/Game.exe 0x14215b764 Instance dispatcher non-default opcodes: {d['instance_dispatcher_non_default_count']}")
    print(f"Sibling patterns:")
    print(f"  Class 2 TalkId 0x0084 ordered in Program.EntityMessage: {p['class2_talk_ordered_in_entity_message']}")
    print(f"  Class 2A Talk(player.TalkingTo): {len(p['class2_talk_talkingto_refresh_sites'])}")
    print(f"  Class 3 ChangeArea: {p['class3_change_area_total']} (default TransitionType=0: {p['class3_change_area_default_type_0']})")
    print(f"  Class 3 Teleport vs FadeMove: {p['class3_teleport_calls']} vs {p['class3_fademove_calls']}")
    print(f"  Class 3 FreezeActions / ActionLockout: {p['class3_freeze_actions_calls']} / {p['class3_action_lockout_calls']}")
    print(f"  Class 3 Direct InstanceEnvironments.Data clobbers: {len(p['class3_env_direct_clobber_sites'])}")

    if args.fail_on_unclassified and t["unclassified_count"] > 0:
        print(f"ERROR: {t['unclassified_count']} unclassified tables: {t['unclassified']}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
