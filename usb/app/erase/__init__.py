"""Erasing drives (docs/SPEC-USB-TOOLS.md 5): what a page needs."""
from .run import Stop, erase_drive, last4, real_io, release, scan

_METHODS = {
    "nvme-sanitize-block": ("NVMe Sanitize（Block Erase）", "NVMe Sanitize (Block Erase)"),
    "nvme-sanitize-crypto": ("NVMe Sanitize（Crypto Erase）", "NVMe Sanitize (Crypto Erase)"),
    "nvme-format": ("NVMe Format（User Data Erase）", "NVMe Format (User Data Erase)"),
    "ata-sanitize-block": ("SATA SANITIZE BLOCK ERASE", "SATA SANITIZE BLOCK ERASE"),
    "ata-sanitize-crypto": ("SATA SANITIZE CRYPTO SCRAMBLE", "SATA SANITIZE CRYPTO SCRAMBLE"),
    "ata-sanitize-overwrite": ("SATA SANITIZE OVERWRITE（1 回）", "SATA SANITIZE OVERWRITE (1 pass)"),
    "ata-secure-erase": ("拡張 SECURITY ERASE", "Enhanced SECURITY ERASE"),
    "emmc-secure-erase": ("eMMC Secure Erase と Sanitize", "eMMC Secure Erase and Sanitize"),
    "overwrite": ("全面上書き（0 を 1 回）", "Full overwrite (zeros, once)"),
}
_REFUSALS = {
    "boot": ("この USB 版を起動したドライブです", "This USB edition started from this drive"),
    "usb": ("USB でつないだドライブは、まだ消せません", "Drives connected by USB cannot be erased yet"),
    "raid": ("RAID や Intel RST の配下で、直接届きません", "It is behind RAID or Intel RST and cannot be reached"),
    "unreachable": ("この接続のドライブは消せません", "Drives on this kind of connection cannot be erased"),
    "removable": ("抜き差しできるドライブは消せません", "Removable drives cannot be erased"),
    "useUnknown": ("使用中かどうか分かりません", "Cannot tell whether it is in use"),
    "inUse": ("使用中です", "It is in use"),
    "noTool": ("必要な道具がこの USB にありません", "A required tool is missing on this USB drive"),
    "unreadable": ("ドライブの情報を読めません", "The drive's information cannot be read"),
    "tcgUnknown": ("ドライブのロック機能（TCG）を確かめられません", "The drive's locking feature (TCG) cannot be checked"),
    "tcg": ("ドライブのロック（TCG Locking）が有効です", "Drive locking (TCG Locking) is turned on"),
    "locked": ("パスワードでロックされています", "It is locked with a password"),
    "sanitizing": ("前の消去が動いています。終わってから調べ直してください",
                   "An earlier erasure is still running. Scan again after it ends"),
    "power": ("AC アダプターにつながっていることを確かめられません", "Cannot confirm that AC power is connected"),
    "noMethod": ("使える消し方がありません", "There is no usable way to erase it"),
    "changed": ("ドライブが選んだ時と違います", "The drive is not the one that was chosen"),
    "unlock": ("書き込みを許可できませんでした", "Could not allow writing to it"),
}
_REASONS = {
    "methodFailed": ("消去に失敗しました", "Erasing failed"),
    "stillRunning": ("終わりを確かめられません。ドライブはまだ消している可能性があります。電源を切らないでください",
                     "The end could not be confirmed. The drive may still be erasing. Do not turn the power off"),
    "notZero": ("読み返すと 0 でない所がありました", "Reading back found data that is not zero"),
    "unchanged": ("読み返すと消す前の内容が残っていました", "Reading back found content from before"),
    "cancelled": ("全面の確認はしていません", "The whole drive was not checked"),
    "readError": ("読めない所があり、全面は確認できていません", "Some parts could not be read, so not all was checked"),
    "undetermined": ("読み返しだけでは消えたと言えません", "Reading back alone cannot show that it was erased"),
    "hiddenAreas": ("隠し領域があり、そこは確かめられません", "There are hidden areas that cannot be checked"),
    "hiddenUnknown": ("隠し領域があるかどうかを確かめられません", "Cannot check whether there are hidden areas"),
    "writeError": ("書き込めない所があり、全部は上書きできていません",
                   "Some parts could not be written, so not all was overwritten"),
    "unseenNamespaces": ("この方法が届かない区画分けがあるかもしれません",
                         "There may be namespaces this method did not reach"),
    "passwordLeft": ("ドライブのパスワードを解除できたと確かめられません",
                     "Could not confirm that the drive password was removed"),
    "error": ("途中でエラーになりました", "An error stopped it"),
}
_NOTES = {
    "sanitizeFrozen": ("Sanitize は凍結されていて使えません", "Sanitize is frozen and cannot be used"),
    "sanitizeUnknown": ("Sanitize の状態を読めないので使いません",
                        "Sanitize is not used because its state cannot be read"),
    "sanitizeFailed": ("前回の Sanitize が失敗しています。Sanitize が成功するまで読み書きできません",
                       "The last Sanitize failed. The drive stays unusable until a Sanitize succeeds"),
    "mediaUnknown": ("SSD か HDD か分かりません", "Cannot tell whether it is an SSD or an HDD"),
    "frozen": ("凍結されているので SECURITY ERASE は使いません", "SECURITY ERASE is not used: the drive is frozen"),
    "passwordSet": ("パスワードが設定されているので SECURITY ERASE は使いません",
                    "SECURITY ERASE is not used: a password is already set"),
    "hidden": ("隠し領域（HPA・DCO・AMA）があります。そこは確かめられません",
               "There are hidden areas (HPA, DCO, AMA) that cannot be checked"),
    "hiddenUnknown": ("隠し領域（HPA・DCO・AMA）の有無が分かりません", "Cannot tell whether there are hidden areas"),
    "allNamespaces": ("この SSD のすべての区画分け（namespace）が消えます",
                      "Every namespace on this SSD is erased"),
    "unseenNamespaces": ("この PC から見えない区画分けがあるかもしれません",
                         "There may be namespaces this PC cannot see"),
    "emmcBoot": ("eMMC の起動用の領域と追加の区画（boot0・boot1 など）は消しません",
                 "The eMMC boot areas and extra partitions (boot0, boot1 and so on) are not erased"),
    "overwriteReach": ("上書きの場合、代替処理済みの不良セクタや予備領域など、OS から見えない所は対象外です",
                       "Overwriting does not reach areas the system cannot see, such as remapped or spare sectors"),
    "readOnlyNotRestored": ("読み取り専用に戻せませんでした。PC を再起動してください",
                            "Could not make the drive read-only again. Restart the PC"),
    "passwordLeft": ("ドライブにパスワード pcmieru が残っている可能性があります。まだ消去中かもしれないと出ている間は、"
                     "電源を切らないでください。そうでなければ、電源を切って入れ直し、この USB の Erase drives で"
                     "起動して、そのドライブを選ぶと外せます",
                     "The password pcmieru may remain on the drive. While the screen says the drive may still be "
                     "erasing, do not turn the power off. Otherwise turn the power off and on, start Erase drives "
                     "from this USB drive and choose that drive to remove the password"),
}

TEXT = {
    **{f"erase.method.{key}": pair for key, pair in _METHODS.items()},
    **{f"erase.refuse.{key}": pair for key, pair in _REFUSALS.items()},
    **{f"erase.reason.{key}": pair for key, pair in _REASONS.items()},
    **{f"erase.note.{key}": pair for key, pair in _NOTES.items()},
    "erase.confirm.mainsPower": ("この PC はコンセントにつないでいます", "This PC is plugged into a wall outlet"),
    "erase.stage.preparing": ("ドライブを確かめています", "Checking the drive"),
    "erase.stage.erasing": ("ドライブが消しています。電源を切らないでください",
                            "The drive is erasing. Do not turn the power off"),
    "erase.stage.cannotStop": ("この消し方は途中で止められません。終わるまで待ちます",
                               "This method cannot be stopped. Waiting for it to end"),
    "erase.stage.writing": ("上書きしています", "Overwriting"),
    "erase.stage.checking": ("全面を読んで確かめています", "Reading the whole drive to check"),
    "erase.verdict.completed": ("完了", "Completed"),
    "erase.verdict.incomplete": ("完了と確かめられません", "Not confirmed as completed"),
    "erase.verdict.failed": ("失敗", "Failed"),
    "erase.verdict.refused": ("始めませんでした", "Not started"),
    "erase.verdict.cancelled": ("中止", "Cancelled"),
    "erase.record.title": ("消去記録", "Erasure record"),
    "erase.record.verdict": ("結果", "Result"),
    "erase.record.why": ("理由", "Reason"),
    "erase.record.drive": ("ドライブ", "Drive"),
    "erase.record.serial": ("シリアルの末尾", "Serial ends with"),
    "erase.record.method": ("手法", "Method"),
    "erase.record.check": ("確認", "Check"),
    "erase.record.read": ("全面を読みました", "The whole drive was read"),
    "erase.record.note": ("注意", "Note"),
    "erase.claim.purge": ("IEEE 2883-2022 が Purge に挙げる手法を実行し、ドライブが成功を返しました",
                          "A method IEEE 2883-2022 lists as Purge was run and the drive reported success"),
    "erase.claim.other": ("この手法を実行し、成功が返りました", "This method was run and reported success"),
    "erase.limits": ("第三者の認証は受けていません。ドライブ内部の処理を独自に検証したものではありません",
                     "Not certified by a third party. The drive's internal processing was not independently verified"),
    "erase.partitions": ("区画表は Windows のインストールの時に作られます",
                         "The partition table is created when Windows is installed"),
}


def lines(record, t):
    """(name, value, tone) rows of a pcm-erase/1 record for the screen."""
    verdict = record["verdict"]
    tone = {"completed": "good", "failed": "danger"}.get(verdict, "warning")
    rows = [(t("erase.record.verdict"), t(f"erase.verdict.{verdict}"), tone)]
    reason = record["reason"]
    if reason:
        key = f"erase.refuse.{reason}" if f"erase.refuse.{reason}" in TEXT else f"erase.reason.{reason}"
        rows.append((t("erase.record.why"), t(key), tone))
    drive = record["drive"]
    if drive["model"]:
        size = f"  {drive['bytes'] / 1e9:.0f} GB" if drive["bytes"] else ""
        rows.append((t("erase.record.drive"), drive["model"] + size, ""))
    if drive["serialLast4"]:
        rows.append((t("erase.record.serial"), drive["serialLast4"], ""))
    if record["method"]:  # set only when the method itself reported success
        rows.append((t("erase.record.method"), t("erase.method." + record["method"]), ""))
        rows.append(("", t("erase.claim.purge" if record["category"] == "purge" else "erase.claim.other"), ""))
        if record["verify"]["result"] == "erased":
            rows.append((t("erase.record.check"), t("erase.record.read"), ""))
    rows += [(t("erase.record.note"), t("erase.note." + key), "") for key in record["notes"]]
    rows.append(("", t("erase.limits"), "dim"))
    if verdict == "completed":
        rows.append(("", t("erase.partitions"), "dim"))
    return rows
