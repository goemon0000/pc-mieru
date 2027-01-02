import os
import re
import shutil
import struct
import subprocess
import tempfile
import unittest
from pathlib import Path, PurePosixPath

from image import head
from manifest import inventories
from verify import dual_signatures, grub_prefix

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
        for name in ("99-pcmieru-readonly.rules", "pcmieru.service", "pcmieru-link.network", "pcmieru-wifi@.service",
                     "live-medium.sh", "ended.sh", "grub.cfg"):
            self.assertIn(name, copied)

    def test_a_program_that_ended_is_not_a_silent_screen(self):
        self.assertIn("ExecStopPost=-/bin/sh /opt/pcmieru/ended.sh", (HERE / "pcmieru.service").read_text())
        shell = shutil.which("sh")
        if not shell:
            self.skipTest("needs a shell")
        with tempfile.TemporaryDirectory() as folder:
            line = Path(folder) / "cmdline"

            def said(options, result):
                line.write_text(options)
                done = subprocess.run([shell, str(HERE / "ended.sh"), str(line)], capture_output=True, text=True,
                                      env={**os.environ, "SERVICE_RESULT": result})
                self.assertEqual(done.returncode, 0)
                return done.stdout
            for options in ("quiet", "quiet pcmieru.mode=erase"):
                self.assertEqual(said(options, "success"), "")
            for result in ("signal", "core-dump", "exit-code", "oom-kill"):
                erase, other = said("quiet pcmieru.mode=erase x=1", result), said("quiet", result)
                self.assertIn("Do not turn the power off", erase)
                self.assertNotIn("hold its power button", erase)
                self.assertIn("hold its power button", other)

    def test_services_that_write_to_the_pc_are_masked(self):
        # They clear hibernation and crash records in the PC's firmware variables.
        text = (HERE / "build.sh").read_text()
        loop = text[text.index("for unit in"):]
        masked = loop[:loop.index("; do")].replace("\\", " ").split()
        for unit in ("swap.target", "systemd-hibernate-resume.service",
                     "systemd-hibernate-clear.service", "systemd-pstore.service",
                     # These would end an erasure half way.
                     "sleep.target", "suspend.target", "ctrl-alt-del.target", "systemd-logind.service"):
            self.assertIn(unit, masked)
        self.assertIn("CtrlAltDelBurstAction=none", text)
        self.assertIn("'kernel.sysrq = 0\\n' > /etc/sysctl.d/zz-", text)
        self.assertIn("/usr/lib/udev/rules.d/*hdparm*", text)

    def test_folders_that_settings_are_written_to_are_made_first(self):
        # The minimal system has no /etc/sysctl.d: the build stopped there once, after three minutes.
        lines = (HERE / "build.sh").read_text().splitlines()
        made = {"/etc"}
        for line in lines:
            if line.strip().startswith("mkdir -p /etc/"):
                for folder in line.split()[2:]:
                    made.update([folder, *map(str, PurePosixPath(folder).parents)])
            if "> /etc/" in line:
                folder = line.split("> ")[1].rsplit("/", 1)[0]
                self.assertIn(folder, made, line)
        self.assertIn("/etc/sysctl.d", made)

    def test_the_network_stays_off_until_started_by_hand(self):
        text = (HERE / "build.sh").read_text()
        loop = text[text.index("for unit in"):]
        masked = loop[:loop.index("; do")].replace("\\", " ").split()
        # The service alone can be started. Nothing that would start it or wait for it.
        self.assertNotIn("systemd-networkd.service", masked)
        for unit in ("systemd-networkd.socket", "systemd-networkd-wait-online.service", "systemd-resolved.service",
                     "systemd-timesyncd.service", "wpa_supplicant.service"):
            self.assertIn(unit, masked)
        self.assertIn("rm -f /etc/systemd/system/*.wants/systemd-networkd*", text)
        self.assertNotRegex(text, r"systemctl (enable|start) systemd-networkd")
        for word in ("openssl", "iproute2"):
            self.assertRegex(text, rf"--include=\S*\b{word}\b")
        settings = [line for line in (HERE / "pcmieru-link.network").read_text().splitlines()
                    if line and not line.startswith("#")]
        self.assertEqual(settings, [
            "[Match]", "Type=ether wlan", "[Link]", "ActivationPolicy=manual",
            "[Network]", "DHCP=ipv4", "LinkLocalAddressing=ipv4", "IPv6AcceptRA=no",
            "[DHCPv4]", "ClientIdentifier=mac", "SendHostname=no", "UseRoutes=no", "UseGateway=no", "UseDNS=no",
            "UseNTP=no", "UseHostname=no", "UseDomains=no"])

    def test_a_wireless_network_is_joined_only_by_hand(self):
        text = (HERE / "build.sh").read_text()
        self.assertIn("rm -f /etc/systemd/system/*.wants/wpa_supplicant*", text)
        self.assertNotRegex(text, r"systemctl (enable|start) \S*(wpa|wifi)")
        unit = (HERE / "pcmieru-wifi@.service").read_text().splitlines()
        self.assertNotIn("[Install]", unit)
        network = (HERE.parent / "app/link/network.py").read_text(encoding="utf-8")
        record = next(line for line in network.splitlines() if line.startswith("RECORD = ")).split('"')[1]
        self.assertTrue(record.startswith("/run/"))  # names of networks stay in memory and out of the log
        for line in (f"StandardOutput=append:{record}", "StandardError=null"):
            self.assertIn(line, unit)
        settings = next(line for line in network.splitlines() if line.startswith("SETTINGS = ")).split('"')[1]
        self.assertTrue([line for line in unit if line.startswith("ExecStart=") and f"-c{settings} " in line])
        packages = next(line for line in text.splitlines() if "--include=" in line).split("=", 1)[1].split()[0].split(",")
        for package in ("wpasupplicant", "iw", "wireless-regdb", "firmware-iwlwifi", "firmware-realtek",
                        "firmware-atheros", "firmware-brcm80211", "firmware-mediatek"):
            self.assertIn(package, packages)
        # Both the image and the collected sources need the section the firmware is in.
        self.assertIn("trixie main non-free-firmware", text)
        self.assertIn("trixie main non-free-firmware", (HERE / "sources.sh").read_text())

    def test_audio_and_camera(self):
        text = (HERE / "build.sh").read_text()
        include = next(line for line in text.splitlines() if "--include=" in line)
        packages = include.split("=", 1)[1].split()[0].split(",")
        for package in ("alsa-utils", "alsa-ucm-conf", "firmware-sof-signed", "firmware-intel-sound", "firmware-cirrus"):
            self.assertIn(package, packages)
        for line in (text + (HERE / "grub.cfg").read_text()).splitlines():
            if "blacklist" in line:
                self.assertNotRegex(line, r"\b(snd[_-]|uvcvideo)")

    def test_only_a_development_build_obeys_commands(self):
        lines = (HERE / "build.sh").read_text().splitlines()
        inside, found = None, []
        for line in lines:
            if line.strip().startswith("if "):
                inside = line.strip()
            elif line.strip() == "fi":
                inside = None
            elif "/dev/start.py" in line or "pcmieru/dev" in line:
                found.append(inside)
        self.assertEqual(len(found), 4)
        self.assertEqual(set(found), {"if [[ -d dev ]]; then  # only in an image made with PCM_DEV=1",
                                      "if [[ -n ${PCM_DEV:-} ]]; then"})
        self.assertIn("NAME=pcmieru-usb-dev", "\n".join(lines))
        # Nobody can log in to the usual one: what belongs to SSH is only there for a development build.
        doors = [line.strip() for line in lines if "openssh" in line]
        self.assertEqual(doors, ["${PCM_DEV:+--include=openssh-server} \\"])
        self.assertFalse([name.name for name in HERE.iterdir() if "ssh" in name.name])
        # The program that everyone gets knows nothing of it.
        self.assertIn("ExecStart=/usr/bin/python3 -B /opt/pcmieru/app/main.py",
                      (HERE / "pcmieru.service").read_text().splitlines())
        for path in [*(HERE.parent / "app").rglob("*.py"), *(HERE.parent / "collector").glob("*.py")]:
            if "tests" not in path.parts:
                self.assertNotRegex(path.read_text(encoding="utf-8"), r"pcmieru-dev|PCM_DEV|pcmieru/dev|op_run|sshd", str(path))

    def test_the_tools_for_erasing_are_in_the_image(self):
        include = next(line for line in (HERE / "build.sh").read_text().splitlines() if "--include=" in line)
        packages = include.split("=", 1)[1].split()[0].split(",")
        for package in ("nvme-cli", "hdparm", "sg3-utils", "mmc-utils"):
            self.assertIn(package, packages)

    def test_only_one_menu_entry_can_erase(self):
        lines = self.kernel_lines()
        erase = [line for line in lines if "erase" in line]
        self.assertEqual(erase, lines[-1:])
        self.assertIn("pcmieru.mode=erase", erase[0].split())
        self.assertIn("libata.allow_tpm=1", erase[0].split())
        self.assertFalse([line for line in lines[:-1] if "allow_tpm" in line])

    def test_the_readme_names_every_kind_of_file_that_is_saved(self):
        app = HERE.parent / "app"
        source = "\n".join(path.read_text(encoding="utf-8") for path in app.rglob("*.py") if "tests" not in path.parts)
        kinds = set(re.findall(r"pcm-([a-z]+)-\{", source))
        for outputs in re.findall(r"^OUTPUTS = \{(.+)\}$", source, re.M):
            kinds.update(re.findall(r'"([a-z]+)": \(', outputs))
        kinds.update(re.findall(r'found\.append\(\("([a-z]+)", "json"', source))
        self.assertLessEqual({"condition", "checkup", "listing", "card", "analysis", "screen", "erase"}, kinds)
        # People decide from this list what to delete before the stick goes to someone else.
        japanese, english = (HERE / "README.txt").read_text(encoding="utf-8").split("-" * 70)
        for text in (japanese, english):
            self.assertEqual(set(re.findall(r"pcm-([a-z]+)\b", text)), kinds)
        # The note beside the results names no file that is never written.
        self.assertEqual(set(re.findall(r"pcm-([a-z]+)\b", (HERE / "results-README.txt").read_text(encoding="utf-8"))),
                         {"listing", "card", "condition", "checkup", "analysis"})

    def test_the_first_steps_name_what_the_screen_and_the_boot_menu_say(self):
        pages = (HERE.parent / "app/pages.py").read_text(encoding="utf-8")
        said = {key: pair for key, *pair in re.findall(r'^    "([\w.]+)": \("([^"]+)",\s+"([^"]+)"\),$', pages, re.M)}
        grub = (HERE / "grub.cfg").read_text(encoding="utf-8")
        steps = []
        for at, (text, end) in enumerate(zip((HERE / "README.txt").read_text(encoding="utf-8").split("-" * 70),
                                             ("[用意]", "Use a FAT32"))):
            first = " ".join(text.split(end)[0].split())
            quoted = re.findall(r"「([^」]+)」" if at == 0 else r'"([^"]+)"', first)
            keys = ["home.all", "home.guide", "home.measure", "home.all", "home.results", "finish.save", "finish.only"]
            names = [said[key][at] for key in keys]
            self.assertEqual([q for q in quoted if q not in ("用意", "使える機種")], names)
            for entry in ("Basic display", "Text screen"):
                self.assertIn(entry, first)
                self.assertIn(entry, grub)
            steps.append(first.count("・" if at == 0 else " - "))
        self.assertEqual(steps, [3, 3])

    def test_the_readme_tells_where_to_report_and_what_may_be_changed(self):
        for text in (HERE / "README.txt").read_text(encoding="utf-8").split("-" * 70):
            for words in ("https://github.com/goemon0000/pc-mieru/issues", "MIT", "GPL", "PCMieru/licenses"):
                self.assertIn(words, text)
            self.assertRegex(text, "ファームウェアには、配れても改変や解析はできない|firmware .*\\s.*not changed")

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
        self.assertEqual(len(lines), 5)
        for line in lines:
            for word in ("boot=live", "nopersistence", "noresume", "noswap", "nofstab", "nonetworking",
                         "raid=noautodetect", "systemd.gpt_auto=0", "systemd.mask=swap.target",
                         # A drive behind the multipath layer looks like no real drive and would go unnoticed.
                         "nvme_core.multipath=N"):
                self.assertIn(word, line.split())
        # The first entry starts by itself, so it must be the plain one.
        self.assertNotIn("pcmieru.", lines[0])
        self.assertIn("set default=0", (HERE / "grub.cfg").read_text())

    def test_pcs_without_a_64_bit_uefi_can_start(self):
        text = (HERE / "build.sh").read_text()
        include = next(line for line in text.splitlines() if "--include=" in line)
        packages = include.split("=", 1)[1].split()[0].split(",")
        for package in ("shim-signed", "grub-efi-amd64-signed", "grub-efi-ia32-unsigned", "grub-pc-bin"):
            self.assertIn(package, packages)
        self.assertRegex(text, r"cp \S+/grubia32\.efi /export/EFI/BOOT/BOOTIA32\.EFI\n")
        self.assertRegex(text, r'verify\.py" .*"\$GRUB" "\$STICK/EFI/BOOT/BOOTIA32\.EFI"')
        # The partition starts where image.py says, and no file is written in front of it.
        self.assertIn('--offset 2048 -h 2048 "$WORK/$NAME.img"', text)
        self.assertIn('mcopy -i "$WORK/$NAME.img@@1M"', text)
        # Nothing can be loaded later in a PC without UEFI: every command of the menu is built in.
        modules = text.split("-o /bios/core.img", 1)[1].split("\n", 2)[1].split()
        menu = (HERE / "grub.cfg").read_text()
        for module in ("biosdisk", "part_msdos", "fat", "normal", "linux", "probe", "test", "echo", "sleep", "reboot", "cpuid", "all_video"):
            self.assertIn(module, modules)
        commands = {line.split()[0] for line in menu.splitlines() if line.strip() and not line.startswith("#")}
        self.assertEqual(commands, {"set", "if", "else", "fi", "menuentry", "}", "linux", "initrd",
                                    "insmod", "echo", "sleep", "reboot", "probe"})

    @unittest.skipUnless(shutil.which("sh"), "needs a shell")
    def test_the_menu_on_every_kind_of_pc(self):
        # The part in front of the entries is close enough to a shell script to run as one.
        text = (HERE / "grub.cfg").read_text().split("\nmenuentry", 1)[0]
        lines = [line.replace("set ", "", 1) if line.strip().startswith("set ") else line
                 for line in text.splitlines() if not line.startswith("probe ")]
        script = """cpuid() { [ "$long" = 1 ]; }
insmod() { echo "insmod $1"; }
sleep() { :; }
reboot() { echo reboot; exit; }
""" + "\n".join(lines) + '\necho "$pcm_args|$gfxpayload"\n'
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "menu.sh"
            path.write_bytes(script.encode())

            def menu(cpu, platform, long):
                done = subprocess.run([shutil.which("sh"), str(path)], capture_output=True, text=True,
                                      env={**os.environ, "grub_cpu": cpu, "grub_platform": platform, "long": long, "gfxpayload": ""})
                self.assertEqual((done.returncode, done.stderr), (0, ""))
                return done.stdout
            signed, small, old = menu("x86_64", "efi", "1"), menu("i386", "efi", "1"), menu("i386", "pc", "1")
            for platform in ("efi", "pc"):
                refused = menu("i386", platform, "0")
                self.assertIn("32-bit processor", refused)
                self.assertTrue(refused.endswith("reboot\n"))
        # Secure Boot allows no other modules, and only the 32-bit UEFI must not be called.
        self.assertNotIn("insmod", signed)
        self.assertNotIn("efi=", signed + old)
        self.assertIn(" panic=10 efi=noruntime|\n", small)
        self.assertTrue(signed.endswith("|\n"))
        self.assertIn("insmod all_video", small)
        self.assertIn("insmod all_video", old)
        self.assertRegex(old, r"\|1024x768x32,.*,auto\n$")

    def grub(self, size=3000):
        boot = bytearray(512)
        boot[0x5c:0x64] = struct.pack("<Q", 1)
        boot[0x66] = 0xeb
        boot[510:] = b"\x55\xaa"
        core = bytearray(b"c" * size)
        core[500:510] = struct.pack("<QH", 2, (size + 511) // 512 - 1)
        return boot, core

    def test_the_image_has_grub_in_front_of_one_active_partition(self):
        boot, core = self.grub()
        data = head(bytes(boot), bytes(core), 1_000_000)
        self.assertEqual(data[512:], bytes(core))
        self.assertEqual(data[510:512], b"\x55\xaa")
        self.assertEqual(data[0x66:0x68], b"\x90\x90")
        self.assertEqual((data[446], data[450], struct.unpack_from("<II", data, 454)), (0x80, 0x0c, (2048, 997_952)))
        self.assertEqual(data[462:510], bytes(48))
        self.assertNotEqual(data[440:444], head(bytes(boot), bytes(core), 1_000_000)[440:444])

    def test_an_unexpected_grub_gives_no_image(self):
        def broken(change, size=3000, sectors=1_000_000):
            boot, core = self.grub(size)
            change(boot, core)
            with self.assertRaises(ValueError):
                head(bytes(boot), bytes(core), sectors)
        broken(lambda boot, core: boot.pop())
        broken(lambda boot, core: boot.__setitem__(510, 0))
        broken(lambda boot, core: boot.__setitem__(0x5c, 2))
        broken(lambda boot, core: boot.__setitem__(0x66, 0x90))
        broken(lambda boot, core: core.__setitem__(500, 3))
        broken(lambda boot, core: core.__setitem__(508, 1))
        broken(lambda boot, core: None, size=2047 * 512 + 1)
        broken(lambda boot, core: None, sectors=2048)
        broken(lambda boot, core: None, sectors=1 << 32)
        boot, core = self.grub(2047 * 512)
        self.assertEqual(len(head(bytes(boot), bytes(core), 1_000_000)), 1 << 20)

    def test_the_prefix_is_read_from_32_and_64_bit_grub(self):
        for kind, layout in ((0x20b, "<I4xQQ"), (0x10b, "<III")):
            start = struct.calcsize(layout)
            prefix = struct.pack("<II", 3, 8 + 16) + b"/EFI/debian".ljust(16, b"\0")
            mods = struct.pack(layout, 0x676d696d, start, start + len(prefix)) + prefix
            pe = bytearray(0x200)
            pe[0x3c:0x40] = struct.pack("<I", 0x40)
            pe[0x40:0x44] = b"PE\0\0"
            pe[0x46:0x48] = struct.pack("<H", 1)
            pe[0x54:0x56] = struct.pack("<H", 2)
            pe[0x58:0x5a] = struct.pack("<H", kind)
            pe[0x5a:0x62] = b"mods".ljust(8, b"\0")
            pe[0x6a:0x72] = struct.pack("<II", len(mods), 0x200)
            self.assertEqual(grub_prefix(bytes(pe) + mods), "/EFI/debian")
            wrong = bytes(pe) + mods.replace(b"debian", b"ubuntu")
            with self.assertRaises(ValueError):
                grub_prefix(wrong)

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
