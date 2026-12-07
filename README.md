# 9b3d-NativeFTMigrator

「九尾の傍観者」のフェイストラッキングを、VRChat SDK のネイティブ Face Tracking(VRC Avatar Descriptor の Face Tracking 設定)で動かすための Unity エディタ拡張です。

VRCFT 用の MA プレハブ(名前に `MA_UE_VRCFT` を含むもの)で動かしていた設定を、ネイティブ Face Tracking へ移行・再設定します。

## できること

- **ネイティブ Face Tracking の自動設定**: 顔のメッシュを探し、Unified Expressions のトラッキングキーと「九尾の傍観者」のシェイプキーを自動で割り当てます。目を閉じたときの眉・目細めの補正や、笑顔で頬・目が細まるなどの補助動作も、Parameter Behaviors の式で設定します。
- **FaceEmo の表情とフェイストラッキングの切り替え**: Expression メニューに「フェイストラッキング」トグルを追加し、FaceEmo のジェスチャー表情で遊ぶときと、トラッキングで顔を動かすときを切り替えられます(詳しくは下の「「フェイストラッキング」トグル」)。
- **FaceEmo での表情編集の補助**: ボタン1つで、FaceEmo が顔のメッシュを見つけられる設定(LipSync を Viseme Blend Shape)と、Face Tracking 用の設定を切り替えられます。
- **点検と修正(FT Doctor)**: 顔のメッシュの参照切れ、シェイプの割り当て漏れ、LipSync の戻し忘れなどを点検し、ボタンで直せます。
- **アップロード前の確認(FTBuildCheck)**: Build & Test / アップロードの直前に設定を確認し、壊れていれば知らせます。

## 「フェイストラッキング」トグル

移行ツールを実行すると、アバターの直下に `FT Mode Toggle` オブジェクトが作られ、Modular Avatar で Expression メニューに「フェイストラッキング」トグルが追加されます。

| | トグル オフ(通常) | トグル オン(フェイストラッキング) |
|---|---|---|
| ハンドジェスチャーの表情(FaceEmo) | 動く | 止まる(手の形で表情が変わらない) |
| まばたき | FaceEmo の自動まばたき | トラッキング(目の開閉がそのまま反映) |
| 目線のシェイプ(EyeLook) | 動かさない(目線はボーンだけで追従) | トラッキング |
| 口・眉・頬・舌など | トラッキング中なら動く | トラッキング |

- まばたきを FaceEmo とトラッキングのどちらか一方にだけ任せることで、二重にまばたきしたり、目を閉じた表情のときにまぶたが引っ張られて崩れたりするのを防ぎます。
- FaceEmo で目を閉じた表情を作っても、通常時は目線のシェイプが邪魔をしません。
- トグルの状態は保存されます(パラメータ `FTMode`、同期 Bool 1bit)。ワールドを移動しても、前回の状態のままです。
- トグルを作りたくない場合は、移行ツールの「「フェイストラッキング」トグルを作る」をオフにして実行してください。この場合、まばたき・目線も常にトラッキングで動きます。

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

1. 「アバター」にシーン上のアバターを指定します。
2. 「実行」を押します。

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

アバター1体、または指定したフォルダ内のアバター Prefab をまとめて点検し、壊れているところを直します。

- Face Tracking Meshes の空欄・参照切れ、シーン上でメッシュが「なし」に上書きされていないか
- Blendshapes Set に実在するシェイプが割り当てられているか
- LipSync が Face Tracking 用か

### FTBuildCheck(自動)

Build & Test / アップロードの直前に Face Tracking の設定を確認し、問題があればダイアログを出します。「中止」でビルドを止められます。

## よくある原因

- **顔が動かない / Auto-Fill で顔のメッシュが見つからない**: 別プロジェクトから unitypackage をインポートしたときに、`body_addShapes.fbx` が古い v2.0 で上書きされていることがあります。FBX の Blend Shapes に `JawOpen` があるか確認してください。インポート時は、共通の素材(`Syebun/9b_addFacials` など)のチェックを外すのがおすすめです。

## 安全について

このツールは Unity エディタ内のデータ(シーン・Prefab・アセット)だけを読み書きします。VRChat クライアント、VRChat の Web API、外部ソフトには一切触れません。

## ライセンス

[MIT License](LICENSE)

シェイプキー・アバター本体の利用条件は、それぞれの配布元の利用規約に従ってください。
