import json
import tempfile
import unittest
from pathlib import Path

import modules
import pages
import session as sessions
from tests.test_app import BANNED, make

faults = modules.load(("faults",))[0]
collector = sessions.collector

START = "[    0.000000] Linux version 6.12.0-test (Debian)\n"
UNCORRECTED = {
    "mce": "mce: [Hardware Error]: CPU 0: Machine Check Exception: 5 Bank 4: b200000000070005",
    "amd": "[Hardware Error]: CPU:0 (19:21:0) MC0_STATUS[Over|UE|MiscV|AddrV|-]: 0xbc002800000c0135",
    "cper": "{1}[Hardware Error]: event severity: fatal",
    "recoverable": "{2}[Hardware Error]: event severity: recoverable",
    "edac": "EDAC MC0: 1 UE memory read error on CPU_SrcID#0_DIMM_A1 (channel:0 slot:0)",
    "poison": "Memory failure: 0x12345: recovery action for dirty LRU page: Recovered",
    "pcie": "pcieport 0000:00:1c.0: PCIe Bus Error: severity=Uncorrectable (Non-Fatal), type=Transaction Layer, (Receiver ID)",
    "medium": "critical medium error, dev sdb, sector 2048 op 0x0:(READ) flags 0x80700 phys_seg 1 prio class 0",
}
WORTH = {
    "mceCorrected": "mce: [Hardware Error]: CPU 1: Machine Check: 0 Bank 7: 8c00004000010093",
    "amdCorrected": "[Hardware Error]: CPU:2 (19:21:0) MC17_STATUS[-|CE|MiscV|AddrV|-]: 0x9c2040000000011b",
    "logged": "mce: [Hardware Error]: Machine check events logged",
    "edac": "EDAC MC1: 3 CE memory read error on CPU_SrcID#0_DIMM_B1",
    "pcie": "nvme 0000:01:00.0: PCIe Bus Error: severity=Correctable, type=Physical Layer, (Receiver ID)",
    "timeout": "nvme nvme0: I/O tag 12 (100c) opcode 0x2 (I/O Cmd) QID 3 timeout, aborting req_op:READ(0) size:4096",
    "reset": "nvme nvme0: controller is down; will reset: CSTS=0xffffffff, PCI_STATUS=0x10",
    "nvmeError": "nvme0n1: Read(0x2) @ LBA 100, 8 blocks, Unrecovered Read Error (sct 0x2 / sc 0x81) DNR",
    "ata": "ata1.00: exception Emask 0x10 SAct 0x0 SErr 0x40d0000 action 0xe frozen",
    "slow": "ata1: limiting SATA link speed to 1.5 Gbps",
    "io": "I/O error, dev sdb, sector 8 op 0x0:(READ) flags 0x0 phys_seg 1 prio class 0",
    "buffer": "Buffer I/O error on dev sdb1, logical block 3, async page read",
    "heat": "CPU0: Core temperature is above threshold, cpu clock is throttled (total events = 1)",
    "usb": "usb 1-4: device descriptor read/64, error -71",
}
QUIET = ("ACPI BIOS Error (bug): Could not resolve symbol [\\_SB.PCI0], AE_NOT_FOUND (20240827/psargs-330)",
         "r8169 0000:02:00.0: Direct firmware load for rtl_nic/test.fw failed with error -2",
         "I/O error, dev sda, sector 8 op 0x0:(READ) flags 0x0 phys_seg 1 prio class 0",
         "Buffer I/O error on dev sda1, logical block 3, async page read",
         "I/O error, dev sr0, sector 8 op 0x0:(READ) flags 0x0 phys_seg 1 prio class 0",
         "operation not supported error, dev sdb, sector 0 op 0x3:(DISCARD) flags 0x800 phys_seg 1 prio class 0",
         "ata1: SATA link up 6.0 Gbps (SStatus 133 SControl 300)",
         "pcieport 0000:00:1c.0: AER: Correctable error message received from 0000:01:00.0",
         "CPU0: Core temperature/speed normal (total events = 1)")


def log(*lines):
    return START + "".join(f"[   12.{i:06d}] {line}\n" for i, line in enumerate(lines))


class Faults(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)

    def run_with(self, output, cancelled=lambda: False, boot_disk="sda"):
        def command(args, accepted=None, binary=False):
            self.assertEqual(args, ["dmesg"])
            if isinstance(output, Exception):
                raise output
            return output.encode() if isinstance(output, str) else output
        session = sessions.Session(root=self.root, command=command, boot_disk=boot_disk)
        return faults.run(session, lambda key, **k: key, lambda *a: None, cancelled)

    def test_only_uncorrected_errors_fail(self):
        for name, line in UNCORRECTED.items():
            with self.subTest(name):
                self.assertEqual(self.run_with(log(line))["status"], "failed")
        for name, line in WORTH.items():
            with self.subTest(name):
                self.assertEqual(self.run_with(log(line))["status"], "attention")

    def test_each_kind_is_counted_once(self):
        record = self.run_with(log(*WORTH.values()))
        self.assertEqual({k: v for k, v in record["counts"].items() if v}, {
            "machineCorrected": 2, "memoryCorrected": 3, "pcieCorrected": 1, "nvmeTimeouts": 1, "nvmeResets": 1,
            "nvmeErrors": 1, "ataErrors": 1, "ataSlowdowns": 1, "ioErrors": 2, "overheat": 1, "usbErrors": 1})
        self.assertEqual(self.run_with(log(WORTH["logged"]))["counts"]["machineOther"], 1)

    def test_common_messages_do_not_change_the_verdict(self):
        record = self.run_with(log(*QUIET))
        self.assertEqual(record["status"], "passed")
        self.assertEqual({k: v for k, v in record["counts"].items() if v},
                         {"acpiErrors": 1, "firmwareMissing": 1, "bootUsbErrors": 2})
        self.assertTrue(record["fromStart"])
        self.assertFalse(self.run_with("[  900.000000] usb 1-1: new device\n")["fromStart"])

    def test_errors_of_an_earlier_start_are_not_counted_as_current(self):
        record = self.run_with(log("BERT: Error records from previous boot:", "[Hardware Error]: event severity: fatal",
                                   "BERT: Total records found: 1"))
        self.assertEqual((record["status"], record["previousBootErrorRecords"], record["counts"]["machineUncorrected"]),
                         ("attention", 1, 0))
        saved = self.root / "var/lib/systemd/pstore/1"
        saved.mkdir(parents=True)
        (saved / "dmesg.txt").write_text("panic")
        (self.root / "sys/firmware/acpi/tables").mkdir(parents=True)
        (self.root / "sys/firmware/acpi/tables/BERT").write_bytes(b"BERT")
        record = self.run_with(log())
        self.assertEqual((record["status"], record["crashRecords"], record["bertTable"]), ("attention", 1, True))

    def test_no_line_of_the_log_is_kept(self):
        record = self.run_with(log("usb 1-4: SerialNumber: FICT0000SERIAL", "eth0: link up 02:00:00:aa:bb:cc",
                                   *UNCORRECTED.values()))
        self.assertNotRegex(json.dumps(record), r"FICT|aa:bb|DIMM|0000:00")

    def test_no_log_and_cancel(self):
        self.assertEqual(self.run_with(collector.Unavailable("unsupported"))["reason"], "noCommand")
        self.assertEqual(self.run_with(collector.Unavailable("timeout"))["status"], "error")
        self.assertEqual(self.run_with("")["status"], "error")
        self.assertEqual(self.run_with(log(), cancelled=lambda: True)["status"], "cancelled")
        self.assertEqual(self.run_with(b"\xff\xfe broken \x00\n")["status"], "passed")

    def test_screen(self):
        records = [self.run_with(log(*UNCORRECTED.values(), *WORTH.values(), *QUIET)), self.run_with(log()),
                   self.run_with(collector.Unavailable("unsupported"))]
        for size in ((640, 480), (1366, 768)):
            for record in records:
                app, session, home = make([faults], size)
                session.records["faults"] = record
                for language in ("ja", "en"):
                    app.words.language = language
                    app.open(pages.CheckPage(app, session, faults))
                    app.draw()
                    shown = faults.lines(record, app.words)
                    self.assertTrue(shown)
                    self.assertFalse([w for w in BANNED if w in json.dumps(shown, ensure_ascii=False).lower()])


if __name__ == "__main__":
    unittest.main()
