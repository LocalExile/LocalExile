# LocalExile 3.29.3c 函数命名工程 — 阶段总结（2026-11-28 → 2026-12-02）

工作目录：`Tools/re/out/naming-night`（台账 `ledger/`，索引 `idx/`，脚本 `bin/`，产物 `work/out/big/`）

## 1. 结论先行

- **已命名 32,409 个不同函数**（台账 37,054 条记录，含历史重复/被覆盖），另有 1,006 条显式标注 `not-established`（读不出机制，宁缺毋滥）。
- 覆盖 **33,270 / 104,696 个 `.pdata` 根函数 = 31.8%**（另加 312 个消息类 vtable）。
- **大函数基本清零**：≥5KB 99.7%、3–5KB 96.7%、2–3KB 96.4%、1–2KB 35.2%；剩余主体是 0.5–1KB（9.5%）与 <200B（23.5%）长尾。
- 质量门 `python3 bin/gate.py` 恒为 **`gate OK`**：锚点 15 万余条全部落在真实指令边界、字符串 6 千余条与只读镜像逐字节一致、unresolved 0、disputes 2。
- 77 轮盲审（独立复推 3 个函数 → 与台账对账），发现并修正数十条错误命名，形成一套可复用的"证据等级 + 复推"流程。

## 2. 数字明细

按根函数大小分桶（`idx/fnmap.tsv` kind=root）：

| 桶 | 已命名 / 总数 | 覆盖率 |
|---|---|---|
| ≥5 KB | 603 / 605 | 99.7% |
| 3–5 KB | 884 / 914 | 96.7% |
| 2–3 KB | 1,268 / 1,316 | 96.4% |
| 1–2 KB | 1,884 / 5,351 | 35.2% |
| 0.5–1 KB | 1,231 / 13,013 | 9.5% |
| 200–500 B | 11,121 / 21,292 | 52.2% |
| <200 B | 14,617 / 62,205 | 23.5% |
| **合计** | **31,608 / 104,696** | **30.2%**（含 vtable 后 31.8%） |

按命名者：`lead` 4,344 条、`big1` 3,139 条、`fm` 429、`w101` 423、`w13` 390 …（w* 为并行通道，同一台账同一 gate）。

命名家族（按名字关键词）：构造/初始化 13,036、UI 部件 2,143、`*_Row` 表加载器 1,351、其他 loader 1,715、事件 handler 536、消息 writer 467、渲染 pass 317、stat calculator 290、parser 250、ExprTk 表达式 92。

数据表加载器专线：`_Row` 字面量定位到 **763 张表**，已收口 715 张（54 张标注过、其余为不可达/无根函数），剩余 26 张列入 `work/out/big/FAMILY-row-loaders.txt`。

## 3. 交付物（可直接拷到本地）

| 文件 | 大小 | 内容 |
|---|---|---|
| `ledger/names.jsonl` | ~44 MB | **主台账**：每行一条 JSON（va / name / role / evidence_class / anchors / strings / check / vtable / message_id / batch / author / state） |
| `ledger/audit.log`、`ledger/audit/` | — | 77 轮盲审的派单、独立复推结论与对账结果 |
| `work/out/big/SHIFT-SUMMARY-big.md` | 363 KB | 全部命名的可读总表（2,759 行，按家族分类） |
| `work/out/big/FINDINGS.md` | 19 KB | **逆向硬结论**（Stats 映射、ClientStrings 映射、LMDB/Oodle/Brotli、表加载器模板、注册器地址…） |
| `work/out/big/CHILD-PROMPT-FRESH.md` | 100 KB | 子代理作业手册：规则、判定表、已踩过的 60+ 个坑（新机器接手必读） |
| `work/out/big/BACKLOG.md` | 19 KB | 已知缺陷清单（措辞、地址誊写、family 待判、未命名 helper） |
| `work/out/big/CHILD-BRIEF.md`、`HANDOVER.md`、`NIGHT-LOG.md`、`RESUME.md`、`CLEANUP.md`、`AUDIT-WATCHLIST.md` | — | 交接与运维记录 |
| `bin/`、`idx/`、`work/out/big/*.py` | — | 工具链（见 §5） |
| `work/out/big/snapshots/` | ~170 MB/份 | 台账+脚本的小时快照（保留最近 3 份） |

## 4. 方法论（这套流程才是最大的收获）

1. **台账 + 证据等级**：每条记录写清 `va / name / role / evidence_class / anchors(真实指令) / strings(独占字面量) / check`。`evidence_class` 只有 `read-in-disassembler`、`read-in-build`、`inferred-from-caller` 三档，推断一律降档。
2. **机器化验收 `bin/gate.py`**：锚点必须是指令起点且字节一致；字符串必须与只读镜像逐字节相同且 `xref_functions == 1`；vtable 槽地址必须指回自身；`audit.log` 轮次必须复推；任何一条不满足就 `gate FAILURES`。**每晚跑了几十次，抓到的都是真错**。
3. **盲审（blind audit）**：审计者不看台账，独立复推 3 个函数，再对账。判 `一致 / 台账更胜 / 台账有误`，后者必须给出反证指令。77 轮下来，台账正确率稳定在 ~90%，剩余错误集中在"角色误判"和"沿用模板时抄错容器/键宽"。
4. **派单器 `work/out/big/next.py`**：从队列取 VA，自动排除已入账、已分配（历史上因为只读一列而重复派单，现已修复）。
5. **子代理提示词工程**：一份 100 KB 的 `CHILD-PROMPT-FRESH.md` 是核心资产——里面是 60 多个"血泪规则"（见 §6），子代理读它就能避开前人踩过的坑；实测把单条命名时间从 15 分钟压到 5 分钟。

## 5. 工具链

- `bin/idx.py`：函数边界、调用者/被调用、字符串归属、vtable 槽（`idx/*.tsv` 为高速缓存：`fnmap.tsv`、`calls.tsv`、`strings.tsv`、`datarefs_by_to.tsv`）。
- `bin/disasm.py`：范围反汇编（注意：起止必须落在指令边界，否则解码会串行）。
- `bin/ledger.py`：`has` / `check` / `add` / `status`（`add` 会对已存在 VA 判 supersede；`check` 拒收不合格草稿）。
- `bin/gate.py`：全库验收。
- `work/out/big/`：`next.py`（派单）、`build_queue.py`（按 root 体积建队）、`gen_shift_summary.py`（生成可读总表）、`sup-lint.py`（抽查最近 N 条）、`alloc.py`/`monitor.sh`/`sup-status.sh`（早期运维）。
- `scripts/re/`（已有）：`decomp/` 反编译产物（23.2 万个 .c，路径 `<dump>/<h[2:5]>/FUN_<h>.c`，覆盖率 89.4%，是**新机器上最值钱的加速器**）。

## 6. 关键逆向结论（可直接进项目文档）

- **Stats 映射**：`Stats` 表 23,362 行，解析器 `0x142502d90` 只接受 id 1…23362（id 0 = 无）⇒ **运行时 stat id = 表行号 + 1（`_row = id − 1`）**。初值快照 `0x142502d90` 区域 + `0x1445d2038` 表；例外成组出现（武器/部位类 id 落在 `_row = id`），必须以"整组语义自洽"逐 id 校验。
- **ClientStrings 映射**：`0x1422045d0` 是通用 id 包装（`Id` 直接 = 字面量），`0x142203b80` 是"行号"访问器（内部 `id − 1`）；`0x142204680` 是同一 id 空间的四参兄弟。
- **`*_Row` 表加载器模板**（763 张表的公共骨架，一条记录就能命名同类）：宽字符流 → 行数 dword → `span = count × stride + 4` → `movabs 0xbbbbbbbbbbbbbbbb` 终结哨兵 → 行向量挂在 `this+0` → 若干 map 头（装载因子 `0x3f4ccccd` 在 +0x38，`0x3e` 在 +0x3e）→ reserve → insert → 逐行 unpack/fixup helper（用 `0xfefefefefefefefe` 指针哨兵）。
- **插入助手 → 键类型判定表**：`0x1422304b0` = QWORD（对象身份）、`0x142230270` = DWORD、`0x142230e80` = WORD、`0x14222f810`/`0x142230000`/`0x14222fae0` = **UTF-16 名字键**、`0x142230be0` = (名字, dword) 复合键、`0x142265610` = id/qword、`0x142265170` = (dword,qword) 复合、`0x1422310b0` = dword+行指针、`0x1423149a0`/`0x142314770` = 私有 dword/内容键。**容器偏移不能决定键宽**，必须读键的载入指令。
- **stat 求值器家族**：`0x14251a1e0` 是 int-key 注册器（key + 求值函数 + 依赖 id 数组），反查 `idx/calls.tsv` 即可得到 stat key 与依赖；`0x14251a150` 是带位缓存的布尔查询门。
- **第三方库定位**：LMDB（`0x1411c69e0`=`mdb_cursor_put` 的两个阶段、`0x1411be3f0`=`mdb_strerror`…，整族可用 env/txn/cursor/page/pgno 术语）、Oodle Kraken（`0x1429a7ee0` 元块头、`0x1429ac360` 可重入解压、`OODLE ERROR : corruption`）、Brotli（`0x1429ab7d0` 状态机）、zlib inflate（`0x142c67e90`）、ExprTk（节点工厂家族 `0x142a50540`/`0x142afd840`/`0x142b0ed70` 等，操作符 id 2–27）、LodePNG 颜色类型判定、TinyMT/LCG 随机、MurmurHash2/FNV-1a 哈希。
- **资源层**：`CreateFile` 走 GGPK 索引块（`'PDIR'` 0x52494450 / `'FILE'` 0x454c4946）；shader 渲染器名表 `0x1432222c0`（9 条 {ptr,len}）；XeSS/Streamline 运行时绑定（19 个导出）；Oodle 文件读取入口。
- **UI 层**：`ClientStrings + vtable +0x378` 是标准文本块下发协议；`[obj+0x1d8]` 是控件类型字（45 个 kind）；`+0x1e8` 位是可见/可用位；`ClientStringsValues::Loaders::ClientStrings` 枚举（如 0x1db6/0x1db5）不是运行时 id。

## 7. 踩过的坑（已固化进 `CHILD-PROMPT-FRESH.md`，接手请通读）

- `_row = id` vs `id − 1` 混用 → 一串"看起来像"的语义错位（warcry、冰缓、武器伤害系列都被这条坑过）。
- 用"容器偏移/插入助手"猜键宽 → 41 条记录集体错，最终靠读键载入指令 + `idx/calls.tsv` 反查纠正 35 条。
- 角色词滥用（`writer` 被用来指任何"写东西"的函数）→ 定义收紧为"消息 id 常量 + 逐字段写缓冲区"，统一 supersede。
- `strings[]` 收转义字面量 / 控制字符 → `gate` 永远对不上（4 次 gate 红灯全是这一类）。
- `audit.log` 共享轮次（别的通道派单）导致 gate 判"5 of 6 复推"→ 必须按 `ledger/audit/roundN.*` 追加 follow-up，而不是改台账。
- 锚点必须取自反汇编列表原文（带 `rex` 前缀），反编译 C 会合并基本块；`disasm.py range` 起点/终点不在指令边界会串行解码。
- 子代理把整个 `instructions()` 字典 print 出来 → 上下文爆炸 / 进程被杀。

## 8. 未完成与后续建议

1. **长尾**：0.5–1KB（还剩 11.8 千个）与 <200B（4.8 万个）是主战场；建议继续按"家族"打法（表加载器 → 求值器 → UI 叶子）批量收口，单靠逐个读效率低。
2. **一处分歧待判**：`0x1419d5890`（"近战攻击 ctor" vs `village UI state writer`），证据与反证都记在 `BACKLOG.md`。
3. **措辞清理**：`check` 里约 40 处手打地址有 1–4 字节偏移（不影响锚点与名字），列在 `BACKLOG.md`，改 `check` 要付一条 supersede 的成本，可择机批量处理。
4. **角色分布再平衡**：`read` 与 `factory` 混用仍存在，建议下一轮盲审专门盯这一项。
5. **接手命令**：
   ```bash
   cd "Tools/re/out/naming-night"
   python3 bin/ledger.py status      # 总量与分布
   python3 bin/gate.py               # 验收，必须是 gate OK
   python3 work/out/big/next.py c1 3 # 取 3 个待命名 VA
   ```
   子代理提示词直接用 `work/out/big/CHILD-PROMPT-FRESH.md`。

## 9. 运维事故记录（供本地留存）

- **内存**：4 核 / 3.9 GB 机器，dsh web ~0.9 GB + 上下文代理 ~1.2 GB，加 6 GB swap；曾两次触发全局 OOM（11-30 17:38、18:07），此后加 `/swapfile2`、`oom_score_adj` 降权 `bin/*.py`、保护 dsh 进程，稳定至今。
- **子代理批量死亡**：12-02 03:19 起我这条会话派出的子代理几乎全部 1–5 分钟内失败（含一行 `date` 探针），同机另一条通道仍在正常产出；排除内存/OOM/重启后判定为会话级子代理路由故障。
- **供应商切换**：用户要求在 `~/.dsh/profiles/web/cordis.patch.yml:372` 新增的 `xingchiapi`（`gpt-6.1-sol`，1.1M 上下文）尚未被运行中的 dsh 加载，需重启 web 服务后生效。

---

生成时间：2026-12-02 04:50 UTC ｜ 数据源：`ledger/names.jsonl`（37,054 条）、`idx/fnmap.tsv`（104,696 roots）、`ledger/audit.log`（77 轮）
