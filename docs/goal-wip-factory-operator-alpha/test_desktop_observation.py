"""Headless regression for the desktop observer, including the AC-4 low/iow misread."""
import hashlib
from pathlib import Path
import runpy
import sys
import tempfile
import unittest
from unittest.mock import patch, Mock

from PIL import Image, ImageGrab


class ObservationTests(unittest.TestCase):
    def setUp(self):
        driver = Path(__file__).resolve().parents[2] / "WIP/Wip.Factory.Host/Factory/desktop_gui.py"
        with patch.dict(sys.modules, {"pyautogui": Mock()}):
            self.observe = runpy.run_path(str(driver))["observe"]
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.prefix = Path(tmp.name) / "AC-4-12"
        self.frame = Image.new("RGB", (80, 60))
        self.checks = [("absent", "apples"), ("see", "ledger"), ("see", "office"),
                       ("see", "2032-05-23"), ("see", "low")]

    def check(self, readings):
        bounds = (0, 0, 80, 60)
        with patch.dict(self.observe.__globals__, focused=lambda app: bounds, window=lambda pid: bounds), \
                patch.object(ImageGrab, "grab", return_value=self.frame), patch("time.sleep"), \
                patch("subprocess.check_output", side_effect=lambda cmd, **kw: readings[2 if len(readings) == 3 and cmd[-1] == "6" else int("input" in kw)]):
            return self.observe(Mock(), self.checks, self.prefix)

    def test_blank_and_legacy_frames_cannot_pass_design(self):
        gate = runpy.run_path(str(Path(__file__).resolve().parents[2] / "WIP/Wip.Factory.Host/Factory/design_review.py"))
        colors = dict(accent="#4F46D8",text="#19223C",surface="#FFFFFF",error="#AD223C")
        for size in ((920,640),(936,679)):
            with self.assertRaisesRegex(RuntimeError, "navigation-rail"):
                gate["check"](Image.new("RGB", size, "white"),colors,"empty")

    def test_reparented_x11_window_uses_absolute_client_origin(self):
        geo = (b"  Absolute upper-left X:  340\n  Absolute upper-left Y:  180\n"
               b"  Relative upper-left X:  1\n  Relative upper-left Y:  20\n  Width: 920\n  Height: 640\n")
        window = self.observe.__globals__["window"]
        with patch.object(sys,"platform","linux"), patch("subprocess.check_output",side_effect=[b"42",b"23",geo,b"42",b"18"]) as call:
            self.assertEqual(window(23),(340,180,1260,820))
            self.assertEqual(call.call_args.args[0],["xwininfo","-id","42"])
            self.assertIsNone(window(23))

    def test_completion_needs_both_arms_of_a_visible_tick(self):
        gate = runpy.run_path(str(Path(__file__).resolve().parents[2] / "WIP/Wip.Factory.Host/Factory/design_review.py"))
        surface = (255,255,255)
        panel = Image.new("RGB",(920,640),"navy")
        for box in (None,(254,251,270,254)):
            if box:
                panel.paste(surface,box)
            with self.assertRaisesRegex(RuntimeError, "check-mark"):
                gate["check_mark"](panel,surface)
        panel.paste("navy",(251,240,273,262))
        for i in range(16):
            y=255-abs(i-5)
            panel.paste(surface,(254+i,y-1,255+i,y+3))
        gate["check_mark"](panel,surface)

    def test_active_navigation_must_show_complete_label(self):
        gate = runpy.run_path(str(Path(__file__).resolve().parents[2] / "WIP/Wip.Factory.Host/Factory/design_review.py"))
        panel = Image.new("RGB",(920,640),"navy")
        with patch("subprocess.check_output",return_value=b"Complet..."):
            with self.assertRaisesRegex(RuntimeError, "completed-label-clipped"):
                gate["check_completed_label"](panel)
        with patch("subprocess.check_output",return_value=b"Completed\n"):
            gate["check_completed_label"](panel)

    def test_scaled_read_preserves_original_frame(self):
        result = self.check([b"ledger office 2032-05-23 iow", b"ledger office 2032-05-23 low"])
        self.assertEqual(result, hashlib.sha256(self.prefix.with_suffix(".png").read_bytes()).hexdigest())
        self.assertEqual(self.prefix.with_suffix(".txt").read_text(), "ledger office 2032-05-23 low")
        with Image.open(self.prefix.with_suffix(".png")) as image:
            self.assertEqual(image.size, self.frame.size)

    def test_submit_diagnostic_records_only_flags(self):
        with patch("subprocess.check_output", return_value=b"title orchard private-marker high"):
            self.observe.__globals__["record_before_submit"](self.frame, ["orchard", "garden", "high"], self.prefix)
        self.assertEqual(self.prefix.with_suffix(".before").read_text(), "101")
        self.assertFalse(self.prefix.with_suffix(".txt").exists())

    def test_block_read_recovers_linux_row(self):
        self.checks = [("absent", "orchard"), ("see", "harvest")]
        self.check([b"garden", b"garden", b"harvest garden"])
        self.assertEqual(self.prefix.with_suffix(".txt").read_text(), "harvest garden")

    def test_no_union_or_fuzzy_match(self):
        with self.assertRaisesRegex(RuntimeError, "desktop-observation-mismatch"):
            self.check([b"ledger office 2032-05-23 iow", b"low"])

    def test_cannot_erase_negative_evidence(self):
        with self.assertRaisesRegex(RuntimeError, "desktop-observation-mismatch"):
            self.check([b"apples ledger office 2032-05-23 iow", b"ledger office 2032-05-23 low"])


if __name__ == "__main__":
    unittest.main()
