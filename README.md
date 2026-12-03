# HardcoreWorld

ハードコアキャラ専用の TShock サーバー向けプラグインです。
ハードコアキャラが死亡したとき、**サーバーを再起動せずに**同じ設定の新しいワールドをその場で生成し、
全員をキックして SSC をリセットします。再接続すると新しいワールドで新しいキャラクターが始まります。

| 対象 | バージョン |
|---|---|
| TShock | 6.2.1 |
| Terraria | 1.4.5.8 |
| .NET | 9.0（`net9.0`） |

## できること

- ハードコア（`difficulty == 2`）の死亡を検知してワールドを再生成
- ワールドサイズ・難易度・evil（corruption / crimson）・特殊シード（drunk, getfixedboi など）を引き継ぎ、**シードだけ**を変更
- 生成前に全員をキックし、再接続で新しいワールドに入れる
- **SSC を全アカウント分消去**するので、どのクライアントキャラで参加しても新しいキャラクターになる
- 古いワールドを `Worlds/HardcoreArchive/` にアーカイブ（既定 20 個まで）
- 生成に失敗したら、退避した元ワールドを復元してサーバーを継続

## 必要なもの

- .NET SDK 9.0 以上
- TShock 6.2.1 のサーバー配布物（`TShock.Server.exe` があるフォルダ）

TShock のバージョンは `HardcoreWorld/Directory.Build.props` の `TShockVersion` で管理しています。
サーバー配布物の `TShockAPI.dll` と同じバージョンにしてください。

## ビルド

```powershell
dotnet build .\HardcoreWorld\HardcoreWorld.sln -c Release
```

出力: `HardcoreWorld\HardcoreWorld\bin\Release\net9.0\HardcoreWorld.dll`

## サーバーへの配置

`ServerPlugins` へコピーするのは**プラグインの DLL だけ**です。
`bin` に出力される `HttpServer.dll` などの依存 DLL は、サーバー側に既にあるものを使うためコピーしません。

```powershell
Copy-Item .\HardcoreWorld\HardcoreWorld\bin\Release\net9.0\HardcoreWorld.dll `
  C:\path\to\tshock1.4.5.8\ServerPlugins\
```

自動配置を使う場合:

```powershell
$env:TSHOCK_SERVER_DIR = 'C:\path\to\tshock1.4.5.8'
dotnet build .\HardcoreWorld\HardcoreWorld.sln -c Release
```

## サーバーの起動

`-world` でワールドファイルを**必ず指定**してください。
`-autocreate` だけではワールドパスが設定されず、ワールド選択画面に入ってしまいます。

```powershell
.\TShock.Server.exe `
  -world "C:\tshock\Worlds\Hardcore.wld" `
  -autocreate 1 `
  -worldname Hardcore `
  -difficulty 2 `
  -port 7777
```

初回はワールドが無いので `-autocreate 1` を付けます。2 回目以降は同じ `-world` のまま起動すれば、
プラグインが上書き再生成した最新のワールドが読み込まれます（`-autocreate` は不要）。

## 初回セットアップ

1. サーバーを起動し、コンソールに出る `/setup <token>` を控える。
2. **ハードコアキャラ**で参加し、ゲーム内で `/setup <token>` を入力する。
3. 以降はハードコアキャラ以外は参加できません。

プラグインは次の TShock 設定をメモリ上で強制します（`tshock` の設定ファイルは書き換えません）。

- `HardcoreOnly = true`
- `KickOnHardcoreDeath = true`
- `BanOnHardcoreDeath = false`
- `RequireLogin = true`
- SSC（`Main.ServerSideCharacter`）有効

## コマンド

| コマンド | 内容 |
|---|---|
| `/hardcoreworld status` | 現在のワールド・SSC・再生成回数を表示 |
| `/hardcoreworld rotate [理由]` | 手動でワールドを再生成 |
| `/hardcoreworld cancel` | カウントダウン中の再生成をキャンセル |
| `/hardcoreworld reload` | `config.json` を再読み込み |

ゲーム内・サーバーコンソールの両方から実行できます。権限名は `hardcoreworld.admin` です。
`hardcoreworld.bypass` を持つプレイヤーは、死亡してもワールド再生成を起こしません（テスト用）。

## 設定ファイル

初回起動時に自動作成されます。

```
<サーバールート>\tshock\HardcoreWorld\config.json
<サーバールート>\tshock\HardcoreWorld\state.json   … 再生成回数などの永続状態
```

主な項目（詳細は [`HardcoreWorld/README.md`](HardcoreWorld/README.md)）:

| 項目 | 既定値 | 説明 |
|---|---|---|
| `Enabled` | `true` | プラグイン全体の有効・無効 |
| `RotationDelaySeconds` | `3` | 死亡検知からキックまでの待ち時間 |
| `DrainTimeoutSeconds` | `15` | キック後、生成を始めるまで接続が空になるのを待つ最大時間 |
| `ArchiveOldWorld` | `true` | 古いワールドを残す（`false` なら生成成功後に削除） |
| `MaxArchivedWorlds` | `20` | 保持するアーカイブ数（`0` は無制限） |
| `ResetAllSscOnRotation` | `true` | 全アカウントの SSC を消去 |
| `PreserveSpecialSeedOptions` | `true` | drunk / getfixedboi などの特殊シード設定を引き継ぐ |
| `WorldNameFormat` | `{name}` | 新しいワールドの表示名（`{name}` / `{run}` が使える） |

## 動作の流れ

1. `GetDataHandlers.KillMe` でハードコアの死亡を検知
2. `RotationDelaySeconds` 秒後に全プレイヤーをキック
3. 接続が空になるまで待つ（最大 `DrainTimeoutSeconds` 秒）
4. 現在のワールドを保存し、`Worlds/HardcoreArchive/` へ退避
5. 同じ設定でシードだけ変えた新ワールドを生成
6. 全アカウントの SSC を削除し、リージョン・ワープを読み直す
7. 再接続したプレイヤーは新ワールドで新キャラクターとして開始

## 注意点

- ワールド生成中はサーバーが応答しません（数十秒程度）。生成完了後に再接続してください。
- SSC を全消去するため、**死亡していないプレイヤーも**新ワールドでは初期装備の新キャラクターになります。
  死亡した本人だけをリセットしたい場合は `ResetAllSscOnRotation` を `false` にしてください
  （その場合、他プレイヤーのアイテムは持ち越されます）。
- SSC 消去後の新キャラは TShock の `StartingInventory`（初期装備）で始まります。
  クライアント側キャラクターのアイテムは読み込まれません。
- リージョンとワープはワールド ID 単位で保存されるため、新ワールドでは空になります。
- `BanOnHardcoreDeath` が有効だと死亡したプレイヤーが BAN されて再接続できません。
  プラグインは既定で無効化します。
- 生成に失敗した場合は、退避した元ワールドを復元してサーバーを継続します。
  ログに `[HardcoreWorld]` で始まるエラーが出ていないか確認してください。

## 構成

```
README.md                          … このファイル
HardcoreWorld/                     … ハードコアワールド再生成プラグイン
  HardcoreWorld.sln
  Directory.Build.props            … 共通設定（TShock バージョン、配置先）
  HardcoreWorld/
    HardcoreWorld.csproj
    Plugin.cs                      … フック・コマンド・再生成の進行管理
    PluginConfig.cs                … JSON 設定
    PluginState.cs                 … 再生成回数などの永続状態
    WorldRotationService.cs        … 保存・退避・生成・SSC 消去
  README.md                        … 詳細マニュアル
```

## 検証済みの動作

TShock 6.2.1 / Terraria 1.4.5.8 の実サーバーで確認済みです。

- 連続 2 回のワールド再生成（seed / world ID が毎回変化、`Runs=2`）
- 再生成後の世界に地形が存在（非空気タイル 268 万 → 258 万）
- 再生成後もサーバーが待ち受けを継続
- 再生成したワールドから `-autocreate` なしで再起動し、同じ seed で読み込み
- アーカイブと `state.json` の更新

実クライアントでの「死亡 → キック → 再接続」だけは未検証です。
