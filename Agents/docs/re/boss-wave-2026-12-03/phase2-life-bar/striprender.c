// ===== FUN_14028d130 @ 14028d130 =====

/* WARNING: Removing unreachable block (ram,0x00014028d3ef) */

void FUN_14028d130(ulonglong param_1,ulonglong param_2)

{
  longlong *plVar1;
  float fVar2;
  undefined4 uVar3;
  float fVar4;
  ulonglong uVar5;
  undefined1 **ppuVar6;
  char cVar7;
  undefined4 uVar8;
  uint uVar9;
  longlong lVar10;
  float *pfVar11;
  ulonglong *puVar12;
  undefined8 uVar13;
  longlong lVar14;
  undefined *puVar15;
  undefined8 *puVar16;
  int iVar17;
  float *pfVar18;
  uint *puVar19;
  longlong *plVar20;
  longlong lVar21;
  float *pfVar22;
  undefined4 *puVar23;
  char *pcVar24;
  char *pcVar25;
  undefined1 **ppuVar26;
  ulonglong uVar27;
  undefined1 auVar28 [16];
  undefined1 auVar29 [16];
  float fVar30;
  float fVar31;
  float fVar32;
  float fVar33;
  float fStackX_18;
  ulonglong uStack_1e8;
  ulonglong uStack_1e0;
  float *pfStack_1d8;
  ulonglong uStack_1d0;
  char *pcStack_1c8;
  float fStack_1c0;
  float fStack_1bc;
  undefined8 uStack_1b8;
  float fStack_1b0;
  float fStack_1ac;
  float afStack_1a8 [2];
  float fStack_1a0;
  undefined4 uStack_19c;
  ulonglong uStack_198;
  undefined8 uStack_190;
  undefined4 uStack_188;
  undefined4 uStack_184;
  undefined8 uStack_180;
  undefined4 uStack_178;
  undefined4 uStack_174;
  uint uStack_170;
  undefined4 uStack_16c;
  undefined4 uStack_168;
  undefined4 uStack_164;
  undefined8 uStack_160;
  undefined4 uStack_158;
  undefined4 uStack_154;
  float fStack_150;
  float fStack_14c;
  float fStack_148;
  float fStack_144;
  undefined8 uStack_140;
  undefined4 uStack_138;
  undefined4 uStack_134;
  float fStack_130;
  float fStack_12c;
  float fStack_128;
  float fStack_124;
  undefined1 **ppuStack_120;
  ulonglong uStack_118;
  ulonglong auStack_110 [26];
  
  uVar9 = 0;
  for (pcVar25 = *(char **)(param_1 + 0x2c0); pcVar25 != *(char **)(param_1 + 0x2c8);
      pcVar25 = pcVar25 + 0x880) {
    if ((*(longlong *)(pcVar25 + 0x850) != 0) && (*pcVar25 != '\0')) {
      uVar9 = uVar9 + 1;
    }
  }
  uVar27 = 3;
  if (uVar9 < 3) {
    uVar27 = (ulonglong)uVar9;
  }
  if (uVar27 != 0) {
    uStack_198 = uVar27 - 1;
    pfVar22 = (float *)&DAT_142fa6d48;
    uStack_118 = uVar27;
    if ((*(longlong *)(param_1 + 1000) == 0) ||
       ((*(char *)(*(longlong *)(param_1 + 1000) + 0x88) == '\0' &&
        (cVar7 = (**(code **)(*(longlong *)(param_1 + 0x3e0) + 8))(param_1 + 0x3e0), cVar7 != '\0'))
       )) {
      pfVar18 = (float *)&DAT_142fa6d48;
    }
    else {
      puVar12 = *(ulonglong **)(param_1 + 1000);
      if ((char)puVar12[0x11] == '\0') {
        FUN_14186b780(puVar12);
      }
      pfVar18 = (float *)(puVar12 + 0xd);
    }
    if ((*(longlong *)(param_1 + 0x3c8) != 0) &&
       ((*(char *)(*(longlong *)(param_1 + 0x3c8) + 0x88) != '\0' ||
        (cVar7 = (**(code **)(*(longlong *)(param_1 + 0x3c0) + 8))((longlong *)(param_1 + 0x3c0)),
        cVar7 == '\0')))) {
      puVar12 = *(ulonglong **)(param_1 + 0x3c8);
      if ((char)puVar12[0x11] == '\0') {
        FUN_14186b780(puVar12);
      }
      pfVar22 = (float *)(puVar12 + 0xd);
    }
    auVar28._0_4_ = (*(float *)(param_1 + 0x2e0) - (*pfVar22 - 90.0)) - (*pfVar18 - 90.0);
    if ((*(longlong *)(param_1 + 0x3c8) == 0) ||
       ((*(char *)(*(longlong *)(param_1 + 0x3c8) + 0x88) == '\0' &&
        (cVar7 = (**(code **)(*(longlong *)(param_1 + 0x3c0) + 8))((longlong *)(param_1 + 0x3c0)),
        cVar7 != '\0')))) {
      pfVar22 = (float *)&DAT_142fa6d48;
    }
    else {
      puVar12 = *(ulonglong **)(param_1 + 0x3c8);
      if ((char)puVar12[0x11] == '\0') {
        FUN_14186b780(puVar12);
      }
      pfVar22 = (float *)(puVar12 + 0xd);
    }
    fVar33 = *pfVar22 - 90.0;
    fStack_1bc = fVar33;
    if ((*(longlong *)(param_1 + 0x3f8) == 0) ||
       ((*(char *)(*(longlong *)(param_1 + 0x3f8) + 0x88) == '\0' &&
        (cVar7 = (**(code **)(*(longlong *)(param_1 + 0x3f0) + 8))((longlong *)(param_1 + 0x3f0)),
        cVar7 != '\0')))) {
      pfVar22 = (float *)&DAT_142fa6d4c;
    }
    else {
      puVar12 = *(ulonglong **)(param_1 + 0x3f8);
      if ((char)puVar12[0x11] == '\0') {
        FUN_14186b780(puVar12);
      }
      pfVar22 = (float *)((longlong)puVar12 + 0x6c);
    }
    fVar2 = *pfVar22;
    fVar32 = (auVar28._0_4_ - (float)(uVar27 - 1) * 20.0) / (float)uVar27;
    if ((*(longlong *)(param_1 + 0x3f8) == 0) ||
       ((*(char *)(*(longlong *)(param_1 + 0x3f8) + 0x88) == '\0' &&
        (cVar7 = (**(code **)(*(longlong *)(param_1 + 0x3f0) + 8))((longlong *)(param_1 + 0x3f0)),
        cVar7 != '\0')))) {
      pfVar22 = (float *)&DAT_142fa6d4c;
    }
    else {
      puVar12 = *(ulonglong **)(param_1 + 0x3f8);
      if ((char)puVar12[0x11] == '\0') {
        FUN_14186b780(puVar12);
      }
      pfVar22 = (float *)((longlong)puVar12 + 0x6c);
    }
    fStack_1ac = *pfVar22 + 50.0;
    fStack_1b0 = fVar33 + auVar28._0_4_;
    uStack_1b8 = (char *)CONCAT44(0x42400000,fVar33);
    FUN_14184a4c0((float *)param_2,(float *)&uStack_1b8,-0x1000000);
    pcVar25 = *(char **)(param_1 + 0x2c8);
    pcStack_1c8 = *(char **)(param_1 + 0x2c0);
    uVar27 = uVar27 - 1;
    fStackX_18 = fVar33;
    uStack_1b8 = pcVar25;
    if (pcStack_1c8 != pcVar25) {
      do {
        pcVar24 = pcStack_1c8;
        if (((*pcStack_1c8 != '\0') && (*(longlong *)(pcStack_1c8 + 0x850) != 0)) &&
           (pcStack_1c8[1] != '\0')) {
          if (0.0 < *(float *)(pcStack_1c8 + 4)) {
            lVar10 = *(longlong *)(param_1 + 0x3f8);
            uVar8 = 0;
            if (lVar10 == 0) {
LAB_14028d59e:
              pfVar22 = (float *)&DAT_142fa6d48;
            }
            else {
              if (*(char *)(lVar10 + 0x88) == '\0') {
                lVar10 = (**(code **)(*(longlong *)(param_1 + 0x3f0) + 8))(param_1 + 0x3f0);
                uVar8 = (undefined4)lVar10;
                if ((char)lVar10 != '\0') goto LAB_14028d59e;
              }
              uVar8 = (undefined4)lVar10;
              puVar12 = *(ulonglong **)(param_1 + 0x3f8);
              if ((char)puVar12[0x11] == '\0') {
                uVar8 = FUN_14186b780(puVar12);
              }
              pfVar22 = (float *)(puVar12 + 0xd);
            }
            auVar28._0_4_ = *(float *)(pcVar24 + 4) * *pfVar22;
            iVar17 = (int)auVar28._0_4_;
            if ((iVar17 != -0x80000000) && ((float)iVar17 != auVar28._0_4_)) {
              auVar28._4_4_ = auVar28._0_4_;
              auVar28._8_8_ = 0;
              uVar9 = movmskps(uVar8,auVar28);
              auVar28._0_4_ = (float)(int)(iVar17 + (uVar9 & 1 ^ 1));
            }
            if ((*(longlong *)(param_1 + 0x3f8) == 0) ||
               ((*(char *)(*(longlong *)(param_1 + 0x3f8) + 0x88) == '\0' &&
                (cVar7 = (**(code **)(*(longlong *)(param_1 + 0x3f0) + 8))(), cVar7 != '\0')))) {
              puVar23 = &DAT_142fa6d4c;
            }
            else {
              puVar12 = *(ulonglong **)(param_1 + 0x3f8);
              if ((char)puVar12[0x11] == '\0') {
                FUN_14186b780(puVar12);
              }
              puVar23 = (undefined4 *)((longlong)puVar12 + 100);
            }
            uStack_184 = *puVar23;
            uStack_190 = 0;
            uStack_188 = (undefined4)(longlong)auVar28._0_4_;
            FUN_14184b500(param_2,(longlong *)(param_1 + 0x3f0),fVar33,48.0,
                          fVar32 * *(float *)(pcVar24 + 4),fVar2,0.0,0.0,0.0,(uint *)&uStack_190,
                          '\0','\0');
          }
          lVar10 = FUN_14013e0d0(*(longlong *)(pcVar24 + 0x850));
          if ((lVar10 != 0) && (0.0 < *(float *)(pcVar24 + 0x10))) {
            fVar30 = *(float *)(pcVar24 + 0x10) / (float)*(int *)(lVar10 + 0x1a4);
            auVar29._0_4_ = fVar32 * *(float *)(pcVar24 + 4) + fVar33;
            auVar28._0_4_ = auVar29._0_4_ - fVar32 * fVar30;
            if (auVar28._0_4_ <= fVar33) {
              auVar28._0_4_ = fVar33;
            }
            FUN_14184b6a0(param_2,(longlong *)(param_1 + 0x460),auVar28._0_4_,48.0,
                          auVar29._0_4_ - auVar28._0_4_,fVar2);
            if (fVar30 < 0.99) {
              plVar1 = (longlong *)(param_1 + 0x470);
              fVar30 = auVar28._0_4_ - 10.0;
              auVar29._0_4_ = fVar32 * *(float *)(pcVar24 + 4) + fVar33 + 10.0;
              if (auVar28._0_4_ != fVar33) {
                FUN_14184ad30(param_2,plVar1,fVar30,48.0);
              }
              FUN_14184bcb0(param_2,plVar1,auVar29._0_4_,48.0,-1.0,1.0,0.0,0.0,0.0,&DAT_1430310f0,
                            '\0','\0');
              fVar31 = (auVar29._0_4_ - 10.0) - (fVar30 + 10.0);
              if ((*(longlong *)(param_1 + 0x478) == 0) ||
                 ((*(char *)(*(longlong *)(param_1 + 0x478) + 0x88) == '\0' &&
                  (cVar7 = (**(code **)(*plVar1 + 8))(plVar1), cVar7 != '\0')))) {
                pfVar22 = (float *)&DAT_142fa6d48;
              }
              else {
                puVar12 = *(ulonglong **)(param_1 + 0x478);
                if ((char)puVar12[0x11] == '\0') {
                  FUN_14186b780(puVar12);
                }
                pfVar22 = (float *)(puVar12 + 0xd);
              }
              fStack_1c0 = 0.0;
              if ((*(longlong *)(param_1 + 0x478) == 0) ||
                 ((*(char *)(*(longlong *)(param_1 + 0x478) + 0x88) == '\0' &&
                  (cVar7 = (**(code **)(*(longlong *)(param_1 + 0x470) + 8))
                                     ((longlong *)(param_1 + 0x470)), cVar7 != '\0')))) {
                pfVar18 = (float *)&DAT_142fa6d48;
              }
              else {
                puVar12 = *(ulonglong **)(param_1 + 0x478);
                if ((char)puVar12[0x11] == '\0') {
                  FUN_14186b780(puVar12);
                }
                pfVar18 = (float *)(puVar12 + 0xd);
              }
              pfVar11 = &fStack_1c0;
              if (0.0 < *pfVar22) {
                pfVar11 = pfVar22;
              }
              fVar4 = *pfVar11;
              if (fVar31 <= *pfVar11) {
                fVar4 = fVar31;
              }
              fVar31 = (fVar4 / *pfVar18) * 255.0;
              if (9.223372e+18 <= fVar31) {
                fVar31 = fVar31 - 9.223372e+18;
              }
              if (DAT_1445b31a0 == DAT_1445b31a8) {
                FUN_14014d100((longlong *)&DAT_1445b3198,(longlong)DAT_1445b31a0,&DAT_1445b3184);
              }
              else {
                *DAT_1445b31a0 = DAT_1445b3184;
                DAT_1445b31a0 = DAT_1445b31a0 + 1;
              }
              DAT_1445b3184 = (int)(longlong)fVar31 * 0x1000000 | 0xffffff;
              FUN_141834970(&DAT_1445b3180);
              if (auVar28._0_4_ != fVar33) {
                FUN_14184ad30(param_2,(longlong *)(param_1 + 0x480),fVar30,48.0);
              }
              FUN_14184bcb0(param_2,(longlong *)(param_1 + 0x480),auVar29._0_4_,48.0,-1.0,1.0,0.0,
                            0.0,0.0,&DAT_1430310f0,'\0','\0');
              DAT_1445b31a0 = DAT_1445b31a0 + -1;
              DAT_1445b3184 = *DAT_1445b31a0;
              FUN_141834970(&DAT_1445b3180);
            }
          }
          if ((0.0 < *(float *)(pcVar24 + 8)) && (pcVar24[0xc] == '\0')) {
            lVar10 = *(longlong *)(param_1 + 0x408);
            uVar8 = 0;
            if (lVar10 == 0) {
LAB_14028da0e:
              pfVar22 = (float *)&DAT_142fa6d48;
            }
            else {
              if (*(char *)(lVar10 + 0x88) == '\0') {
                lVar10 = (**(code **)(*(longlong *)(param_1 + 0x400) + 8))
                                   ((longlong *)(param_1 + 0x400));
                uVar8 = (undefined4)lVar10;
                if ((char)lVar10 != '\0') goto LAB_14028da0e;
              }
              uVar8 = (undefined4)lVar10;
              puVar12 = *(ulonglong **)(param_1 + 0x408);
              if ((char)puVar12[0x11] == '\0') {
                uVar8 = FUN_14186b780(puVar12);
              }
              pfVar22 = (float *)(puVar12 + 0xd);
            }
            auVar29._0_4_ = *(float *)(pcVar24 + 8) * *pfVar22;
            iVar17 = (int)auVar29._0_4_;
            if ((iVar17 != -0x80000000) && ((float)iVar17 != auVar29._0_4_)) {
              auVar29._4_4_ = auVar29._0_4_;
              auVar29._8_8_ = 0;
              uVar9 = movmskps(uVar8,auVar29);
              auVar29._0_4_ = (float)(int)(iVar17 + (uVar9 & 1 ^ 1));
            }
            if ((*(longlong *)(param_1 + 0x408) == 0) ||
               ((*(char *)(*(longlong *)(param_1 + 0x408) + 0x88) == '\0' &&
                (cVar7 = (**(code **)(*(longlong *)(param_1 + 0x400) + 8))
                                   ((longlong *)(param_1 + 0x400)), cVar7 != '\0')))) {
              puVar23 = &DAT_142fa6d4c;
            }
            else {
              puVar12 = *(ulonglong **)(param_1 + 0x408);
              if ((char)puVar12[0x11] == '\0') {
                FUN_14186b780(puVar12);
              }
              puVar23 = (undefined4 *)((longlong)puVar12 + 100);
            }
            uStack_174 = *puVar23;
            uStack_180 = 0;
            uStack_178 = (undefined4)(longlong)auVar29._0_4_;
            FUN_14184b500(param_2,(longlong *)(param_1 + 0x400),fVar33,48.0,
                          fVar32 * *(float *)(pcVar24 + 8),fVar2,0.0,0.0,0.0,(uint *)&uStack_180,
                          '\0','\0');
            if (*(float *)(pcVar24 + 8) != 1.0) {
              if ((*(longlong *)(param_1 + 0x418) == 0) ||
                 ((*(char *)(*(longlong *)(param_1 + 0x418) + 0x88) == '\0' &&
                  (cVar7 = (**(code **)(*(longlong *)(param_1 + 0x410) + 8))
                                     ((longlong *)(param_1 + 0x410)), cVar7 != '\0')))) {
                puVar12 = (ulonglong *)&DAT_142fa6d48;
              }
              else {
                puVar12 = *(ulonglong **)(param_1 + 0x418);
                if ((char)puVar12[0x11] == '\0') {
                  FUN_14186b780(puVar12);
                }
                puVar12 = puVar12 + 0xc;
              }
              auVar28._0_4_ = fVar32 * *(float *)(pcVar24 + 8) - (float)(uint)*puVar12;
              if (auVar28._0_4_ <= 0.0) {
                auVar28._0_4_ = 0.0;
              }
              if ((*(longlong *)(param_1 + 0x418) == 0) ||
                 ((*(char *)(*(longlong *)(param_1 + 0x418) + 0x88) == '\0' &&
                  (cVar7 = (**(code **)(*(longlong *)(param_1 + 0x410) + 8))
                                     ((longlong *)(param_1 + 0x410)), cVar7 != '\0')))) {
                puVar23 = &DAT_142fa6d4c;
              }
              else {
                puVar12 = *(ulonglong **)(param_1 + 0x418);
                if ((char)puVar12[0x11] == '\0') {
                  FUN_14186b780(puVar12);
                }
                puVar23 = (undefined4 *)((longlong)puVar12 + 100);
              }
              uVar8 = *puVar23;
              if ((*(longlong *)(param_1 + 0x418) == 0) ||
                 ((*(char *)(*(longlong *)(param_1 + 0x418) + 0x88) == '\0' &&
                  (cVar7 = (**(code **)(*(longlong *)(param_1 + 0x410) + 8))
                                     ((longlong *)(param_1 + 0x410)), cVar7 != '\0')))) {
                puVar12 = (ulonglong *)&DAT_142fa6d48;
              }
              else {
                puVar12 = *(ulonglong **)(param_1 + 0x418);
                if ((char)puVar12[0x11] == '\0') {
                  FUN_14186b780(puVar12);
                }
                puVar12 = puVar12 + 0xc;
              }
              uVar3 = (undefined4)*puVar12;
              if ((*(longlong *)(param_1 + 0x418) == 0) ||
                 ((*(char *)(*(longlong *)(param_1 + 0x418) + 0x88) == '\0' &&
                  (cVar7 = (**(code **)(*(longlong *)(param_1 + 0x410) + 8))
                                     ((longlong *)(param_1 + 0x410)), cVar7 != '\0')))) {
                pfVar22 = (float *)&DAT_142fa6d48;
              }
              else {
                puVar12 = *(ulonglong **)(param_1 + 0x418);
                if ((char)puVar12[0x11] == '\0') {
                  FUN_14186b780(puVar12);
                }
                pfVar22 = (float *)(puVar12 + 0xd);
              }
              afStack_1a8[0] = fVar32 * *(float *)(pcStack_1c8 + 8);
              pfVar18 = afStack_1a8;
              if (*pfVar22 <= afStack_1a8[0] && afStack_1a8[0] != *pfVar22) {
                pfVar18 = pfVar22;
              }
              if ((*(longlong *)(param_1 + 0x418) == 0) ||
                 ((*(char *)(*(longlong *)(param_1 + 0x418) + 0x88) == '\0' &&
                  (cVar7 = (**(code **)(*(longlong *)(param_1 + 0x410) + 8))
                                     ((longlong *)(param_1 + 0x410)), cVar7 != '\0')))) {
                pfVar22 = (float *)&DAT_142fa6d48;
              }
              else {
                puVar12 = *(ulonglong **)(param_1 + 0x418);
                if ((char)puVar12[0x11] == '\0') {
                  FUN_14186b780(puVar12);
                }
                pfVar22 = (float *)(puVar12 + 0xd);
              }
              uStack_16c = 0;
              uStack_170 = (uint)(longlong)(*pfVar22 - *pfVar18);
              uStack_168 = uVar3;
              uStack_164 = uVar8;
              if ((*(longlong *)(param_1 + 0x418) == 0) ||
                 ((*(char *)(*(longlong *)(param_1 + 0x418) + 0x88) == '\0' &&
                  (cVar7 = (**(code **)(*(longlong *)(param_1 + 0x410) + 8))
                                     ((longlong *)(param_1 + 0x410)), cVar7 != '\0')))) {
                pfVar22 = (float *)&DAT_142fa6d48;
              }
              else {
                puVar12 = *(ulonglong **)(param_1 + 0x418);
                if ((char)puVar12[0x11] == '\0') {
                  FUN_14186b780(puVar12);
                }
                pfVar22 = (float *)(puVar12 + 0xd);
              }
              pcVar24 = pcStack_1c8;
              auVar29._0_4_ = *pfVar22;
              if (fVar32 * *(float *)(pcStack_1c8 + 8) <= *pfVar22) {
                auVar29._0_4_ = fVar32 * *(float *)(pcStack_1c8 + 8);
              }
              FUN_14184b500(param_2,(longlong *)(param_1 + 0x410),auVar28._0_4_ + fVar33,48.0,
                            auVar29._0_4_,fVar2,0.0,0.0,0.0,&uStack_170,'\0','\0');
            }
          }
          FUN_1400f33d0(param_1,(float *)&ppuStack_120);
          ppuVar6 = ppuStack_120;
          auVar28._0_4_ = fVar32 * 0.5 + fVar33;
          uVar13 = CONCAT44(fVar2 * 0.5 + 48.0,auVar28._0_4_);
          ppuVar26 = ppuStack_120;
          FUN_14028a670((longlong)(pcVar24 + 0x18),param_2,uVar13,ppuStack_120);
          if (*(char *)(param_1 + 0x2e8) != '\0') {
            if (pcVar24[0x7a8] != '\0') {
              puVar12 = FUN_140293120(auStack_110,*(longlong *)(pcVar24 + 0x850),uVar13,ppuVar26);
              uStack_1e8 = *puVar12;
              uStack_1e0 = puVar12[1];
              pfStack_1d8 = (float *)puVar12[2];
              uStack_1d0 = puVar12[3];
              puVar12[2] = 0;
              puVar12[3] = 7;
              *(undefined2 *)puVar12 = 0;
              uVar13 = FUN_1418ae9d0((longlong)(pcVar24 + 0x3e0),(longlong *)&uStack_1e8);
              if ((char)uVar13 != '\0') {
                pcVar24[0x770] = '\x01';
              }
              FUN_140134500((longlong *)puVar12);
              pcVar24[0x7a8] = '\0';
            }
            FUN_14028a670((longlong)(pcVar24 + 0x3e0),param_2,CONCAT44(fVar2 + 96.0,auVar28._0_4_),
                          ppuVar6);
          }
          uVar27 = FUN_140295700((longlong)(pcVar24 + 0x7c8));
          plVar1 = *(longlong **)(pcVar24 + 0x828);
          plVar20 = *(longlong **)(pcVar24 + 0x820);
          auVar29._0_4_ = fVar2 + 96.0 + *(float *)(pcVar24 + 0x778);
          auVar28._0_4_ = (fVar32 - ((float)uVar27 * 70.0 - -20.0)) * 0.5 + fVar33;
          if (plVar20 != plVar1) {
            do {
              if ((*plVar20 != 0) && (*(char *)(*plVar20 + 0x118) == '\x02')) {
                lVar21 = plVar20[3];
                FUN_1418af000(lVar21);
                lVar10 = lVar21 + 0x218;
                if (7 < *(ulonglong *)(lVar21 + 0x230)) {
                  lVar10 = *(longlong *)(lVar21 + 0x218);
                }
                if ((*(longlong *)(lVar21 + 0x228) == 0) || (lVar10 == 0)) {
                  cVar7 = (**(code **)(plVar20[1] + 8))(plVar20 + 1);
                  if (cVar7 == '\0') {
                    if ((plVar20[2] == 0) ||
                       ((*(char *)(plVar20[2] + 0x88) == '\0' &&
                        (cVar7 = (**(code **)(plVar20[1] + 8))(plVar20 + 1), cVar7 != '\0')))) {
                      pfVar22 = (float *)&DAT_142fa6d48;
                    }
                    else {
                      puVar12 = (ulonglong *)plVar20[2];
                      if ((char)puVar12[0x11] == '\0') {
                        FUN_14186b780(puVar12);
                      }
                      pfVar22 = (float *)(puVar12 + 0xd);
                    }
                    FUN_14184bcb0(param_2,plVar20 + 1,auVar28._0_4_ + 19.0,auVar29._0_4_ + 13.0,
                                  ((auVar28._0_4_ + 71.0) - (auVar28._0_4_ + 19.0)) / *pfVar22,
                                  ((auVar29._0_4_ + 65.0) - (auVar29._0_4_ + 13.0)) / pfVar22[1],0.0
                                  ,0.0,0.0,&DAT_1430310f0,'\0','\0');
                  }
                  FUN_14184bcb0(param_2,(longlong *)(param_1 + 0x4a0),auVar28._0_4_,
                                auVar29._0_4_ - 4.0,1.0,1.0,0.0,0.0,0.0,&DAT_1430310f0,'\0','\0');
                }
                else {
                  if ((plVar20[2] == 0) ||
                     ((*(char *)(plVar20[2] + 0x88) == '\0' &&
                      (cVar7 = (**(code **)(plVar20[1] + 8))(plVar20 + 1), cVar7 != '\0')))) {
                    puVar12 = (ulonglong *)&DAT_142fa6d48;
                  }
                  else {
                    puVar12 = (ulonglong *)plVar20[2];
                    if ((char)puVar12[0x11] == '\0') {
                      FUN_14186b780(puVar12);
                    }
                    puVar12 = puVar12 + 0xc;
                  }
                  uVar27 = *puVar12;
                  if ((plVar20[2] == 0) ||
                     ((*(char *)(plVar20[2] + 0x88) == '\0' &&
                      (cVar7 = (**(code **)(plVar20[1] + 8))(plVar20 + 1), cVar7 != '\0')))) {
                    puVar19 = &DAT_142fa6d4c;
                  }
                  else {
                    puVar12 = (ulonglong *)plVar20[2];
                    if ((char)puVar12[0x11] == '\0') {
                      FUN_14186b780(puVar12);
                    }
                    puVar19 = (uint *)((longlong)puVar12 + 100);
                  }
                  uStack_160 = 0;
                  uStack_154 = (undefined4)(longlong)((float)*puVar19 * 0.7307692);
                  uStack_158 = (int)uVar27;
                  FUN_14184b500(param_2,plVar20 + 1,auVar28._0_4_ + 19.0,auVar29._0_4_ + 13.0,
                                (auVar28._0_4_ + 71.0) - (auVar28._0_4_ + 19.0),
                                (auVar29._0_4_ + 51.0) - (auVar29._0_4_ + 13.0),0.0,0.0,0.0,
                                (uint *)&uStack_160,'\0','\0');
                  FUN_14184bcb0(param_2,(longlong *)(param_1 + 0x490),auVar28._0_4_,auVar29._0_4_,
                                1.0,1.0,0.0,0.0,0.0,&DAT_1430310f0,'\0','\0');
                  lVar10 = plVar20[3];
                  fStack_150 = auVar28._0_4_ + 17.0;
                  uStack_1e0 = 0;
                  fStack_14c = auVar29._0_4_ + 54.0;
                  pfStack_1d8 = (float *)((ulonglong)pfStack_1d8 & 0xffffffffffff0000);
                  uStack_1e8 = 0xffffffff;
                  fStack_148 = auVar28._0_4_ + 76.0;
                  fStack_144 = auVar29._0_4_ + 84.0;
                  FUN_1418af000(lVar10);
                  lVar21 = plVar20[3];
                  uVar13 = *(undefined8 *)(lVar10 + 0x180);
                  FUN_1418af000(lVar21);
                  FUN_14015dd60(param_2,lVar21 + 0x78,0,(longlong)(int)uVar13,&fStack_150,1,
                                &uStack_1e8,0);
                }
                auVar28._0_4_ = auVar28._0_4_ + 70.0;
              }
              plVar20 = plVar20 + 4;
            } while (plVar20 != plVar1);
            pcVar24 = pcStack_1c8;
            fVar33 = fStackX_18;
          }
          lVar10 = *(longlong *)(pcVar24 + 0x840);
          lVar21 = *(longlong *)(pcVar24 + 0x838);
          if (lVar21 != lVar10) {
            do {
              if ((*(char *)(lVar21 + 0x30) != '\0') && (*(int *)(lVar21 + 0x10) != 0)) {
                FUN_1418af000(lVar21 + 0x48);
                lVar14 = lVar21 + 0x260;
                if (7 < *(ulonglong *)(lVar21 + 0x278)) {
                  lVar14 = *(longlong *)(lVar21 + 0x260);
                }
                if ((*(longlong *)(lVar21 + 0x270) == 0) || (lVar14 == 0)) {
                  cVar7 = (**(code **)(*(longlong *)(lVar21 + 0x38) + 8))(lVar21 + 0x38);
                  if (cVar7 == '\0') {
                    if ((*(longlong *)(lVar21 + 0x40) == 0) ||
                       ((*(char *)(*(longlong *)(lVar21 + 0x40) + 0x88) == '\0' &&
                        (cVar7 = (**(code **)(*(longlong *)(lVar21 + 0x38) + 8))(lVar21 + 0x38),
                        cVar7 != '\0')))) {
                      pfVar22 = (float *)&DAT_142fa6d48;
                    }
                    else {
                      puVar12 = *(ulonglong **)(lVar21 + 0x40);
                      if ((char)puVar12[0x11] == '\0') {
                        FUN_14186b780(puVar12);
                      }
                      pfVar22 = (float *)(puVar12 + 0xd);
                    }
                    FUN_14184bcb0(param_2,(longlong *)(lVar21 + 0x38),auVar28._0_4_ + 19.0,
                                  auVar29._0_4_ + 13.0,
                                  ((auVar28._0_4_ + 71.0) - (auVar28._0_4_ + 19.0)) / *pfVar22,
                                  ((auVar29._0_4_ + 65.0) - (auVar29._0_4_ + 13.0)) / pfVar22[1],0.0
                                  ,0.0,0.0,&DAT_1430310f0,'\0','\0');
                  }
                  FUN_14184bcb0(param_2,(longlong *)(param_1 + 0x4a0),auVar28._0_4_,
                                auVar29._0_4_ - 4.0,1.0,1.0,0.0,0.0,0.0,&DAT_1430310f0,'\0','\0');
                }
                else {
                  if ((*(longlong *)(lVar21 + 0x40) == 0) ||
                     ((*(char *)(*(longlong *)(lVar21 + 0x40) + 0x88) == '\0' &&
                      (cVar7 = (**(code **)(*(longlong *)(lVar21 + 0x38) + 8))(lVar21 + 0x38),
                      cVar7 != '\0')))) {
                    puVar12 = (ulonglong *)&DAT_142fa6d48;
                  }
                  else {
                    puVar12 = *(ulonglong **)(lVar21 + 0x40);
                    if ((char)puVar12[0x11] == '\0') {
                      FUN_14186b780(puVar12);
                    }
                    puVar12 = puVar12 + 0xc;
                  }
                  uVar27 = *puVar12;
                  if ((*(longlong *)(lVar21 + 0x40) == 0) ||
                     ((*(char *)(*(longlong *)(lVar21 + 0x40) + 0x88) == '\0' &&
                      (cVar7 = (**(code **)(*(longlong *)(lVar21 + 0x38) + 8))(lVar21 + 0x38),
                      cVar7 != '\0')))) {
                    puVar19 = &DAT_142fa6d4c;
                  }
                  else {
                    puVar12 = *(ulonglong **)(lVar21 + 0x40);
                    if ((char)puVar12[0x11] == '\0') {
                      FUN_14186b780(puVar12);
                    }
                    puVar19 = (uint *)((longlong)puVar12 + 100);
                  }
                  uStack_140 = 0;
                  uStack_134 = (undefined4)(longlong)((float)*puVar19 * 0.7307692);
                  uStack_138 = (int)uVar27;
                  FUN_14184b500(param_2,(longlong *)(lVar21 + 0x38),auVar28._0_4_ + 19.0,
                                auVar29._0_4_ + 13.0,(auVar28._0_4_ + 71.0) - (auVar28._0_4_ + 19.0)
                                ,(auVar29._0_4_ + 51.0) - (auVar29._0_4_ + 13.0),0.0,0.0,0.0,
                                (uint *)&uStack_140,'\0','\0');
                  FUN_14184bcb0(param_2,(longlong *)(param_1 + 0x490),auVar28._0_4_,auVar29._0_4_,
                                1.0,1.0,0.0,0.0,0.0,&DAT_1430310f0,'\0','\0');
                  uStack_1e8 = 0xffffffff;
                  fStack_130 = auVar28._0_4_ + 17.0;
                  uStack_1e0 = 0;
                  fStack_12c = auVar29._0_4_ + 54.0;
                  pfStack_1d8 = (float *)((ulonglong)pfStack_1d8 & 0xffffffffffff0000);
                  fStack_128 = auVar28._0_4_ + 76.0;
                  fStack_124 = auVar29._0_4_ + 84.0;
                  FUN_1418af000(lVar21 + 0x48);
                  uVar13 = *(undefined8 *)(lVar21 + 0x1c8);
                  FUN_1418af000(lVar21 + 0x48);
                  FUN_14015dd60(param_2,lVar21 + 0xc0,0,(longlong)(int)uVar13,&fStack_130,1,
                                &uStack_1e8,0);
                }
                auVar28._0_4_ = auVar28._0_4_ + 70.0;
              }
              lVar21 = lVar21 + 0x330;
            } while (lVar21 != lVar10);
            pcVar24 = pcStack_1c8;
            fVar33 = fStackX_18;
          }
          pfStack_1d8 = &fStack_1a0;
          uStack_19c = 0x42f80000;
          fStack_1a0 = (fVar32 + fVar33) - 35.0;
          uStack_1e8 = param_2;
          uStack_1e0 = param_1;
          FUN_14028ef10(&uStack_1e8,0,*(int *)(pcVar24 + 0x7b8),3);
          FUN_14028ef10(&uStack_1e8,3,*(int *)(pcVar24 + 0x7b4),3);
          FUN_14028ef10(&uStack_1e8,1,*(int *)(pcVar24 + 0x7b0),3);
          FUN_14028ef10(&uStack_1e8,2,*(int *)(pcVar24 + 0x7ac),3);
          FUN_14028ef10(&uStack_1e8,4,*(int *)(pcVar24 + 0x7bc),3);
          FUN_14028ef10(&uStack_1e8,0,*(int *)(pcVar24 + 0x7b8),1);
          FUN_14028ef10(&uStack_1e8,3,*(int *)(pcVar24 + 0x7b4),1);
          FUN_14028ef10(&uStack_1e8,1,*(int *)(pcVar24 + 0x7b0),1);
          FUN_14028ef10(&uStack_1e8,2,*(int *)(pcVar24 + 0x7ac),1);
          FUN_14028ef10(&uStack_1e8,4,*(int *)(pcVar24 + 0x7bc),1);
          FUN_14028ef10(&uStack_1e8,0,*(int *)(pcVar24 + 0x7b8),2);
          FUN_14028ef10(&uStack_1e8,3,*(int *)(pcVar24 + 0x7b4),2);
          FUN_14028ef10(&uStack_1e8,1,*(int *)(pcVar24 + 0x7b0),2);
          FUN_14028ef10(&uStack_1e8,2,*(int *)(pcVar24 + 0x7ac),2);
          fVar33 = fVar33 + fVar32 + 20.0;
          pcVar25 = uStack_1b8;
          fStackX_18 = fVar33;
        }
        pcStack_1c8 = pcVar24 + 0x880;
      } while (pcStack_1c8 != pcVar25);
      uVar27 = uStack_198;
      fVar33 = fStack_1bc;
    }
    FUN_14184ad30(param_2,(longlong *)(param_1 + 0x3c0),0.0,0.0);
    if ((*(longlong *)(param_1 + 0x3c8) == 0) ||
       ((*(char *)(*(longlong *)(param_1 + 0x3c8) + 0x88) == '\0' &&
        (cVar7 = (**(code **)(*(longlong *)(param_1 + 0x3c0) + 8))(param_1 + 0x3c0), cVar7 != '\0'))
       )) {
      pfVar22 = (float *)&DAT_142fa6d48;
    }
    else {
      puVar12 = *(ulonglong **)(param_1 + 0x3c8);
      if ((char)puVar12[0x11] == '\0') {
        FUN_14186b780(puVar12);
      }
      pfVar22 = (float *)(puVar12 + 0xd);
    }
    FUN_14184ad30(param_2,(longlong *)(param_1 + 0x3d0),*pfVar22,0.0);
    if ((*(longlong *)(param_1 + 1000) == 0) ||
       ((*(char *)(*(longlong *)(param_1 + 1000) + 0x88) == '\0' &&
        (cVar7 = (**(code **)(*(longlong *)(param_1 + 0x3e0) + 8))(param_1 + 0x3e0), cVar7 != '\0'))
       )) {
      pfVar22 = (float *)&DAT_142fa6d48;
    }
    else {
      puVar12 = *(ulonglong **)(param_1 + 1000);
      if ((char)puVar12[0x11] == '\0') {
        FUN_14186b780(puVar12);
      }
      pfVar22 = (float *)(puVar12 + 0xd);
    }
    FUN_14184ad30(param_2,(longlong *)(param_1 + 0x3e0),*(float *)(param_1 + 0x2e0) - *pfVar22,0.0);
    uVar5 = uStack_198;
    if ((1 < uStack_118) && (iVar17 = 1, uVar27 != 0)) {
      do {
        if ((*(longlong *)(param_1 + 0x3b8) == 0) ||
           ((*(char *)(*(longlong *)(param_1 + 0x3b8) + 0x88) == '\0' &&
            (cVar7 = (**(code **)(*(longlong *)(param_1 + 0x3b0) + 8))
                               ((longlong *)(param_1 + 0x3b0)), cVar7 != '\0')))) {
          pfVar22 = (float *)&DAT_142fa6d48;
        }
        else {
          puVar12 = *(ulonglong **)(param_1 + 0x3b8);
          if ((char)puVar12[0x11] == '\0') {
            FUN_14186b780(puVar12);
          }
          pfVar22 = (float *)(puVar12 + 0xd);
        }
        FUN_14184ad30(param_2,(longlong *)(param_1 + 0x3b0),
                      ((float)iVar17 * (fVar32 + 10.0) + fVar33) - *pfVar22 * 0.5,48.0);
        iVar17 = iVar17 + 1;
      } while ((ulonglong)(longlong)iVar17 <= uVar5);
    }
    pcVar25 = *(char **)(param_1 + 0x2c8);
    for (pcVar24 = *(char **)(param_1 + 0x2c0); pcVar24 != pcVar25; pcVar24 = pcVar24 + 0x880) {
      if ((*pcVar24 != '\0') && (*(longlong *)(pcVar24 + 0x850) != 0)) {
        if (pcVar24[0xd] != '\0') {
          lVar10 = *(longlong *)(pcVar24 + 0x860);
          if (lVar10 == 0) {
            auVar28._0_4_ = 255.0;
          }
          else {
            auVar28._0_4_ =
                 ((*(float *)(lVar10 + 0x18) - *(float *)(lVar10 + 0x1c)) /
                 *(float *)(lVar10 + 0x18)) * 94.35 + 58.65;
          }
          DAT_1445b31e0 = 1;
          puVar15 = FUN_1410279a0();
          puVar23 = (undefined4 *)
                    FUN_1429b3840(*(undefined8 **)
                                   (*(longlong *)(puVar15 + 8) + 0xf18 +
                                   (longlong)*(int *)(*(longlong *)(puVar15 + 8) + 0xf28) * 8),8);
          *puVar23 = 8;
          puVar23[1] = 1;
          if (9.223372e+18 <= auVar28._0_4_) {
            auVar28._0_4_ = auVar28._0_4_ - 9.223372e+18;
          }
          if (DAT_1445b31a0 == DAT_1445b31a8) {
            FUN_14014d100((longlong *)&DAT_1445b3198,(longlong)DAT_1445b31a0,&DAT_1445b3184);
          }
          else {
            *DAT_1445b31a0 = DAT_1445b3184;
            DAT_1445b31a0 = DAT_1445b31a0 + 1;
          }
          DAT_1445b3184 = (int)(longlong)auVar28._0_4_ * 0x1000000 | 0xe5e5e5;
          FUN_141834970(&DAT_1445b3180);
          if ((*(longlong *)(param_1 + 0x448) == 0) ||
             ((*(char *)(*(longlong *)(param_1 + 0x448) + 0x88) == '\0' &&
              (cVar7 = (**(code **)(*(longlong *)(param_1 + 0x440) + 8))
                                 ((longlong *)(param_1 + 0x440)), cVar7 != '\0')))) {
            pfVar22 = (float *)&DAT_142fa6d4c;
          }
          else {
            puVar12 = *(ulonglong **)(param_1 + 0x448);
            if ((char)puVar12[0x11] == '\0') {
              FUN_14186b780(puVar12);
            }
            pfVar22 = (float *)((longlong)puVar12 + 0x6c);
          }
          auVar28._0_4_ = *pfVar22;
          if ((*(longlong *)(param_1 + 0x448) == 0) ||
             ((*(char *)(*(longlong *)(param_1 + 0x448) + 0x88) == '\0' &&
              (cVar7 = (**(code **)(*(longlong *)(param_1 + 0x440) + 8))
                                 ((longlong *)(param_1 + 0x440)), cVar7 != '\0')))) {
            pfVar22 = (float *)&DAT_142fa6d4c;
          }
          else {
            puVar12 = *(ulonglong **)(param_1 + 0x448);
            if ((char)puVar12[0x11] == '\0') {
              FUN_14186b780(puVar12);
            }
            pfVar22 = (float *)((longlong)puVar12 + 0x6c);
          }
          FUN_14184b1b0(param_2,(longlong *)(param_1 + 0x440),fVar33,(48.0 - *pfVar22) + 4.0,fVar32,
                        auVar28._0_4_,0.0,0.0);
          DAT_1445b31a0 = DAT_1445b31a0 + -1;
          DAT_1445b3184 = *DAT_1445b31a0;
          FUN_141834970(&DAT_1445b3180);
          DAT_1445b31e0 = 0;
          puVar15 = FUN_1410279a0();
          puVar16 = (undefined8 *)
                    FUN_1429b3840(*(undefined8 **)
                                   (*(longlong *)(puVar15 + 8) + 0xf18 +
                                   (longlong)*(int *)(*(longlong *)(puVar15 + 8) + 0xf28) * 8),8);
          *puVar16 = 8;
        }
        if (pcVar24[0xe] != '\0') {
          if ((*(longlong *)(param_1 + 0x458) == 0) ||
             ((*(char *)(*(longlong *)(param_1 + 0x458) + 0x88) == '\0' &&
              (cVar7 = (**(code **)(*(longlong *)(param_1 + 0x450) + 8))(param_1 + 0x450),
              cVar7 != '\0')))) {
            pfVar22 = (float *)&DAT_142fa6d4c;
          }
          else {
            puVar12 = *(ulonglong **)(param_1 + 0x458);
            if ((char)puVar12[0x11] == '\0') {
              FUN_14186b780(puVar12);
            }
            pfVar22 = (float *)((longlong)puVar12 + 0x6c);
          }
          FUN_14184b1b0(param_2,(longlong *)(param_1 + 0x450),fVar33,0.0,fVar32,*pfVar22,0.0,0.0);
        }
        fVar33 = fVar33 + fVar32 + 20.0;
      }
    }
    if ((*(longlong *)(param_1 + 0x3a8) == 0) ||
       ((*(char *)(*(longlong *)(param_1 + 0x3a8) + 0x88) == '\0' &&
        (cVar7 = (**(code **)(*(longlong *)(param_1 + 0x3a0) + 8))((longlong *)(param_1 + 0x3a0)),
        cVar7 != '\0')))) {
      pfVar22 = (float *)&DAT_142fa6d4c;
    }
    else {
      puVar12 = *(ulonglong **)(param_1 + 0x3a8);
      if ((char)puVar12[0x11] == '\0') {
        FUN_14186b780(puVar12);
      }
      pfVar22 = (float *)((longlong)puVar12 + 0x6c);
    }
    auVar28._0_4_ = *(float *)(param_1 + 0x2e4);
    fVar33 = *pfVar22;
    if ((*(longlong *)(param_1 + 0x3a8) == 0) ||
       ((*(char *)(*(longlong *)(param_1 + 0x3a8) + 0x88) == '\0' &&
        (cVar7 = (**(code **)(*(longlong *)(param_1 + 0x3a0) + 8))((longlong *)(param_1 + 0x3a0)),
        cVar7 != '\0')))) {
      pfVar22 = (float *)&DAT_142fa6d48;
    }
    else {
      puVar12 = *(ulonglong **)(param_1 + 0x3a8);
      if ((char)puVar12[0x11] == '\0') {
        FUN_14186b780(puVar12);
      }
      pfVar22 = (float *)(puVar12 + 0xd);
    }
    FUN_14184ad30(param_2,(longlong *)(param_1 + 0x3a0),
                  (*(float *)(param_1 + 0x2e0) - *pfVar22) * 0.5,(auVar28._0_4_ - fVar33) * 0.5);
  }
  return;
}


