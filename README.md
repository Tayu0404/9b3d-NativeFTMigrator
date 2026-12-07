# 9b3d-NativeFTMigrator

「九尾の傍観者」のフェイストラッキングを、VRChat SDK のネイティブ Face Tracking(VRC Avatar Descriptor の Face Tracking 設定)で動かすための Unity エディタ拡張です。

VRCFT 用の MA プレハブ(名前に `MA_UE_VRCFT` を含むもの)で動かしていた設定を、ネイティブ Face Tracking へ移行・再設定します。

## 必要なもの

| 必要なもの | 備考 |
|---|---|
| Unity 2022.3 | VRChat の推奨バージョン |
| VRChat Avatars SDK 3.10.6 以降 | ネイティブ Face Tracking に対応した版 |
| [Modular Avatar](https://modular-avatar.nadena.dev/ja) | 「フェイストラッキング」トグルの作成に使用 |
| [オリジナル3Dモデル 九尾の傍観者](https://booth.pm/ja/items/5250102)(アバターショップ コトブキヤ) | |
| [【九尾の傍観者用(v1, v2両対応)】【フェイストラッキングアドオン付き】表情追加・調整用Shapeキー追加パッチ](https://booth.pm/ja/items/7230864)(syebunの工房)**v2.1** | フェイストラッキング用のシェイプキー(`JawOpen` など)が入っているのは v2.1 です。v2.0 では動きません |
| [FaceEmo](https://booth.pm/ja/items/4915091)(任意) | 「フェイストラッキング」トグルで FaceEmo のジェスチャー・まばたきと切り替えます |

このリポジトリには、上記のアバター・パッチのデータは含まれていません。

## 導入

[Releases](https://github.com/Tayu0404/9b3d-NativeFTMigrator/releases) から `.unitypackage` をダウンロードして、プロジェクトにインポートしてください。

`Assets/Tayu/Editor` に入ります。

## 使い方

### Native Face Tracking Migrator(`Tools → Tayu → Native Face Tracking Migrator`)

1. 大元のアバターの Prefab をダブルクリックして、Prefab Mode で開きます(シーン上のインスタンスで実行すると、Prefab には保存されません)。
2. 「アバター」に Prefab Mode のアバターを指定して「実行」を押します。
3. `Ctrl+S` で保存します。

実行するたびに、次の内容を作り直します。

- Face Tracking の有効化、LipSync / Eye Look / Eyelids の設定(目のボーンは手動)
- Face Tracking Meshes(顔のメッシュを自動で探して登録)
- Blendshapes Set(トラッキングキーとシェイプの割り当て、ビセーム)
- Parameter Behaviors(補正シェイプ・補助動作の式)
- 「フェイストラッキング」トグル(Modular Avatar のメニュー)

注意点:

- **1つ目の Blendshapes Set で Auto-Fill を押さないでください。** まばたき(EyeClosed)と目線(EyeLook)は、トグルで切り替えるために別のセット(FTModeOnly)に分けてあります。Auto-Fill を押すとこの欄が埋まり、通常時もトラッキングで目が動いてしまいます。設定を作り直したいときは、このツールをもう一度実行してください。
- FaceEmo で表情を編集するときは「FaceEmo編集用に切り替える」を押し、終わったら「Face Trackingに戻す」を押してください(LipSync が Face Tracking 用のままだと、FaceEmo が顔のメッシュを見つけられません)。
- 生成したアセット(トグルの FX、複製した Animator)は「生成アセットの保存先」(初期値 `Assets/Tayu/NativeFTMigrator/Generated`)に作ります。元のアセットは変更しません。
- 設定はプロジェクトごとに保存されます(`Library` 内)。
- 「実験機能」(表情パーツ、しっぽぴこ+・みみぴこの連動)は作者の環境向けの機能で、初期値はオフです。

### FT Doctor(`Tools → Tayu → FT Doctor(フェイストラッキング点検)`)

アバター1体、または指定したフォルダ内のアバター Prefab(と Variant の大元)をまとめて点検し、壊れているところを直します。

- Face Tracking Meshes の空欄・参照切れ、シーン上でメッシュが「なし」に上書きされていないか
- Blendshapes Set に実在するシェイプが割り当てられているか
- LipSync が Face Tracking 用か
- Variant に残った Face Tracking の上書き(「上書きを元に戻す」で大元の設定に戻します)

### FTBuildCheck(自動)

Build & Test / アップロードの直前に Face Tracking の設定を確認し、問題があればダイアログを出します。「中止」でビルドを止められます。

## よくある原因

- **顔が動かない / Auto-Fill で顔のメッシュが見つからない**: 別プロジェクトから unitypackage をインポートしたときに、`body_addShapes.fbx` が古い v2.0 で上書きされていることがあります。FBX の Blend Shapes に `JawOpen` があるか確認してください。インポート時は、共通の素材(`Syebun/9b_addFacials` など)のチェックを外すのがおすすめです。

## 安全について

このツールは Unity エディタ内のデータ(シーン・Prefab・アセット)だけを読み書きします。VRChat クライアント、VRChat の Web API、外部ソフトには一切触れません。

## ライセンス

[MIT License](LICENSE)

シェイプキー・アバター本体の利用条件は、それぞれの配布元の利用規約に従ってください。
