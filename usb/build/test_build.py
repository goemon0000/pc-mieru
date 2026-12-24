import tempfile
import unittest
from pathlib import Path

from manifest import inventories
from verify import dual_signatures

OLD = "signature 1\nimage signature issuers:\n - /CN=Microsoft Corporation UEFI CA 2011\nimage signature certificates:\n"
NEW = "signature 2\nimage signature issuers:\n - /CN=Microsoft UEFI CA 2023\nimage signature certificates:\n"


HERE = Path(__file__).parent


class BuildTests(unittest.TestCase):
    def kernel_lines(self):
        text = (HERE / "grub.cfg").read_text()
        args = next(line for line in text.splitlines() if line.startswith("set pcm_args=")).split('"')[1]
        lines = [line for line in text.splitlines() if "/live/vmlinuz" in line]
        self.assertTrue(lines)
        return [line.replace("${pcm_args}", args) for line in lines]

    def test_readonly_rule_skips_usb_and_fails_closed(self):
        lines = [line for line in (HERE / "99-pcmieru-readonly.rules").read_text().splitlines()
                 if line and not line.startswith("#")]
        self.assertFalse([line for line in lines if "SUBSYSTEMS!=" in line])
        self.assertLess(lines.index('SUBSYSTEMS=="usb", GOTO="pcmieru_end"'),
                        next(i for i, line in enumerate(lines) if "--setro" in line))
        self.assertEqual(lines[-1], 'LABEL="pcmieru_end"')

    def test_every_installed_file_is_copied_into_the_image(self):
        text = (HERE / "build.sh").read_text()
        copied = next(line for line in text.splitlines() if line.startswith('cp "$BASE"/{'))
        for name in ("99-pcmieru-readonly.rules", "pcmieru.service", "live-medium.sh", "grub.cfg"):
            self.assertIn(name, copied)

    def test_services_that_write_to_the_pc_are_masked(self):
        # They clear hibernation and crash records in the PC's firmware variables.
        text = (HERE / "build.sh").read_text()
        loop = text[text.index("for unit in"):]
        masked = loop[:loop.index("; do")].replace("\\", " ").split()
        for unit in ("swap.target", "systemd-hibernate-resume.service",
                     "systemd-hibernate-clear.service", "systemd-pstore.service"):
            self.assertIn(unit, masked)

    def test_kernel_failure_restarts_instead_of_hanging(self):
        for line in self.kernel_lines():
            self.assertIn("panic=10", line.split())
            # README.md adds an option for test builds after the last word.
            self.assertTrue(line.endswith(" quiet loglevel=3"))

    def test_kernel_errors_stay_off_the_screen(self):
        # Harmless driver errors look like a broken PC. "quiet" alone still shows
        # errors, and a "quiet" after loglevel=3 would set the level back to 4.
        for line in self.kernel_lines():
            levels = [word for word in line.split() if word in ("quiet", "debug") or word.startswith("loglevel=")]
            self.assertEqual(levels, ["quiet", "loglevel=3"])

    def test_every_menu_entry_keeps_the_disks_untouched(self):
        lines = self.kernel_lines()
        self.assertEqual(len(lines), 4)
        for line in lines:
            for word in ("boot=live", "nopersistence", "noresume", "noswap", "nofstab", "nonetworking",
                         "raid=noautodetect", "systemd.gpt_auto=0", "systemd.mask=swap.target"):
                self.assertIn(word, line.split())
        # The first entry starts by itself, so it must be the plain one.
        self.assertNotIn("pcmieru.", lines[0])
        self.assertIn("set default=0", (HERE / "grub.cfg").read_text())

    def test_dual_signatures(self):
        dual_signatures(OLD + NEW)
        for text in (OLD, NEW, "", OLD + "issuer: /CN=Microsoft UEFI CA 2023\n"):
            with self.assertRaises(ValueError):
                dual_signatures(text)

    def test_source_inventory_and_license(self):
        with tempfile.TemporaryDirectory() as work:
            root = Path(work)
            doc = root / "usr/share/doc/test"
            doc.mkdir(parents=True)
            (doc / "copyright").write_text("License: MIT\nPermission text\n")
            query = "installed\ttest\t1\ttest-src\t2\tlibx (= 3)\tliby (= 4)\n"
            target = root / "out"
            inventories(root, target, query)
            self.assertIn("MIT", (target / "packages.tsv").read_text())
            self.assertEqual((target / "sources.tsv").read_text(), "source\tversion\nlibx\t3\nliby\t4\ntest-src\t2\n")
            self.assertEqual((target / "copyright/test.txt").read_text(), (doc / "copyright").read_text())

    def test_missing_copyright_fails(self):
        with tempfile.TemporaryDirectory() as work:
            root = Path(work)
            with self.assertRaises(ValueError):
                inventories(root, root / "out", "installed\ttest\t1\ttest\t1\t\t\n")


if __name__ == "__main__":
    unittest.main()
