# HardcoreWorld

TShock 6.2.1 / Terraria 1.4.5.8 / .NET 9 向けのプラグインです。
ハードコアキャラが死亡したとき、サーバーを再起動せずに**同じ設定の新しいワールド**をその場で生成します。

- ワールドサイズ・難易度・evil（corruption / crimson）・特殊シード（drunk, getfixedboi など）を引き継ぎ、**シードだけ**を変更します。
- 生成前に全プレイヤーをキックします。再接続すると新しいワールドに入ります。
- SSC（ServerSideCharacter）を全アカウント分消去します。どのクライアントキャラで参加しても、新しいキャラクターとして始まります。
- 古いワールドはアーカイブされます（既定 20 個まで）。

## 必要なもの

- .NET SDK 9.0 以上（`net9.0` をビルドできること）
- TShock 6.2.1 のサーバー配布物（`TShock.Server.exe` があるフォルダ）
- サーバー設定で SSC とログイン必須を有効にする（プラグインが既定で強制します）

TShock のバージョンは `Directory.Build.props` の `TShockVersion` で管理しています。
サーバー配布物の `TShockAPI.dll` と同じバージョンにしてください。

## ビルド

```powershell
dotnet build .\HardcoreWorld.sln -c Release
```

出力: `HardcoreWorld\bin\Release\net9.0\HardcoreWorld.dll`

## サーバーへの配置

`ServerPlugins` へコピーするのは**プラグインの DLL だけ**です。
`bin` に出力される `HttpServer.dll` などの依存 DLL は、サーバー側に既にあるものを使うためコピーしません。

### 自動配置

環境変数 `TSHOCK_SERVER_DIR` にサーバーのルートを設定してビルドすると、
ビルド後に `ServerPlugins` へ自動コピーします。

```powershell
$env:TSHOCK_SERVER_DIR = 'C:\path\to\tshock1.4.5.8'
dotnet build .\HardcoreWorld.sln -c Release
```

1 回だけ指定する場合:

```powershell
dotnet build .\HardcoreWorld.sln -c Release -p:TShockServerDir=C:\path\to\tshock1.4.5.8
```

### 手動配置

```powershell
Copy-Item .\HardcoreWorld\bin\Release\net9.0\HardcoreWorld.dll `
  C:\path\to\tshock1.4.5.8\ServerPlugins\
```

配置後、サーバーを再起動すると読み込まれます。

## 動作の流れ

1. `GetDataHandlers.KillMe` でハードコア（`difficulty == 2`）の死亡を検知します。
2. `RotationDelaySeconds` 秒待ってから、接続中の全プレイヤーをキックします。
3. 切断処理と SSC の保存が終わるまで待ちます（最大 `DrainTimeoutSeconds` 秒）。
4. 現在のワールドを保存し、`Worlds/HardcoreArchive/` へ退避します。
5. 同じサイズ・難易度・evil・特殊シードで、シードだけランダムな新ワールドを生成します。
6. 全アカウントの SSC データを削除し、リージョン・ワープのキャッシュを新ワールド ID で読み直します。
7. プレイヤーが再接続すると、新しいワールドで新しいキャラクターとして始まります。

生成中はサーバーのメインスレッドが止まります（ワールド生成時間は数十秒程度）。
その間クライアントは接続できません。生成完了後に再接続してください。

SSC を消去したあと、プレイヤーは TShock の `StartingInventory`（初期装備）を持つ
**新しいキャラクター**として始まります。クライアント側のキャラクターのアイテムは読み込まれません。

## コマンド

| コマンド | 内容 |
|---|---|
| `/hardcoreworld status` | 現在のワールド・SSC・再生成回数を表示 |
| `/hardcoreworld rotate [理由]` | 手動でワールドを再生成 |
| `/hardcoreworld cancel` | カウントダウン中の再生成をキャンセル |
| `/hardcoreworld reload` | `config.json` を再読み込み |

権限名は `hardcoreworld.admin` です。
`superadmin` は権限をバイパスできます。それ以外のグループに許可する場合:

```
/group addperm <グループ名> hardcoreworld.admin
```

サーバーコンソールからも同じコマンドを実行できます（例: `hardcoreworld rotate 手動`）。

`hardcoreworld.bypass` を持つプレイヤーは、死亡してもワールド再生成を起こしません（テスト用）。

## 設定ファイル

初回起動時に自動作成されます。

```
<TShock.SavePath>/HardcoreWorld/config.json
```

`TShock.SavePath` は通常 `tshock/` フォルダです。

```json
{
  "Enabled": true,
  "EnforceRecommendedSettings": true,
  "RequireHardcore": true,
  "KickOnDeath": true,
  "RotationDelaySeconds": 3,
  "DrainTimeoutSeconds": 15,
  "ArchiveOldWorld": true,
  "ArchiveFolderName": "HardcoreArchive",
  "MaxArchivedWorlds": 20,
  "ResetAllSscOnRotation": true,
  "PreserveSpecialSeedOptions": true,
  "WorldNameFormat": "{name}",
  "DeathKickMessage": "ハードコアキャラが死亡しました。新しいワールドを生成します。",
  "RotationKickMessage": "ワールドを更新しています。少し待って再接続してください。",
  "NonHardcoreKickMessage": "このサーバーはハードコアキャラ専用です。",
  "WelcomeMessage": "ハードコア専用サーバーです。死亡すると新しいワールドが生成されます。",
  "AnnounceRotation": true
}
```

### 主な項目

| 項目 | 既定値 | 説明 |
|---|---|---|
| `Enabled` | `true` | プラグイン全体の有効・無効 |
| `EnforceRecommendedSettings` | `true` | TShock の `HardcoreOnly` / `KickOnHardcoreDeath` / `RequireLogin` / SSC をメモリ上で強制 |
| `RequireHardcore` | `true` | 非ハードコアキャラの参加を拒否（TShock 設定が無効でも動く） |
| `KickOnDeath` | `true` | TShock のキック設定が無効でも、死亡した本人を切断 |
| `RotationDelaySeconds` | `3` | 死亡検知からキックまでの待ち時間 |
| `DrainTimeoutSeconds` | `15` | キック後、生成を始めるまで接続が空になるのを待つ最大時間 |
| `ArchiveOldWorld` | `true` | 古いワールドを残す。`false` なら生成成功後に削除 |
| `ArchiveFolderName` | `HardcoreArchive` | ワールドフォルダ内のアーカイブ先 |
| `MaxArchivedWorlds` | `20` | 保持するアーカイブ数。`0` は無制限 |
| `ResetAllSscOnRotation` | `true` | 全アカウントの SSC を消去 |
| `PreserveSpecialSeedOptions` | `true` | drunk / getfixedboi などの特殊シード設定を引き継ぐ |
| `WorldNameFormat` | `{name}` | 新しいワールドの表示名。`{name}` と `{run}` が使える |
| `AnnounceRotation` | `true` | 再生成のアナウンスを全員に送る |

`WorldNameFormat` を変えても**ワールドファイルのパスは変わりません**。
サーバー起動引数 `-world` がそのまま使えるように、同じファイルを上書き再生成します。

## 注意点

- TShock は同時に 1 ワールドしか持てません。このプラグインは「その場でワールドを作り直す」方式です。
- ワールド生成中はサーバーが応答しません。生成が終わるまで待ってから再接続してください。
- SSC を全消去するため、**死亡していないプレイヤーのキャラクターも**新ワールドでは初期状態になります。
  死亡した本人だけをリセットしたい場合は `ResetAllSscOnRotation` を `false` にしてください
  （その場合、他プレイヤーのアイテムは持ち越されます）。
- リージョンとワープはワールド ID 単位で保存されます。新ワールドでは空になります。
- `TShock.Config.Settings.BanOnHardcoreDeath` が有効だと、死亡したプレイヤーが BAN されて再接続できません。
  プラグインは既定で無効化します。
- 生成に失敗した場合は、退避した古いワールドを復元してサーバーを継続します。
  ログに `[HardcoreWorld]` で始まるエラーが出ていないか確認してください。

## 構成

```
HardcoreWorld.sln
Directory.Build.props                 … 共通設定（TShock バージョン、配置先）
HardcoreWorld/
  HardcoreWorld.csproj
  Plugin.cs                           … フック・コマンド・再生成の進行管理
  PluginConfig.cs                     … JSON 設定の読み書き
  PluginState.cs                      … 再生成回数などの永続状態
  WorldRotationService.cs             … ワールドの保存・退避・生成・SSC 消去
```

## トラブルシューティング

- `[HardcoreWorld] TShock の推奨設定を適用しました` が出ない:
  `EnforceRecommendedSettings` が `false` です。TShock 側の設定を手動で確認してください。
- ワールドが生成されない:
  サーバーのログで `ワールド再生成に失敗しました` を検索してください。
  ディスク容量、ワールドフォルダの書き込み権限、`Worlds` フォルダの存在を確認します。
- 再接続しても古いワールドに見える:
  クライアント側のワールドキャッシュではなく、サーバーの `Worlds` フォルダの更新時刻を確認してください。
  生成完了ログの `path=` が起動時の `-world` と同じか確認します。
