# PCミエル (PCMieru)

[English](#english)

Windows PC の中身と状態を「見える」ようにする道具です。動いているプログラム、部品の型番と状態、検査、
中古で売る時のまとめを、1 つのアプリで見られます。測れなかった物は「測れなかった」と出し、合否や寿命の
保証はしません。

| | 何をする物か | 入手 |
|---|---|---|
| Windows 版 | ふだん使う PC で動かすアプリ。64bit の Windows 用 | [最新版](https://github.com/goemon0000/pc-mieru/releases/latest) |
| USB 版（試用版） | USB メモリから起動して、PC の計測と検査をする。Windows が無い PC でも使える | [Releases](https://github.com/goemon0000/pc-mieru/releases) の `usb-v` で始まる版 |

USB 版の使い方、使える機種、実機で確かめた機種、保存する物としない物は
[usb/build/README.txt](usb/build/README.txt) にあります（ZIP の中の説明と同じ物です）。

## 感想と不具合

[Issues](https://github.com/goemon0000/pc-mieru/issues/new/choose) へどうぞ。「この機種で動いた」だけでも
助かります。日本語でも英語でもかまいません。書いた内容は誰でも読めるので、シリアル番号や氏名が写った
写真は載せないでください。

## 自由に直して使えます

このリポジトリのプログラムは [MIT ライセンス](LICENSE)です。改変、再配布、商用利用ができます。著作権の表示と
ライセンスの文は残してください。無保証です。直した物をこちらへ送る義務はありませんが、Pull request も歓迎します。

USB 版の ZIP には、Debian の部品も入っています。GPL など、別のライセンスの物があります。ZIP の中身を配る時は、
その条件も守ってください。部品のソース一式は ZIP と同じ Release に、一覧とライセンスの文は ZIP の
`PCMieru/licenses` にあります。Windows 版に入っている他の人の物は [NOTICE.txt](NOTICE.txt) にあります。

## 作り方

- Windows 版: .NET 10 の SDK を入れて `dotnet build PcMieru.slnx`
- USB 版: [usb/build/README.md](usb/build/README.md)（Linux で作ります）
- 試験: [docs/TESTING.md](docs/TESTING.md)
- 仕組み: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)、変更点: [docs/RELEASE-NOTES.md](docs/RELEASE-NOTES.md)

## English

PCMieru shows what is inside a Windows PC and how it is doing: running programs, parts and their condition,
checks, and a summary for selling a used PC. What could not be measured is shown as not measured. It does not
guarantee anything about the future of a part.

- **Windows app** (64-bit): [latest release](https://github.com/goemon0000/pc-mieru/releases/latest)
- **USB edition (trial)**: starts a PC from a USB stick, then measures and checks it, with or without Windows
  installed. See the versions that start with `usb-v` in
  [Releases](https://github.com/goemon0000/pc-mieru/releases). The guide, with the PCs it was tested on and what
  it saves, is the second half of [usb/build/README.txt](usb/build/README.txt).

**Feedback**: open an [issue](https://github.com/goemon0000/pc-mieru/issues/new/choose) in English or Japanese.
"It works on this model" helps too. Issues are public, so leave out serial numbers and names.

**License**: the program is under the [MIT License](LICENSE). You may change it, pass it on and use it
commercially if you keep the copyright and license notice. No warranty. Pull requests are welcome but not
required. The USB edition also contains Debian packages under their own licenses, some of them the GPL; follow
those if you pass it on. Their sources are in the same release as the ZIP.

**Build**: `dotnet build PcMieru.slnx` with the .NET 10 SDK; the USB edition is built on Linux, see
[usb/build/README.md](usb/build/README.md).
