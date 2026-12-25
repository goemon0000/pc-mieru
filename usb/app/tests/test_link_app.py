"""What the mothership can ask for, the screen of the connection and the networks. No network is touched."""
import hashlib
import io
import json
from pathlib import Path
import tempfile
import threading
import time
import unittest
from types import SimpleNamespace
from unittest.mock import patch

from PIL import Image

import inputs
import session as sessions  # first: it adds the folder of the collector
from link import letters, network as networks, screens, wifi as wireless
from link.operations import Operations, about_machine
from link.server import Refused
from link.service import MISSES, Link
import modules.link
import pages
import collector

from tests.test_app import fake_module, make

SERIAL = "FAKESERIAL123456"
SCAN = """BSS 02:00:00:00:00:01(on wlan0)
\tTSF: 1 usec (0d, 00:00:00)
\tcapability: ESS Privacy ShortSlotTime (0x0411)
\tsignal: -71.00 dBm
\tSSID: Example Home
\tRSN:\t * Version: 1
\t\t * Group cipher: CCMP
\t\t * Authentication suites: PSK SAE
\tWPA:\t * Version: 1
BSS 02:00:00:00:00:02(on wlan0)
\tfreq: 2462.0
\tcapability: ESS Privacy (0x0411)
\tsignal: -40.00 dBm
\tSSID: Example Home
\tRSN:\t * Version: 1
\t\t * Authentication suites: PSK
BSS 02:00:00:00:00:03(on wlan0)
\tcapability: ESS (0x0401)
\tsignal: -30.00 dBm
\tSSID: Example Cafe
BSS 02:00:00:00:00:04(on wlan0)
\tcapability: ESS Privacy (0x0411)
\tsignal: -80.00 dBm
\tSSID: \\xe5\\xae\\xb6\\x5cnet
\tRSN:\t * Version: 1
\t\t * Authentication suites: SAE FT/SAE
BSS 02:00:00:00:00:05(on wlan0)
\tcapability: ESS Privacy (0x0411)
\tsignal: -50.00 dBm
\tSSID: Example Office
\tRSN:\t * Version: 1
\t\t * Authentication suites: IEEE 802.1X
BSS 02:00:00:00:00:06(on wlan0)
\tcapability: ESS Privacy (0x0411)
\tsignal: -50.00 dBm
\tSSID: Example Old
BSS 02:00:00:00:00:07(on wlan0)
\tsignal: -50.00 dBm
\tSSID: \\x00\\x00
"""
UUID = "12345678-1234-1234-1234-123456789abc"
MAC = "02:00:5e:10:20:30"


def commands(args):
    if args == ["dmidecode"]:
        return ("Handle 0x0001, DMI type 1, 27 bytes\nSystem Information\n\tManufacturer: Example Maker\n"
                f"\tProduct Name: Model {SERIAL}\n\tSerial Number: {SERIAL}\n\tUUID: {UUID}\n")
    raise collector.Unavailable("unsupported")


class Screen(unittest.TestCase):
    """The app with a thread that plays the loop of the screen."""

    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.files = {}

        def measure(session, progress=None):
            session.condition = {"format": "pcm-condition/1", "measuredAtUtc": "2026-12-24T00:00:00Z", "checks": []}
            session.identifiers = {SERIAL}
            session.revision += 1

        for target in (patch.object(sessions.Session, "measure", measure),
                       patch.object(sessions.medium, "save_payload", self.keep),
                       patch.object(sessions.medium, "serialize", sessions.serialize)):
            target.start()
            self.addCleanup(target.stop)
        self.gate = threading.Event()
        self.gate.set()
        self.module = fake_module()

        def run(session, t, progress, cancelled):
            progress("working", 0.25)
            while not self.gate.wait(0.01):
                if cancelled():
                    return {"status": "cancelled", "seconds": 1}
            return {"status": "passed", "seconds": 2}

        self.module.run = run
        hand = fake_module("hand", auto=False)
        hand.TEXT["hand.title"] = ("手の確認", "By hand")
        self.app, self.session, self.home = make([self.module, hand, modules.link])
        self.session.root, self.session.command = self.root, commands
        self.operations, self.state = Operations(self.app, self.session, about_machine(self.session)), {}
        stop = threading.Event()

        def loop():
            while not stop.is_set():
                self.app.step()
                time.sleep(0.005)

        thread = threading.Thread(target=loop, daemon=True)
        thread.start()
        self.addCleanup(thread.join, 5)
        self.addCleanup(stop.set)
        self.addCleanup(self.gate.set)

    def keep(self, payload, name, identity, step=None, overwrite=False):
        if name in self.files and not overwrite:
            raise FileExistsError()
        self.files[name] = payload

    def ask(self, op, **fields):
        return self.operations({**fields, "id": 1, "op": op}, self.state)

    def refused(self, word, op, **fields):
        with self.assertRaises(Refused) as caught:
            self.ask(op, **fields)
        self.assertEqual(str(caught.exception), word)

    def on_screen(self, call):
        return self.operations.on_screen(call)

    def idle(self):
        end = time.monotonic() + 5
        while self.ask("status")[0]["job"]:
            self.assertLess(time.monotonic(), end)
            time.sleep(0.01)

    def test_hello(self):
        answer = self.ask("hello", language="en")[0]
        self.assertEqual(answer["vendor"], "Example Maker")
        self.assertIsNone(answer["product"])  # it holds the serial number
        self.assertEqual(answer["modules"][0], {"key": "demo", "title": "Demo", "auto": True})
        self.assertEqual(self.app.words.language, "ja")  # the screen of this PC stays as it was
        self.refused("invalid", "hello", language="fr")
        self.refused("unknown", "erase")
        self.refused("unknown", "__call__")

    def test_one_check_and_then_another(self):
        self.gate.clear()
        self.ask("start", what="demo")
        status = self.ask("status")[0]
        self.assertEqual((status["job"]["what"], status["job"]["fraction"], status["busy"]), ("demo", 0.25, True))
        self.refused("busy", "start", what="demo")
        self.refused("busy", "results")
        self.gate.set()
        self.idle()
        status = self.ask("status")[0]
        self.assertEqual((status["records"], status["busy"]), ({"demo": "passed"}, False))
        self.ask("start", what="demo")
        self.idle()
        for what in ("hand", "link", "nothing", None):
            self.refused("invalid", "start", what=what)

    def test_all_checks_and_cancel(self):
        self.gate.clear()
        self.refused("notMeasured", "results")
        self.ask("start", what="all")
        self.assertEqual(self.ask("status")[0]["job"]["what"], "all")
        self.ask("cancel")
        self.idle()
        self.assertEqual(self.ask("status")[0]["records"], {"demo": "cancelled"})
        self.ask("cancel")  # nothing to stop
        self.assertIs(self.app.page, self.home)

    def test_nothing_starts_on_another_page(self):
        self.on_screen(lambda: self.app.open(pages.MessagePage(self.app, "home.title", "home.title")))
        self.assertTrue(self.ask("status")[0]["busy"])
        self.refused("busy", "start", what="all")
        self.on_screen(self.app.back)
        self.on_screen(lambda: self.app.open(modules.link.page(self.app, self.session)))
        self.ask("start", what="demo")
        self.idle()
        self.assertIsInstance(self.app.page, modules.link.LinkPage)

    def test_results_are_what_is_saved(self):
        self.session.outputs = {"listing": ("txt", lambda s: b"text"), "broken": ("txt", lambda s: {}["x"])}
        self.ask("start", what="all")
        self.idle()
        revision = self.ask("status")[0]["revision"]
        self.session.save_screen(Image.new("RGB", (4, 4)))
        self.assertGreater(self.ask("status")[0]["revision"], revision)
        listed = self.ask("results")[0]["files"]
        self.assertEqual(sorted(f["name"].split("-")[1] for f in listed), ["checkup", "condition", "listing", "screen"])
        for found in listed:
            answer, data = self.ask("file", name=found["name"])
            self.assertEqual((answer["bytes"], answer["sha256"]), (len(data), hashlib.sha256(data).hexdigest()))
            self.assertEqual(data, self.files[found["name"]])  # the same name and content as on the USB drive
        for name in ("../main.py", "/etc/passwd", "pcm-condition-20000101-000000.json", None, ["x"]):
            self.refused("notFound", "file", name=name)
        other, self.state = self.state, {}
        self.refused("notFound", "file", name=listed[0]["name"])  # a new connection asks for results first
        self.state = other

    def test_results_without_the_usb_drive(self):
        self.session.identity = None
        self.ask("start", what="all")
        self.idle()
        with self.assertRaises(ValueError):
            self.session.save_screen(Image.new("RGB", (4, 4)))
        names = [f["name"].split("-")[1] for f in self.ask("results")[0]["files"]]
        self.assertEqual(sorted(names), ["checkup", "condition", "screen"])
        self.assertEqual(self.files, {})
        self.assertFalse(self.ask("status")[0]["saved"])

    def test_pictures_in_memory_are_limited(self):
        with patch.object(sessions, "PICTURE_COUNT", 2):
            for _ in range(3):
                self.session.save_screen(Image.new("RGB", (4, 4)))
        self.assertEqual(list(self.session.screens), list(self.files)[1:])

    def test_picture(self):
        answer, data = self.ask("picture")
        self.assertRegex(answer["name"], r"\Apcm-screen-\d{8}-\d{6}\.png\Z")
        self.assertEqual(Image.open(io.BytesIO(data)).size, (1366, 768))

    def test_no_picture_of_a_private_page(self):
        private = pages.MessagePage(self.app, "home.title", "home.title")
        private.private = True
        self.on_screen(lambda: self.app.open(private))
        self.refused("private", "picture")
        # Leaving it and asking before the next drawing must not send the old image.
        self.on_screen(lambda: self.app.draw())
        real = self.operations.on_screen

        def leave_and_ask(call):
            def both():
                self.app.back()
                return call()  # in one turn of the screen's loop: nothing is drawn in between
            return real(both)

        with patch.object(self.operations, "on_screen", leave_and_ask):
            data = self.ask("picture")[1]
        shown = self.on_screen(lambda: self.app.image)
        self.assertEqual(Image.open(io.BytesIO(data)).convert("RGB").tobytes(), shown.tobytes())

    def test_the_mark_of_the_image_decides(self):
        real = self.operations.on_screen

        def marked(call):
            def both():
                self.app.draw()
                self.app.secret = True
                return call()  # in one turn: the page on top is not private, the image is
            return real(both)

        with patch.object(self.operations, "on_screen", marked):
            self.refused("private", "picture")

    def test_no_identifier_leaves(self):
        self.session.outputs = {"listing": ("txt", lambda s: b"text")}

        def broken(session, t, progress, cancelled):
            raise OSError(f"{SERIAL} {UUID} {MAC}")

        self.module.run = broken
        answers = [self.ask("hello", language="ja")[0]]
        self.ask("start", what="all")
        self.idle()
        self.ask("start", what="demo")
        self.idle()
        answers += [self.ask("status")[0], self.ask("results")[0]]
        sent = json.dumps(answers).encode() + b"".join(self.state["files"].values())
        for secret in (SERIAL, UUID, MAC):
            self.assertNotIn(secret.encode(), sent)

    def test_the_screen_of_the_connection(self):
        class Fake:
            address, stopped = "192.168.10.20", False

            def start(self, cancelled, wifi=None):
                raise networks.Problem("noCable")

            def stop(self):
                self.stopped = True

        def ids():
            self.app.draw()
            return [w.id for w, _ in self.app.hits]

        self.app.link = link = Link(self.app, self.session, Fake())
        page = modules.link.page(self.app, self.session)
        self.assertTrue(page.private)
        self.on_screen(lambda: self.app.open(page))
        self.assertEqual(self.on_screen(ids), ["back", "wifi", "start"])
        self.on_screen(link.start)
        link.thread.join(5)
        self.assertEqual((link.state, link.problem, link.network.stopped), ("off", "noCable", True))
        texts = self.on_screen(lambda: [getattr(w, "text", "") for w in page.body()])
        self.assertIn(self.app.words("link.noCable"), texts)

        class Listening:
            code, port, connected = "12345678", 50000, False

        for language in ("ja", "en"):
            for size in ((640, 480), (1366, 768)):
                app, session, _ = make([modules.link], size)
                app.words.language = language
                app.link = Link(app, session, Fake())
                app.link.state, app.link.server = "on", Listening()
                app.open(modules.link.page(app, session))
                app.draw()
                shown = [getattr(w, "text", "") for w in app.page.body()]
                for value in ("192.168.10.20", "50000", "1234 5678"):
                    self.assertIn(value, shown)
                self.assertEqual([w.id for w, box in app.hits], ["back", "renew", "end"])
                for widget, (left, top, right, bottom) in app.hits:
                    self.assertGreaterEqual(left, 0, (size, language, widget.id))
                    self.assertLessEqual(right, size[0], (size, language, widget.id))


class Served:
    """Stands for the server."""

    made = []

    def __init__(self, *args, **options):
        self.locked, self.connected, self.code, self.port = threading.Event(), False, "12345678", 50000
        self.closed = False
        Served.made.append(self)

    def close(self):
        self.closed = True


class Lifetime(unittest.TestCase):
    def link(self, **checks):
        app, session, _ = make([modules.link])

        class Fake:
            stops = 0
            word = None

            def start(self, cancelled, wifi=None):
                return "eth0", "192.168.10.20", 24

            def check(self):
                return self.word

            def stop(self):
                self.stops += 1

        Served.made = []
        link = Link(app, session, Fake(), pause=0.01)
        link.listen = lambda *found: Served()
        self.addCleanup(link.close)
        link.start()
        self.wait(lambda: link.state == "on")
        return link

    def wait(self, condition):
        end = time.monotonic() + 3
        while not condition():
            self.assertLess(time.monotonic(), end)
            time.sleep(0.005)

    def gone(self, link, problem):
        self.wait(lambda: link.state == "off")
        self.assertEqual((link.problem, link.server, link.network.stops), (problem, None, 1))
        self.assertTrue(all(s.closed for s in Served.made))

    def test_end(self):
        link = self.link()
        link.end()
        self.gone(link, None)

    def test_a_new_code(self):
        link = self.link()
        first = link.server
        link.renew()
        self.wait(lambda: len(Served.made) == 2 and link.server is not first)
        self.assertTrue(first.closed)
        self.assertEqual(link.network.stops, 0)

    def test_the_cable_slips_out_for_a_moment(self):
        link = self.link()
        looks, answers = [], ["lost"] * (MISSES - 1) + [None] + ["lost"] * (MISSES - 1) + [None] * 3

        def look():
            looks.append(1)
            if len(looks) == 2:
                raise OSError()  # the command itself failed
            return answers[len(looks) - 1] if len(looks) <= len(answers) else None

        link.network.check = look
        self.wait(lambda: len(looks) > len(answers))
        self.assertEqual((link.state, len(Served.made)), ("on", 1))

    def test_a_way_out_ends_it_at_once(self):
        link = self.link()
        looks = []
        link.network.check = lambda: looks.append(1) or "route"
        self.gone(link, "route")
        self.assertEqual(len(looks), 1)

    def test_the_name_is_read_before_anyone_can_connect(self):
        app, session, _ = make([modules.link])
        order = []

        class Fake:
            def start(self, cancelled, wifi=None):
                order.append("network")
                return "eth0", "192.168.10.20", 24

            def check(self):
                return None

            def stop(self):
                pass

        link = Link(app, session, Fake(), pause=0.01)
        self.addCleanup(link.close)
        given = []
        with patch("link.service.about_machine", lambda s: order.append("name") or {"vendor": None, "product": "X"}), \
                patch("link.service.Server", lambda command, operations, *rest, **more:
                      given.append(operations.machine) or Served()):
            link.start()
            self.wait(lambda: link.state == "on")
            link.renew()
            self.wait(lambda: len(given) == 2)
        self.assertEqual((order, given), (["name", "network"], [{"vendor": None, "product": "X"}] * 2))

    def test_the_address_changes(self):
        link = self.link()
        first, asked, words = link.server, [], ["lost", "moved"]
        link.listen = lambda *found: asked.append(found) or Served()
        link.network.address, link.network.prefix = "192.168.10.77", 16
        link.network.check = lambda: words.pop(0) if words else None
        self.wait(lambda: link.server is not first)
        self.wait(lambda: not link.renewing)
        self.assertEqual((asked, first.closed, link.state), ([("eth0", "192.168.10.77", 16)], True, "on"))

    def test_the_cable_is_pulled(self):
        link = self.link()
        link.network.word = "lost"
        self.gone(link, "lost")

    def test_five_wrong_codes(self):
        link = self.link()
        link.server.locked.set()
        self.gone(link, "locked")


class Wired(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root, self.run = Path(folder.name), []
        self.time, self.addresses, self.routes = 0.0, {}, []
        self.scan, self.scans, self.joined = SCAN.encode("latin-1"), [], []
        self.says, self.kernel = {}, []  # what wpa_supplicant and the kernel say; number of the try -> lines
        (self.root / "run").mkdir()
        self.session = sessions.Session(self.root, self.command, clock=lambda: self.time, sleep=self.pass_time)
        self.network = networks.Network(self.session)

    def pass_time(self, seconds):
        self.time += seconds

    def command(self, args, **options):
        self.run.append(args)
        if args[0] == "iw":
            self.scans.append(options)
            if isinstance(self.scan, Exception):
                raise self.scan
            return self.scan
        if args[0:2] == ["systemctl", "start"] and "wifi" in args[2]:
            path = self.root / "run/pcmieru-wifi.conf"
            self.joined.append((args[2], path.read_text(), path.stat().st_mode & 0o777))
            (self.root / "run/pcmieru-wifi.log").write_text(self.says.get(len(self.joined), ""), encoding="utf-8")
        if args == ["dmesg"]:
            return "\n".join(self.kernel)
        if args[:4] == ["ip", "-j", "-4", "addr"]:
            return json.dumps([{"ifname": name, "addr_info": [{"family": "inet", "local": a, "prefixlen": 24}
                                                              for a in found]}
                               for name, found in self.addresses.items()])
        if "route" in args:
            return json.dumps(self.routes if "-4" in args else [])
        return ""

    def card(self, name, carrier="1", kind="1", device=True, wireless=False, state="down"):
        folder = self.root / "sys/class/net" / name
        folder.mkdir(parents=True, exist_ok=True)
        (folder / "type").write_text(kind)
        (folder / "carrier").write_text(carrier)
        (folder / "operstate").write_text(state)
        if device:
            (folder / "device").mkdir(exist_ok=True)
        if wireless:
            (folder / "wireless").mkdir(exist_ok=True)

    def switch(self, soft="0", hard="0", kind="wlan"):
        folder = self.root / "sys/class/rfkill/rfkill0"
        folder.mkdir(parents=True, exist_ok=True)
        for name, text in (("type", kind), ("soft", soft), ("hard", hard)):
            (folder / name).write_text(text)
        return folder / "soft"

    def problem(self, wifi=None):
        with self.assertRaises(networks.Problem) as caught:
            self.network.start(lambda: False, wifi)
        return caught.exception.word

    def test_only_wired_cards(self):
        self.card("wlan0", wireless=True)
        self.card("lo", kind="772", device=False)
        self.card("veth0", device=False)
        self.assertEqual(self.problem(), "noNic")
        self.assertEqual(self.run, [])  # nothing is started without a card
        self.card("eth0")
        self.assertEqual(self.network.wired(), ["eth0"])

    def test_address(self):
        self.card("eth0")
        self.card("eth1", carrier="0")
        self.addresses = {"eth0": ["192.168.10.20"], "eth1": ["10.0.0.1"]}
        self.assertEqual(self.network.start(lambda: False), ("eth0", "192.168.10.20", 24))
        self.assertIn(["systemctl", "start", "systemd-networkd.service"], self.run)
        self.assertIsNone(self.network.check())
        for gone in ([], ["169.254.3.4"], ["203.0.113.5"], ["192.168.10.21", "203.0.113.5"]):
            self.addresses = {"eth0": gone, "eth1": ["10.0.0.1"]}
            self.assertEqual((self.network.check(), self.network.address), ("lost", "192.168.10.20"), gone)
        self.addresses = {"eth0": ["192.168.10.20"]}
        self.routes = [{"dst": "default"}]
        self.assertEqual(self.network.check(), "route")
        self.card("eth0", carrier="0")
        self.assertEqual(self.network.check(), "lost")

    def test_an_address_without_dhcp_is_taken_late(self):
        self.card("eth0")
        self.addresses = {"eth0": ["169.254.3.4"]}
        self.assertEqual(self.network.start(lambda: False)[1], "169.254.3.4")
        self.assertGreaterEqual(self.time, networks.DHCP)

    def test_the_router_answers_late(self):
        self.card("eth0")
        self.addresses = {"eth0": ["169.254.3.4"]}
        self.network.start(lambda: False)
        self.addresses, self.routes = {"eth0": ["192.168.10.20"]}, [{"dst": "default"}]
        self.assertEqual((self.network.check(), self.network.address), ("route", "169.254.3.4"))
        self.routes = []
        self.assertEqual((self.network.check(), self.network.address), ("moved", "192.168.10.20"))
        self.assertIsNone(self.network.check())

    def test_why_it_does_not_start(self):
        self.card("eth0", carrier="0")
        self.assertEqual(self.problem(), "noCable")
        self.assertGreaterEqual(self.time, networks.WAIT)
        self.card("eth0")
        self.assertEqual(self.problem(), "noAddress")
        for public in (["203.0.113.5"], ["192.168.1.2", "203.0.113.5"], ["172.32.0.1"]):
            self.addresses = {"eth0": public}
            self.assertEqual(self.problem(), "notPrivate", public)
        self.addresses, self.routes = {"eth0": ["192.168.1.2"]}, [{"dst": "default"}]
        self.assertEqual(self.problem(), "route")

    def test_stop_takes_the_network_down_even_when_a_step_fails(self):
        self.card("eth0")
        self.card("eth1")

        def command(args, **options):
            self.run.append(args)
            raise collector.Unavailable("error")

        self.session.command = command
        self.network.stop()
        self.assertEqual(self.run[0], ["systemctl", "stop", "systemd-networkd.service"])
        for name in ("eth0", "eth1"):
            self.assertIn(["ip", "addr", "flush", "dev", name], self.run)
            self.assertIn(["ip", "link", "set", "dev", name, "down"], self.run)

    def found(self):
        self.card("wlan0", wireless=True)
        return self.network.scan(lambda: False)

    def test_what_a_scan_says(self):
        soft = self.switch(soft="1")
        self.assertEqual([(w.name, w.strength, w.psk, w.sae, w.why) for w in self.found()], [
            ("Example Home", "strong", True, True, None), ("\u5bb6\\net", "weak", False, True, None),
            ("Example Cafe", "strong", False, False, "open"), ("Example Office", "strong", False, False, "company"),
            ("Example Old", "strong", False, False, "old")])
        self.assertEqual(soft.read_text(), "0")
        self.assertTrue(self.scans[0]["binary"])
        self.assertEqual(self.run[-1], ["ip", "link", "set", "dev", "wlan0", "down"])  # off again after the search
        self.assertFalse([a for a in self.run if a[0] == "systemctl"])

    def test_damaged_scans_do_not_stop_it(self):
        text = SCAN.encode("latin-1")
        for cut in range(0, len(text), 7):
            wireless.merged(wireless.networks(text[:cut] + b"\xff\t\n\t\t * Authentication suites:\n" + text[cut:], "wlan0"))
        self.assertEqual(wireless.networks(b"\tSSID: a\nBSS \n\tsignal: x\n\tSSID: " + b"a" * 33, "wlan0"), [])
        shown = wireless.Wifi("a\u202eb\nc".encode() + b"\xff", "wlan0", -50.0).name
        self.assertEqual(shown, "a\ufffdb\ufffdc\ufffd")

    def test_why_there_is_nothing_to_choose(self):
        def word():
            with self.assertRaises(networks.Problem) as caught:
                self.network.scan(lambda: False)
            return caught.exception.word

        self.card("eth0")
        self.assertEqual(word(), "noWifiCard")
        self.card("wlan0", wireless=True)
        self.switch(hard="1", kind="bluetooth")
        self.scan = collector.Unavailable("error")
        self.assertEqual(word(), "scanFailed")
        self.assertEqual(len(self.scans), 3)
        self.switch(hard="1")
        self.assertEqual(word(), "wifiOff")
        self.scan = SCAN.encode("latin-1")  # the switch holds another card
        self.assertTrue(self.found())
        self.assertFalse(self.network.lock.locked())
        self.assertEqual(self.network.scan(lambda: True) if self.network.lock.acquire() else None, [])

    def test_a_cancelled_search_turns_no_card_on_again(self):
        self.card("wlan0", wireless=True)
        self.card("wlan1", wireless=True)
        self.scan = collector.Unavailable("error")
        with self.assertRaises(networks.Problem):
            self.network.scan(lambda: bool(self.scans))
        self.assertEqual(len(self.scans), 1)
        self.assertNotIn(["ip", "link", "set", "dev", "wlan1", "up"], self.run)
        self.assertEqual(self.run[-1], ["ip", "link", "set", "dev", "wlan0", "down"])

    def test_joining_a_wireless_network(self):
        self.card("eth0")
        home = wireless.dataclasses.replace(self.found()[0], password='pass "word#1')
        self.card("wlan0", wireless=True, state="up")
        self.addresses = {"eth0": ["192.168.1.9"], "wlan0": ["192.168.10.20"]}
        self.run.clear()
        self.assertEqual(self.network.start(lambda: False, home), ("wlan0", "192.168.10.20", 24))
        (unit, text, mode), = self.joined
        self.assertEqual(unit, "pcmieru-wifi@wlan0.service")
        self.assertIn('psk="pass "word#1"\n', text)
        self.assertIn("ssid=" + b"Example Home".hex() + "\n", text)
        if networks.os.name == "posix":
            self.assertEqual(mode, 0o600)
        self.assertEqual(list((self.root / "run").iterdir()), [])
        self.assertEqual(self.session.wifi_notes, ["way: usual", "result: joined"])
        self.assertNotIn(["ip", "link", "set", "dev", "eth0", "up"], self.run)
        self.assertNotIn("word#1", str(self.run) + repr(home))
        self.assertIsNone(self.network.check())
        self.card("wlan0", wireless=True, state="dormant")
        self.assertEqual(self.network.check(), "lost")
        self.network.stop()
        self.assertIn(["systemctl", "stop", unit], self.run)
        self.assertIn(["ip", "link", "set", "dev", "wlan0", "down"], self.run)

    def test_why_a_wireless_network_is_not_joined(self):
        home = wireless.dataclasses.replace(self.found()[0], password="password")
        self.assertEqual(self.problem(home), "noWifi")
        self.assertGreaterEqual(self.time, networks.WIRELESS_WAIT)
        self.card("wlan0", wireless=True, state="up")
        self.assertEqual(self.problem(home), "wifiNoAddress")
        self.addresses = {"wlan0": ["169.254.3.4"]}
        self.assertEqual(self.problem(home), "wifiNoAddress")
        self.addresses = {"wlan0": ["203.0.113.5"]}
        self.assertEqual(self.problem(home), "notPrivate")
        self.assertEqual(list((self.root / "run").iterdir()), [])
        self.assertEqual(self.problem(wireless.dataclasses.replace(home, card="wlan9")), "noWifiCard")

    REFUSAL = ("wlan0: SME: Trying to authenticate with 02:00:00:00:00:02 (SSID='Example Home' freq=2462 MHz)\n"
               "wlan0: Trying to associate with 02:00:00:00:00:02 (SSID='Example Home' freq=2462 MHz)\n"
               "wlan0: Associated with 02:00:00:00:00:02\n"
               "wlan0: WPA: 4-Way Handshake failed - pre-shared key may be incorrect\n"
               "wlan0: CTRL-EVENT-DISCONNECTED bssid=02:00:00:00:00:02 reason=15\n"
               'wlan0: CTRL-EVENT-SSID-TEMP-DISABLED id=0 ssid="Example Home" auth_failures=1 duration=10 reason=WRONG_KEY\n')

    def test_a_card_that_fails_in_the_usual_way_is_tried_in_simpler_ways(self):
        home = wireless.dataclasses.replace(self.found()[0], password="password")
        self.assertTrue(home.low)
        self.addresses = {"wlan0": ["192.168.10.20"]}
        self.says = {1: "wlan0: CTRL-EVENT-ASSOC-REJECT bssid=02:00:00:00:00:02 status_code=30\n"}
        self.kernel = ["[    1.5] wlan0: authenticate with 02:00:00:00:00:09 (old)"]
        plain = self.session.command

        def command(args, **options):
            answer = plain(args, **options)
            if len(self.joined) == 1:
                self.kernel[1:] = ["[   20.1] wlan0: associate with 02:00:00:00:00:02 (try 1/3)", "[   20.2] eth0: associated"]
            if len(self.joined) == 3:
                self.card("wlan0", wireless=True, state="up")
            return answer

        self.session.command = command
        self.assertEqual(self.network.start(lambda: False, home)[1], "192.168.10.20")
        usual, simple, low = (text for _, text, _ in self.joined)
        self.assertIn("key_mgmt=WPA-PSK WPA-PSK-SHA256\nieee80211w=1\n", usual)
        self.assertIn("key_mgmt=WPA-PSK\nieee80211w=0\n", simple)
        self.assertIn("\ndisable_ht=1\ndisable_vht=1\n", simple)
        self.assertNotIn("disable_", usual + low)
        self.assertNotIn("freq_list", usual + simple)
        self.assertIn("freq_list=2412 2417 ", low)
        self.assertEqual(self.session.wifi_notes, [
            "way: usual", "ASSOC rejected, status 30", "kernel: associate with - (try 1/3)", "result: noWifi",
            "way: basic", "result: noWifi", "way: low", "result: joined"])

    def test_a_wrong_password_is_told_and_not_waited_for(self):
        home = wireless.dataclasses.replace(self.found()[0], password="password")
        self.says = {1: self.REFUSAL}  # once can be a weak signal
        self.assertEqual(self.problem(home), "noWifi")
        self.assertGreaterEqual(self.time, 3 * networks.WIRELESS_WAIT)
        self.joined.clear()
        self.time, self.says = 0.0, dict.fromkeys((1, 2, 3), self.REFUSAL * 2)
        self.assertEqual(self.problem(home), "wifiPassword")
        self.assertLess(self.time, networks.WIRELESS_WAIT)
        self.assertEqual(self.session.wifi_notes[:7], [
            "way: usual", "trying to authenticate at 2462 MHz", "trying to associate at 2462 MHz", "associated",
            "handshake failed", "disconnected, reason 15", "paused, WRONG_KEY"])
        self.assertNotRegex(str(self.session.wifi_notes), "Example|02:00|password")
        three = wireless.dataclasses.replace(home, psk=False)
        self.joined.clear()
        self.says = dict.fromkeys(
            (1, 2), "wlan0: CTRL-EVENT-AUTH-REJECT 02:00:00:00:00:02 auth_type=3 auth_transaction=2 status_code=1\n")
        self.assertEqual(self.problem(three), "wifiPassword")
        self.assertEqual(self.session.wifi_notes, [
            "way: usual", "password not accepted, status 1", "result: wifiPassword",
            "way: basic", "password not accepted, status 1", "result: wifiPassword"])
        self.assertEqual(len(self.joined), 2)
        for _, text, _ in self.joined:  # WPA3 stays WPA3
            self.assertIn("key_mgmt=SAE\nieee80211w=2\n", text)

    def test_a_setting_that_wpa_supplicant_does_not_know_is_noted(self):
        said = "Line 7: unknown network field 'disable_he'.\nLine 12: failed to parse network block.\n"
        self.assertEqual(wireless.events(said), ["setting not known, disable_he"])

    def test_a_name_cannot_write_into_the_notes(self):
        name = "x freq=1 MHz) CTRL-EVENT-CONNECTED 4-Way Handshake failed secret"
        said = wireless.events(f"wlan0: Trying to associate with 02:00:00:00:00:02 (SSID='{name}' freq=5180 MHz)\n"
                               f"wlan0: CTRL-EVENT-SSID-TEMP-DISABLED id=0 ssid=\"{name}\" reason=CONN_FAILED\n{name}\n")
        self.assertEqual(said, ["trying to associate at 5180 MHz", "paused, CONN_FAILED"])
        self.assertEqual(wireless.kernel_events("wlan0: something else\nwlan1: associated\njunk", "wlan0"), [])

    def test_the_wired_network_leaves_the_wireless_card_off(self):
        self.card("eth0")
        self.card("wlan0", wireless=True, state="up")
        self.addresses = {"wlan0": ["192.168.10.20"]}
        self.assertEqual(self.problem(), "noAddress")
        self.assertIn(["ip", "link", "set", "dev", "eth0", "up"], self.run)
        self.assertNotIn(["ip", "link", "set", "dev", "wlan0", "up"], self.run)

    def test_the_settings(self):
        base = wireless.Wifi(b"x\n}", "wlan0", -50.0, psk=True, password="0" * 64)
        text = wireless.settings(base)
        self.assertIn("ssid=780a7d\n", text)
        self.assertIn("psk=" + "0" * 64 + "\n", text)
        text = wireless.settings(wireless.dataclasses.replace(base, psk=False, sae=True, password="short"))
        self.assertIn('key_mgmt=SAE\nieee80211w=2\nsae_password="short"\n', text)
        for bad in ("", "seven77", "g" * 64, "new\nline12", "\u3042" * 8):
            with self.assertRaises(ValueError, msg=bad):
                wireless.settings(wireless.dataclasses.replace(base, password=bad))
        with self.assertRaises(ValueError):
            wireless.settings(wireless.dataclasses.replace(base, psk=False, why="open"))


class Choosing(unittest.TestCase):
    """The screens for a wireless network."""

    def open(self, size=(1366, 768), language="ja", answer=None):
        app, session, _ = make([modules.link], size)
        app.words.language = language

        class Fake:
            typed, address = {}, "192.168.10.20"

            def scan(self, cancelled):
                if isinstance(answer, Exception):
                    raise answer
                return wireless.merged(wireless.networks(SCAN.encode("latin-1"), "wlan0")) if answer is None else answer

        app.inputs = SimpleNamespace(shift=False)
        app.link = link = Link(app, session, Fake())
        link.started = []
        link.start = link.started.append
        app.open(modules.link.page(app, session))
        app.draw()
        next(w for w, _ in app.hits if w.id == "wifi").action()
        app.page.job.thread.join(5)
        app.queue.get(timeout=5)()
        app.draw()
        return app, link

    def type(self, app, text):
        for char in text:
            table = letters.LAYOUTS[app.page.layout]
            code, app.inputs.shift = next((c, s) for c in table for s in (False, True)
                                          if letters.character(app.page.layout, c, s) == char)
            app.handle(("key", inputs.KEYS.get(code, ""), code, 1))
        app.inputs.shift = False
        app.draw()

    def enter(self, app):
        app.handle(("key", "enter", 28, 1))
        app.draw()

    def test_from_the_list_to_the_connection(self):
        app, link = self.open()
        self.assertEqual(app.focus, b"Example Home".hex())
        self.enter(app)
        page = app.page
        self.assertIsInstance(page, screens.PasswordPage)
        self.assertTrue(page.private)
        self.enter(app)  # nothing typed yet: a text says what is wrong
        self.assertIn(app.words("link.wrongLength"), [getattr(w, "text", "") for w in page.body()])
        password = "aB 1@^~_|\\'x"
        self.type(app, password + "z")
        app.handle(("key", "backspace", 14, 1))
        self.assertEqual(page.text, password)
        self.enter(app)
        self.assertEqual([(w.ssid, w.password) for w in link.started], [(b"Example Home", password)])
        self.assertIs(type(app.page), modules.link.LinkPage)
        app.open(screens.PasswordPage(app, page.chooser, page.wifi))
        self.assertEqual(app.page.text, password)  # not typed twice

    def test_everything_fits_and_no_one_can_choose_what_does_not_work(self):
        for language in ("ja", "en"):
            for size in ((640, 480), (1366, 768)):
                app, link = self.open(size, language)
                rows = {w.name: w for w in app.page.body() if hasattr(w, "name")}
                self.assertFalse(rows["Example Cafe"].enabled)
                for _ in range(3):
                    for widget, (left, _, right, _) in app.hits:
                        self.assertGreaterEqual(left, 0, (size, language, widget.id))
                        self.assertLessEqual(right, size[0], (size, language, widget.id))
                    app.handle(("key", "enter", 28, 1)) if app.focus == b"Example Home".hex() else app.back()
                    if isinstance(app.page, screens.PasswordPage):
                        self.type(app, "W" * 70)
                        self.assertEqual(len(app.page.text), 64)
                    app.draw()

    def test_problems_are_shown_and_leaving_ends_the_search(self):
        for answer, word in ((networks.Problem("noWifiCard"), "noWifiCard"), (OSError("x"), "scanFailed"), ([], "nothingFound")):
            app, _ = self.open(answer=answer)
            self.assertIn(app.words("link." + word), [getattr(w, "text", "") for w in app.page.body()])
            next(w for w, _ in app.hits if w.id == "again").action()
            job = app.page.job
            app.back()
            self.assertTrue(job.stop.is_set())
            job.thread.join(5)
            app.queue.get(timeout=5)()  # its answer after leaving changes nothing

    def test_every_character_can_be_typed(self):
        for layout, table in letters.LAYOUTS.items():
            typed = {c for pair in table.values() for c in pair if c}
            self.assertEqual(typed, {chr(c) for c in range(32, 127)}, layout)
        for layout, code, shift, char in (("jis", 3, True, '"'), ("us", 3, True, "@"), ("jis", 26, False, "@"),
                                          ("us", 40, True, '"'), ("jis", 39, True, "+"), ("us", 43, True, "|")):
            self.assertEqual(letters.character(layout, code, shift), char)
