# 署名つきの版の出し方

自作の exe・DLL（17 個）にコード署名を付けて公開する手順です。証明書は USB の鍵（スマートカード）の中にあり、GitHub Actions からは使えません。そこで、CI が作った一式をオーナーの PC で署名し、詰め直してから公開します。

## 流れ

| 段 | 場所 | すること |
|---|---|---|
| 1 | GitHub Actions | タグ `vX.Y.Z` を push すると `release.yml` が試験・ビルドをして、**下書き**の Release を作る。公開はしない |
| 2 | PC・鍵なし | `-Action Prepare`: 下書きを取り、ハッシュを確かめて展開する。未署名のプログラムが自作の 17 個ちょうどかを見る |
| 3 | PC・**オーナーが立ち会う** | `-Action Sign`: 鍵を使うのはここだけ。17 個を 1 回の signtool で署名し、時刻印を付ける。PIN は Windows の窓にオーナーが入れる |
| 4 | PC・鍵なし | `-Action Pack`: 変わったのが署名だけかを確かめ、内側の manifest・zip・外側の manifest・差分・`SHA256.txt` を作り直す。起動も確かめる |
| 5 | PC・鍵なし | `-Action Publish`: 下書きの中身を差し替え、取り直して照合してから公開する |

```powershell
powershell -ExecutionPolicy Bypass -File tools\sign-release.ps1 -Version X.Y.Z -Action Prepare
powershell -ExecutionPolicy Bypass -File tools\sign-release.ps1 -Version X.Y.Z -Action Sign -Thumbprint <証明書の拇印>
powershell -ExecutionPolicy Bypass -File tools\sign-release.ps1 -Version X.Y.Z -Action Pack
powershell -ExecutionPolicy Bypass -File tools\sign-release.ps1 -Version X.Y.Z -Action Publish
```

作業場所は `dist\signing\<版>`（Git には入らない）。Prepare はここを空にしてから始める。Pack は起動の確かめがあるので、パーツぐらしを閉じてから動かす。

## 決まり

- **公開済みの版のファイルは差し替えない。** 直す時は新しい版を出す。`release.yml` も台本も、公開済みの Release を見つけたら止まる。
- **PIN を台本に扱わせない。** 聞かない・引数にしない・保存しない。
- **署名者の名前を書かない。** 証明書には個人の本名が入る。台本は名前を表示しない。リリースノート・ページ・投稿・記録にも書かない。
- **Publish の間に `release.yml` を動かし直さない。** そのタグの実行が残っていれば台本が止まる。公開の直前にも、下書きの全ファイルのハッシュを見直す。
- 自作のプログラムを増やしたら、台本の `$OwnPrograms` に足す。足し忘れは Prepare が止める。
- 署名と時刻印は別の呼び出しにしてある。時刻印のサーバが答えない時に、PIN を入れ直さずに済む。

## 空運転（鍵なし）

`release.yml` を手動で動かすと（`delta=attach`）、成果物に同じ形のファイルができる。1 つのフォルダに集め（`SHA256.txt` は 4 行の方）、次を動かす。未署名のまま Pack の最後まで進み、Sign と Publish は動かない。

```powershell
powershell -ExecutionPolicy Bypass -File tools\sign-release.ps1 -Version X.Y.Z -Action Prepare -AssetsFrom <フォルダ>
powershell -ExecutionPolicy Bypass -File tools\sign-release.ps1 -Version X.Y.Z -Action Pack
```

## 急ぎで署名なしの版を出す時

鍵が手元に無い時は、CI が作った下書きをそのまま公開する。先に `-Action Prepare` を通し（下書きが CI の一式のままで、未署名が自作の 17 個ちょうどだと確かめる。Publish が途中で止まった下書きはここで断られる）、すぐに `gh release edit vX.Y.Z --draft=false --latest`。その版は後から署名しない。

## 更新との関係

アプリの更新は、新しいか変わった exe・DLL の署名を確かめる（`src/PcMieru.Update/Staging/Authenticode.cs`）。

- **有効な署名と、署名なしは通す。** 壊れた署名と、信頼できない署名は断る。断った版は、その PC では二度と試さない。このため、署名に中間証明書が入っていることを台本が確かめる。足りなければ `-IntermediateFile` で足す。
- **ルート証明書**（2027-01-02 に GitHub Actions の Windows で測定）: SSL.com のルートが入っていない PC でも、Windows の「ルート証明書の自動更新」が有効なら（初期値）、確かめる時に自動で補われて有効になった。無効にしていてルートも無い PC では断られた。その場合は zip を自分で取って入れ替える。測ったのは SSL.com の RSA の署名だけ。ECC の署名と、ルートを取りに行けない（ネットにつながらない等の）PC は確かめていない。ECC は最初の試し署名で確かめる。
- **署名者の照合はまだしない。** `docs/unify/SPEC-unify.md` §7.3 の「署名者をコードに埋め込む」は、公開のコードに本名を書くことになるので、別に決める。

## System.Management.dll

NuGet では Microsoft の署名つきだが、ReadyToRun の変換が書き換えて署名を落としていた。`Directory.Build.props` の `PublishReadyToRunExclude` で変換から外し、元の署名のまま入れる。
