// ===== FUN_14028b150 @ 14028b150 =====

undefined8 *
FUN_14028b150(undefined8 *param_1,undefined8 param_2,ulonglong *param_3,undefined8 param_4)

{
  longlong *plVar1;
  int *piVar2;
  longlong *plVar3;
  int iVar4;
  undefined8 uVar5;
  longlong lVar6;
  ushort uVar7;
  undefined8 *puVar8;
  longlong *plVar9;
  ulonglong *puVar10;
  uint uVar11;
  longlong lVar12;
  undefined8 uVar13;
  int iVar14;
  char *pcVar15;
  ulonglong *puVar16;
  char *pcVar17;
  longlong lVar18;
  undefined **extraout_XMM0_Qa;
  undefined **extraout_XMM0_Qa_00;
  undefined **extraout_XMM0_Qa_01;
  longlong *extraout_XMM0_Qb;
  longlong *extraout_XMM0_Qb_00;
  longlong *extraout_XMM0_Qb_01;
  undefined **ppuStack_128;
  longlong *plStack_120;
  ulonglong uStack_118;
  longlong lStack_110;
  undefined8 uStack_108;
  longlong lStack_100;
  undefined2 uStack_f8;
  undefined4 uStack_f6;
  undefined2 uStack_f2;
  undefined4 uStack_f0;
  undefined1 uStack_ec;
  undefined1 uStack_eb;
  undefined2 uStack_ea;
  undefined2 uStack_e8;
  ulonglong auStack_e0 [4];
  undefined2 uStack_c0;
  undefined4 uStack_be;
  undefined2 uStack_ba;
  undefined4 uStack_b8;
  undefined1 uStack_b4;
  undefined4 uStack_b2;
  longlong lStack_a0;
  longlong alStack_98 [8];
  longlong lStack_58;
  
  iVar14 = 0;
  puVar8 = param_1;
  FUN_1418afc50(param_1);
  *puVar8 = &PTR_FUN_14305fc80;
  puVar8[0x44] = &PTR__guard_check_icall_143060d48;
  puVar8[0x45] = &PTR_LAB_14305e708;
  puVar8[0x46] = &PTR_FUN_14305c998;
  puVar8[0x49] = 0;
  puVar8[0x4a] = 0;
  puVar8[0x4b] = 0;
  puVar8[0x4c] = 0;
  puVar8[0x4d] = 0;
  puVar8[0x47] = 0;
  puVar8[0x48] = 0;
  puVar8[0x49] = 0;
  puVar8[0x4a] = 7;
  *(undefined2 *)(puVar8 + 0x47) = 0;
  *(undefined2 *)(puVar8 + 0x4b) = 0;
  *(undefined1 *)((longlong)puVar8 + 0x25c) = 0;
  *(undefined2 *)((longlong)puVar8 + 0x25e) = 0;
  *(undefined4 *)(puVar8 + 0x4c) = 0x3f800000;
  *(undefined1 *)((longlong)puVar8 + 0x264) = 0;
  *(undefined1 *)(puVar8 + 0x4d) = 0;
  *(undefined2 *)(puVar8 + 0x4e) = 0;
  puVar8[0x4f] = 0;
  param_1[0x50] = 0;
  param_1[0x51] = 0;
  *(undefined4 *)(param_1 + 0x52) = 0xffffffff;
  *(undefined8 *)((longlong)param_1 + 0x294) = 0;
  *(undefined4 *)((longlong)param_1 + 0x29c) = 0;
  *(undefined2 *)(param_1 + 0x54) = 0;
  plVar9 = param_1 + 0x55;
  *plVar9 = 0;
  param_1[0x56] = 0;
  param_1[0x57] = 0;
  param_1[0x58] = 0;
  param_1[0x59] = 0;
  param_1[0x5a] = 0;
  param_1[0x5b] = 0;
  param_1[0x5c] = 0;
  *(undefined1 *)(param_1 + 0x5d) = 1;
  param_1[0x60] = 0;
  param_1[0x61] = 0;
  param_1[0x62] = 0;
  param_1[99] = 0;
  param_1[100] = 0;
  param_1[0x5e] = 0;
  param_1[0x5f] = 0;
  param_1[0x60] = 0;
  param_1[0x61] = 7;
  *(undefined2 *)(param_1 + 0x5e) = 0;
  *(undefined2 *)(param_1 + 0x62) = 0;
  *(undefined1 *)((longlong)param_1 + 0x314) = 0;
  *(undefined2 *)((longlong)param_1 + 0x316) = 0;
  *(undefined4 *)(param_1 + 99) = 0x3f800000;
  *(undefined1 *)((longlong)param_1 + 0x31c) = 0;
  *(undefined1 *)(param_1 + 100) = 0;
  *(undefined2 *)(param_1 + 0x65) = 0;
  param_1[0x66] = 0;
  param_1[0x67] = 0;
  param_1[0x68] = 0;
  plVar3 = param_1 + 0x69;
  param_1[0x6b] = 0;
  param_1[0x6c] = 0;
  param_1[0x6d] = 0;
  param_1[0x6e] = 0;
  param_1[0x6f] = 0;
  *plVar3 = 0;
  param_1[0x6a] = 0;
  param_1[0x6b] = 0;
  param_1[0x6c] = 7;
  *(undefined2 *)plVar3 = 0;
  *(undefined2 *)(param_1 + 0x6d) = 0;
  *(undefined1 *)((longlong)param_1 + 0x36c) = 0;
  *(undefined2 *)((longlong)param_1 + 0x36e) = 0;
  *(undefined4 *)(param_1 + 0x6e) = 0x3f800000;
  *(undefined1 *)((longlong)param_1 + 0x374) = 0;
  *(undefined1 *)(param_1 + 0x6f) = 0;
  *(undefined2 *)(param_1 + 0x70) = 0;
  param_1[0x71] = 0;
  param_1[0x72] = 0;
  param_1[0x73] = 0;
  param_1[0x74] = &PTR_FUN_142fa68f8;
  param_1[0x75] = 0;
  param_1[0x76] = &PTR_FUN_142fa68f8;
  param_1[0x77] = 0;
  param_1[0x78] = &PTR_FUN_142fa68f8;
  param_1[0x79] = 0;
  param_1[0x7a] = &PTR_FUN_142fa68f8;
  param_1[0x7b] = 0;
  param_1[0x7c] = &PTR_FUN_142fa68f8;
  param_1[0x7d] = 0;
  param_1[0x7e] = &PTR_FUN_142fa68f8;
  param_1[0x7f] = 0;
  param_1[0x80] = &PTR_FUN_142fa68f8;
  param_1[0x81] = 0;
  param_1[0x82] = &PTR_FUN_142fa68f8;
  param_1[0x83] = 0;
  param_1[0x84] = &PTR_FUN_142fa68f8;
  param_1[0x85] = 0;
  param_1[0x86] = &PTR_FUN_142fa68f8;
  param_1[0x87] = 0;
  param_1[0x88] = &PTR_FUN_142fa68f8;
  param_1[0x89] = 0;
  param_1[0x8a] = &PTR_FUN_142fa68f8;
  param_1[0x8b] = 0;
  param_1[0x8c] = &PTR_FUN_142fa68f8;
  param_1[0x8d] = 0;
  param_1[0x8e] = &PTR_FUN_142fa68f8;
  param_1[0x8f] = 0;
  param_1[0x90] = &PTR_FUN_142fa68f8;
  param_1[0x91] = 0;
  param_1[0x92] = &PTR_FUN_142fa68f8;
  param_1[0x93] = 0;
  param_1[0x94] = &PTR_FUN_142fa68f8;
  param_1[0x95] = 0;
  *(undefined1 *)(param_1 + 0xa2) = 0;
  FUN_1418b1150((longlong)param_1,0);
  puVar8 = FUN_1400f2c70(&ppuStack_128,
                         (undefined **)L"Art/2DArt/UIImages/InGame/EnemyHealthBars/EnemyLifeBar",
                         param_3,param_4);
  if (param_1 + 0x7e != puVar8) {
    if (param_1[0x7f] != 0) {
      FUN_14186b400(param_1[0x7f]);
    }
    uVar5 = puVar8[1];
    puVar8[1] = 0;
    param_1[0x7f] = uVar5;
  }
  ppuStack_128 = &PTR_FUN_142fa68f8;
  if (plStack_120 != (longlong *)0x0) {
    FUN_14186b400((longlong)plStack_120);
  }
  puVar8 = FUN_1400f2c70(&ppuStack_128,
                         (undefined **)L"Art/2DArt/UIImages/InGame/EnemyHealthBars/EnemyShieldBar",
                         param_3,param_4);
  if (param_1 + 0x80 != puVar8) {
    if (param_1[0x81] != 0) {
      FUN_14186b400(param_1[0x81]);
    }
    uVar5 = puVar8[1];
    puVar8[1] = 0;
    param_1[0x81] = uVar5;
  }
  ppuStack_128 = &PTR_FUN_142fa68f8;
  if (plStack_120 != (longlong *)0x0) {
    FUN_14186b400((longlong)plStack_120);
  }
  puVar8 = FUN_1400f2c70(&ppuStack_128,
                         (undefined **)
                         L"Art/2DArt/UIImages/InGame/EnemyHealthBars/EnemyShieldBarTrim",param_3,
                         param_4);
  if (param_1 + 0x82 != puVar8) {
    if (param_1[0x83] != 0) {
      FUN_14186b400(param_1[0x83]);
    }
    uVar5 = puVar8[1];
    puVar8[1] = 0;
    param_1[0x83] = uVar5;
  }
  ppuStack_128 = &PTR_FUN_142fa68f8;
  if (plStack_120 != (longlong *)0x0) {
    FUN_14186b400((longlong)plStack_120);
  }
  puVar8 = FUN_1400f2c70(&ppuStack_128,
                         (undefined **)L"Art/2DArt/UIImages/InGame/EnemyHealthBars/PoiseBarBg",
                         param_3,param_4);
  if (param_1 + 0x84 != puVar8) {
    if (param_1[0x85] != 0) {
      FUN_14186b400(param_1[0x85]);
    }
    uVar5 = puVar8[1];
    puVar8[1] = 0;
    param_1[0x85] = uVar5;
  }
  ppuStack_128 = &PTR_FUN_142fa68f8;
  if (plStack_120 != (longlong *)0x0) {
    FUN_14186b400((longlong)plStack_120);
  }
  puVar8 = FUN_1400f2c70(&ppuStack_128,
                         (undefined **)L"Art/2DArt/UIImages/InGame/EnemyHealthBars/PoiseBarFill",
                         param_3,param_4);
  if (param_1 + 0x86 != puVar8) {
    if (param_1[0x87] != 0) {
      FUN_14186b400(param_1[0x87]);
    }
    uVar5 = puVar8[1];
    puVar8[1] = 0;
    param_1[0x87] = uVar5;
  }
  ppuStack_128 = &PTR_FUN_142fa68f8;
  if (plStack_120 != (longlong *)0x0) {
    FUN_14186b400((longlong)plStack_120);
  }
  puVar8 = FUN_1400f2c70(&ppuStack_128,
                         (undefined **)L"Art/2DArt/UIImages/InGame/EnemyHealthBars/EnemyWardBar",
                         param_3,param_4);
  if (param_1 + 0x88 != puVar8) {
    if (param_1[0x89] != 0) {
      FUN_14186b400(param_1[0x89]);
    }
    uVar5 = puVar8[1];
    puVar8[1] = 0;
    param_1[0x89] = uVar5;
  }
  ppuStack_128 = &PTR_FUN_142fa68f8;
  if (plStack_120 != (longlong *)0x0) {
    FUN_14186b400((longlong)plStack_120);
  }
  puVar8 = FUN_1400f2c70(&ppuStack_128,
                         (undefined **)L"Art/2DArt/UIImages/InGame/UniqueBossFrameImmuneOverlay",
                         param_3,param_4);
  if (param_1 + 0x8a != puVar8) {
    if (param_1[0x8b] != 0) {
      FUN_14186b400(param_1[0x8b]);
    }
    uVar5 = puVar8[1];
    puVar8[1] = 0;
    param_1[0x8b] = uVar5;
  }
  ppuStack_128 = &PTR_FUN_142fa68f8;
  if (plStack_120 != (longlong *)0x0) {
    FUN_14186b400((longlong)plStack_120);
  }
  puVar8 = FUN_1400f2c70(&ppuStack_128,
                         (undefined **)
                         L"Art/2DArt/UIImages/InGame/EnemyHealthBars/ActBossHealthBarFillDeepwater",
                         param_3,param_4);
  if (param_1 + 0x8c != puVar8) {
    if (param_1[0x8d] != 0) {
      FUN_14186b400(param_1[0x8d]);
    }
    uVar5 = puVar8[1];
    puVar8[1] = 0;
    param_1[0x8d] = uVar5;
  }
  ppuStack_128 = &PTR_FUN_142fa68f8;
  if (plStack_120 != (longlong *)0x0) {
    FUN_14186b400((longlong)plStack_120);
  }
  puVar8 = FUN_1400f2c70(&ppuStack_128,
                         (undefined **)L"Art/2DArt/UIImages/InGame/EnemyHealthBars/DeepwaterTrim",
                         param_3,param_4);
  if (param_1 + 0x8e != puVar8) {
    if (param_1[0x8f] != 0) {
      FUN_14186b400(param_1[0x8f]);
    }
    uVar5 = puVar8[1];
    puVar8[1] = 0;
    param_1[0x8f] = uVar5;
  }
  ppuStack_128 = &PTR_FUN_142fa68f8;
  if (plStack_120 != (longlong *)0x0) {
    FUN_14186b400((longlong)plStack_120);
  }
  puVar8 = FUN_1400f2c70(&ppuStack_128,
                         (undefined **)
                         L"Art/2DArt/UIImages/InGame/EnemyHealthBars/DeepwaterTrimGlow",param_3,
                         param_4);
  if (param_1 + 0x90 != puVar8) {
    if (param_1[0x91] != 0) {
      FUN_14186b400(param_1[0x91]);
    }
    uVar5 = puVar8[1];
    puVar8[1] = 0;
    param_1[0x91] = uVar5;
  }
  ppuStack_128 = &PTR_FUN_142fa68f8;
  if (plStack_120 != (longlong *)0x0) {
    FUN_14186b400((longlong)plStack_120);
  }
  puVar8 = FUN_1400f2c70(&ppuStack_128,
                         (undefined **)L"Art/2DArt/UIImages/InGame/AilmentIconFrameLong",param_3,
                         param_4);
  if (param_1 + 0x92 != puVar8) {
    if (param_1[0x93] != 0) {
      FUN_14186b400(param_1[0x93]);
    }
    uVar5 = puVar8[1];
    puVar8[1] = 0;
    param_1[0x93] = uVar5;
  }
  ppuStack_128 = &PTR_FUN_142fa68f8;
  if (plStack_120 != (longlong *)0x0) {
    FUN_14186b400((longlong)plStack_120);
  }
  if (DAT_1445998ce == '\x02') {
    FUN_1400f2c70(&uStack_118,
                  (undefined **)
                  L"Art/2DArt/UIImages/InGame/Console/ConsoleMonsterResistanceIconChaos",param_3,
                  param_4);
    FUN_1400f2c70(&uStack_108,
                  (undefined **)
                  L"Art/2DArt/UIImages/InGame/Console/ConsoleMonsterResistanceIconChaos",param_3,
                  param_4);
    FUN_1400f2c70((undefined8 *)&uStack_f8,
                  (undefined **)
                  L"Art/2DArt/UIImages/InGame/Console/ConsoleMonsterResistanceIconChaosRed",param_3,
                  param_4);
    lVar18 = lStack_100;
    lVar12 = lStack_110;
    puVar8 = (undefined8 *)param_1[0x56];
    if (puVar8 == (undefined8 *)param_1[0x57]) {
      param_3 = &uStack_118;
      FUN_1402be4c0(plVar9,(longlong)puVar8,(longlong)param_3);
      lVar12 = CONCAT26(uStack_ea,CONCAT15(uStack_eb,CONCAT14(uStack_ec,uStack_f0)));
    }
    else {
      *puVar8 = &PTR_FUN_142fa68f8;
      lStack_110 = 0;
      puVar8[1] = lVar12;
      puVar8[2] = &PTR_FUN_142fa68f8;
      lStack_100 = 0;
      puVar8[3] = lVar18;
      puVar8[4] = &PTR_FUN_142fa68f8;
      uVar5 = CONCAT26(uStack_ea,CONCAT15(uStack_eb,CONCAT14(uStack_ec,uStack_f0)));
      lVar12 = 0;
      uStack_f0 = 0;
      uStack_ec = 0;
      uStack_eb = 0;
      uStack_ea = 0;
      puVar8[5] = uVar5;
      param_1[0x56] = param_1[0x56] + 0x30;
    }
    lVar6 = lStack_100;
    lVar18 = lStack_110;
    if (lVar12 != 0) {
      FUN_14186b400(lVar12);
    }
    if (lVar6 != 0) {
      FUN_14186b400(lVar6);
    }
    if (lVar18 != 0) {
      FUN_14186b400(lVar18);
    }
    FUN_1400f2c70(&uStack_118,
                  (undefined **)
                  L"Art/2DArt/UIImages/InGame/Console/ConsoleMonsterResistanceIconCold",param_3,
                  param_4);
    FUN_1400f2c70(&uStack_108,
                  (undefined **)
                  L"Art/2DArt/UIImages/InGame/Console/ConsoleMonsterResistanceIconCold",param_3,
                  param_4);
    FUN_1400f2c70((undefined8 *)&uStack_f8,
                  (undefined **)
                  L"Art/2DArt/UIImages/InGame/Console/ConsoleMonsterResistanceIconColdRed",param_3,
                  param_4);
    lVar18 = lStack_100;
    lVar12 = lStack_110;
    puVar8 = (undefined8 *)param_1[0x56];
    if (puVar8 == (undefined8 *)param_1[0x57]) {
      param_3 = &uStack_118;
      FUN_1402be4c0(plVar9,(longlong)puVar8,(longlong)param_3);
      lVar12 = CONCAT26(uStack_ea,CONCAT15(uStack_eb,CONCAT14(uStack_ec,uStack_f0)));
    }
    else {
      *puVar8 = &PTR_FUN_142fa68f8;
      lStack_110 = 0;
      puVar8[1] = lVar12;
      puVar8[2] = &PTR_FUN_142fa68f8;
      lStack_100 = 0;
      puVar8[3] = lVar18;
      puVar8[4] = &PTR_FUN_142fa68f8;
      uVar5 = CONCAT26(uStack_ea,CONCAT15(uStack_eb,CONCAT14(uStack_ec,uStack_f0)));
      lVar12 = 0;
      uStack_f0 = 0;
      uStack_ec = 0;
      uStack_eb = 0;
      uStack_ea = 0;
      puVar8[5] = uVar5;
      param_1[0x56] = param_1[0x56] + 0x30;
    }
    lVar6 = lStack_100;
    lVar18 = lStack_110;
    if (lVar12 != 0) {
      FUN_14186b400(lVar12);
    }
    if (lVar6 != 0) {
      FUN_14186b400(lVar6);
    }
    if (lVar18 != 0) {
      FUN_14186b400(lVar18);
    }
    FUN_1400f2c70(&uStack_118,
                  (undefined **)
                  L"Art/2DArt/UIImages/InGame/Console/ConsoleMonsterResistanceIconFire",param_3,
                  param_4);
    FUN_1400f2c70(&uStack_108,
                  (undefined **)
                  L"Art/2DArt/UIImages/InGame/Console/ConsoleMonsterResistanceIconFire",param_3,
                  param_4);
    FUN_1400f2c70((undefined8 *)&uStack_f8,
                  (undefined **)
                  L"Art/2DArt/UIImages/InGame/Console/ConsoleMonsterResistanceIconFireRed",param_3,
                  param_4);
    lVar18 = lStack_100;
    lVar12 = lStack_110;
    puVar8 = (undefined8 *)param_1[0x56];
    if (puVar8 == (undefined8 *)param_1[0x57]) {
      param_3 = &uStack_118;
      FUN_1402be4c0(plVar9,(longlong)puVar8,(longlong)param_3);
      lVar12 = CONCAT26(uStack_ea,CONCAT15(uStack_eb,CONCAT14(uStack_ec,uStack_f0)));
    }
    else {
      *puVar8 = &PTR_FUN_142fa68f8;
      lStack_110 = 0;
      puVar8[1] = lVar12;
      puVar8[2] = &PTR_FUN_142fa68f8;
      lStack_100 = 0;
      puVar8[3] = lVar18;
      puVar8[4] = &PTR_FUN_142fa68f8;
      uVar5 = CONCAT26(uStack_ea,CONCAT15(uStack_eb,CONCAT14(uStack_ec,uStack_f0)));
      lVar12 = 0;
      uStack_f0 = 0;
      uStack_ec = 0;
      uStack_eb = 0;
      uStack_ea = 0;
      puVar8[5] = uVar5;
      param_1[0x56] = param_1[0x56] + 0x30;
    }
    lVar6 = lStack_100;
    lVar18 = lStack_110;
    if (lVar12 != 0) {
      FUN_14186b400(lVar12);
    }
    if (lVar6 != 0) {
      FUN_14186b400(lVar6);
    }
    if (lVar18 != 0) {
      FUN_14186b400(lVar18);
    }
    FUN_1400f2c70(&uStack_118,
                  (undefined **)
                  L"Art/2DArt/UIImages/InGame/Console/ConsoleMonsterResistanceIconLightning",param_3
                  ,param_4);
    FUN_1400f2c70(&uStack_108,
                  (undefined **)
                  L"Art/2DArt/UIImages/InGame/Console/ConsoleMonsterResistanceIconLightning",param_3
                  ,param_4);
    FUN_1400f2c70((undefined8 *)&uStack_f8,
                  (undefined **)
                  L"Art/2DArt/UIImages/InGame/Console/ConsoleMonsterResistanceIconLightningRed",
                  param_3,param_4);
    lVar18 = lStack_100;
    lVar12 = lStack_110;
    puVar8 = (undefined8 *)param_1[0x56];
    if (puVar8 == (undefined8 *)param_1[0x57]) {
      param_3 = &uStack_118;
      FUN_1402be4c0(plVar9,(longlong)puVar8,(longlong)param_3);
      lVar12 = CONCAT26(uStack_ea,CONCAT15(uStack_eb,CONCAT14(uStack_ec,uStack_f0)));
    }
    else {
      *puVar8 = &PTR_FUN_142fa68f8;
      lStack_110 = 0;
      puVar8[1] = lVar12;
      puVar8[2] = &PTR_FUN_142fa68f8;
      lStack_100 = 0;
      puVar8[3] = lVar18;
      puVar8[4] = &PTR_FUN_142fa68f8;
      uVar5 = CONCAT26(uStack_ea,CONCAT15(uStack_eb,CONCAT14(uStack_ec,uStack_f0)));
      lVar12 = 0;
      uStack_f0 = 0;
      uStack_ec = 0;
      uStack_eb = 0;
      uStack_ea = 0;
      puVar8[5] = uVar5;
      param_1[0x56] = param_1[0x56] + 0x30;
    }
    lVar6 = lStack_100;
    lVar18 = lStack_110;
    if (lVar12 != 0) {
      FUN_14186b400(lVar12);
    }
    if (lVar6 != 0) {
      FUN_14186b400(lVar6);
    }
    if (lVar18 != 0) {
      FUN_14186b400(lVar18);
    }
    FUN_1400f2c70(&uStack_118,(undefined **)&DAT_14305a080,param_3,param_4);
    FUN_1400f2c70(&uStack_108,(undefined **)&DAT_14305a080,param_3,param_4);
    FUN_1400f2c70((undefined8 *)&uStack_f8,(undefined **)&DAT_143027a30,param_3,param_4);
    lVar18 = lStack_100;
    lVar12 = lStack_110;
    puVar8 = (undefined8 *)param_1[0x56];
    if (puVar8 == (undefined8 *)param_1[0x57]) {
      param_3 = &uStack_118;
      FUN_1402be4c0(plVar9,(longlong)puVar8,(longlong)param_3);
      lVar12 = CONCAT26(uStack_ea,CONCAT15(uStack_eb,CONCAT14(uStack_ec,uStack_f0)));
    }
    else {
      *puVar8 = &PTR_FUN_142fa68f8;
      lStack_110 = 0;
      puVar8[1] = lVar12;
      puVar8[2] = &PTR_FUN_142fa68f8;
      lStack_100 = 0;
      puVar8[3] = lVar18;
      puVar8[4] = &PTR_FUN_142fa68f8;
      uVar5 = CONCAT26(uStack_ea,CONCAT15(uStack_eb,CONCAT14(uStack_ec,uStack_f0)));
      lVar12 = 0;
      uStack_f0 = 0;
      uStack_ec = 0;
      uStack_eb = 0;
      uStack_ea = 0;
      puVar8[5] = uVar5;
      param_1[0x56] = param_1[0x56] + 0x30;
    }
    lVar6 = lStack_100;
    lVar18 = lStack_110;
    if (lVar12 != 0) {
      FUN_14186b400(lVar12);
    }
    if (lVar6 != 0) {
      FUN_14186b400(lVar6);
    }
  }
  else {
    FUN_1400f2c70(&uStack_118,(undefined **)L"Art/2DArt/UIImages/InGame/MonsterResistanceIconChaos",
                  param_3,param_4);
    FUN_1400f2c70(&uStack_108,(undefined **)L"Art/2DArt/UIImages/InGame/MonsterResistanceIconChaos",
                  param_3,param_4);
    FUN_1400f2c70((undefined8 *)&uStack_f8,
                  (undefined **)L"Art/2DArt/UIImages/InGame/MonsterResistanceIconChaosRed",param_3,
                  param_4);
    lVar18 = lStack_100;
    lVar12 = lStack_110;
    puVar8 = (undefined8 *)param_1[0x56];
    if (puVar8 == (undefined8 *)param_1[0x57]) {
      param_3 = &uStack_118;
      FUN_1402be4c0(plVar9,(longlong)puVar8,(longlong)param_3);
      lVar12 = CONCAT26(uStack_ea,CONCAT15(uStack_eb,CONCAT14(uStack_ec,uStack_f0)));
    }
    else {
      *puVar8 = &PTR_FUN_142fa68f8;
      lStack_110 = 0;
      puVar8[1] = lVar12;
      puVar8[2] = &PTR_FUN_142fa68f8;
      lStack_100 = 0;
      puVar8[3] = lVar18;
      puVar8[4] = &PTR_FUN_142fa68f8;
      uVar5 = CONCAT26(uStack_ea,CONCAT15(uStack_eb,CONCAT14(uStack_ec,uStack_f0)));
      lVar12 = 0;
      uStack_f0 = 0;
      uStack_ec = 0;
      uStack_eb = 0;
      uStack_ea = 0;
      puVar8[5] = uVar5;
      param_1[0x56] = param_1[0x56] + 0x30;
    }
    lVar6 = lStack_100;
    lVar18 = lStack_110;
    if (lVar12 != 0) {
      FUN_14186b400(lVar12);
    }
    if (lVar6 != 0) {
      FUN_14186b400(lVar6);
    }
    if (lVar18 != 0) {
      FUN_14186b400(lVar18);
    }
    FUN_1400f2c70(&uStack_118,(undefined **)L"Art/2DArt/UIImages/InGame/MonsterResistanceIconCold",
                  param_3,param_4);
    FUN_1400f2c70(&uStack_108,(undefined **)L"Art/2DArt/UIImages/InGame/MonsterResistanceIconCold",
                  param_3,param_4);
    FUN_1400f2c70((undefined8 *)&uStack_f8,
                  (undefined **)L"Art/2DArt/UIImages/InGame/MonsterResistanceIconColdRed",param_3,
                  param_4);
    lVar18 = lStack_100;
    lVar12 = lStack_110;
    puVar8 = (undefined8 *)param_1[0x56];
    if (puVar8 == (undefined8 *)param_1[0x57]) {
      param_3 = &uStack_118;
      FUN_1402be4c0(plVar9,(longlong)puVar8,(longlong)param_3);
      lVar12 = CONCAT26(uStack_ea,CONCAT15(uStack_eb,CONCAT14(uStack_ec,uStack_f0)));
    }
    else {
      *puVar8 = &PTR_FUN_142fa68f8;
      lStack_110 = 0;
      puVar8[1] = lVar12;
      puVar8[2] = &PTR_FUN_142fa68f8;
      lStack_100 = 0;
      puVar8[3] = lVar18;
      puVar8[4] = &PTR_FUN_142fa68f8;
      uVar5 = CONCAT26(uStack_ea,CONCAT15(uStack_eb,CONCAT14(uStack_ec,uStack_f0)));
      lVar12 = 0;
      uStack_f0 = 0;
      uStack_ec = 0;
      uStack_eb = 0;
      uStack_ea = 0;
      puVar8[5] = uVar5;
      param_1[0x56] = param_1[0x56] + 0x30;
    }
    lVar6 = lStack_100;
    lVar18 = lStack_110;
    if (lVar12 != 0) {
      FUN_14186b400(lVar12);
    }
    if (lVar6 != 0) {
      FUN_14186b400(lVar6);
    }
    if (lVar18 != 0) {
      FUN_14186b400(lVar18);
    }
    FUN_1400f2c70(&uStack_118,(undefined **)L"Art/2DArt/UIImages/InGame/MonsterResistanceIconFire",
                  param_3,param_4);
    FUN_1400f2c70(&uStack_108,(undefined **)L"Art/2DArt/UIImages/InGame/MonsterResistanceIconFire",
                  param_3,param_4);
    FUN_1400f2c70((undefined8 *)&uStack_f8,
                  (undefined **)L"Art/2DArt/UIImages/InGame/MonsterResistanceIconFireRed",param_3,
                  param_4);
    lVar18 = lStack_100;
    lVar12 = lStack_110;
    puVar8 = (undefined8 *)param_1[0x56];
    if (puVar8 == (undefined8 *)param_1[0x57]) {
      param_3 = &uStack_118;
      FUN_1402be4c0(plVar9,(longlong)puVar8,(longlong)param_3);
      lVar12 = CONCAT26(uStack_ea,CONCAT15(uStack_eb,CONCAT14(uStack_ec,uStack_f0)));
    }
    else {
      *puVar8 = &PTR_FUN_142fa68f8;
      lStack_110 = 0;
      puVar8[1] = lVar12;
      puVar8[2] = &PTR_FUN_142fa68f8;
      lStack_100 = 0;
      puVar8[3] = lVar18;
      puVar8[4] = &PTR_FUN_142fa68f8;
      uVar5 = CONCAT26(uStack_ea,CONCAT15(uStack_eb,CONCAT14(uStack_ec,uStack_f0)));
      lVar12 = 0;
      uStack_f0 = 0;
      uStack_ec = 0;
      uStack_eb = 0;
      uStack_ea = 0;
      puVar8[5] = uVar5;
      param_1[0x56] = param_1[0x56] + 0x30;
    }
    lVar6 = lStack_100;
    lVar18 = lStack_110;
    if (lVar12 != 0) {
      FUN_14186b400(lVar12);
    }
    if (lVar6 != 0) {
      FUN_14186b400(lVar6);
    }
    if (lVar18 != 0) {
      FUN_14186b400(lVar18);
    }
    FUN_1400f2c70(&uStack_118,
                  (undefined **)L"Art/2DArt/UIImages/InGame/MonsterResistanceIconLightning",param_3,
                  param_4);
    FUN_1400f2c70(&uStack_108,
                  (undefined **)L"Art/2DArt/UIImages/InGame/MonsterResistanceIconLightning",param_3,
                  param_4);
    FUN_1400f2c70((undefined8 *)&uStack_f8,
                  (undefined **)L"Art/2DArt/UIImages/InGame/MonsterResistanceIconLightningRed",
                  param_3,param_4);
    lVar18 = lStack_100;
    lVar12 = lStack_110;
    puVar8 = (undefined8 *)param_1[0x56];
    if (puVar8 == (undefined8 *)param_1[0x57]) {
      param_3 = &uStack_118;
      FUN_1402be4c0(plVar9,(longlong)puVar8,(longlong)param_3);
      lVar12 = CONCAT26(uStack_ea,CONCAT15(uStack_eb,CONCAT14(uStack_ec,uStack_f0)));
    }
    else {
      *puVar8 = &PTR_FUN_142fa68f8;
      lStack_110 = 0;
      puVar8[1] = lVar12;
      puVar8[2] = &PTR_FUN_142fa68f8;
      lStack_100 = 0;
      puVar8[3] = lVar18;
      puVar8[4] = &PTR_FUN_142fa68f8;
      uVar5 = CONCAT26(uStack_ea,CONCAT15(uStack_eb,CONCAT14(uStack_ec,uStack_f0)));
      lVar12 = 0;
      uStack_f0 = 0;
      uStack_ec = 0;
      uStack_eb = 0;
      uStack_ea = 0;
      puVar8[5] = uVar5;
      param_1[0x56] = param_1[0x56] + 0x30;
    }
    lVar6 = lStack_100;
    lVar18 = lStack_110;
    if (lVar12 != 0) {
      FUN_14186b400(lVar12);
    }
    if (lVar6 != 0) {
      FUN_14186b400(lVar6);
    }
    if (lVar18 != 0) {
      FUN_14186b400(lVar18);
    }
    FUN_1400f2c70(&uStack_118,
                  (undefined **)L"Art/2DArt/UIImages/InGame/MonsterResistanceIconMediumArmour",
                  param_3,param_4);
    FUN_1400f2c70(&uStack_108,
                  (undefined **)L"Art/2DArt/UIImages/InGame/MonsterResistanceIconMediumArmour",
                  param_3,param_4);
    FUN_1400f2c70((undefined8 *)&uStack_f8,(undefined **)&DAT_143027a30,param_3,param_4);
    lVar18 = lStack_100;
    lVar12 = lStack_110;
    puVar8 = (undefined8 *)param_1[0x56];
    if (puVar8 == (undefined8 *)param_1[0x57]) {
      param_3 = &uStack_118;
      FUN_1402be4c0(plVar9,(longlong)puVar8,(longlong)param_3);
      lVar12 = CONCAT26(uStack_ea,CONCAT15(uStack_eb,CONCAT14(uStack_ec,uStack_f0)));
    }
    else {
      *puVar8 = &PTR_FUN_142fa68f8;
      lStack_110 = 0;
      puVar8[1] = lVar12;
      puVar8[2] = &PTR_FUN_142fa68f8;
      lStack_100 = 0;
      puVar8[3] = lVar18;
      puVar8[4] = &PTR_FUN_142fa68f8;
      uVar5 = CONCAT26(uStack_ea,CONCAT15(uStack_eb,CONCAT14(uStack_ec,uStack_f0)));
      lVar12 = 0;
      uStack_f0 = 0;
      uStack_ec = 0;
      uStack_eb = 0;
      uStack_ea = 0;
      puVar8[5] = uVar5;
      param_1[0x56] = param_1[0x56] + 0x30;
    }
    lVar6 = lStack_100;
    lVar18 = lStack_110;
    if (lVar12 != 0) {
      FUN_14186b400(lVar12);
    }
    if (lVar6 != 0) {
      FUN_14186b400(lVar6);
    }
  }
  if (lVar18 != 0) {
    FUN_14186b400(lVar18);
  }
  ppuStack_128 = (undefined **)&DAT_14303d2e0;
  plStack_120 = (longlong *)&DAT_0000000d;
  puVar8 = FUN_14014ce00((longlong *)&DAT_1445b2f38,&ppuStack_128);
  puVar16 = &DAT_1445b2f48;
  if (puVar8 == DAT_1445b2f38) {
    if (DAT_1445b2f30 == 0) {
      puVar10 = &DAT_1445b2f48;
    }
    else {
      ppuStack_128 = extraout_XMM0_Qa;
      plStack_120 = extraout_XMM0_Qb;
      puVar10 = FUN_14012bba0(DAT_1445b2f30,&ppuStack_128);
    }
  }
  else {
    puVar10 = puVar8 + 8;
  }
  FUN_140130840(&uStack_118,puVar10);
  uStack_f8 = (undefined2)puVar10[4];
  uStack_f6 = *(undefined4 *)((longlong)puVar10 + 0x22);
  uStack_f2 = *(undefined2 *)((longlong)puVar10 + 0x26);
  uStack_f0 = (undefined4)puVar10[5];
  uStack_ec = *(undefined1 *)((longlong)puVar10 + 0x2c);
  uStack_ea = (undefined2)*(undefined4 *)((longlong)puVar10 + 0x2e);
  uStack_e8 = (undefined2)((uint)*(undefined4 *)((longlong)puVar10 + 0x2e) >> 0x10);
  plVar9 = FUN_14186aa10((longlong *)auStack_e0,(longlong *)&uStack_118);
  FUN_14028c580(param_1 + 0x5e,plVar9);
  if (lStack_a0 != 0) {
    LOCK();
    *(int *)(lStack_a0 + 0x3c) = *(int *)(lStack_a0 + 0x3c) + -1;
    UNLOCK();
    lStack_a0 = 0;
  }
  FUN_140134500((longlong *)auStack_e0);
  puVar8 = FUN_1402bad40(&ppuStack_128);
  uVar5 = *puVar8;
  uVar13 = puVar8[1];
  *puVar8 = 0;
  puVar8[1] = 0;
  param_1[0x67] = uVar5;
  plVar9 = (longlong *)param_1[0x68];
  param_1[0x68] = uVar13;
  if (plVar9 != (longlong *)0x0) {
    LOCK();
    plVar1 = plVar9 + 1;
    lVar12 = *plVar1;
    *(int *)plVar1 = (int)*plVar1 + -1;
    UNLOCK();
    if ((int)lVar12 == 1) {
      (**(code **)*plVar9)(plVar9);
      LOCK();
      piVar2 = (int *)((longlong)plVar9 + 0xc);
      iVar4 = *piVar2;
      *piVar2 = *piVar2 + -1;
      UNLOCK();
      if (iVar4 == 1) {
        (**(code **)(*plVar9 + 8))(plVar9);
      }
    }
  }
  plVar9 = plStack_120;
  if (plStack_120 != (longlong *)0x0) {
    LOCK();
    plVar1 = plStack_120 + 1;
    lVar12 = *plVar1;
    *(int *)plVar1 = (int)*plVar1 + -1;
    UNLOCK();
    if ((int)lVar12 == 1) {
      (**(code **)*plStack_120)(plStack_120);
      LOCK();
      piVar2 = (int *)((longlong)plVar9 + 0xc);
      iVar4 = *piVar2;
      *piVar2 = *piVar2 + -1;
      UNLOCK();
      if (iVar4 == 1) {
        (**(code **)(*plVar9 + 8))(plVar9);
      }
    }
  }
  ppuStack_128 = (undefined **)&DAT_14302ea78;
  plStack_120 = (longlong *)&DAT_00000005;
  puVar8 = FUN_14014ce00((longlong *)&DAT_1445b2f38,&ppuStack_128);
  if (puVar8 == DAT_1445b2f38) {
    if (DAT_1445b2f30 == 0) {
      puVar10 = &DAT_1445b2f48;
    }
    else {
      ppuStack_128 = extraout_XMM0_Qa_00;
      plStack_120 = extraout_XMM0_Qb_00;
      puVar10 = FUN_14012bba0(DAT_1445b2f30,&ppuStack_128);
    }
  }
  else {
    puVar10 = puVar8 + 8;
  }
  FUN_140130840(&uStack_118,puVar10);
  uStack_f8 = (undefined2)puVar10[4];
  uStack_f6 = *(undefined4 *)((longlong)puVar10 + 0x22);
  uStack_f2 = *(undefined2 *)((longlong)puVar10 + 0x26);
  uStack_f0 = (undefined4)puVar10[5];
  uStack_ec = *(undefined1 *)((longlong)puVar10 + 0x2c);
  uStack_ea = (undefined2)*(undefined4 *)((longlong)puVar10 + 0x2e);
  uStack_e8 = (undefined2)((uint)*(undefined4 *)((longlong)puVar10 + 0x2e) >> 0x10);
  plVar9 = FUN_14186aa10((longlong *)auStack_e0,(longlong *)&uStack_118);
  FUN_14028c580(plVar3,plVar9);
  if (lStack_a0 != 0) {
    LOCK();
    *(int *)(lStack_a0 + 0x3c) = *(int *)(lStack_a0 + 0x3c) + -1;
    UNLOCK();
    lStack_a0 = 0;
  }
  FUN_140134500((longlong *)auStack_e0);
  uVar11 = (uint)((float)*(ushort *)(param_1 + 0x6d) * 0.9);
  uVar7 = (ushort)uVar11;
  if (uVar7 != *(ushort *)(param_1 + 0x6d)) {
    *(ushort *)(param_1 + 0x6d) = uVar7;
    uVar7 = (ushort)(int)((float)(uVar11 & 0xffff) * *(float *)(param_1 + 0x6e));
    if (uVar7 == 0) {
      uVar7 = 1;
    }
    *(ushort *)(param_1 + 0x70) = uVar7;
    if (*(char *)((longlong)param_1 + 0x374) == '\0') {
      if (uVar7 < 0xb) {
        uVar7 = 0xb;
      }
      *(ushort *)(param_1 + 0x70) = uVar7;
    }
    FUN_14186b0d0(plVar3);
  }
  puVar8 = FUN_1402bad40(&ppuStack_128);
  uVar5 = *puVar8;
  uVar13 = puVar8[1];
  *puVar8 = 0;
  puVar8[1] = 0;
  param_1[0x72] = uVar5;
  plVar9 = (longlong *)param_1[0x73];
  param_1[0x73] = uVar13;
  if (plVar9 != (longlong *)0x0) {
    LOCK();
    plVar3 = plVar9 + 1;
    lVar12 = *plVar3;
    *(int *)plVar3 = (int)*plVar3 + -1;
    UNLOCK();
    if ((int)lVar12 == 1) {
      (**(code **)*plVar9)(plVar9);
      LOCK();
      piVar2 = (int *)((longlong)plVar9 + 0xc);
      iVar4 = *piVar2;
      *piVar2 = *piVar2 + -1;
      UNLOCK();
      if (iVar4 == 1) {
        (**(code **)(*plVar9 + 8))(plVar9);
      }
    }
  }
  plVar9 = plStack_120;
  if (plStack_120 != (longlong *)0x0) {
    LOCK();
    plVar3 = plStack_120 + 1;
    lVar12 = *plVar3;
    *(int *)plVar3 = (int)*plVar3 + -1;
    UNLOCK();
    if ((int)lVar12 == 1) {
      (**(code **)*plStack_120)(plStack_120);
      LOCK();
      piVar2 = (int *)((longlong)plVar9 + 0xc);
      iVar4 = *piVar2;
      *piVar2 = *piVar2 + -1;
      UNLOCK();
      if (iVar4 == 1) {
        (**(code **)(*plVar9 + 8))(plVar9);
      }
    }
  }
  ppuStack_128 = (undefined **)&DAT_14302ea78;
  plStack_120 = (longlong *)&DAT_00000005;
  puVar8 = FUN_14014ce00((longlong *)&DAT_1445b2f38,&ppuStack_128);
  if (puVar8 == DAT_1445b2f38) {
    if (DAT_1445b2f30 != 0) {
      ppuStack_128 = extraout_XMM0_Qa_01;
      plStack_120 = extraout_XMM0_Qb_01;
      puVar16 = FUN_14012bba0(DAT_1445b2f30,&ppuStack_128);
    }
  }
  else {
    puVar16 = puVar8 + 8;
  }
  FUN_140130840(&uStack_118,puVar16);
  uStack_f6 = *(undefined4 *)((longlong)puVar16 + 0x22);
  uStack_f2 = *(undefined2 *)((longlong)puVar16 + 0x26);
  uStack_f0 = (undefined4)puVar16[5];
  uStack_ec = *(undefined1 *)((longlong)puVar16 + 0x2c);
  uStack_ea = (undefined2)*(undefined4 *)((longlong)puVar16 + 0x2e);
  uStack_e8 = (undefined2)((uint)*(undefined4 *)((longlong)puVar16 + 0x2e) >> 0x10);
  uStack_f8 = (undefined2)(int)((float)(ushort)puVar16[4] * 0.9);
  FUN_140130840(auStack_e0,&uStack_118);
  uStack_c0 = uStack_f8;
  uStack_be = uStack_f6;
  uStack_ba = uStack_f2;
  uStack_b8 = uStack_f0;
  uStack_b4 = uStack_ec;
  uStack_b2 = CONCAT22(uStack_e8,uStack_ea);
  plVar9 = FUN_14186aa10(alStack_98,(longlong *)auStack_e0);
  FUN_14028c580(param_1 + 0x47,plVar9);
  if (lStack_58 != 0) {
    LOCK();
    *(int *)(lStack_58 + 0x3c) = *(int *)(lStack_58 + 0x3c) + -1;
    UNLOCK();
    lStack_58 = 0;
  }
  FUN_140134500(alStack_98);
  FUN_140134500((longlong *)&uStack_118);
  puVar8 = FUN_1402bad40(&ppuStack_128);
  uVar5 = *puVar8;
  uVar13 = puVar8[1];
  *puVar8 = 0;
  puVar8[1] = 0;
  param_1[0x50] = uVar5;
  plVar9 = (longlong *)param_1[0x51];
  param_1[0x51] = uVar13;
  if (plVar9 != (longlong *)0x0) {
    LOCK();
    plVar3 = plVar9 + 1;
    lVar12 = *plVar3;
    *(int *)plVar3 = (int)*plVar3 + -1;
    UNLOCK();
    if ((int)lVar12 == 1) {
      (**(code **)*plVar9)(plVar9);
      LOCK();
      piVar2 = (int *)((longlong)plVar9 + 0xc);
      iVar4 = *piVar2;
      *piVar2 = *piVar2 + -1;
      UNLOCK();
      if (iVar4 == 1) {
        (**(code **)(*plVar9 + 8))(plVar9);
      }
    }
  }
  plVar9 = plStack_120;
  if (plStack_120 != (longlong *)0x0) {
    LOCK();
    plVar3 = plStack_120 + 1;
    lVar12 = *plVar3;
    *(int *)plVar3 = (int)*plVar3 + -1;
    UNLOCK();
    if ((int)lVar12 == 1) {
      (**(code **)*plStack_120)(plStack_120);
      LOCK();
      piVar2 = (int *)((longlong)plVar9 + 0xc);
      iVar4 = *piVar2;
      *piVar2 = *piVar2 + -1;
      UNLOCK();
      if (iVar4 == 1) {
        (**(code **)(*plVar9 + 8))(plVar9);
      }
    }
  }
  *(undefined4 *)(param_1 + 0x52) = 0xffffffff;
  FUN_14028f9b0((longlong)param_1,uVar13,param_3,param_4);
  pcVar15 = (char *)param_1[0x58];
  pcVar17 = (char *)param_1[0x59];
  if (pcVar15 != pcVar17) {
    do {
      FUN_1402bcf70((longlong)pcVar15);
      pcVar15 = pcVar15 + 0x880;
    } while (pcVar15 != pcVar17);
    pcVar17 = (char *)param_1[0x58];
    param_1[0x59] = pcVar17;
  }
  for (pcVar15 = (char *)param_1[0x58]; pcVar15 != pcVar17; pcVar15 = pcVar15 + 0x880) {
    if ((*(longlong *)(pcVar15 + 0x850) != 0) && (*pcVar15 != '\0')) {
      iVar14 = iVar14 + 1;
    }
  }
  FUN_1418b0a30(param_1,iVar14 != 0);
  return param_1;
}


