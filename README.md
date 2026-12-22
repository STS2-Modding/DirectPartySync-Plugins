# DirectPartySync-Plugins

[Direct Party Sync](https://github.com/STS2-Modding/DirectPartySync) のプラグインです。本体の公開 API(`DirectPartySync.Contracts`)だけを使います。

| プラグイン | MOD ID | 内容 |
|---|---|---|
| Cvc | `DirectPartySync.Cvc` | CrossVersionCompat の補正対象をホストに合わせる |
| RitsuLib | `DirectPartySync.RitsuLib` | 診断と信頼済みホストを RitsuLib の設定画面に出す |
| BaseLib | `DirectPartySync.BaseLib` | BaseLib の設定を設定同期の提供元にする |
| ModConfig | `DirectPartySync.ModConfig` | ModConfig の保存済みの設定を設定同期の提供元にする |
| SkinChanger | `DirectPartySync.SkinChanger` | スキンと見た目を共有し、同期の外観画面に加える |
| Voice | `DirectPartySync.Voice` | VoiceModFramework のボイスパックを共有する |
| RelicRewardChoice | `DirectPartySync.RelicRewardChoice` | RelicRewardChoice のどの設定がホストが決めるゲーム規則かを DPS に伝える |

各プラグインは対象の MOD が入っているときだけ働きます。通信プロトコルとプラグイン API の版(0.2)は、製品の版とは別に管理します。

## 導入

[Releases](https://github.com/STS2-Modding/DirectPartySync-Plugins/releases) の ZIP から、必要なフォルダーをゲームの `mods` へ置きます。Direct Party Sync が必要です。

## Supported languages

プレイヤーに見えるテキストは日本語(`ja`、基準言語)と英語(`en`)に対応しています。ゲームの言語に合わせて切り替わり、翻訳がない言語は日本語、次に英語で表示されます。文言は各プラグインの `lang/<言語タグ>.json` に入っていて、DLL に埋め込まれます(プラグインは今までどおり DLL とマニフェストの 2 ファイルです)。

## 既知の制約

- 対象 MOD の版によっては、設定の読み取りが対応していない場合があります。動作確認したゲームの版は Release の説明に記載します。
- 設定の同期は、対象 MOD が保存済みの設定だけが対象です(未保存の項目は一覧に出ません)。

## ビルド

前提: .NET 9 SDK。次の環境変数(または同名の `-p:` 引数)で場所を指します。

| 変数 | 内容 |
|---|---|
| `STS2_PATH` | ゲームのフォルダー |
| `DPS_DLL` | ビルド済みの `DirectPartySync.dll`(Direct Party Sync) |

```
dotnet build -c Release src/DirectPartySync.Cvc
```

## テスト

**単体テスト**(このリポジトリだけで実行できます): `dotnet run -c Release --project tests/Voice`(ボイスパックの資産収集が、パスの逸脱・リンク・外部の種類を拒否することを確かめます)。

**翻訳テスト**: `dotnet run -c Release --project tests/Translations`(全プラグインの `ja` と `en` のキーとプレースホルダーが一致すること、コードが使うキーがすべてあり余りがないこと、言語の選び方と整形を確かめます)。

**結合テスト**(実ゲームで Direct Party Sync と組み合わせる検査)は、このリポジトリには含みません。実ゲームを複数起動できる専用のテスト環境が必要です。

## ライセンス

MIT License(`LICENSE`)。Copyright (c) 2026 LoserCorgi。
