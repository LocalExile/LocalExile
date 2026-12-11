# Skill-wave naming brief (passive skill tree / ascendancy / skill screen)

The client's passive-skill-tree, ascendancy and skill-screen code in Path of Exile
3.29.3c lives in one big UI translation unit starting at `0x1409c0000`. Most of it is
already named in `Agents/docs/protocol/address-index.md`, but 318 functions in
`0x1409c0000..0x140a20000` are still `FUN_*`. This wave names the ones that are
**skill-related**, with evidence.

## Where the evidence is

Everything below is read from `F:/LocalExile-RE-Database`. The decompiled bodies were
produced from a binary whose code section is byte-identical to the 3.29.3c release
(`cc8aa38345be2a837575215d2ce142ebecf7b007345843265b335ebb8ac5964c`).

```bash
cd F:/LocalExile-RE-Database

# what a function is: signature, size, callers/callees, source path
python -I -X utf8 scripts/re/re_db_decomp.py at <va>

# its decompiled C body
python -I -X utf8 scripts/re/re_db_decomp.py src <va>

# who calls it / what it calls (direct calls only; virtual calls are not here)
python -I -X utf8 scripts/re/re_db_decomp.py callers <va>
python -I -X utf8 scripts/re/re_db_decomp.py callees <va>

# strings it references
python -I -X utf8 scripts/re/re_db_decomp.py strings "<text>"   # global search
```

For names of addresses outside your range use the database:

```bash
python -I scripts/re/re_db.py query "select printf('0x%x',a.va), s.name from address_map a join symbol s on s.id=a.symbol_id where a.va=0x141ecc000"
```

Read `Agents/docs/re/ascendancy-client-3.29.3b.md` for the ascendancy background
(that study is pinned to 3.29.3b; your addresses are 3.29.3c).

## What "skill-related" means

A function is in scope when it is part of the passive skill tree, ascendancy, the
passive/skill screens, jewel slots, tree graphics, tree builds, or the data loaders
for those tables. The same translation unit also contains shop, chat, options, Epic
and Steam payment UI, and an `std::regex` engine — those are **out of scope**.

Signals that a function belongs to the skill module (strongest first):

1. it loads or looks up a passive/skill table (`PassiveSkillTrees`,
   `PassiveSkills`, `PassiveJewelSlots`, `PassiveSkillStatCategories`,
   `AlternateTreeArt`, `AlternateTreeVersions`, `PassiveSkillTreeConnectionArt*`,
   `UIArtAscendancy`, `PassiveSkillTreeUIArtAscendancy`, `MavenJewelRadiusKeystones`,
   `PassiveSkillTattoos`, `PassiveSkillTreeNodeFrameArt`, `PassiveSkillTreeNodeSounds`,
   `PassiveSkillTreeGroupBackgroundArt`);
2. it loads `Art/2DArt/UIImages/InGame/Passive*` or `Art/2DArt/SkillIcons/*` assets;
3. it is a member of `PassiveSkill*`, `PassiveSkillGraph*`, `PassiveSkillTree*`,
   `PassiveTree*`, `PassiveJewel*`, `GoldenThreadOfHopeEffect` (the RTTI names in the
   index give the class);
4. it sends the passive packets (`0x33`, `0x37`, `0x38`, `0x40`, `0x41`);
5. it reads `/Builds` passive-tree build files or the PSG tree format.

If none of these hold, it is out of scope for this wave. Say so, and stop — do not
invent a skill name for a shop function.

## The naming rules (hard constraints, from the RE-database discipline)

- English, technical, using the game's own vocabulary.
- **A name says what the function is or does, never where it is.** No addresses
  (`0x` + 6+ hex digits). Message ids such as `0x0038` are allowed.
- At most 120 characters. One meaning, one name. No invented numbering (`(1)`,
  `handler_a`). No `sub_`, `unknown_`, `probably_`, `maybe`.
- Four evidence classes, pick the one you actually did:
  - `read-in-build` — name comes from a table, a manifest, or a type string; cite which.
  - `read-in-disassembler` — name comes from instructions you read; **must** carry an
    anchor: va + raw bytes + asm.
  - `inferred-from-caller` — only the call site is understood; anchor is the call site.
  - `not-established` — evidence is insufficient. Say what is missing. **This is a valid
    and useful answer, not a failure.**
- If the code contradicts an existing name, do not rename: write a dispute line.

## Output: one ledger per worker

Write `Agents/docs/re/skill-wave/<your-name>.jsonl`, one JSON object per function, and
`Agents/docs/re/skill-wave/<your-name>-notes.md` with a short coverage statement.

Each JSONL line:

```json
{"va":"0x1409e74c0","name":"passive tree graphics builder: frame states, masks, curves and group backgrounds","role":"draw","evidence_class":"read-in-disassembler","state":"candidate","strings":["Art/2DArt/UIImages/InGame/PassiveSkillScreenPassiveFrameActive"],"anchors":[{"va":"0x1409e74c0","bytes":"48895c2408","asm":"mov [rsp+8], rbx"}],"rationale":"one or two sentences tying the body to the name","missing":null}
```

- `role`: one of `ctor`, `dtor`, `draw`, `update`, `handler`, `loader`, `lookup`,
  `sender`, `helper`, `thunk`, `stl`.
- For out-of-scope functions still add a line with `"state":"out-of-scope"` and
  `"rationale":"<why: shop/chat/regex/options UI>"`, so the gap is counted, not hidden.
- For in-scope functions you cannot identify, `"state":"not-established"` and a
  `missing` string naming the missing evidence.

Do not edit `Agents/docs/protocol/address-index.md`, `data/re.db` or any other file.
The Lead consolidates the ledgers into the index and runs the gates.
