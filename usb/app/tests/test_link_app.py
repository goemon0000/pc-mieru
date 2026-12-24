"""What the mothership can ask for, the screen of the connection and the wired network. No network is touched."""
import hashlib
import io
import json
from pathlib import Path
import tempfile
import threading
import time
import unittest
from unittest.mock import patch

from PIL import Image

import session as sessions  # first: it adds the folder of the collector
from link import network as networks
from link.operations import Operations, about_machine
from link.server import Refused
from link.service import MISSES, Link
import modules.link
import pages
import collector

from tests.test_app import fake_module, make

SERIAL = "FAKESERIAL123456"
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

            def start(self, cancelled):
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
        self.assertEqual(self.on_screen(ids), ["back", "start"])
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

            def start(self, cancelled):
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
            def start(self, cancelled):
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
        self.session = sessions.Session(self.root, self.command, clock=lambda: self.time, sleep=self.pass_time)
        self.network = networks.Network(self.session)

    def pass_time(self, seconds):
        self.time += seconds

    def command(self, args):
        self.run.append(args)
        if args[:4] == ["ip", "-j", "-4", "addr"]:
            return json.dumps([{"ifname": name, "addr_info": [{"family": "inet", "local": a, "prefixlen": 24}
                                                              for a in found]}
                               for name, found in self.addresses.items()])
        if "route" in args:
            return json.dumps(self.routes if "-4" in args else [])
        return ""

    def card(self, name, carrier="1", kind="1", device=True, wireless=False):
        folder = self.root / "sys/class/net" / name
        folder.mkdir(parents=True, exist_ok=True)
        (folder / "type").write_text(kind)
        (folder / "carrier").write_text(carrier)
        if device:
            (folder / "device").mkdir(exist_ok=True)
        if wireless:
            (folder / "wireless").mkdir(exist_ok=True)

    def problem(self):
        with self.assertRaises(networks.Problem) as caught:
            self.network.start(lambda: False)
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
        self.addresses = {"eth0": ["192.168.10.21"]}
        self.assertEqual(self.network.check(), "lost")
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

        def command(args):
            self.run.append(args)
            raise collector.Unavailable("error")

        self.session.command = command
        self.network.stop()
        self.assertEqual(self.run[0], ["systemctl", "stop", "systemd-networkd.service"])
        for name in ("eth0", "eth1"):
            self.assertIn(["ip", "addr", "flush", "dev", name], self.run)
            self.assertIn(["ip", "link", "set", "dev", name, "down"], self.run)
