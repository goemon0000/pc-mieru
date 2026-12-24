"""The screen that lets PCMieru for Windows on the same local network connect to this PC."""
from link.screens import WifiPage
from link.service import Link
from pages import Button, Label, Page, Progress

KEY, KIND, AUTO = "link", None, False
GROUP = "more"

TEXT = {
    "link.title": ("母艦とつなぐ", "Connect to the main PC"),
    "link.about": ("同じ LAN（有線か無線）の Windows の PCミエルから、この PC の検査を始めて結果を取り込めます。"
                   "始めるまで、ネットワークは使いません。",
                   "PCMieru for Windows on the same local network, wired or Wi-Fi, can start the checks of this PC and "
                   "fetch the results. The network is not used until you start."),
    "link.aboutErase": ("同じ LAN（有線か無線）の Windows の PCミエルから、消去記録を取り込めます。消去を始められるのは、"
                        "この PC で 1 台ずつ許可した時だけです。始めるまで、ネットワークは使いません。",
                        "PCMieru for Windows on the same local network, wired or Wi-Fi, can fetch the erase records. It "
                        "can start an erasure only for a drive you allow here, one at a time. The network is not used "
                        "until you start."),
    "link.start": ("接続を始める", "Start connection"),
    "link.startAbout": ("「接続を始める」は有線 LAN でつなぎます。無線でつなぐ時は「無線 LAN を使う」を選んでください。",
                        "Start connection uses the network cable. For a wireless connection, choose Use Wi-Fi."),
    "link.useWifi": ("無線 LAN を使う", "Use Wi-Fi"),
    "link.end": ("終わる", "End"),
    "link.renew": ("番号を作り直す", "New code"),
    "link.starting": ("ネットワークを準備しています（ふつう 30 秒まで）", "Preparing the network (usually up to 30 seconds)"),
    "link.startingWifi": ("無線 LAN「{name}」につないでいます（ふつう 30 秒、長くて 2 分ほど）", "Joining {name} (usually 30 seconds, at most about 2 minutes)"),
    "link.stopping": ("ネットワークを切っています", "Turning the network off"),
    "link.over": ("無線 LAN「{name}」でつないでいます。", "Connected over Wi-Fi: {name}"),
    "link.enter": ("母艦の PCミエルに、次の 3 つを入れてください。", "Enter these three in PCMieru on the main PC."),
    "link.address": ("アドレス", "Address"),
    "link.port": ("ポート", "Port"),
    "link.code": ("番号（続けて 8 桁）", "Code (8 digits, no space)"),
    "link.connected": ("母艦とつながっています。", "The main PC is connected."),
    "link.waiting": ("母艦からの接続を待っています。", "Waiting for the main PC."),
    "link.keeps": ("この画面を閉じても、接続は続きます。", "The connection stays when you close this screen."),
    "link.noNic": ("有線 LAN の口が見つかりません。USB の LAN アダプターをさすか、無線 LAN を使ってください。",
                   "No wired network port was found. Plug in a USB network adapter or use Wi-Fi."),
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
    "link.wifiLost": ("無線 LAN が切れたため、終わりました。親機に近づけて、もう一度始めてください。",
                      "The Wi-Fi connection was lost, so it ended. Move closer to the router and start again."),
    "link.noWifiCard": ("使える無線 LAN カードが見つかりません。有線 LAN でつないでください。",
                        "No usable Wi-Fi card was found. Please use a network cable."),
    "link.wifiOff": ("無線 LAN がこの PC のスイッチか BIOS の設定で切れています。入れてから、もう一度試してください。",
                     "Wi-Fi is turned off by a switch or a BIOS setting of this PC. Turn it on and try again."),
    "link.scanFailed": ("無線 LAN を探せませんでした。もう一度探すか、有線 LAN でつないでください。",
                        "Could not search for Wi-Fi networks. Search again, or use a network cable."),
    "link.nothingFound": ("無線 LAN が見つかりませんでした。親機に近づけて、もう一度探してください。",
                          "No Wi-Fi network was found. Move closer to the router and search again."),
    "link.noWifi": ("無線 LAN につながりませんでした。親機に近づけ、パスワードも確かめて、もう一度始めてください。だめな時は、有線 LAN を使ってください。",
                    "Could not join the Wi-Fi network. Move closer to the router, check the password and start again, or use a network cable."),
    "link.wifiPassword": ("無線 LAN に断られました。パスワードが違うようです。大文字・小文字と記号、キーボードの種類を確かめてください。",
                          "The Wi-Fi network refused. The password seems to be wrong. Check capitals, symbols and the keyboard type."),
    "link.wifiNoAddress": ("無線 LAN にはつながりましたが、アドレスが取れませんでした。親機の設定を確かめてください。",
                           "Joined the Wi-Fi network but got no address. Check the settings of the router."),
    "link.wifi": ("無線 LAN を選ぶ", "Choose a Wi-Fi network"),
    "link.scanning": ("近くの無線 LAN を探しています", "Searching for Wi-Fi networks"),
    "link.choose": ("母艦の PC と同じネットワークの無線 LAN を選んでください。",
                    "Choose the Wi-Fi of the same network as the main PC."),
    "link.hidden": ("名前を隠している無線 LAN は使えません。来客用の無線 LAN では、母艦とつながらない場合があります。",
                    "Networks with a hidden name cannot be used. A guest network may keep the two PCs apart."),
    "link.again": ("もう一度探す", "Search again"),
    "link.strong": ("電波: 強い", "Signal: strong"),
    "link.fair": ("電波: ふつう", "Signal: fair"),
    "link.weak": ("電波: 弱い", "Signal: weak"),
    "link.open": ("使えません（パスワードなし）", "Cannot be used (no password)"),
    "link.old": ("使えません（古い暗号化）", "Cannot be used (old encryption)"),
    "link.company": ("使えません（会社・学校用の認証）", "Cannot be used (company or school sign-in)"),
    "link.other": ("使えません（対応していない方式）", "Cannot be used (unsupported type)"),
    "link.password": ("無線 LAN のパスワード", "Wi-Fi password"),
    "link.passwordOf": ("「{name}」のパスワードを、この PC のキーボードで入れてください。",
                        "Type the password of {name} on the keyboard of this PC."),
    "link.count": ("{count} 文字", "{count} characters"),
    "link.wrongLength": ("パスワードは 8～63 文字です。もう一度確かめてください。",
                         "The password has 8 to 63 characters. Please check it."),
    "link.wrongText": ("パスワードは 1～63 文字です。もう一度確かめてください。",
                       "The password has 1 to 63 characters. Please check it."),
    "link.layout": ("キーボードの種類", "Keyboard"),
    "link.jis": ("日本語", "Japanese"),
    "link.us": ("英語（US）", "English (US)"),
    "link.layoutAbout": ("記号が違う字になる時に切り替えます。", "Switch this when symbols come out wrong."),
    "link.typed": ("パスワードは USB メモリにも内蔵ドライブにも保存しません。電源を切ると消えます。",
                   "The password is not saved to the USB drive or to the drives of this PC. It is gone when the power is off."),
    "link.join": ("つなぐ", "Join"),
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
            wifi = self.link.wifi
            text = self.t("link.startingWifi", name=wifi.name) if wifi else self.t("link.starting")
            return [Label(text), Progress(None)]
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
                              *([Label(self.t("link.over", name=self.link.wifi.name), 13, "dim")] if self.link.wifi else []),
                              Label(self.t("link.keeps"), 13, "dim")]
        widgets = [Label(self.t(self.about)), Label(self.t("link.startAbout"), 14, "dim")]
        if self.link.problem:
            widgets.append(Label(self.t("link." + self.link.problem), 16, "warning"))
        return widgets

    def buttons(self):
        if self.link.state == "off":
            extra = [Button(self.t("link.useWifi"), lambda: self.app.open(WifiPage(self.app, self.link)), "wifi"),
                     Button(self.t("link.start"), self.link.start, "start", primary=True)]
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
