# AsterCord

Windows 向け Discord Phoenix 用クライアントモッド（[PhoeCord](https://github.com/Nanda070/phoecord) フォーク）と、シンプルなインストーラー・署名検証付き自動アップデーターです。

## ダウンロード

最新のインストーラー（AsterCordInjectSetup-*.exe）は **[Releases](https://github.com/newhonke/astercord/releases/latest)** からダウンロードしてください。

## 特徴

- **シンプルなインストーラー**: Discord / Discord PTB / Discord Canary を各 1 行で表示し、ワンクリックで導入・修復・解除が可能（本体ファイル無改変、ショートカット・discord:// 統合、解除時に元へ復元）
- **署名検証付き自動アップデート**:
  - GitHub Releases + オフライン minisign 署名検証 + SHA-256 二重検証
  - Discord の更新で主要フック（設定画面等）が動作しなくなった際に即時で最新版をチェック
  - ユーザー承認型の軽量ネイティブ更新ダイアログ（失敗時の自動ロールバック付き）
- **Discord Phoenix 2.0.101652 以降対応**: コンパイラによる clone_context / Vec::push のインライン化に追従

## ご注意

- **Phoenix のアクセス権がないアカウントでは、導入後に Discord を開けません。** 誤って導入した場合はインストーラーの「**解除**」ボタンから元に戻してください。
- AsterCord はアクセス制限のバイパスや回避機能を含みません。

## リポジトリ構成

- AsterCord/inject-fork/ — Rust 製ローダー (ersion.dll)・プロキシ／CLI (phoecord.exe)・構造ロケータ (phoecord-sigs)・プラグイン群
- AsterCord/inject-setup/ — Windows 向け WPF インストーラー & 軽量アップデーター (ster-updater.exe)・自動テスト (Check.cs)
- AsterCord/scripts/ — オフライン署名鍵生成 (init-release-key.ps1)・リリースビルド (publish-release.ps1)・署名 (sign-release.ps1)
- AsterCord/server-info/・AsterCord/toolbox/ — 同梱 WASM プラグインのソースコード
- AsterCord/migration/ — Vencord 設定移行ヘルパー

## ライセンス / クレジット

本リポジトリは [PhoeCord](https://github.com/Nanda070/phoecord) をベースにしており、**GNU General Public License v3.0 or later (GPL-3.0-or-later)** のもとで公開しています。詳細は [LICENSE](LICENSE) および [NOTICE](NOTICE) を参照してください。

AsterCord is not affiliated with Discord Inc. or Vencord.