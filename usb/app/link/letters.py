"""From the number of a key to the character printed on it, for Japanese and US keyboards."""


def _table(plain, shifted, starts):
    table = {}
    for start, count in starts:
        for code in range(start, start + count):
            table[code], plain, shifted = (plain[0], shifted[0]), plain[1:], shifted[1:]
    assert not plain and not shifted
    return table


_LETTERS = {code: (c, c.upper()) for start, row in ((16, "qwertyuiop"), (30, "asdfghjkl"), (44, "zxcvbnm"))
            for code, c in enumerate(row, start)}
_KEYPAD = {code: (c, c) for code, c in {55: "*", 74: "-", 78: "+", 83: ".", 98: "/", 71: "7", 72: "8", 73: "9", 75: "4",
                                      76: "5", 77: "6", 79: "1", 80: "2", 81: "3", 82: "0"}.items()}
_COMMON = {**_LETTERS, **_KEYPAD, 57: (" ", " ")}
LAYOUTS = {
    # The 0 of a Japanese keyboard has nothing above it.
    "jis": {**_COMMON, 11: ("0", ""), 124: ("\\", "|"), 89: ("\\", "_"),
            **_table("123456789-^@[;:],./", "!\"#$%&'()=~`{+*}<>?",
                     ((2, 9), (12, 2), (26, 2), (39, 2), (43, 1), (51, 3)))},
    "us": {**_COMMON, 86: ("\\", "|"),
           **_table("1234567890-=[];'`\\,./", "!@#$%^&*()_+{}:\"~|<>?", ((2, 12), (26, 2), (39, 3), (43, 1), (51, 3)))},
}


def character(layout, code, shift):
    """An empty text for a key without a character."""
    return LAYOUTS[layout].get(code, ("", ""))[bool(shift)]
