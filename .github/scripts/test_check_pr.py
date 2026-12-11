#!/usr/bin/env python3
"""Offline unit tests for .github/scripts/check-pr.py."""
import importlib.util
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

SCRIPT_PATH = Path(__file__).resolve().parent / "check-pr.py"
SPEC = importlib.util.spec_from_file_location("check_pr", SCRIPT_PATH)
check_pr = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(check_pr)

VALID_BODY = """## What changes

Add packet validation for inventory move requests.

## Layer

Framework (`src/GameServer.Gateway`)

## Issue

Closes #42

## Checks

- Base commit of `main`: abc1234
- Head commit: def5678
- [x] `dotnet build GameServer.slnx`
"""


def run_git(repo, *args):
    subprocess.run(
        ["git", "-C", str(repo), *args],
        check=True,
        capture_output=True,
        text=True,
        encoding="utf-8",
    )


def make_repo(root):
    repo = Path(root) / "repo"
    repo.mkdir()
    run_git(repo, "init", "-b", "main")
    run_git(repo, "config", "user.name", "Test User")
    run_git(repo, "config", "user.email", "test@example.com")
    (repo / "README.md").write_text("# Repo\nLine 2\n", encoding="utf-8")
    (repo / "src").mkdir()
    (repo / "src" / "Code.cs").write_text("class Code {}\n", encoding="utf-8")
    (repo / "tests").mkdir()
    (repo / "tests" / "CodeTests.cs").write_text("class CodeTests {}\n", encoding="utf-8")
    (repo / ".github").mkdir()
    (repo / ".github" / "CODEOWNERS").write_text(
        "AGENTS.md @Wrathen\n"
        "/.github/ @Wrathen\n"
        "*.csproj @Wrathen\n"
        "/src/LocalExile/ @Wrathen @evrydayjunglist\n",
        encoding="utf-8",
    )
    run_git(repo, "add", ".")
    run_git(repo, "commit", "-m", "chore: initial")
    run_git(repo, "checkout", "-b", "feature")
    return repo


class TitleValidationTests(unittest.TestCase):
    def test_valid_titles(self):
        valid = [
            "feat: add inventory sync",
            "fix(gateway): handle empty buffer",
            "chore(ci)!: drop legacy workflow",
            "docs(agents/status.md): update trade section",
            "refactor(core_v2): simplify codec",
            "revert: undo broken packet change",
        ]
        for title in valid:
            with self.subTest(title=title):
                self.assertEqual(check_pr.validate_title(title), [])

    def test_invalid_titles(self):
        invalid = [
            "",
            "Add inventory sync",
            "FEAT: uppercase type",
            "unknown: unsupported type",
            "feat(BAD): uppercase scope",
            "feat:",
            "feat:    ",
            "feat: line1\nline2",
            "feat: " + ("a" * 115),
        ]
        for title in invalid:
            with self.subTest(title=title):
                self.assertTrue(check_pr.validate_title(title))


class BodyValidationTests(unittest.TestCase):
    def test_valid_body_has_no_errors_or_warnings(self):
        errors, warnings = check_pr.validate_body(VALID_BODY)
        self.assertEqual(errors, [])
        self.assertEqual(warnings, [])

    def test_empty_body_fails(self):
        errors, _ = check_pr.validate_body("   \n\n ")
        self.assertTrue(errors)

    def test_missing_or_blank_what_changes_fails(self):
        body = "## What changes\n\n<!-- note -->\n\n## Layer\n\nFramework\n\n## Checks\n\n- [x] Done\n"
        errors, _ = check_pr.validate_body(body)
        self.assertTrue(any("What changes" in e for e in errors))

    def test_untouched_layer_prompt_fails(self):
        body = (
            "## What changes\n\nFix bug.\n\n"
            "## Layer\n\n"
            "Framework, Module, League or Mod, and the folder\n"
            "([What goes where](https://github.com/LocalExile/LocalExile/blob/main/AGENTS.md#what-goes-where)):\n\n"
            "## Checks\n\n- [x] `dotnet build GameServer.slnx`\n"
        )
        errors, warnings = check_pr.validate_body(body)
        self.assertTrue(any("Layer" in e for e in errors))
        self.assertEqual(warnings, [])

    def test_layer_prompt_with_answer_passes(self):
        body = (
            "## What changes\n\nFix bug.\n\n"
            "## Layer\n\n"
            "Framework, Module, League or Mod, and the folder\n"
            "([What goes where](https://github.com/LocalExile/LocalExile/blob/main/AGENTS.md#what-goes-where)):\n"
            "Module (`Modules/Core/Combat`)\n\n"
            "## Checks\n\n- [x] `dotnet build GameServer.slnx`\n"
        )
        errors, warnings = check_pr.validate_body(body)
        self.assertEqual(errors, [])
        self.assertEqual(warnings, [])

    def test_checks_advisory_warnings(self):
        missing_checks = "## What changes\n\nFix.\n\n## Layer\n\nFramework\n"
        errors, warnings = check_pr.validate_body(missing_checks)
        self.assertEqual(errors, [])
        self.assertTrue(any("Checks" in w for w in warnings))

        unchecked = (
            "## What changes\n\nFix.\n\n## Layer\n\nFramework\n\n"
            "## Checks\n\n- Base commit of `main`:\n- Head commit:\n- [ ] `dotnet build GameServer.slnx`\n"
        )
        errors, warnings = check_pr.validate_body(unchecked)
        self.assertEqual(errors, [])
        self.assertTrue(any("Checks" in w for w in warnings))

        commit_only = (
            "## What changes\n\nFix.\n\n## Layer\n\nFramework\n\n"
            "## Checks\n\n- Base commit of `main`: 1234567\n- [ ] `dotnet build GameServer.slnx`\n"
        )
        errors, warnings = check_pr.validate_body(commit_only)
        self.assertEqual(errors, [])
        self.assertEqual(warnings, [])


class GitDiffChecksTests(unittest.TestCase):
    def test_micro_pr_tiny_doc_edit_warns(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
            repo = make_repo(tmp)
            (repo / "README.md").write_text("# Repo\nLine 2 fixed\n", encoding="utf-8")
            run_git(repo, "commit", "-am", "docs: typo")

            result, _ = check_pr.evaluate_pr(
                "main",
                "feature",
                "docs: fix typo in readme",
                VALID_BODY,
                repo / ".github" / "CODEOWNERS",
                cwd=repo,
            )
            self.assertTrue(result["ok"])
            self.assertFalse(result["protected"])
            self.assertTrue(any("CONTRIBUTING.md" in w for w in result["warnings"]))

    def test_micro_pr_tiny_code_with_doc_test_churn_warns(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
            repo = make_repo(tmp)
            (repo / "src" / "Code.cs").write_text("class Code { int X => 1; }\n", encoding="utf-8")
            (repo / "tests" / "CodeTests.cs").write_text(
                "class CodeTests {\n" + "".join(f"  void T{i}() {{}}\n" for i in range(22)) + "}\n",
                encoding="utf-8",
            )
            run_git(repo, "commit", "-am", "fix: small tweak with test churn")

            result, _ = check_pr.evaluate_pr(
                "main",
                "feature",
                "fix: small tweak",
                VALID_BODY,
                repo / ".github" / "CODEOWNERS",
                cwd=repo,
                labels=["extra-tests"],
            )
            self.assertTrue(result["ok"])
            self.assertTrue(any("CONTRIBUTING.md" in w for w in result["warnings"]))

    def test_substantive_code_change_does_not_warn(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
            repo = make_repo(tmp)
            (repo / "src" / "Code.cs").write_text(
                "class Code {\n"
                + "".join(f"  int _p{i} = {i};\n" for i in range(10))
                + "}\n",
                encoding="utf-8",
            )
            (repo / "README.md").write_text(
                "# Repo\n" + "".join(f"Doc line {i}\n" for i in range(25)),
                encoding="utf-8",
            )
            run_git(repo, "commit", "-am", "feat: substantive change")

            result, _ = check_pr.evaluate_pr(
                "main",
                "feature",
                "feat: substantive change",
                VALID_BODY,
                repo / ".github" / "CODEOWNERS",
                cwd=repo,
            )
            self.assertTrue(result["ok"])
            self.assertEqual(result["warnings"], [])

    def test_status_line_wrap_and_union_duplicates(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
            repo = make_repo(tmp)
            run_git(repo, "checkout", "main")
            status_dir = repo / "Agents" / "status"
            status_dir.mkdir(parents=True)
            status_file = status_dir / "world.md"
            # Pre-existing long line on main must NOT fail untouched lines.
            status_file.write_text(
                "## Works\n"
                "- Existing item already on main.\n"
                "- " + ("x" * 130) + " untouched legacy line.\n",
                encoding="utf-8",
            )
            run_git(repo, "add", "Agents/status/world.md")
            run_git(repo, "commit", "-m", "docs: seed status")
            run_git(repo, "checkout", "-B", "feature")

            # Add an overlong line (>120) and a duplicate bullet line.
            status_file.write_text(
                "## Works\n"
                "- Existing item already on main.\n"
                "- Existing item already on main.\n"
                "- " + ("x" * 130) + " untouched legacy line.\n"
                "- " + ("word " * 27) + "exceeds wrap limit.\n",
                encoding="utf-8",
            )
            run_git(repo, "commit", "-am", "docs: status bad wrap and dup")

            result, _ = check_pr.evaluate_pr(
                "main", "feature", "docs: update world status", VALID_BODY,
                repo / ".github" / "CODEOWNERS", cwd=repo,
            )
            self.assertFalse(result["ok"])
            self.assertTrue(any("line length > 120" in e for e in result["errors"]))
            self.assertTrue(any("Duplicate status/roadmap entry" in e for e in result["errors"]))

            # Long line only because of markdown link target is allowed; removing dup makes it pass.
            status_file.write_text(
                "## Works\n"
                "- Existing item already on main.\n"
                "- " + ("x" * 130) + " untouched legacy line.\n"
                "- Short entry pointing at [a very descriptive link](../docs/protocol/very-long-file-name-for-protocol-reference-section-12345.md).\n"
                "\n## Quests\n\n| Feature | Status |\n| --- | --- |\n| Bandits | Planned |\n"
                "\n## NPCs\n\n| Feature | Status |\n| --- | --- |\n| Vendors | Planned |\n",
                encoding="utf-8",
            )
            run_git(repo, "commit", "-am", "docs: fix wrap and dup")
            result2, _ = check_pr.evaluate_pr(
                "main", "feature", "docs: update world status", VALID_BODY,
                repo / ".github" / "CODEOWNERS", cwd=repo,
            )
            self.assertTrue(result2["ok"], result2["errors"])

            # Moving an overlong line unchanged and repeating a child bullet under another parent are both fine.
            parts = status_file.read_text(encoding="utf-8").splitlines(keepends=True)
            parts.append(parts.pop(2))
            parts.append("- Act 1:\n  - Not checked.\n- Act 2:\n  - Not checked.\n")
            status_file.write_text("".join(parts), encoding="utf-8")
            run_git(repo, "commit", "-qam", "docs: move entry")
            paths = ["Agents/status/world.md"]
            self.assertEqual([], check_pr.check_status_and_roadmap_hygiene("main", "feature", paths, cwd=repo))
            run_git(repo, "checkout", "-q", "-b", "rename")
            run_git(repo, "mv", "Agents/status/world.md", "Agents/status/areas.md")
            run_git(repo, "commit", "-qm", "docs: rename status file")
            paths.append("Agents/status/areas.md")
            self.assertEqual([], check_pr.check_status_and_roadmap_hygiene("main", "rename", paths, cwd=repo))
            run_git(repo, "checkout", "-q", "feature")

            with status_file.open("a", encoding="utf-8") as status:
                status.write("| Vendors | Planned |\n")
            run_git(repo, "commit", "-am", "docs: duplicate vendor entry")
            errors = check_pr.check_status_and_roadmap_hygiene("main", "feature", ["Agents/status/world.md"], cwd=repo)
            self.assertTrue(any("Duplicate status/roadmap entry" in e for e in errors))

    def test_shared_module_build_settings_and_removing_misplaced_files(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
            repo = make_repo(tmp)
            misplaced = repo / "Modules" / "Legacy"
            misplaced.mkdir(parents=True)
            (misplaced / "Moved.cs").write_text("class Moved {}\n", encoding="utf-8")
            (misplaced / "Deleted.cs").write_text("class Deleted {}\n", encoding="utf-8")
            props = repo / "Modules" / "Directory.Build.props"
            props.write_text("<Project />\n", encoding="utf-8")
            run_git(repo, "add", "Modules")
            run_git(repo, "commit", "-qm", "chore: seed legacy layout")
            run_git(repo, "branch", "before-cleanup")

            (repo / "Modules" / "Core").mkdir()
            run_git(repo, "mv", "Modules/Legacy/Moved.cs", "Modules/Core/Moved.cs")
            run_git(repo, "rm", "Modules/Legacy/Deleted.cs")
            props.write_text("<Project><ItemGroup /></Project>\n", encoding="utf-8")
            run_git(repo, "commit", "-qam", "chore: move module content and update shared settings")
            result, _ = check_pr.evaluate_pr(
                "before-cleanup", "feature", "chore: restore module layout", VALID_BODY, repo / ".github/CODEOWNERS", cwd=repo,
            )
            self.assertTrue(result["ok"], result["errors"])

    def test_module_layer_and_test_budget_with_label_override(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
            repo = make_repo(tmp)
            (repo / "Modules" / "Custom").mkdir(parents=True)
            (repo / "Modules" / "Custom" / "Foo.cs").write_text(
                "class Foo { [Fact] void BadModTest() {} }\n", encoding="utf-8"
            )
            (repo / "tests" / "CodeTests.cs").write_text(
                "class CodeTests {\n"
                "  [Fact] void A() {}\n"
                "  [ClientTablesFact] void B() {}\n"
                "  [GameFilesFact] void C() {}\n"
                "}\n",
                encoding="utf-8",
            )
            run_git(repo, "add", ".")
            run_git(repo, "commit", "-m", "feat: bad module path and too many tests")

            result, _ = check_pr.evaluate_pr(
                "main", "feature", "feat: custom mod and tests", VALID_BODY,
                repo / ".github" / "CODEOWNERS", cwd=repo,
            )
            self.assertFalse(result["ok"])
            self.assertTrue(any("Invalid Modules/ path" in e for e in result["errors"]))
            self.assertTrue(any("inside `Modules/`" in e for e in result["errors"]))
            self.assertTrue(any("Net added test cases is +4" in e for e in result["errors"]))

            # Remove Modules/Custom; committing tests still fails without label, passes with extra-tests label.
            run_git(repo, "rm", "-rf", "Modules")
            run_git(repo, "commit", "-m", "fix: drop invalid module")
            res_no_label, _ = check_pr.evaluate_pr(
                "main", "feature", "test: three gateway tests", VALID_BODY,
                repo / ".github" / "CODEOWNERS", cwd=repo,
            )
            self.assertFalse(res_no_label["ok"])
            self.assertTrue(any("must not commit tests" in e for e in res_no_label["errors"]))
            self.assertTrue(any("Net added test cases is +3" in e for e in res_no_label["errors"]))

            res_labeled, _ = check_pr.evaluate_pr(
                "main", "feature", "test: three gateway tests", VALID_BODY,
                repo / ".github" / "CODEOWNERS", cwd=repo, labels=["extra-tests"],
            )
            self.assertTrue(res_labeled["ok"], res_labeled["errors"])
            self.assertTrue(any("extra-tests" in w for w in res_labeled["warnings"]))

            # Even a single non-attribute edit under tests/ fails without the maintainer label.
            (repo / "tests" / "CodeTests.cs").write_text("class CodeTests { void Helper() {} }\n", encoding="utf-8")
            run_git(repo, "commit", "-am", "chore: edit test helper")
            res_edit, _ = check_pr.evaluate_pr(
                "main", "feature", "chore: edit test helper", VALID_BODY,
                repo / ".github" / "CODEOWNERS", cwd=repo,
            )
            self.assertFalse(res_edit["ok"])
            self.assertTrue(any("must not commit tests" in e for e in res_edit["errors"]))

    def test_unused_methods_are_advisory_and_recognize_tests_and_tools(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
            repo = make_repo(tmp)
            (repo / "src" / "Code.cs").write_text(
                "class Code {\n"
                "    public static int ActiveEntry() => UsedPrivate() + UsedInternal();\n"
                "    static int UsedPrivate() => 1;\n"
                "    static int OrphanPrivateHelper() => 2;\n"
                "    internal static int UsedInternal() => 3;\n"
                "    internal static int TestHookInternal() => 4;\n"
                "    internal static int OrphanInternalHelper() => 5;\n"
                "    public static int OrphanPublicEncoder() => 6;\n"
                "    internal static int CountBenchTargets() => 7;\n"
                "    static void Main() { _ = ActiveEntry(); }\n"
                "}\n"
                "public interface IFrameBudget {\n"
                "    int DefaultFrameBudget() => 16;\n"
                "}\n",
                encoding="utf-8",
            )
            (repo / "tests" / "CodeTests.cs").write_text(
                "class CodeTests { void T(IFrameBudget budget) { _ = Code.TestHookInternal() + budget.DefaultFrameBudget(); } }\n",
                encoding="utf-8",
            )
            bench = repo / "scripts" / "perf" / "PerfBench"
            bench.mkdir(parents=True)
            (bench / "Sample.cs").write_text("class Sample { int Value() => Code.CountBenchTargets(); }\n", encoding="utf-8")
            run_git(repo, "add", ".")
            run_git(repo, "commit", "-m", "feat: add helpers")

            result, _ = check_pr.evaluate_pr(
                "main", "feature", "feat: add helpers", VALID_BODY,
                repo / ".github" / "CODEOWNERS", cwd=repo, labels=["extra-tests"],
            )
            self.assertTrue(result["ok"], result["errors"])
            advisories = [w for w in result["warnings"] if "Unused-method advisory" in w]
            self.assertEqual(len(advisories), 1)
            for name in ("OrphanPrivateHelper", "OrphanInternalHelper", "OrphanPublicEncoder"):
                self.assertIn(name, advisories[0])
            for name in ("UsedPrivate", "TestHookInternal", "ActiveEntry", "CountBenchTargets", "DefaultFrameBudget"):
                self.assertNotIn(name, advisories[0])

    def test_large_pr_and_cross_review_advisories(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
            repo = make_repo(tmp)
            saves_dir = repo / "src" / "GameServer.Gateway" / "Saves"
            saves_dir.mkdir(parents=True)
            (saves_dir / "SaveRows.cs").write_text(
                "class SaveRows {\n" + "".join(f"    int _f{i} = {i};\n" for i in range(1005)) + "}\n",
                encoding="utf-8",
            )
            run_git(repo, "add", ".")
            run_git(repo, "commit", "-m", "feat: big save change")

            result, _ = check_pr.evaluate_pr(
                "main", "feature", "feat: expand save rows", VALID_BODY,
                repo / ".github" / "CODEOWNERS", cwd=repo,
            )
            self.assertTrue(result["ok"], result["errors"])
            self.assertTrue(any("Large PR advisory" in w for w in result["warnings"]))
            self.assertTrue(any("Cross-review advisory" in w for w in result["warnings"]))

            for path in (
                "src/GameServer.Gateway/Player/PlayerInventories.SkinTransfer.cs",
                "src/GameServer.Core/Accounts/AccountService.cs",
                "src/GameServer.Core/Trade/ExchangeMarket.cs",
            ):
                with self.subTest(path=path):
                    advisories = check_pr.check_size_and_cross_review_advisories([path], [(1, 1, path)])
                    self.assertTrue(any("Cross-review advisory" in w for w in advisories))

    def test_codeowners_protected_paths(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
            repo = make_repo(tmp)
            (repo / "AGENTS.md").write_text("# Agents\n", encoding="utf-8")
            run_git(repo, "add", "AGENTS.md")
            run_git(repo, "commit", "-m", "docs: update agents")

            result, report = check_pr.evaluate_pr(
                "main",
                "feature",
                "docs: update agent rules",
                VALID_BODY,
                repo / ".github" / "CODEOWNERS",
                cwd=repo,
            )
            self.assertTrue(result["ok"])
            self.assertTrue(result["protected"])
            self.assertIn("AGENTS.md", report)

    def test_cli_isolated_mode_and_sanitized_report(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
            repo = make_repo(tmp)
            (repo / "src" / "Code.cs").write_text(
                "class Code {\n" + "".join(f"  int P{i}() => {i};\n" for i in range(8)) + "}\n",
                encoding="utf-8",
            )
            run_git(repo, "commit", "-am", "feat: code")

            body_file = Path(tmp) / "body.md"
            json_out = Path(tmp) / "result.json"
            report_out = Path(tmp) / "report.md"
            secret_marker = "RAW_BODY_TOKEN_@someone_<script>"
            body_file.write_text(f"## Random\n\n{secret_marker}\n", encoding="utf-8")

            proc = subprocess.run(
                [
                    sys.executable,
                    "-I",
                    str(SCRIPT_PATH),
                    "--base",
                    "main",
                    "--head",
                    "feature",
                    "--title=-bad-title-@attacker",
                    "--body-file",
                    str(body_file),
                    "--codeowners",
                    str(repo / ".github" / "CODEOWNERS"),
                    "--json-out",
                    str(json_out),
                    "--report",
                    str(report_out),
                ],
                cwd=repo,
                capture_output=True,
                text=True,
                encoding="utf-8",
            )
            self.assertEqual(proc.returncode, 1)
            payload = json.loads(json_out.read_text(encoding="utf-8"))
            report_text = report_out.read_text(encoding="utf-8")
            self.assertFalse(payload["ok"])
            self.assertFalse(payload["protected"])
            self.assertNotIn("-bad-title-@attacker", report_text)
            self.assertNotIn(secret_marker, report_text)
            self.assertNotIn("-bad-title-@attacker", json.dumps(payload))
            self.assertNotIn(secret_marker, json.dumps(payload))


if __name__ == "__main__":
    unittest.main()
