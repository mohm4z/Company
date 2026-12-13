"""The lane spec checker (tools/factory/lane_spec.py): every case of lane_spec_cases.py, run as one process."""
import os
import subprocess
import sys
import unittest

import _util


class LaneSpec(unittest.TestCase):
    def test_every_case_of_the_lane_spec_check_passes(self):
        cases = os.path.join(_util.ROOT, "tests", "engine", "lane_spec_cases.py")
        r = subprocess.run([sys.executable, "-I", cases, _util.ROOT], capture_output=True, text=True, encoding="utf-8",
                           errors="replace", timeout=600)
        failed = [l for l in r.stdout.splitlines() if l.startswith("FAIL")]
        self.assertEqual(r.returncode, 0, "\n".join(failed[:20]) + r.stderr[-2000:])
        self.assertIn("spec-check check: PASS", r.stdout)


if __name__ == "__main__":
    unittest.main()
