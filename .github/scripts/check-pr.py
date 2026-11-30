#!/usr/bin/env python3
"""Validate pull request title, template sections, diff hygiene, mechanical invariants, and CODEOWNERS protection.

Only reads git objects and CLI inputs (never checks out or executes PR code); never echoes raw PR title, body, or
unsanitized diff lines into reports.
Exit code: 0 when no hard errors exist (advisory warnings may be present), 1 when any hard error exists.
"""
import argparse
import collections
import json
import re
import subprocess
import sys
from pathlib import Path

MAX_TITLE_LENGTH = 120
MAX_STATUS_LINE_LENGTH = 120
MAX_NET_NEW_TESTS = 2
LARGE_PR_CODE_LINES = 1000
EXTRA_TESTS_LABEL = "extra-tests"

TITLE_RE = re.compile(
    r"^(feat|fix|docs|style|refactor|perf|test|build|ci|chore|revert)(\([a-z0-9._/-]+\))?!?: .+\Z"
)
LAYER_TEMPLATE_RE = re.compile(
    r"Framework,\s*Module,\s*League or Mod,\s*and the folder"
    r"(?:\s*\(\[What goes where\]\([^)]*\)\))?\s*:?",
    re.IGNORECASE,
)
HTML_COMMENT_RE = re.compile(r"<!--.*?-->", re.DOTALL)
CHECKED_BOX_RE = re.compile(r"^[ \t]*[-*][ \t]*\[[xX]\]", re.MULTILINE)
COMMIT_LINE_RE = re.compile(
    r"^[ \t]*(?:[-*][ \t]*)?(?:\*\*)?(?:base|head)[ \t]+commit[^:\r\n]*:(?:\*\*)?[ \t]*([^\r\n]+)$",
    re.IGNORECASE | re.MULTILINE,
)
HUNK_RE = re.compile(r"^@@ -\d+(?:,(\d+))? \+(\d+)(?:,(\d+))? @@")
TEST_ATTR_RE = re.compile(r"(?:^|[\s{])\[(?:Fact|Theory|GameFilesFact|ClientArchiveFact)\b")
COMMENT_LINE_RE = re.compile(r"^\s*(?://|/\*|\*)")
MD_LINK_TARGET_RE = re.compile(r"\]\([^)\s]+\)")
TABLE_SEP_RE = re.compile(r"^\|\s*:?-{2,}:?\s*(?:\|\s*:?-{2,}:?\s*)+\|?$")

CWT_DECL_RE = re.compile(r"\bConditionalWeakTable\s*<\s*([^,>]+)")
CWT_SAFE_KEY_RE = re.compile(
    r"^(?:SkillCatalog|ItemCatalog|ModCatalog|MonsterCatalog(?:\.\w+)?|MapMods|Item)$|^(?:IReadOnlyList|IReadOnlyDictionary)<"
)

METHOD_DECL_RE = re.compile(
    r"^(?P<indent>[ \t]{4,8})"
    r"(?:(?P<vis>public|internal|private|protected)\s+)?"
    r"(?:(?:static|sealed|virtual|override|async|unsafe|new|partial|readonly|extern)\s+)*"
    r"(?P<ret>[A-Za-z_][\w<>,.\[\]? ()]*?)\s+"
    r"(?P<name>[A-Z][A-Za-z0-9_]{3,})\s*(?:<[^>]+>)?\s*\("
)
DEAD_SKIP_NAMES = {
    "Main", "Dispose", "DisposeAsync", "ToString", "Equals", "GetHashCode", "GetEnumerator",
    "Register", "Initialize", "LoadData", "Unload", "Configure", "OnLoad", "OnUnload",
    "Deconstruct", "CompareTo", "Clone", "WriteTo", "ReadFrom", "TryParse", "Parse",
}
DEAD_SKIP_RET = {
    "return", "throw", "new", "if", "else", "for", "foreach", "while", "switch", "catch",
    "using", "lock", "await", "case", "yield", "class", "struct", "record", "interface",
    "enum", "namespace", "delegate", "event", "operator", "public", "internal", "private", "protected",
}

CROSS_REVIEW_PATH_RE = re.compile(
    r"^(?:src/GameServer\.Gateway/Saves/|src/GameServer\.Auth/)"
    r"|(?:^|/)(?:PlayerInventories|ItemMoves|[^/]*Trade[^/]*)\.cs$",
    re.IGNORECASE,
)

DOC_EXTENSIONS = (".md", ".rst", ".txt")


def safe(text):
    """Text reduced so it cannot format or mention anything in a comment."""
    return re.sub(r"[^A-Za-z0-9_./+ :=-]", "?", text)[:160]


def owner_rules(text):
    """The patterns of a CODEOWNERS file as (pattern, regex, owners), in the file's order."""
    found = []
    for raw in text.splitlines():
        line = raw.split("#", 1)[0].strip()
        if not line:
            continue
        pattern, *owners = line.split()
        body = pattern.strip("/")
        anchored = pattern.startswith("/") or "/" in body
        regex = "".join(
            ".*" if part == "**" else "[^/]*" if part == "*" else re.escape(part)
            for part in re.split(r"(\*\*|\*)", body)
        )
        found.append(
            (
                pattern,
                re.compile(("^" if anchored else "^(?:.*/)?") + regex + "(?:/.*)?$"),
                [owner.lstrip("@") for owner in owners],
            )
        )
    return found


def owners_of(path, rules):
    """(pattern, owners) of the last pattern that matches, as GitHub reads the file; None when nothing does."""
    hit = None
    for pattern, regex, owners in rules:
        if regex.match(path):
            hit = (pattern, owners)
    return hit


def parse_sections(body):
    """Return a lowercase heading -> content mapping for level-2 markdown headings."""
    sections = {}
    current = None
    in_fence = False
    for line in body.splitlines():
        stripped = line.strip()
        if stripped.startswith("```") or stripped.startswith("~~~"):
            in_fence = not in_fence
        if not in_fence:
            heading = re.match(r"^(#{1,6})\s+(.+?)\s*#*$", stripped)
            if heading:
                level = len(heading.group(1))
                if level == 2:
                    current = heading.group(2).strip().lower()
                    sections.setdefault(current, [])
                    continue
                if level == 1:
                    current = None
                    continue
        if current is not None:
            sections[current].append(line)
    return {name: "\n".join(lines).strip() for name, lines in sections.items()}


def strip_comments(text):
    """Remove HTML comments from markdown text."""
    return HTML_COMMENT_RE.sub("", text)


def validate_title(title):
    """Validate Conventional Commits format and max length; never include raw title in error messages."""
    errors = []
    if "\n" in title or "\r" in title:
        errors.append("PR title must be a single line.")
        return errors
    if len(title) > MAX_TITLE_LENGTH:
        errors.append(f"PR title exceeds {MAX_TITLE_LENGTH} characters.")
    if not TITLE_RE.match(title) or not title.split(": ", 1)[1].strip():
        errors.append(
            "PR title must follow Conventional Commits: <type>[optional scope]: <subject> "
            "(allowed types: feat, fix, docs, style, refactor, perf, test, build, ci, chore, revert)."
        )
    return errors


def validate_body(body):
    """Validate required PR template sections and optional checks advisory."""
    errors = []
    warnings = []
    if not body or not body.strip():
        errors.append("PR description is empty; fill in .github/pull_request_template.md.")
        return errors, warnings

    sections = parse_sections(body)

    what_changes = strip_comments(sections.get("what changes", "")).strip()
    if not what_changes:
        errors.append("## What changes section is missing or empty.")

    if "layer" not in sections:
        errors.append("## Layer section is missing.")
    else:
        layer_text = strip_comments(sections["layer"])
        layer_remaining = LAYER_TEMPLATE_RE.sub("", layer_text).strip(" \t\r\n:-")
        if not layer_remaining:
            errors.append("## Layer section is empty or still contains only the template prompt.")

    if "checks" not in sections:
        warnings.append("## Checks section is missing.")
    else:
        checks_text = strip_comments(sections["checks"])
        has_checked_box = bool(CHECKED_BOX_RE.search(checks_text))
        has_commit = any(
            m.group(1).strip().strip("`-_ ")
            for m in COMMIT_LINE_RE.finditer(checks_text)
        )
        if not has_checked_box and not has_commit:
            warnings.append(
                "## Checks section has neither a checked box ([x]) nor a filled Base commit / Head commit."
            )

    return errors, warnings


def run_git(args, cwd=None, check=True):
    """Execute a git command and return stdout text (or CompletedProcess when check=False)."""
    cmd = ["git"]
    if cwd is not None:
        cmd.extend(["-C", str(cwd)])
    cmd.extend(args)
    result = subprocess.run(cmd, check=check, capture_output=True, text=True, encoding="utf-8", errors="replace")
    return result.stdout if check else result


def get_merge_base(base, head, cwd=None):
    """Return merge-base commit OID between base and head."""
    return run_git(["merge-base", base, head], cwd=cwd).strip()


def get_changed_files(merge_base, head, cwd=None):
    """Return non-renamed changed paths between merge_base and head."""
    out = run_git(["-c", "core.quotePath=false", "diff", "--name-only", "--no-renames", merge_base, head], cwd=cwd)
    return [line.rstrip("\r") for line in out.splitlines() if line.strip()]


def get_numstat(merge_base, head, cwd=None):
    """Return list of (added, deleted, path) from git diff --numstat."""
    out = run_git(["-c", "core.quotePath=false", "diff", "--numstat", "--no-renames", merge_base, head], cwd=cwd)
    entries = []
    for raw in out.splitlines():
        if not raw.strip():
            continue
        parts = raw.rstrip("\r").split("\t", 2)
        if len(parts) != 3:
            continue
        added_s, deleted_s, path = parts
        added = 0 if added_s == "-" else int(added_s)
        deleted = 0 if deleted_s == "-" else int(deleted_s)
        entries.append((added, deleted, path))
    return entries


def get_diff_lines(merge_base, head, paths=None, cwd=None):
    """Yield (path, sign, new_line_no, text) for '+' and '-' lines in a --unified=0 diff."""
    args = ["-c", "core.quotePath=false", "diff", "--unified=0", "--no-color", "--no-renames", merge_base, head]
    if paths:
        args.extend(["--", *paths])
    diff_text = run_git(args, cwd=cwd)
    path = ""
    lines = diff_text.splitlines()
    idx = 0
    while idx < len(lines):
        line = lines[idx]
        idx += 1
        if line.startswith("+++ "):
            target = line[4:].strip().strip('"')
            path = "" if target == "/dev/null" else (target[2:] if target.startswith("b/") else target)
            continue
        if line.startswith("--- ") and not path:
            source = line[4:].strip().strip('"')
            if source != "/dev/null":
                path = source[2:] if source.startswith("a/") else source
            continue
        m = HUNK_RE.match(line)
        if not m:
            continue
        removed = int(m.group(1) or 1)
        new_no = int(m.group(2))
        added = int(m.group(3) or 1)
        seen_del = 0
        seen_add = 0
        while idx < len(lines) and (seen_del < removed or seen_add < added):
            row = lines[idx]
            idx += 1
            if row.startswith("\\"):
                continue
            if row.startswith("+"):
                yield path, "+", new_no, row[1:]
                new_no += 1
                seen_add += 1
            elif row.startswith("-"):
                yield path, "-", new_no, row[1:]
                seen_del += 1
            else:
                break


def read_blob(head, path, cwd=None):
    """Read a file from git object store at head, or None if missing/deleted."""
    res = run_git(["show", f"{head}:{path}"], cwd=cwd, check=False)
    return res.stdout if res.returncode == 0 else None


def is_doc_path(path):
    """Return True if path is a documentation file."""
    return path.lower().endswith(DOC_EXTENSIONS)


def is_test_path(path):
    """Return True if path resides under a tests/ directory."""
    lower = path.lower()
    return lower.startswith("tests/") or "/tests/" in lower


def check_micro_pr(numstat_entries):
    """Return an advisory warning string if diff matches micro-PR / doc-churn heuristics, else None."""
    if not numstat_entries:
        return None
    code_added = 0
    doc_added = 0
    doc_deleted = 0
    test_added = 0
    all_docs = True

    for added, deleted, path in numstat_entries:
        if is_doc_path(path):
            doc_added += added
            doc_deleted += deleted
        else:
            all_docs = False
            if is_test_path(path):
                test_added += added
            else:
                code_added += added

    churn_with_tiny_code = code_added <= 5 and (doc_added + test_added) >= 20
    tiny_doc_only = all_docs and doc_added <= 5 and doc_deleted <= 5
    if churn_with_tiny_code or tiny_doc_only:
        return (
            "Micro-PR / doc-churn advisory: this PR changes very few non-doc, non-test code lines "
            "or makes a tiny doc-only edit. Consider batching related changes per CONTRIBUTING.md."
        )
    return None


def check_module_layer_paths(changed_paths):
    """Hard-fail paths under Modules/ outside Modules/Core/ (past leagues and custom features belong in LocalExile-Mods)."""
    bad = [p for p in changed_paths if p.lower().startswith("modules/") and not p.lower().startswith("modules/core/")]
    if not bad:
        return []
    sample = ", ".join(f"`{safe(p)}`" for p in bad[:5])
    more = f" (+{len(bad) - 5} more)" if len(bad) > 5 else ""
    return [
        f"Invalid Modules/ path: {sample}{more}. Only `Modules/Core/` exists in this repo (PoE 3.29 parity); "
        "past leagues and custom/QoL features belong in `LocalExile-Mods`."
    ]


def check_status_and_roadmap_hygiene(merge_base, head, changed_paths, cwd=None):
    """Hard-fail Agents/status/ added lines > 120 chars and merge=union duplicate entries in touched status/roadmap files."""
    status_paths = [p for p in changed_paths if p.startswith("Agents/status/") and p.endswith(".md")]
    union_paths = [
        p for p in changed_paths
        if (p.startswith("Agents/status/") or p.startswith("Agents/roadmap/")) and p.endswith(".md")
    ]
    if not union_paths:
        return []

    added_by_file = collections.defaultdict(list)
    for path, sign, line_no, text in get_diff_lines(merge_base, head, paths=union_paths, cwd=cwd):
        if sign == "+" and path:
            added_by_file[path].append((line_no, text))

    errors = []
    # 1. Line length <= 120 on newly added lines in Agents/status/*.md (skip tables, fenced code, and link-target-only overflows).
    long_hits = []
    for path in status_paths:
        blob = read_blob(head, path, cwd=cwd)
        if blob is None:
            continue
        in_fence = set()
        fenced = False
        for idx, fline in enumerate(blob.splitlines(), 1):
            if fline.lstrip().startswith(("```", "~~~")):
                fenced = not fenced
                in_fence.add(idx)
            elif fenced:
                in_fence.add(idx)
        for line_no, text in added_by_file.get(path, []):
            if line_no in in_fence or len(text) <= MAX_STATUS_LINE_LENGTH:
                continue
            stripped = text.strip()
            if not stripped or stripped.startswith("|"):
                continue
            # Allow lines that only cross 120 because of markdown link target URLs or a single long token.
            if len(MD_LINK_TARGET_RE.sub("]()", text)) <= MAX_STATUS_LINE_LENGTH:
                continue
            if " " not in stripped:
                continue
            long_hits.append(f"`{safe(path)}:{line_no}` ({len(text)} chars)")

    if long_hits:
        sample = ", ".join(long_hits[:6])
        more = f" (+{len(long_hits) - 6} more)" if len(long_hits) > 6 else ""
        errors.append(
            f"`Agents/status/` line length > {MAX_STATUS_LINE_LENGTH} chars: {sample}{more}. "
            "Wrap only lines you added/changed per `Agents/Status.md` (do not rewrap untouched lines)."
        )

    # 2. Exact duplicate bullet/table lines in touched status/roadmap files where this PR added at least one copy.
    dup_hits = []
    for path in union_paths:
        blob = read_blob(head, path, cwd=cwd)
        if blob is None:
            continue
        added_line_nos = {ln for ln, _ in added_by_file.get(path, [])}
        if not added_line_nos:
            continue
        occurrences = collections.defaultdict(list)
        for idx, fline in enumerate(blob.splitlines(), 1):
            norm = fline.strip()
            if not norm or TABLE_SEP_RE.match(norm):
                continue
            if norm.startswith(("- ", "* ", "|")):
                occurrences[norm].append(idx)
        for _, line_nos in occurrences.items():
            if len(line_nos) >= 2 and any(ln in added_line_nos for ln in line_nos):
                dup_hits.append(f"`{safe(path)}:{line_nos[0]},{line_nos[1]}`")

    if dup_hits:
        sample = ", ".join(dup_hits[:6])
        more = f" (+{len(dup_hits) - 6} more)" if len(dup_hits) > 6 else ""
        errors.append(
            f"Duplicate status/roadmap entry detected (likely `merge=union` artifact): {sample}{more}. "
            "Remove the duplicate or superseded line."
        )

    return errors


def check_test_budget(merge_base, head, changed_paths, labels=(), cwd=None):
    """Hard-fail net new tests > 2 unless maintainer `extra-tests` label is present, and forbid tests inside Modules/."""
    cs_paths = [p for p in changed_paths if p.lower().endswith(".cs")]
    if not cs_paths:
        return [], []

    net_tests = 0
    module_test_hits = []
    for path, sign, line_no, text in get_diff_lines(merge_base, head, paths=cs_paths, cwd=cwd):
        if COMMENT_LINE_RE.match(text):
            continue
        code_part = text.split("//", 1)[0]
        if not TEST_ATTR_RE.search(code_part):
            continue
        if sign == "+":
            net_tests += 1
            if path.startswith("Modules/"):
                module_test_hits.append(f"`{safe(path)}:{line_no}`")
        elif sign == "-":
            net_tests -= 1

    errors = []
    warnings = []
    if module_test_hits:
        sample = ", ".join(module_test_hits[:5])
        errors.append(
            f"Test attribute added inside `Modules/` ({sample}). "
            "Per `AGENTS.md`, modules have no tests; place tests in `tests/GameServer.Gateway.Tests/`."
        )

    has_override = any(lbl.lower() == EXTRA_TESTS_LABEL for lbl in labels)
    if net_tests > MAX_NET_NEW_TESTS:
        if has_override:
            warnings.append(
                f"Test budget override (`{EXTRA_TESTS_LABEL}`): net added test cases is +{net_tests} "
                f"(standard cap is {MAX_NET_NEW_TESTS})."
            )
        else:
            errors.append(
                f"Net added test cases is +{net_tests} (`AGENTS.md` limit is {MAX_NET_NEW_TESTS} per PR). "
                f"Consolidate related assertions into <= {MAX_NET_NEW_TESTS} tests, or ask a maintainer to add the "
                f"`{EXTRA_TESTS_LABEL}` label when more tests are genuinely required."
            )
    return errors, warnings


def check_raw_cwt_in_game_module(merge_base, head, changed_paths, cwd=None):
    """Hard-fail newly added raw ConditionalWeakTable on runtime objects inside Modules/Core/Game/."""
    game_cs = [
        p for p in changed_paths
        if p.startswith("Modules/Core/Game/") and p.endswith(".cs") and p != "Modules/Core/Game/RuleTable.cs"
    ]
    if not game_cs:
        return []

    hits = []
    for path, sign, line_no, text in get_diff_lines(merge_base, head, paths=game_cs, cwd=cwd):
        if sign != "+" or COMMENT_LINE_RE.match(text):
            continue
        code = text.split("//", 1)[0]
        if "RuleTable<" in code:
            continue
        m = CWT_DECL_RE.search(code)
        if not m:
            continue
        key_type = m.group(1).strip()
        if CWT_SAFE_KEY_RE.match(key_type):
            continue
        hits.append(f"`{safe(path)}:{line_no}`")

    if not hits:
        return []
    sample = ", ".join(hits[:6])
    more = f" (+{len(hits) - 6} more)" if len(hits) > 6 else ""
    return [
        f"New raw `ConditionalWeakTable` in `Modules/Core/Game/`: {sample}{more}. "
        "Use `RuleTable<TKey, TValue>` or `Store<TKey, TValue>` (`Modules/Core/Game/RuleTable.cs`) "
        "so hot-reload empties runtime state on module unload."
    ]


def check_uncalled_added_methods(merge_base, head, changed_paths, cwd=None):
    """Detect newly added methods in src/ or Modules/ with zero callers.

    - private methods with <= 1 occurrence in src/ + Modules/: hard error (cannot be called by tests or mods).
    - internal methods with <= 1 occurrence in src/ + Modules/ + tests/: hard error (cannot be called by mods).
    - public methods (outside Modding/) with <= 1 occurrence in src/ + Modules/: advisory warning (catches multi-wave
      orphaned helpers/encoders without blocking legitimate LocalExile-Mods hooks).
    """
    code_paths = [
        p for p in changed_paths
        if p.endswith(".cs")
        and (p.startswith("src/") or p.startswith("Modules/"))
        and not p.startswith("src/GameServer.Modding/")
        and "/Modding/" not in p
    ]
    if not code_paths:
        return [], []

    candidates = []
    for path, sign, line_no, line in get_diff_lines(merge_base, head, paths=code_paths, cwd=cwd):
        if sign != "+":
            continue
        stripped = line.lstrip()
        if stripped.startswith(("//", "/*", "*", "[")):
            continue
        if " override " in line or " partial " in line or " extern " in line or "=>" in line.split("(", 1)[0]:
            continue
        m = METHOD_DECL_RE.match(line)
        if not m:
            continue
        ret = m.group("ret").strip()
        first_ret = ret.split()[0] if ret else ""
        if first_ret in DEAD_SKIP_RET or "=>" in ret or "=" in ret:
            continue
        name = m.group("name")
        if name in DEAD_SKIP_NAMES:
            continue
        stem = path.rsplit("/", 1)[-1].split(".", 1)[0]
        if name == stem:
            continue
        vis = m.group("vis") or "private"
        candidates.append((path, line_no, vis, name))

    if not candidates:
        return [], []

    file_cache = {}
    filtered = []
    seen = set()
    for path, line_no, vis, name in candidates:
        if (path, name) in seen:
            continue
        seen.add((path, name))
        if path not in file_cache:
            file_cache[path] = read_blob(head, path, cwd=cwd) or ""
        content = file_cache[path]
        flines = content.splitlines()
        if 2 <= line_no <= len(flines) and flines[line_no - 2].lstrip().startswith("["):
            continue
        if re.search(rf"\b(?:class|struct|record|interface)\s+{re.escape(name)}\b", content):
            continue
        filtered.append((path, line_no, vis, name))

    if not filtered:
        return [], []

    def count_occurrences(names_list, scopes):
        counts = collections.Counter()
        for i in range(0, len(names_list), 80):
            chunk = names_list[i:i + 80]
            pattern = r"\b(" + "|".join(re.escape(n) for n in chunk) + r")\b"
            res = run_git(["grep", "-E", "-o", pattern, head, "--", *scopes], cwd=cwd, check=False)
            if res.returncode == 0:
                for row in res.stdout.splitlines():
                    counts[row.rsplit(":", 1)[-1]] += 1
        return counts

    all_names = sorted({n for _, _, _, n in filtered})
    prod_counts = count_occurrences(all_names, ["src/", "Modules/"])

    internal_zero = sorted({n for _, _, vis, n in filtered if vis == "internal" and prod_counts[n] <= 1})
    test_counts = count_occurrences(internal_zero, ["tests/"]) if internal_zero else collections.Counter()

    dead_priv_int = []
    uncalled_pub = []
    for path, line_no, vis, name in filtered:
        if prod_counts[name] > 1:
            continue
        loc = f"`{safe(path)}:{line_no}` (`{safe(name)}`)"
        if vis == "private":
            dead_priv_int.append(loc)
        elif vis == "internal":
            if test_counts[name] == 0:
                dead_priv_int.append(loc)
        elif vis == "public":
            uncalled_pub.append(loc)

    errors = []
    warnings = []
    if dead_priv_int:
        sample = ", ".join(dead_priv_int[:8])
        more = f" (+{len(dead_priv_int) - 8} more)" if len(dead_priv_int) > 8 else ""
        errors.append(
            f"Uncalled newly added `private`/`internal` method(s): {sample}{more}. "
            "Wire them up or delete orphaned helpers from earlier edits."
        )
    if uncalled_pub:
        sample = ", ".join(uncalled_pub[:8])
        more = f" (+{len(uncalled_pub) - 8} more)" if len(uncalled_pub) > 8 else ""
        warnings.append(
            f"Newly added `public` method(s) with no non-test callers in `src/` or `Modules/`: {sample}{more}. "
            "Delete unused prototype encoders/helpers, or ignore if intentionally exposed for `LocalExile-Mods`."
        )
    return errors, warnings


def check_size_and_cross_review_advisories(changed_paths, numstat_entries):
    """Emit non-blocking advisories for large PRs (> 1,000 non-doc code lines) and security/save/trade/auth paths."""
    warnings = []
    code_churn = 0
    for added, deleted, path in numstat_entries:
        if path.startswith(("src/", "Modules/")):
            code_churn += added + deleted
    if code_churn > LARGE_PR_CODE_LINES:
        warnings.append(
            f"Large PR advisory: {code_churn} changed lines in `src/` + `Modules/` (> {LARGE_PR_CODE_LINES}). "
            "Request cross-maintainer review before merging, and consider splitting new league features into two PRs "
            "(1: data/`SaveRows`/core rules; 2: wire presentation/co-op/live client)."
        )

    critical_hits = [p for p in changed_paths if CROSS_REVIEW_PATH_RE.search(p)]
    if critical_hits:
        sample = ", ".join(f"`{safe(p)}`" for p in critical_hits[:5])
        more = f" (+{len(critical_hits) - 5} more)" if len(critical_hits) > 5 else ""
        warnings.append(
            f"Cross-review advisory: touches save/auth/trade/inventory integrity paths ({sample}{more}). "
            "Request peer review before merging and sweep all sibling mutation opcodes and failure/rollback exits."
        )
    return warnings


def detect_protected_paths(changed_paths, codeowners_text):
    """Return list of (path, pattern, owners) for changed paths matching CODEOWNERS."""
    rules = owner_rules(codeowners_text)
    hits = []
    for path in changed_paths:
        hit = owners_of(path, rules)
        if hit:
            hits.append((path, hit[0], hit[1]))
    return hits


def build_report(errors, warnings, protected_hits):
    """Render a sanitized Markdown report with no raw PR title or body text."""
    lines = []
    if errors:
        lines.append(f"**Errors ({len(errors)})**")
        lines.append("")
        for err in errors:
            lines.append(f"- {err}")
        lines.append("")
    if warnings:
        lines.append(f"**Warnings ({len(warnings)})**")
        lines.append("")
        for warn in warnings:
            lines.append(f"- {warn}")
        lines.append("")
    if protected_hits:
        lines.append(f"**Protected paths ({len(protected_hits)})**")
        lines.append("")
        for path, pattern, owners in protected_hits[:40]:
            owner_list = ", ".join(safe(o) for o in owners) if owners else "none"
            lines.append(f"- `{safe(path)}` (rule `{safe(pattern)}`, owners: {owner_list})")
        if len(protected_hits) > 40:
            lines.append(f"- and {len(protected_hits) - 40} more")
        lines.append("")
    if not errors and not warnings:
        lines.append("All PR hygiene checks pass.")
        lines.append("")
    return "\n".join(lines)


def evaluate_pr(base, head, title, body, codeowners_path, cwd=None, labels=()):
    """Run all PR checks and return (result_dict, report_markdown)."""
    errors = []
    warnings = []

    errors.extend(validate_title(title))
    body_errors, body_warnings = validate_body(body)
    errors.extend(body_errors)
    warnings.extend(body_warnings)

    merge_base = get_merge_base(base, head, cwd=cwd)
    changed_paths = get_changed_files(merge_base, head, cwd=cwd)
    numstat = get_numstat(merge_base, head, cwd=cwd)

    errors.extend(check_module_layer_paths(changed_paths))
    errors.extend(check_status_and_roadmap_hygiene(merge_base, head, changed_paths, cwd=cwd))
    test_errors, test_warnings = check_test_budget(merge_base, head, changed_paths, labels=labels, cwd=cwd)
    errors.extend(test_errors)
    warnings.extend(test_warnings)
    errors.extend(check_raw_cwt_in_game_module(merge_base, head, changed_paths, cwd=cwd))
    dead_errors, dead_warnings = check_uncalled_added_methods(merge_base, head, changed_paths, cwd=cwd)
    errors.extend(dead_errors)
    warnings.extend(dead_warnings)

    micro_warning = check_micro_pr(numstat)
    if micro_warning:
        warnings.append(micro_warning)
    warnings.extend(check_size_and_cross_review_advisories(changed_paths, numstat))

    codeowners_text = Path(codeowners_path).read_text(encoding="utf-8")
    protected_hits = detect_protected_paths(changed_paths, codeowners_text)
    protected = bool(protected_hits)

    result = {
        "ok": len(errors) == 0,
        "protected": protected,
        "errors": errors,
        "warnings": warnings,
    }
    report = build_report(errors, warnings, protected_hits)
    return result, report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base", required=True, help="Base branch or commit ref")
    parser.add_argument("--head", required=True, help="Pull request head commit or ref")
    parser.add_argument("--title", required=True, help="Pull request title")
    parser.add_argument("--body-file", required=True, help="Path to file containing pull request body")
    parser.add_argument("--codeowners", default=".github/CODEOWNERS", help="Path to CODEOWNERS file")
    parser.add_argument("--label", action="append", default=[], help="Pull request label name (repeatable)")
    parser.add_argument("--allow-extra-tests", action="store_true", help=f"Alias for --label {EXTRA_TESTS_LABEL}")
    parser.add_argument("--json-out", help="Optional path to write JSON summary")
    parser.add_argument("--report", help="Optional path to write Markdown report")
    args = parser.parse_args()

    labels = list(args.label)
    if args.allow_extra_tests:
        labels.append(EXTRA_TESTS_LABEL)

    body = Path(args.body_file).read_text(encoding="utf-8", errors="replace")
    result, report = evaluate_pr(args.base, args.head, args.title, body, args.codeowners, labels=labels)

    if args.json_out:
        Path(args.json_out).write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    if args.report:
        Path(args.report).write_text(report, encoding="utf-8")

    print(report)
    return 0 if result["ok"] else 1


if __name__ == "__main__":
    sys.exit(main())
