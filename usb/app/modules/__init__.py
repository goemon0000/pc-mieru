"""The checks and tools of the USB edition. docs/SPEC-USB-TOOLS.md, section 3, has the rules for a module."""
import importlib

# The order on the start page. "All checks" runs those with AUTO = True in this order.
NAMES = ("cpu", "memory", "drives", "windows", "keyboard", "screen", "pointer", "qr")


def load(names=NAMES):
    return [importlib.import_module("modules." + name) for name in names]
