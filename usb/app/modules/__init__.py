"""The checks and tools of the USB edition. docs/SPEC-USB-TOOLS.md, section 3, has the rules for a module."""
import importlib

# The order on the start page. "All checks" runs those with AUTO = True in this order.
NAMES = ("cpu", "memory", "drives", "faults", "windows", "battery", "keyboard", "screen", "pointer", "gamepad",
         "sound", "camera", "ports", "looks",
         "listing", "qr", "analysis", "boot", "link")


def load(names=NAMES):
    return [importlib.import_module("modules." + name) for name in names]
