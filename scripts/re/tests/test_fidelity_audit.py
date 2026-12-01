from contextlib import redirect_stdout
import io
from pathlib import Path
import sys
import unittest

sys.path.append(str(Path(__file__).resolve().parents[1]))
from fidelity_audit import print_calibration


class CalibrationTests(unittest.TestCase):
    def test_shifted_finding_and_repeated_new_call_sites(self):
        path = "Example.cs"
        call = "player.NpcEndTalk();\n"
        base = "Begin();\n" + call + "End();\n"

        def report(ref, source):
            findings = [
                {"class": "C3-TALK-TIMING", "entity": path, "hook": f"NpcEndTalk() without NpcClose @ {path}:{line}"}
                for line, text in enumerate(source.splitlines(keepends=True), 1) if text == call
            ]
            return {"ref": ref, "surfaces": [{"surface": "NPC", "findings": findings}]}

        for added_lines in ([], [5, 6]):
            with self.subTest(added_lines=added_lines):
                head = "\n" + base + call * len(added_lines)
                output = io.StringIO()
                with redirect_stdout(output):
                    count = print_calibration(report("base", base), report("head", head), {path: base}, {path: head})
                self.assertEqual(len(added_lines), count)
                self.assertIn("Caught on base & resolved by HEAD: 0", output.getvalue())
                new_lines = [line.rsplit(":", 1)[1] for line in output.getvalue().splitlines() if "[NEW]" in line]
                self.assertEqual([str(n) for n in added_lines], new_lines)


if __name__ == "__main__":
    unittest.main()
