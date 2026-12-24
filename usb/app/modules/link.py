"""The screen that lets PCMieru for Windows on the same wired network connect to this PC."""
from link.service import Link
from pages import Button, Label, Page, Progress

KEY, KIND, AUTO = "link", None, False
GROUP = "more"

TEXT = {
    "link.title": ("母艦とつなぐ", "Connect to the main PC"),
    "link.about": ("同じ有線 LAN の Windows の PCミエルから、この PC の検査を始めて結果を取り込めます。"
                   "始めるまで、ネットワークは使いません。",
                   "PCMieru for Windows on the same wired network can start the checks of this PC and fetch the results. "
                   "The network is not used until you start."),
    "link.aboutErase": ("同じ有線 LAN の Windows の PCミエルから、消去記録を取り込めます。消去を始められるのは、"
                        "この PC で 1 台ずつ許可した時だけです。始めるまで、ネットワークは使いません。",
                        "PCMieru for Windows on the same wired network can fetch the erase records. It can start an "
                        "erasure only for a drive you allow here, one at a time. The network is not used until you "
                        "start."),
    "link.start": ("接続を始める", "Start connection"),
    "link.end": ("終わる", "End"),
    "link.renew": ("番号を作り直す", "New code"),
    "link.starting": ("ネットワークを準備しています（ふつう 30 秒まで）", "Preparing the network (usually up to 30 seconds)"),
    "link.stopping": ("ネットワークを切っています", "Turning the network off"),
    "link.enter": ("母艦の PCミエルに、次の 3 つを入れてください。", "Enter these three in PCMieru on the main PC."),
    "link.address": ("アドレス", "Address"),
    "link.port": ("ポート", "Port"),
    "link.code": ("番号（続けて 8 桁）", "Code (8 digits, no space)"),
    "link.connected": ("母艦とつながっています。", "The main PC is connected."),
    "link.waiting": ("母艦からの接続を待っています。", "Waiting for the main PC."),
    "link.keeps": ("この画面を閉じても、接続は続きます。", "The connection stays when you close this screen."),
    "link.noNic": ("有線 LAN の口が見つかりません。USB の LAN アダプターをさすと使える場合があります。",
                   "No wired network port was found. A USB network adapter may work."),
    "link.noCable": ("LAN ケーブルがつながっていないようです。ルーターかハブにつないで、もう一度始めてください。",
                     "No network cable seems to be connected. Connect it to the router or hub and start again."),
    "link.noAddress": ("アドレスが取れませんでした。ケーブルの先の機器を確かめて、もう一度始めてください。",
                       "Got no address. Check the device at the other end of the cable and start again."),
    "link.notPrivate": ("このネットワークは家や社内の LAN ではないため、始めません。ルーターの内側につないでください。",
                        "This is not a home or office network, so it does not start. Connect behind a router."),
    "link.route": ("この PC から外へ出られる状態になったため、切りました。別のネットワークで始めてください。",
                   "This PC could reach beyond the local network, so it was cut. Use another network."),
    "link.lost": ("ネットワークが切れたため、終わりました。ケーブルを確かめて、もう一度始めてください。",
                  "The network was lost, so it ended. Check the cable and start again."),
    "link.locked": ("番号の間違いが 5 回あったため、止めました。もう一度始めると新しい番号になります。",
                    "Stopped after 5 wrong codes. Start again to get a new code."),
    "link.failed": ("ネットワークを準備できませんでした。もう一度始めてください。",
                    "Could not set up the network. Please start again."),
}


class LinkPage(Page):
    private = True  # the code must not be in a picture
    refresh = 1
    remote_start = True  # checks asked for from the other side may start while this page is shown

    def __init__(self, app, link, about="link.about"):
        super().__init__(app)
        self.link, self.about = link, about

    def title(self):
        return self.t("link.title")

    def body(self):
        server, state = self.link.server, self.link.state
        if state == "starting":
            return [Label(self.t("link.starting")), Progress(None)]
        if state == "stopping":
            return [Label(self.t("link.stopping")), Progress(None)]
        code = server.code if server else None  # read once: the server drops it when it ends
        if state == "on" and code:
            widgets = [Label(self.t("link.enter"), 14, "dim")]
            for key, value in (("link.address", self.link.network.address), ("link.port", str(server.port)),
                               ("link.code", f"{code[:4]} {code[4:]}")):
                widgets += [Label(self.t(key), 13, "dim", 0), Label(value or "", 32, "", 4)]
            return widgets + [Label(self.t("link.connected"), 16, "good") if server.connected
                              else Label(self.t("link.waiting")),
                              Label(self.t("link.keeps"), 13, "dim")]
        widgets = [Label(self.t(self.about))]
        if self.link.problem:
            widgets.append(Label(self.t("link." + self.link.problem), 16, "warning"))
        return widgets

    def buttons(self):
        if self.link.state == "off":
            extra = [Button(self.t("link.start"), self.link.start, "start", primary=True)]
        else:
            extra = [Button(self.t("link.end"), self.link.end, "end", enabled=self.link.state != "stopping")]
            if self.link.state == "on":
                extra.insert(0, Button(self.t("link.renew"), self.link.renew, "renew"))
        return super().buttons() + extra


def page(app, session):
    # Kept on the app: the connection goes on while other pages are shown.
    if not hasattr(app, "link"):
        app.link = Link(app, session)
    return LinkPage(app, app.link)
