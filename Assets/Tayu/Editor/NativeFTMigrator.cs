// NativeFTMigrator.cs
// VRCFT用のMAプレハブ(名前に MA_UE_VRCFT を含むもの)で動いていたフェイストラッキングを、
// VRChat SDK 3.10.6以降のネイティブFace Tracking(VRC Avatar Descriptor)へ移行・再設定する補助ツール。
//
// 実行するたびに、ツールが管理する設定を作り直す(上書きする):
//   ・Blendshapes Set の1つ目(キーの割り当て、強さ、ビセームの割り当て)
//   ・Parameter Behaviors(既定ではすべて消してから作り直す)
//   ・Face Tracking Meshes の空欄(参照が外れている欄は消さずに警告する)
//
// 顔のメッシュは、Face Tracking Meshes → Viseme Skinned Mesh → まぶたのメッシュ → 旧VRCFTプレハブが動かしていたメッシュ
// → トラッキングキーと同名のシェイプを多く持つメッシュ → アバター直下の「Body」の順に探し、見つけたら Viseme Skinned Mesh にも入れる。
// 「FaceEmo編集用に切り替える」ボタンで LipSync を一時的に Viseme Blend Shape にでき、FaceEmoが顔のメッシュを見つけられるようになる。
// 旧プレハブが見つかった場合だけアバターを複製し、見つからなければ指定したアバターに直接上書きする。
//
// LipSync / Eye Look / Eyelids と Face Tracking の有効化は自動で設定する(目のボーンだけは手動)。
// 生成するアセット(トグルのFX、複製したAnimator)は「生成アセットの保存先」に作る。設定はプロジェクトごとに保存する。
// 「実験機能」は特定のアバター・ギミック向けの機能で、既定ではオフ。
// このツールはUnityエディタ内のデータだけを書き換えます。VRChatクライアントやWeb APIには触れません。

#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase;

namespace Tayu.FTMigration
{
    public class NativeFTMigrator : EditorWindow
    {
        // このツールが追加したParameter Behaviorの目印
        const string Prefix = "FTMig/";
        const string OldPrefabNameHint = "MA_UE_VRCFT";

        // VRChatのビセーム順(sil, PP, FF, TH, DD, kk, CH, SS, nn, RR, aa, E, ih, oh, ou)
        static readonly string[] VisemeShapes =
        {
            "vrc_v_sil", "vrc_v_pp", "vrc_v_ff", "vrc_v_th", "vrc_v_dd", "vrc_v_kk", "vrc_v_ch", "vrc_v_ss",
            "vrc_v_nn", "vrc_v_rr", "vrc_v_aa", "vrc_v_e", "vrc_v_ih", "vrc_v_oh", "vrc_v_ou",
        };

        VRCAvatarDescriptor avatar;
        GameObject oldPrefabOverride;

        bool duplicateIfOld = true;
        bool removeOldPrefab = true;
        bool clearAllBehaviors = true;
        bool pupil = true;
        bool correctives = true;
        bool assists = true;
        bool createToggle = true;
        bool gazeShapesFtOnly = true;
        bool setModes = true;
        int gazeMode = 2; // 0: Bone Rotation, 1: Face Tracking, 2: Both
        static readonly string[] GazeLabels = { "Bone Rotation", "Face Tracking", "Both" };

        // 耳・しっぽへ渡すパラメータ(Forward to Animator)
        const string FtSmile = "FT/Smile";
        const string FtAngry = "FT/Angry";
        const string FtWorry = "FT/Worry";

        // FTモードのトグル
        const string EyelidsSetName = "FTModeOnly";   // FTモードのときだけ動くセット
        const string LegacyEyelidsSetName = "Eyelids"; // 以前の版の名前(見つけたら消す)
        const string ToggleObjectName = "FT Mode Toggle";
        const string ToggleParam = "FTMode";
        const string ToggleAssetName = "FTModeToggle_FX.controller";
        string ToggleAssetPath => StrippedFxFolder + "/" + ToggleAssetName;
        // FaceEmoのパラメータ(FaceEmoが生成したFXに存在することを確認済み。すべてBool)
        static readonly string[] FaceEmoParams = { "CN_EMOTE_SELECT_DISABLE_LEFT", "CN_EMOTE_SELECT_DISABLE_RIGHT", "SYNC_CN_FORCE_BLINK_DISABLE" };
        float squintLimit = 0.52f;
        string shapeOverrides = "";
        // 素体FXのうち、外すレイヤー(「Eye Blink」は条件なしで常にまばたきさせ続けるため)
        bool stripBaseLayers = true;
        bool faceParts = false;    // アニメ調の表情パーツ(にっこり目、頬染め、怒り眉、困り眉、ジト目、ω口)
        bool linkEars = false;     // みみぴこ(耳)をFTモードで表情と連動(オフなら、FTモード中もハンドサインで動く)
        bool linkTail = false;     // しっぽぴこ+をFTモードで表情と連動
        const string LinkedSuffix = "_FT";
        // 連動させるギミックのAnimator名(Merge Animatorに設定されているもの)
        string mimipicoController = "9b3d_Mimipico";
        string shippopicoController = "9b3d_shippopico+";
        bool showExperimental;
        string baseLayersToStrip = "Eye Blink";
        const string DefaultOutputFolder = "Assets/Tayu/NativeFTMigrator/Generated";
        string outputFolder = DefaultOutputFolder;
        string StrippedFxFolder => string.IsNullOrWhiteSpace(outputFolder) ? DefaultOutputFolder : outputFolder.Trim().Replace('\\', '/').TrimEnd('/');
        const string StrippedSuffix = "_NoBlink";

        Vector2 scroll, logScroll;
        readonly List<KeyValuePair<MessageType, string>> log = new List<KeyValuePair<MessageType, string>>();

        [MenuItem("Tools/Tayu/Native Face Tracking Migrator")]
        static void Open()
        {
            GetWindow<NativeFTMigrator>("FT Migrator");
        }

        // ---------------------------------------------------------------- GUI

        // ---------------------------------------------------------------- 設定の保存(プロジェクトごと。Library に保存され、Assets には残らない)

        const string PrefKey = "Tayu.NativeFTMigrator.";
        static string GetS(string k, string d) => EditorUserSettings.GetConfigValue(PrefKey + k) ?? d;
        static void SetS(string k, string v) => EditorUserSettings.SetConfigValue(PrefKey + k, v ?? "");
        static bool GetB(string k, bool d) { var v = EditorUserSettings.GetConfigValue(PrefKey + k); return v == null ? d : v == "1"; }
        static void SetB(string k, bool v) => SetS(k, v ? "1" : "0");
        static int GetI(string k, int d) => int.TryParse(EditorUserSettings.GetConfigValue(PrefKey + k), out var v) ? v : d;
        static float GetF(string k, float d) =>
            float.TryParse(EditorUserSettings.GetConfigValue(PrefKey + k), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : d;

        void OnEnable()
        {
            duplicateIfOld = GetB("duplicateIfOld", duplicateIfOld);
            removeOldPrefab = GetB("removeOldPrefab", removeOldPrefab);
            clearAllBehaviors = GetB("clearAllBehaviors", clearAllBehaviors);
            pupil = GetB("pupil", pupil);
            correctives = GetB("correctives", correctives);
            assists = GetB("assists", assists);
            createToggle = GetB("createToggle", createToggle);
            gazeShapesFtOnly = GetB("gazeShapesFtOnly", gazeShapesFtOnly);
            setModes = GetB("setModes", setModes);
            gazeMode = Mathf.Clamp(GetI("gazeMode", gazeMode), 0, GazeLabels.Length - 1);
            squintLimit = Mathf.Clamp(GetF("squintLimit", squintLimit), 0.1f, 1f);
            shapeOverrides = GetS("shapeOverrides", shapeOverrides);
            stripBaseLayers = GetB("stripBaseLayers", stripBaseLayers);
            baseLayersToStrip = GetS("baseLayersToStrip", baseLayersToStrip);
            outputFolder = GetS("outputFolder", outputFolder);
            faceParts = GetB("faceParts", faceParts);
            linkEars = GetB("linkEars", linkEars);
            linkTail = GetB("linkTail", linkTail);
            mimipicoController = GetS("mimipicoController", mimipicoController);
            shippopicoController = GetS("shippopicoController", shippopicoController);
            showExperimental = GetB("showExperimental", showExperimental);
        }

        void SaveSettings()
        {
            SetB("duplicateIfOld", duplicateIfOld);
            SetB("removeOldPrefab", removeOldPrefab);
            SetB("clearAllBehaviors", clearAllBehaviors);
            SetB("pupil", pupil);
            SetB("correctives", correctives);
            SetB("assists", assists);
            SetB("createToggle", createToggle);
            SetB("gazeShapesFtOnly", gazeShapesFtOnly);
            SetB("setModes", setModes);
            SetS("gazeMode", gazeMode.ToString(CultureInfo.InvariantCulture));
            SetS("squintLimit", squintLimit.ToString(CultureInfo.InvariantCulture));
            SetS("shapeOverrides", shapeOverrides);
            SetB("stripBaseLayers", stripBaseLayers);
            SetS("baseLayersToStrip", baseLayersToStrip);
            SetS("outputFolder", outputFolder);
            SetB("faceParts", faceParts);
            SetB("linkEars", linkEars);
            SetB("linkTail", linkTail);
            SetS("mimipicoController", mimipicoController);
            SetS("shippopicoController", shippopicoController);
            SetB("showExperimental", showExperimental);
        }

        void OnGUI()
        {
            EditorGUI.BeginChangeCheck();
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.LabelField("ネイティブFace Tracking 移行・再設定ツール", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "LipSync / Eye Look / Eyelids と Face Tracking の有効化は、下の「自動設定する」がオンなら実行時に自動で行います(目のボーンだけは手動)。\n" +
                "実行するたびに、キーの割り当て・強さ・ビセーム・Parameter Behaviors を作り直します(手で変えた値も上書きされます)。\n" +
                "調整したい値は、下の設定に書いておけば毎回反映されます。",
                MessageType.Info);

            avatar = (VRCAvatarDescriptor)EditorGUILayout.ObjectField("アバター", avatar, typeof(VRCAvatarDescriptor), true);
            if (avatar != null && IsSceneInstance(avatar))
                EditorGUILayout.HelpBox(
                    "シーン上のPrefab(Variant)が指定されています。ここで変えた内容はシーンの上書きになり、Prefabには保存されません。\n" +
                    "大元や全Variantに反映したい場合は、Prefabをダブルクリックして Prefab Mode で開き、その中のアバターを指定してください。",
                    MessageType.Warning);
            oldPrefabOverride = (GameObject)EditorGUILayout.ObjectField(
                new GUIContent("旧プレハブ(空欄で自動検出)", "VRCFT用のMAプレハブ(名前に MA_UE_VRCFT を含むもの)。空欄ならアバター内から自動で探します。"),
                oldPrefabOverride, typeof(GameObject), true);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("処理", EditorStyles.boldLabel);
            int mode = EditorGUILayout.Popup(
                new GUIContent("適用先", "「このアバターに直接上書き」はコピーを作らず、指定したアバターそのものを書き換えます(Undo可)。"),
                duplicateIfOld ? 0 : 1,
                new[] { "複製を作って適用(旧プレハブがある場合のみ)", "このアバターに直接上書き(コピーしない)" });
            duplicateIfOld = mode == 0;
            if (!duplicateIfOld)
                EditorGUILayout.HelpBox("指定したアバターを直接書き換えます。旧プレハブも、このアバターから外します。念のため、実行前にシーンを保存しておいてください。", MessageType.Warning);
            removeOldPrefab = EditorGUILayout.ToggleLeft("旧プレハブを外す", removeOldPrefab);
            clearAllBehaviors = EditorGUILayout.ToggleLeft("Parameter Behaviors をすべて消してから作り直す(オフならツールが作った分だけ)", clearAllBehaviors);
            pupil = EditorGUILayout.ToggleLeft("瞳孔(EyeDilation / EyeConstrict)を割り当てる(必要ならそのメッシュを登録)", pupil);
            correctives = EditorGUILayout.ToggleLeft("補正シェイプ(目閉じ×眉、目閉じ×目細め)を式で動かす", correctives);
            assists = EditorGUILayout.ToggleLeft("旧プレハブの補助動作(笑顔で頬・目を細める、目を見開くと眉が上がる)", assists);
            stripBaseLayers = EditorGUILayout.ToggleLeft(
                new GUIContent("素体FXのまばたきレイヤーを外す(FXを複製して差し替え。元のアセットは変更しない)",
                    "素体の「Eye Blink」レイヤーは条件なしで常にまばたきさせ続けるため、FTモードでもまばたきが残ります。まばたきはFaceEmoが担当します。オフにすると元のFXに戻します。"),
                stripBaseLayers);
            using (new EditorGUI.DisabledScope(!stripBaseLayers))
            {
                EditorGUI.indentLevel++;
                baseLayersToStrip = EditorGUILayout.TextField("外すレイヤー名(カンマ区切り)", baseLayersToStrip);
                EditorGUI.indentLevel--;
            }
            setModes = EditorGUILayout.ToggleLeft("LipSync / Eye Look / Eyelids もFace Tracking向けに自動設定する", setModes);
            using (new EditorGUI.DisabledScope(!setModes))
            {
                EditorGUI.indentLevel++;
                gazeMode = EditorGUILayout.Popup("Eye Gaze Mode", gazeMode, GazeLabels);
                EditorGUI.indentLevel--;
            }
            createToggle = EditorGUILayout.ToggleLeft(
                new GUIContent("「フェイストラッキング」トグルを作る(FaceEmoのジェスチャー・まばたきとVRChatのまばたきを切り替え)",
                    "オフ: FaceEmoのジェスチャーとまばたき有効、VRChatの自動まばたきは停止\nオン: FaceEmoのジェスチャーとまばたき停止、トラッキング(とVRChatの自動まばたき)でまばたき"),
                createToggle);
            using (new EditorGUI.DisabledScope(!createToggle))
            {
                EditorGUI.indentLevel++;
                gazeShapesFtOnly = EditorGUILayout.ToggleLeft(
                    new GUIContent("目線のシェイプ(EyeLook)もFTモードのときだけ動かす(通常時はボーンだけで目線追従)",
                        "目を閉じたFaceEmoの表情で、自動の目線がまぶたを引っ張って崩れるのを防ぎます"),
                    gazeShapesFtOnly);
                EditorGUI.indentLevel--;
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("調整", EditorStyles.boldLabel);
            squintLimit = EditorGUILayout.Slider(
                new GUIContent("目細めの上限(EyeSquint)", "目を最大まで細めたときのシェイプの強さ。補助動作と補正シェイプにも同じ割合をかけます。"),
                squintLimit, 0.1f, 1f);
            EditorGUILayout.LabelField("シェイプの割り当ての上書き(1行に1つ、キー名=シェイプ名)");
            shapeOverrides = EditorGUILayout.TextArea(shapeOverrides, GUILayout.MinHeight(48));
            EditorGUILayout.HelpBox("例: TongueOut=mouth_tongue_1 。シェイプ名を空にすると(TongueRoll= など)そのキーは割り当てません。", MessageType.None);

            using (new EditorGUILayout.HorizontalScope())
            {
                outputFolder = EditorGUILayout.TextField(
                    new GUIContent("生成アセットの保存先", "トグルのFXや、複製したAnimatorを作るフォルダ(Assets 以下)"), outputFolder);
                if (GUILayout.Button("選択", GUILayout.Width(50)))
                {
                    string abs = EditorUtility.OpenFolderPanel("生成アセットの保存先", Application.dataPath, "");
                    string root = Application.dataPath.Substring(0, Application.dataPath.Length - "Assets".Length);
                    if (!string.IsNullOrEmpty(abs))
                    {
                        abs = abs.Replace('\\', '/');
                        if (abs.StartsWith(root + "Assets")) outputFolder = abs.Substring(root.Length);
                        else EditorUtility.DisplayDialog("FT Migrator", "プロジェクトの Assets 以下のフォルダを選んでください。", "OK");
                    }
                    GUI.FocusControl(null);
                }
            }
            if (!StrippedFxFolder.StartsWith("Assets/") && StrippedFxFolder != "Assets")
                EditorGUILayout.HelpBox("保存先は Assets/ から始まるパスにしてください。", MessageType.Error);

            EditorGUILayout.Space();
            showExperimental = EditorGUILayout.Foldout(showExperimental, "実験機能(特定のアバター・ギミック向け。既定ではオフ)", true);
            if (showExperimental)
            {
                EditorGUI.indentLevel++;
                EditorGUILayout.HelpBox("ここの機能は作者のアバター(九尾)向けに作ったものです。対応するシェイプやAnimatorがないアバターでは何もしません。", MessageType.None);
                faceParts = EditorGUILayout.ToggleLeft(
                    new GUIContent("表情パーツをトラッキングで動かす(にっこり目・頬染め・怒り眉・困り眉・ジト目・ω口)",
                        "対応するシェイプを持つアバター向け。シェイプがなければその項目は作りません。"),
                    faceParts);
                using (new EditorGUI.DisabledScope(!createToggle))
                {
                    linkTail = EditorGUILayout.ToggleLeft(
                        new GUIContent("しっぽぴこ+をFTモードで表情と連動(Animatorを複製して差し替え。元のアセットは変更しない)",
                            "FTモード中: 笑顔→喜び、怒り→怒り、無表情→メニューで選んだ動き。通常時は今までどおりメニューで動きます。トグルが必要です。"),
                        linkTail);
                    using (new EditorGUI.DisabledScope(!linkTail))
                        shippopicoController = EditorGUILayout.TextField("　しっぽのAnimator名", shippopicoController);
                    linkEars = EditorGUILayout.ToggleLeft(
                        new GUIContent("みみぴこをFTモードで表情と連動(オフならFTモード中もハンドサインで動く)",
                            "FTモード中: 笑顔→喜び、怒り→怒り、困り顔→困惑。オンにするとFTモード中はハンドサインで耳が動かなくなります。"),
                        linkEars);
                    using (new EditorGUI.DisabledScope(!linkEars))
                        mimipicoController = EditorGUILayout.TextField("　耳のAnimator名", mimipicoController);
                }
                EditorGUI.indentLevel--;
            }

            EditorGUILayout.Space();
            using (new EditorGUI.DisabledScope(avatar == null))
            {
                if (GUILayout.Button("実行", GUILayout.Height(32)))
                {
                    log.Clear();
                    try { Run(); }
                    catch (Exception ex)
                    {
                        Add(MessageType.Error, "エラーで中断しました: " + ex.Message);
                        Debug.LogException(ex);
                    }
                }
            }

            DrawFaceEmoSwitch();

            EditorGUILayout.Space();
            foreach (var kv in log) EditorGUILayout.HelpBox(kv.Value, kv.Key);
            EditorGUILayout.EndScrollView();
            if (EditorGUI.EndChangeCheck()) SaveSettings();
        }

        void Add(MessageType t, string msg)
        {
            log.Add(new KeyValuePair<MessageType, string>(t, msg));
            if (t == MessageType.Error) Debug.LogError("[FT Migrator] " + msg);
            else if (t == MessageType.Warning) Debug.LogWarning("[FT Migrator] " + msg);
            else Debug.Log("[FT Migrator] " + msg);
        }

        // ---------------------------------------------------------------- 本体

        void Run()
        {
            var so0 = new SerializedObject(avatar);
            if (so0.FindProperty("faceTrackingBlendshapesSetList") == null)
            {
                Add(MessageType.Error, "Descriptorに Face Tracking の項目が見つかりません。Avatars SDK 3.10.6以降が入っているか確認してください。");
                return;
            }
            var keyNames = GetTrackingKeyNames(avatar);
            if (keyNames == null)
            {
                Add(MessageType.Error, "トラッキングキーの一覧を取得できませんでした。");
                return;
            }

            var overrides = ParseOverrides(shapeOverrides, keyNames);
            if (overrides == null) return;
            if (!StrippedFxFolder.StartsWith("Assets/") && StrippedFxFolder != "Assets")
            {
                Add(MessageType.Error, "「生成アセットの保存先」は Assets/ から始まるパスにしてください。");
                return;
            }

            // 1. 旧プレハブがあれば複製
            var target = avatar;
            GameObject oldRoot = FindOldPrefab(avatar, avatar);
            if (oldRoot != null && duplicateIfOld)
            {
                Selection.activeGameObject = avatar.gameObject;
                Unsupported.DuplicateGameObjectsUsingPasteboard();
                var dup = Selection.activeGameObject;
                if (dup == null || dup == avatar.gameObject)
                {
                    Add(MessageType.Error, "アバターの複製に失敗しました。");
                    return;
                }
                dup.name = avatar.gameObject.name + " (NativeFT)";
                target = dup.GetComponent<VRCAvatarDescriptor>();
                oldRoot = FindOldPrefab(avatar, target);
                Add(MessageType.Info, $"アバターを複製しました: {dup.name}(元のアバターは変更していません)");
            }
            else
            {
                Add(MessageType.Info, oldRoot == null
                    ? $"旧プレハブがないため、{avatar.name} に直接上書きします"
                    : $"コピーを作らず、{avatar.name} に直接上書きします");
            }

            var oldShapes = new HashSet<string>();
            if (oldRoot != null)
            {
                oldShapes = CollectAnimatedShapes(oldRoot);
                Add(MessageType.Info, $"旧プレハブを検出: {oldRoot.name}(動かしていたシェイプ {oldShapes.Count} 個)");
            }

            // 2. 基本設定とメッシュ
            var so = new SerializedObject(target);
            SetBool(so, "enableFaceTracking", true);
            SetBool(so, "useAllTrackingKeys", true);
            if (setModes) ApplyModes(so, target);

            var meshesProp = so.FindProperty("faceTrackingMeshes");
            CleanEmptyMeshSlots(meshesProp);
            var faceMesh = FindFaceMesh(target, so, meshesProp, oldRoot, keyNames, true);
            if (faceMesh != null)
            {
                EnsureMeshRegistered(meshesProp, faceMesh);
                SetVisemeMeshIfEmpty(so, faceMesh);
            }
            if (pupil) RegisterMeshesHaving(target, meshesProp, new[] { "EyeDilation", "EyeConstrict" });
            var shapes = CollectShapes(meshesProp);
            if (shapes.Count == 0)
            {
                Add(MessageType.Error, "Face Tracking Meshes に顔のメッシュがありません。Face Tracking Meshes に顔のメッシュを入れてから実行してください。");
                return;
            }
            foreach (var kv in overrides)
                if (kv.Value.Length > 0 && !shapes.Contains(kv.Value))
                    Add(MessageType.Warning, $"上書き設定のシェイプ {kv.Value} がメッシュにありません({kv.Key})");

            // 3. Blendshapes Set の1つ目を作り直す
            var sets = so.FindProperty("faceTrackingBlendshapesSetList");
            if (sets.arraySize == 0)
            {
                sets.arraySize = 1;
                ResetChildren(sets.GetArrayElementAtIndex(0));
                SetString(sets.GetArrayElementAtIndex(0), "setName", "unnamed1");
                Add(MessageType.Info, "Blendshapes Set を新しく作りました");
            }
            var set = sets.GetArrayElementAtIndex(0);
            var setWeight = set.FindPropertyRelative("setWeight");
            if (setWeight != null) setWeight.floatValue = 1f;

            var slotNames = set.FindPropertyRelative("faceTrackingBlendshapeNames");
            var slotMults = set.FindPropertyRelative("faceTrackingBlendshapeMultipliers");
            slotNames.arraySize = keyNames.Length;
            slotMults.arraySize = keyNames.Length;

            int mapped = 0;
            var empty = new List<string>();
            for (int i = 0; i < keyNames.Length; i++)
            {
                string key = keyNames[i] ?? "";
                string shape = "";
                if (overrides.TryGetValue(key, out var ov)) shape = ov;
                else if (key.Length > 0)
                {
                    bool isPupil = key.StartsWith("EyeDilation") || key.StartsWith("EyeConstrict");
                    if (!isPupil || pupil)
                    {
                        shape = Candidates(key).FirstOrDefault(c => shapes.Contains(c)) ?? "";
                        if (shape.Length == 0) shape = LooseMatch(key, shapes); // 大文字小文字・区切り文字違いも拾う
                    }
                }
                slotNames.GetArrayElementAtIndex(i).stringValue = shape;
                slotMults.GetArrayElementAtIndex(i).floatValue = key.StartsWith("EyeSquint") ? squintLimit : 1f;
                if (shape.Length > 0) mapped++; else if (key.Length > 0) empty.Add(key);
            }
            Add(MessageType.Info, $"キーの割り当てを作り直しました: {mapped} / {keyNames.Length} 個(EyeSquint の強さ {squintLimit:0.00})");
            foreach (var kv in overrides)
                Add(MessageType.Info, $"上書き: {kv.Key} → {(kv.Value.Length > 0 ? kv.Value : "(割り当てなし)")}");
            if (empty.Count > 0)
                Add(MessageType.Info, "シェイプがなく空欄のキー: " + string.Join(", ", empty));

            // ビセーム
            var visNames = set.FindPropertyRelative("visemeBlendshapeNames");
            var visMults = set.FindPropertyRelative("visemeBlendshapeMultipliers");
            if (visNames != null && visMults != null)
            {
                visNames.arraySize = VisemeShapes.Length;
                visMults.arraySize = VisemeShapes.Length;
                int vm = 0;
                for (int i = 0; i < VisemeShapes.Length; i++)
                {
                    string v = shapes.Contains(VisemeShapes[i]) ? VisemeShapes[i] : "";
                    visNames.GetArrayElementAtIndex(i).stringValue = v;
                    visMults.GetArrayElementAtIndex(i).floatValue = 1f;
                    if (v.Length > 0) vm++;
                }
                if (vm == VisemeShapes.Length) Add(MessageType.Info, "ビセームを割り当てました(15 / 15)");
                else Add(MessageType.Warning, $"ビセームのシェイプが {vm} / 15 個しか見つかりません。Auto-Fill でビセームを確認してください。");
            }

            // まばたき(EyeClosed)を別セットに分ける
            SetupEyelidsSet(sets, set, keyNames);
            if (createToggle)
                Add(MessageType.Warning,
                    "1つ目のセットの EyeClosed" + (gazeShapesFtOnly ? " / EyeLook" : "") + " の欄は、FTモード切り替えのために意図的に空欄です(FTModeOnly セットに移しています)。\n" +
                    "1つ目のセットで Auto-Fill を押すとここが埋まり、通常時もまばたき・目線がトラッキングで動いてしまいます。Auto-Fill は押さず、このツールを再実行してください。");

            // 4. Parameter Behaviors を作り直す
            var behs = so.FindProperty("faceTrackingParameterBehaviors");
            int removed = 0;
            for (int i = behs.arraySize - 1; i >= 0; i--)
            {
                var o = behs.GetArrayElementAtIndex(i).FindPropertyRelative("outputParameterName");
                if (clearAllBehaviors || (o != null && (o.stringValue.StartsWith(Prefix) ||
                    o.stringValue == FtSmile || o.stringValue == FtAngry || o.stringValue == FtWorry)))
                {
                    behs.DeleteArrayElementAtIndex(i);
                    removed++;
                }
            }
            if (removed > 0) Add(MessageType.Info, $"既存のParameter Behaviorsを {removed} 個削除しました");

            var keySet = new HashSet<string>(keyNames.Where(n => !string.IsNullOrEmpty(n)));
            int added = 0, skipped = 0;
            foreach (var r in BuildRules())
            {
                if (!r.Forward && !shapes.Contains(r.Shape)) { skipped++; continue; }
                var missing = IdentifiersIn(r.Expr).Where(id => !keySet.Contains(id)).ToList();
                if (missing.Count > 0)
                {
                    Add(MessageType.Warning, $"スキップ: {r.Shape} の式に未知のキー({string.Join(", ", missing)})");
                    continue;
                }
                if (AddBehavior(behs, r))
                {
                    added++;
                    Add(MessageType.Info, $"{r.Label}: {(r.Forward ? "Animator " + r.Output : r.Shape)} = {r.Expr}");
                }
                else
                {
                    Add(MessageType.Warning, $"追加できませんでした: {r.Shape}(Target Modeの種類を判別できません)");
                }
            }
            Add(MessageType.Info, $"Parameter Behaviorsを {added} 個作りました(対象のシェイプがないため省略 {skipped} 個)");

            so.ApplyModifiedProperties();

            // 素体FXのまばたきレイヤー
            StripBaseFxLayers(target);

            // トグル(MAのコンポーネントとFXレイヤー)
            if (createToggle) { if (!BuildToggle(target)) return; }
            else RemoveToggle(target);

            // みみぴこ・しっぽぴこ+の連動
            LinkEarsTail(target, linkEars && createToggle, linkTail && createToggle);

            // 5. 網羅チェック
            if (oldShapes.Count > 0)
            {
                var covered = CoveredShapes(new SerializedObject(target));
                var existing = new HashSet<string>();
                foreach (var smr in target.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    if (smr.sharedMesh != null)
                        for (int b = 0; b < smr.sharedMesh.blendShapeCount; b++) existing.Add(smr.sharedMesh.GetBlendShapeName(b));
                var uncovered = oldShapes.Where(s => existing.Contains(s) && !covered.Contains(s)).OrderBy(s => s).ToList();
                if (uncovered.Count == 0)
                    Add(MessageType.Info, "網羅チェック: 旧プレハブが動かしていたシェイプは、すべて新しい設定でも動きます");
                else
                    Add(MessageType.Warning, "網羅チェック: 次のシェイプは新しい設定では動きません\n" + string.Join(", ", uncovered));
            }

            // 6. 旧プレハブを外す
            if (removeOldPrefab && oldRoot != null)
            {
                string n = oldRoot.name;
                try { Undo.DestroyObjectImmediate(oldRoot); } catch (Exception) { /* 下で確認 */ }
                if (oldRoot == null)
                {
                    Add(MessageType.Info, $"旧プレハブ {n} を削除しました");
                }
                else
                {
                    Undo.RecordObject(oldRoot, "Disable old FT prefab");
                    oldRoot.tag = "EditorOnly";
                    oldRoot.SetActive(false);
                    Add(MessageType.Warning, $"旧プレハブ {n} はPrefabの一部のため削除できませんでした。代わりに EditorOnly タグを付けて非アクティブにしました(アップロード時は除外されます)");
                }
            }

            Selection.activeGameObject = target.gameObject;
            Add(MessageType.Info, "完了しました。Build & Test で確認してください");
        }

        // ---------------------------------------------------------------- LipSync / Eye Look / Eyelids

        // 内部名がSDKの版で変わる可能性があるので、選択肢の名前で探して設定する
        void ApplyModes(SerializedObject so, VRCAvatarDescriptor target)
        {
            // LipSync: 「Viseme Blend Shape Face Tracking」
            var lip = so.FindProperty("lipSync");
            if (SetEnumByName(lip, n => n.Contains("viseme") && n.Contains("facetracking")))
                Add(MessageType.Info, "LipSync → Viseme Blend Shape Face Tracking");
            else
                Add(MessageType.Warning, "LipSync のモードを自動で設定できませんでした。手動で「Viseme Blend Shape Face Tracking」にしてください");

            // Eye Look を有効に
            var eyeLook = so.FindProperty("enableEyeLook");
            if (eyeLook != null) eyeLook.boolValue = true;
            var leftEye = so.FindProperty("customEyeLookSettings.leftEye");
            var rightEye = so.FindProperty("customEyeLookSettings.rightEye");
            if (leftEye != null && rightEye != null &&
                (leftEye.objectReferenceValue == null || rightEye.objectReferenceValue == null))
                Add(MessageType.Warning, "Eye Look の目のボーン(Left / Right Eye Bone)が未設定です。手動で設定してください");

            // Eyelids: 「Face Tracking」
            var eyelid = so.FindProperty("customEyeLookSettings.eyelidType");
            if (SetEnumByName(eyelid, n => n.Contains("facetracking")))
                Add(MessageType.Info, "Eyelid Type → Face Tracking");
            else
                Add(MessageType.Warning, "Eyelid Type を自動で設定できませんでした。手動で「Face Tracking」にしてください");

            // Eye Gaze Mode: 選択肢に Bone Rotation と Both を持つenumを探す
            var gaze = FindEnumProperty(so, names =>
                names.Any(n => n.Contains("both")) && names.Any(n => n.Contains("bone")));
            string want = gazeMode == 0 ? "bone" : gazeMode == 1 ? "facetracking" : "both";
            if (gaze != null && SetEnumByName(gaze, n => n.Contains(want)))
                Add(MessageType.Info, $"Eye Gaze Mode → {GazeLabels[gazeMode]}");
            else
                Add(MessageType.Warning, $"Eye Gaze Mode を自動で設定できませんでした。手動で「{GazeLabels[gazeMode]}」にしてください");
        }

        static bool SetEnumByName(SerializedProperty p, Func<string, bool> match)
        {
            if (p == null || p.propertyType != SerializedPropertyType.Enum) return false;
            var names = p.enumNames;
            for (int i = 0; i < names.Length; i++)
            {
                if (match(names[i].Replace(" ", "").ToLowerInvariant()))
                {
                    p.enumValueIndex = i;
                    return true;
                }
            }
            return false;
        }

        static SerializedProperty FindEnumProperty(SerializedObject so, Func<string[], bool> match)
        {
            var it = so.GetIterator();
            bool enter = true;
            while (it.Next(enter))
            {
                enter = !it.isArray; // 配列の中までは探さない
                if (it.propertyType != SerializedPropertyType.Enum) continue;
                var names = it.enumNames.Select(n => n.Replace(" ", "").ToLowerInvariant()).ToArray();
                if (match(names)) return it.Copy();
            }
            return null;
        }

        // ---------------------------------------------------------------- まばたきのセットとトグル

        // トグルを作る場合: まばたき(EyeClosed)と、必要なら目線のシェイプ(EyeLook)を1つ目のセットから外し、
        //                   「FTModeOnly」セット(初期の重み0)に移す
        // トグルを作らない場合: FTModeOnlyセットを消す(1つ目のセットには上の処理で既に入っている)
        void SetupEyelidsSet(SerializedProperty sets, SerializedProperty mainSet, string[] keyNames)
        {
            // 以前の版で作った「Eyelids」セットは消す
            for (int i = sets.arraySize - 1; i >= 1; i--)
                if (sets.GetArrayElementAtIndex(i).FindPropertyRelative("setName")?.stringValue == LegacyEyelidsSetName)
                {
                    sets.DeleteArrayElementAtIndex(i);
                    Add(MessageType.Info, "以前の版の Eyelids セットを削除しました");
                }

            int eyelidsIdx = -1;
            for (int i = 1; i < sets.arraySize; i++)
                if (sets.GetArrayElementAtIndex(i).FindPropertyRelative("setName")?.stringValue == EyelidsSetName) eyelidsIdx = i;

            if (!createToggle)
            {
                if (eyelidsIdx > 0)
                {
                    sets.DeleteArrayElementAtIndex(eyelidsIdx);
                    Add(MessageType.Info, $"{EyelidsSetName} セットを削除しました(まばたき・目線は1つ目のセットに戻しました)");
                }
                return;
            }

            var mainNames = mainSet.FindPropertyRelative("faceTrackingBlendshapeNames");
            var moved = new Dictionary<int, string>();
            for (int i = 0; i < keyNames.Length; i++)
            {
                string k = keyNames[i] ?? "";
                bool isBlink = k == "EyeClosedLeft" || k == "EyeClosedRight";
                bool isGaze = gazeShapesFtOnly && k.StartsWith("EyeLook");
                if (!isBlink && !isGaze) continue;
                var p = mainNames.GetArrayElementAtIndex(i);
                if (!string.IsNullOrEmpty(p.stringValue)) moved[i] = p.stringValue;
                p.stringValue = "";
            }

            if (eyelidsIdx < 0)
            {
                sets.arraySize++;
                eyelidsIdx = sets.arraySize - 1;
                ResetChildren(sets.GetArrayElementAtIndex(eyelidsIdx));
            }
            var eSet = sets.GetArrayElementAtIndex(eyelidsIdx);
            SetString(eSet, "setName", EyelidsSetName);
            var w = eSet.FindPropertyRelative("setWeight");
            if (w != null) w.floatValue = 0f; // 通常時はVRChatの自動まばたきを止める
            var names = eSet.FindPropertyRelative("faceTrackingBlendshapeNames");
            var mults = eSet.FindPropertyRelative("faceTrackingBlendshapeMultipliers");
            names.arraySize = keyNames.Length;
            mults.arraySize = keyNames.Length;
            for (int i = 0; i < keyNames.Length; i++)
            {
                names.GetArrayElementAtIndex(i).stringValue = moved.TryGetValue(i, out var sh) ? sh : "";
                mults.GetArrayElementAtIndex(i).floatValue = 1f;
            }
            var vn = eSet.FindPropertyRelative("visemeBlendshapeNames");
            var vm = eSet.FindPropertyRelative("visemeBlendshapeMultipliers");
            if (vn != null) { vn.arraySize = VisemeShapes.Length; for (int i = 0; i < vn.arraySize; i++) vn.GetArrayElementAtIndex(i).stringValue = ""; }
            if (vm != null) { vm.arraySize = VisemeShapes.Length; for (int i = 0; i < vm.arraySize; i++) vm.GetArrayElementAtIndex(i).floatValue = 1f; }

            Add(MessageType.Info, $"{(gazeShapesFtOnly ? "まばたきと目線のシェイプ" : "まばたき")}({moved.Count} キー)を {EyelidsSetName} セットに分けました(初期の重み0 = 通常時は止める)\n" +
                                  string.Join(", ", moved.Values.Distinct()));
        }

        // 追加できる型(抽象クラスやジェネリックでないもの)だけを対象に探す。
        // SDKやMAには同じような名前の土台クラスがあるので、それを避ける。
        static Type FindType(Type baseType, Func<Type, bool> match)
        {
            var candidates = TypeCache.GetTypesDerivedFrom(baseType)
                .Where(t => !t.IsAbstract && !t.IsGenericTypeDefinition && !t.IsInterface && match(t))
                .ToList();
            // VRChat SDK3 の型を優先する
            return candidates.FirstOrDefault(t => (t.Namespace ?? "").Contains("SDK3")) ?? candidates.FirstOrDefault();
        }

        void RemoveToggle(VRCAvatarDescriptor target)
        {
            var t = target.transform.Find(ToggleObjectName);
            if (t != null)
            {
                Undo.DestroyObjectImmediate(t.gameObject);
                Add(MessageType.Info, $"{ToggleObjectName} を削除しました");
            }
        }

        bool BuildToggle(VRCAvatarDescriptor target)
        {
            // 必要な型(Modular Avatar と SDK)を名前で探す
            var maMerge = FindType(typeof(MonoBehaviour), t => t.Name == "ModularAvatarMergeAnimator");
            var maParams = FindType(typeof(MonoBehaviour), t => t.Name == "ModularAvatarParameters");
            var maItem = FindType(typeof(MonoBehaviour), t => t.Name == "ModularAvatarMenuItem");
            var maInstaller = FindType(typeof(MonoBehaviour), t => t.Name == "ModularAvatarMenuInstaller");
            var ftSetBehaviour = FindType(typeof(StateMachineBehaviour),
                t => t.Name.IndexOf("FaceTracking", StringComparison.OrdinalIgnoreCase) >= 0 &&
                     t.GetField("blendSets", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) != null);
            if (maMerge == null || maParams == null || maItem == null || maInstaller == null)
            {
                Add(MessageType.Error, "Modular Avatar のコンポーネントが見つかりません。トグルは作れませんでした。");
                return false;
            }
            if (ftSetBehaviour == null)
            {
                Add(MessageType.Error, "SDKの「VRC Animator Face Tracking Blendshapes Set」が見つかりません。トグルは作れませんでした。");
                return false;
            }
            Debug.Log($"[FT Migrator] 使用する型: {maMerge.FullName}, {maParams.FullName}, {maItem.FullName}, {maInstaller.FullName}, {ftSetBehaviour.FullName}");

            // FXレイヤー(毎回作り直す)
            string dir = System.IO.Path.GetDirectoryName(ToggleAssetPath).Replace('\\', '/');
            EnsureFolder(dir);
            if (AssetDatabase.LoadAssetAtPath<AnimatorController>(ToggleAssetPath) != null) AssetDatabase.DeleteAsset(ToggleAssetPath);
            var ctrl = AnimatorController.CreateAnimatorControllerAtPath(ToggleAssetPath);
            ctrl.AddParameter(ToggleParam, AnimatorControllerParameterType.Bool);
            foreach (var p in FaceEmoParams) ctrl.AddParameter(p, AnimatorControllerParameterType.Bool);

            var layers = ctrl.layers;
            layers[0].name = "FT Mode";
            layers[0].defaultWeight = 1f;
            ctrl.layers = layers;
            var sm = ctrl.layers[0].stateMachine;

            var normal = sm.AddState("Normal (FaceEmo)", new Vector3(300, 100, 0));
            var ft = sm.AddState("FaceTracking", new Vector3(300, 200, 0));
            sm.defaultState = normal;
            normal.writeDefaultValues = false;
            ft.writeDefaultValues = false;

            var toFt = normal.AddTransition(ft);
            toFt.hasExitTime = false; toFt.duration = 0f;
            toFt.AddCondition(AnimatorConditionMode.If, 0, ToggleParam);
            var toNormal = ft.AddTransition(normal);
            toNormal.hasExitTime = false; toNormal.duration = 0f;
            toNormal.AddCondition(AnimatorConditionMode.IfNot, 0, ToggleParam);

            AddDriver(normal, 0f); // FaceEmoのジェスチャー・まばたきを有効に
            AddDriver(ft, 1f);     // FaceEmoのジェスチャー(左右)・まばたきを無効に
            if (!AddSetWeight(ftSetBehaviour, normal, 0f) || !AddSetWeight(ftSetBehaviour, ft, 1f))
            {
                Add(MessageType.Error, $"State Behavior({ftSetBehaviour.FullName})をFXレイヤーに追加できませんでした。トグルは作れませんでした。");
                return false;
            }
            EditorUtility.SetDirty(ctrl);
            AssetDatabase.SaveAssets();

            // MAのコンポーネント(毎回作り直す)
            RemoveToggle(target);
            var go = new GameObject(ToggleObjectName);
            Undo.RegisterCreatedObjectUndo(go, "Create FT Mode Toggle");
            go.transform.SetParent(target.transform, false);

            Component Need(Type t)
            {
                var c = go.AddComponent(t);
                if (c == null) throw new Exception($"{t.FullName} をオブジェクトに追加できませんでした");
                return c;
            }
            var merge = new SerializedObject(Need(maMerge));
            SetObj(merge, "animator", ctrl);
            SetInt(merge, "layerType", 5); // FX
            SetInt(merge, "pathMode", 1);  // Absolute(パスは使わない)
            SetBoolProp(merge, "deleteAttachedAnimator", false);
            SetBoolProp(merge, "matchAvatarWriteDefaults", true);
            merge.ApplyModifiedPropertiesWithoutUndo();

            var prm = new SerializedObject(Need(maParams));
            var list = prm.FindProperty("parameters");
            list.arraySize = 1;
            var e = list.GetArrayElementAtIndex(0);
            ResetChildren(e);
            SetString(e, "nameOrPrefix", ToggleParam);
            SetIntRel(e, "syncType", 3); // Bool
            SetBoolRel(e, "localOnly", false);
            SetBoolRel(e, "saved", true);
            prm.ApplyModifiedPropertiesWithoutUndo();

            Need(maInstaller); // 既定のまま(メニューの一番上に追加)

            var item = new SerializedObject(Need(maItem));
            var ctl = item.FindProperty("Control");
            if (ctl != null)
            {
                SetString(ctl, "name", "フェイストラッキング");
                SetIntRel(ctl, "type", 102); // Toggle
                var pn = ctl.FindPropertyRelative("parameter");
                if (pn != null) SetString(pn, "name", ToggleParam);
                var v = ctl.FindPropertyRelative("value");
                if (v != null) v.floatValue = 1f;
            }
            var label = item.FindProperty("label");
            if (label != null) label.stringValue = "フェイストラッキング";
            SetBoolProp(item, "isSynced", true);
            SetBoolProp(item, "isSaved", true);
            item.ApplyModifiedPropertiesWithoutUndo();

            Add(MessageType.Info, $"トグルを作りました: メニュー「フェイストラッキング」(パラメータ {ToggleParam}、同期Bool 1bit)\n" +
                                  $"FXレイヤー: {ToggleAssetPath}");
            return true;
        }

        static void AddDriver(AnimatorState state, float value)
        {
            var d = state.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
            d.localOnly = true;
            d.parameters = new List<VRC_AvatarParameterDriver.Parameter>();
            foreach (var p in FaceEmoParams)
                d.parameters.Add(new VRC_AvatarParameterDriver.Parameter
                {
                    type = VRC_AvatarParameterDriver.ChangeType.Set,
                    name = p,
                    value = value,
                });
        }

        static bool AddSetWeight(Type behaviourType, AnimatorState state, float weight)
        {
            var b = state.AddStateMachineBehaviour(behaviourType);
            if (b == null) return false;
            var so = new SerializedObject(b);
            var arr = so.FindProperty("blendSets");
            arr.arraySize = 1;
            var e = arr.GetArrayElementAtIndex(0);
            SetIntRel(e, "type", 0); // 見本と同じ「Apply Weight」
            SetString(e, "sourceParameter", "");
            SetString(e, "blendshapesSetName", EyelidsSetName);
            SetFloatRel(e, "weight", weight);
            SetBoolRel(e, "convertRange", false);
            SetFloatRel(e, "sourceMin", 0f);
            SetFloatRel(e, "sourceMax", 1f);
            SetFloatRel(e, "destMin", 0f);
            SetFloatRel(e, "destMax", 1f);
            SetFloatRel(e, "lerpSpeed", 20f);
            so.ApplyModifiedPropertiesWithoutUndo();
            return true;
        }

        // ---------------------------------------------------------------- みみぴこ・しっぽぴこ+の連動

        // 各ギミックのMerge Animatorに設定されたAnimatorを複製し、FTモード中は表情で動く遷移を足して差し替える。
        // enable=false のときは、元のAnimatorに戻す。
        void LinkEarsTail(VRCAvatarDescriptor target, bool enableEars, bool enableTail)
        {
            var merges = target.GetComponentsInChildren<MonoBehaviour>(true)
                .Where(m => m != null && m.GetType().Name == "ModularAvatarMergeAnimator").ToList();
            int done = 0;
            foreach (var m in merges)
            {
                var so = new SerializedObject(m);
                var prop = so.FindProperty("animator");
                var current = prop?.objectReferenceValue as AnimatorController;
                if (current == null) continue;

                string curPath = AssetDatabase.GetAssetPath(current);
                bool isCopy = current.name.EndsWith(LinkedSuffix);
                string baseName = isCopy ? current.name.Substring(0, current.name.Length - LinkedSuffix.Length) : current.name;
                bool isEar = baseName == mimipicoController, isTail = baseName == shippopicoController;
                if (!isEar && !isTail) continue;
                bool enable = isEar ? enableEars : enableTail;

                AnimatorController original = current;
                if (isCopy)
                {
                    var found = AssetDatabase.FindAssets(baseName + " t:AnimatorController").Select(AssetDatabase.GUIDToAssetPath)
                        .Where(x => System.IO.Path.GetFileNameWithoutExtension(x) == baseName).ToList();
                    if (found.Count != 1) { Add(MessageType.Warning, $"元のAnimator({baseName})を特定できなかったため、連動の設定は変更しませんでした"); continue; }
                    original = AssetDatabase.LoadAssetAtPath<AnimatorController>(found[0]);
                }

                if (!enable)
                {
                    if (isCopy)
                    {
                        prop.objectReferenceValue = original;
                        so.ApplyModifiedProperties();
                        Add(MessageType.Info, $"{baseName} を元のAnimatorに戻しました" + (isEar ? "(FTモード中もハンドサインで動きます)" : ""));
                    }
                    continue;
                }

                EnsureFolder(StrippedFxFolder);
                string copyPath = $"{StrippedFxFolder}/{baseName}{LinkedSuffix}.controller";
                if (AssetDatabase.LoadAssetAtPath<AnimatorController>(copyPath) != null) AssetDatabase.DeleteAsset(copyPath);
                if (!AssetDatabase.CopyAsset(AssetDatabase.GetAssetPath(original), copyPath))
                {
                    Add(MessageType.Error, $"{baseName} の複製に失敗しました");
                    continue;
                }
                var copy = AssetDatabase.LoadAssetAtPath<AnimatorController>(copyPath);
                string result = isEar ? PatchEars(copy) : PatchTail(copy);
                EditorUtility.SetDirty(copy);
                AssetDatabase.SaveAssets();
                if (result != null) { Add(MessageType.Warning, $"{baseName}: {result}"); continue; }

                prop.objectReferenceValue = copy;
                so.ApplyModifiedProperties();
                done++;
                Add(MessageType.Info, $"{baseName} を表情と連動する複製に差し替えました: {copyPath}(元のアセットは変更していません)");
            }
            if ((enableEars || enableTail) && done == 0)
                Add(MessageType.Info, $"連動させるMerge Animator({(enableEars ? mimipicoController : "")}{(enableEars && enableTail ? " / " : "")}{(enableTail ? shippopicoController : "")})がアバターにないため、連動は追加しませんでした");
        }

        static void EnsureParam(AnimatorController c, string name, AnimatorControllerParameterType type)
        {
            if (!c.parameters.Any(p => p.name == name)) c.AddParameter(name, type);
        }

        static AnimatorState FindStateByMotion(AnimatorStateMachine sm, string motionName) =>
            sm.states.Select(x => x.state).FirstOrDefault(st => st.motion != null && st.motion.name == motionName);

        static AnimatorState FindStateByName(AnimatorStateMachine sm, string stateName) =>
            sm.states.Select(x => x.state).FirstOrDefault(st => st.name == stateName);

        static AnimatorStateTransition AddAny(AnimatorStateMachine sm, AnimatorState dst, params (AnimatorConditionMode mode, float th, string p)[] conds)
        {
            var t = sm.AddAnyStateTransition(dst);
            t.hasExitTime = false;
            t.duration = 0.1f;
            t.canTransitionToSelf = false;
            foreach (var c in conds) t.AddCondition(c.mode, c.th, c.p);
            return t;
        }

        // 既存のAnyState遷移のうち、ジェスチャーやモードで動くもの(OFFへの遷移以外)を「通常モードのときだけ」にする
        static List<AnimatorStateTransition> RestrictToNormal(AnimatorStateMachine sm, string onParam)
        {
            var restricted = new List<AnimatorStateTransition>();
            foreach (var t in sm.anyStateTransitions)
            {
                bool isOff = t.conditions.Any(c => c.parameter == onParam && c.mode == AnimatorConditionMode.IfNot);
                if (isOff) continue;
                t.AddCondition(AnimatorConditionMode.IfNot, 0, ToggleParam);
                restricted.Add(t);
            }
            return restricted;
        }

        // 耳: FTモード中は 怒り→oko1 / 困り→konwaku1 / 笑顔→joy1 / 無表情→idol
        string PatchEars(AnimatorController c)
        {
            const string on = "Mimipico_ON";
            if (c.layers.Length == 0) return "レイヤーがありません";
            var sm = c.layers[0].stateMachine;
            var joy = FindStateByMotion(sm, "9b3d_mimipico_joy1");
            var oko = FindStateByMotion(sm, "9b3d_mimipico_oko1");
            var worry = FindStateByMotion(sm, "9b3d_mimipico_konwaku1");
            var idle = FindStateByName(sm, "idol");
            if (joy == null || oko == null || worry == null || idle == null)
                return "想定した耳のアニメーション(joy1 / oko1 / konwaku1 / idol)が見つからないため、連動は追加しませんでした";

            foreach (var p in new[] { FtSmile, FtAngry, FtWorry }) EnsureParam(c, p, AnimatorControllerParameterType.Float);
            EnsureParam(c, ToggleParam, AnimatorControllerParameterType.Bool);
            RestrictToNormal(sm, on);

            var If = AnimatorConditionMode.If;
            var Gt = AnimatorConditionMode.Greater;
            var Lt = AnimatorConditionMode.Less;
            // 優先順: 怒り > 困り > 笑顔。入るのは0.5超、無表情に戻るのは全部0.35未満(ちらつき防止)
            AddAny(sm, oko, (If, 0, ToggleParam), (If, 0, on), (Gt, 0.5f, FtAngry));
            AddAny(sm, worry, (If, 0, ToggleParam), (If, 0, on), (Gt, 0.5f, FtWorry));
            AddAny(sm, joy, (If, 0, ToggleParam), (If, 0, on), (Gt, 0.5f, FtSmile));
            AddAny(sm, idle, (If, 0, ToggleParam), (If, 0, on), (Lt, 0.35f, FtAngry), (Lt, 0.35f, FtWorry), (Lt, 0.35f, FtSmile));
            return null;
        }

        // しっぽ: FTモード中は 怒り→oko / 笑顔→joy / 無表情→メニューで選んだモード
        string PatchTail(AnimatorController c)
        {
            const string on = "9b3d_Shippopico_ON";
            if (c.layers.Length == 0) return "レイヤーがありません";
            var sm = c.layers[0].stateMachine;
            var joy = FindStateByName(sm, "joy");
            var oko = FindStateByName(sm, "oko");
            if (joy == null || oko == null)
                return "想定したしっぽのアニメーション(joy / oko)が見つからないため、連動は追加しませんでした";

            foreach (var p in new[] { FtSmile, FtAngry }) EnsureParam(c, p, AnimatorControllerParameterType.Float);
            EnsureParam(c, ToggleParam, AnimatorControllerParameterType.Bool);

            // 元のモード遷移(メニュー)を、通常モード用と「FTモードで無表情のとき」用に分ける
            var originals = RestrictToNormal(sm, on);
            var If = AnimatorConditionMode.If;
            var Gt = AnimatorConditionMode.Greater;
            var Lt = AnimatorConditionMode.Less;
            AddAny(sm, oko, (If, 0, ToggleParam), (If, 0, on), (Gt, 0.5f, FtAngry));
            AddAny(sm, joy, (If, 0, ToggleParam), (If, 0, on), (Gt, 0.5f, FtSmile));
            foreach (var t in originals)
            {
                if (t.destinationState == null) continue;
                var conds = t.conditions.Where(x => x.parameter != ToggleParam)
                    .Select(x => (x.mode, x.threshold, x.parameter)).ToList();
                conds.Add((If, 0, ToggleParam));
                conds.Add((Lt, 0.35f, FtAngry));
                conds.Add((Lt, 0.35f, FtSmile));
                var nt = AddAny(sm, t.destinationState, conds.ToArray());
                nt.duration = t.duration;
            }
            return null;
        }

        // ---------------------------------------------------------------- 素体FXのレイヤーを外す

        // DescriptorのFXを複製し、指定レイヤーを外した複製に差し替える(元のアセットは変更しない)。
        // オフにした場合は、元のFXに戻す。
        void StripBaseFxLayers(VRCAvatarDescriptor target)
        {
            var so = new SerializedObject(target);
            var layers = so.FindProperty("baseAnimationLayers");
            SerializedProperty fx = null;
            for (int i = 0; layers != null && i < layers.arraySize; i++)
            {
                var e = layers.GetArrayElementAtIndex(i);
                var type = e.FindPropertyRelative("type");
                if (type != null && type.intValue == 5) fx = e; // FX
            }
            var ctrlProp = fx?.FindPropertyRelative("animatorController");
            var current = ctrlProp?.objectReferenceValue as AnimatorController;
            if (current == null)
            {
                if (stripBaseLayers) Add(MessageType.Info, "DescriptorのFXに Animator Controller が設定されていないため、素体のレイヤーの処理は省略しました");
                return;
            }

            string currentPath = AssetDatabase.GetAssetPath(current);
            bool isOurCopy = System.IO.Path.GetFileNameWithoutExtension(currentPath).EndsWith(StrippedSuffix);

            // 元のFXを特定する(このツールの複製なら、名前から元を探す)
            AnimatorController original = current;
            if (isOurCopy)
            {
                string origName = System.IO.Path.GetFileNameWithoutExtension(currentPath);
                origName = origName.Substring(0, origName.Length - StrippedSuffix.Length);
                var found = AssetDatabase.FindAssets(origName + " t:AnimatorController")
                    .Select(AssetDatabase.GUIDToAssetPath)
                    .Where(pth => System.IO.Path.GetFileNameWithoutExtension(pth) == origName)
                    .ToList();
                if (found.Count != 1)
                {
                    Add(MessageType.Warning, $"元のFX({origName})を特定できなかったため、素体のレイヤーの処理は変更しませんでした");
                    return;
                }
                original = AssetDatabase.LoadAssetAtPath<AnimatorController>(found[0]);
            }

            if (!stripBaseLayers)
            {
                if (isOurCopy)
                {
                    ctrlProp.objectReferenceValue = original;
                    so.ApplyModifiedProperties();
                    Add(MessageType.Info, $"DescriptorのFXを元の {original.name} に戻しました");
                }
                return;
            }

            var names = new HashSet<string>((baseLayersToStrip ?? "").Split(',').Select(x => x.Trim()).Where(x => x.Length > 0));
            if (names.Count == 0) return;

            // 外すレイヤーが元のFXに1つもなければ、複製しない(このツールの複製を使っていたら元に戻す)
            var present = original.layers.Select(l => l.name).Where(names.Contains).ToList();
            if (present.Count == 0)
            {
                if (isOurCopy)
                {
                    ctrlProp.objectReferenceValue = original;
                    so.ApplyModifiedProperties();
                }
                Add(MessageType.Info, $"素体のFX({original.name})に「{string.Join(", ", names)}」レイヤーがないため、FXはそのまま使います");
                return;
            }

            // 元のFXから毎回複製し直す
            EnsureFolder(StrippedFxFolder);
            string originalPath = AssetDatabase.GetAssetPath(original);
            string copyPath = $"{StrippedFxFolder}/{original.name}{StrippedSuffix}.controller";
            if (AssetDatabase.LoadAssetAtPath<AnimatorController>(copyPath) != null) AssetDatabase.DeleteAsset(copyPath);
            if (!AssetDatabase.CopyAsset(originalPath, copyPath))
            {
                Add(MessageType.Error, $"FXの複製に失敗しました: {originalPath}");
                return;
            }
            var copy = AssetDatabase.LoadAssetAtPath<AnimatorController>(copyPath);
            var removed = new List<string>();
            for (int i = copy.layers.Length - 1; i >= 0; i--)
            {
                if (!names.Contains(copy.layers[i].name)) continue;
                removed.Add(copy.layers[i].name);
                copy.RemoveLayer(i);
            }
            EditorUtility.SetDirty(copy);
            AssetDatabase.SaveAssets();

            var notFound = names.Where(n => !removed.Contains(n)).ToList();
            if (notFound.Count > 0)
                Add(MessageType.Info, "素体のFXにないため外さなかったレイヤー: " + string.Join(", ", notFound));

            ctrlProp.objectReferenceValue = copy;
            var isDefault = fx.FindPropertyRelative("isDefault");
            if (isDefault != null) isDefault.boolValue = false;
            so.ApplyModifiedProperties();
            Add(MessageType.Info, $"素体のFX({original.name})を複製し、レイヤー「{string.Join(", ", removed)}」を外してDescriptorに設定しました\n" +
                                  $"複製: {copyPath}(元のアセットは変更していません)");
        }

        static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            string parent = System.IO.Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, System.IO.Path.GetFileName(path));
        }

        static void SetObj(SerializedObject so, string n, UnityEngine.Object v) { var p = so.FindProperty(n); if (p != null) p.objectReferenceValue = v; }
        static void SetInt(SerializedObject so, string n, int v) { var p = so.FindProperty(n); if (p != null) p.intValue = v; }
        static void SetBoolProp(SerializedObject so, string n, bool v) { var p = so.FindProperty(n); if (p != null) p.boolValue = v; }
        static void SetIntRel(SerializedProperty sp, string n, int v) { var p = sp.FindPropertyRelative(n); if (p != null) p.intValue = v; }
        static void SetBoolRel(SerializedProperty sp, string n, bool v) { var p = sp.FindPropertyRelative(n); if (p != null) p.boolValue = v; }
        static void SetFloatRel(SerializedProperty sp, string n, float v) { var p = sp.FindPropertyRelative(n); if (p != null) p.floatValue = v; }

        // 「キー名=シェイプ名」の行を読む
        Dictionary<string, string> ParseOverrides(string text, string[] keyNames)
        {
            var result = new Dictionary<string, string>();
            var known = new HashSet<string>(keyNames.Where(n => !string.IsNullOrEmpty(n)));
            int lineNo = 0;
            foreach (var raw in (text ?? "").Split('\n'))
            {
                lineNo++;
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0)
                {
                    Add(MessageType.Error, $"割り当ての上書き {lineNo}行目の形式が違います: 「キー名=シェイプ名」で書いてください");
                    return null;
                }
                string key = line.Substring(0, eq).Trim();
                string shape = line.Substring(eq + 1).Trim();
                if (!known.Contains(key))
                {
                    Add(MessageType.Error, $"割り当ての上書き {lineNo}行目: {key} というトラッキングキーはありません");
                    return null;
                }
                result[key] = shape;
            }
            return result;
        }

        // ---------------------------------------------------------------- ルール

        struct Rule
        {
            public string Label;
            public string Shape;
            public string Expr;
            public bool LimitMin; // false: Apply to Blendshape / true: Limit Blendshape (Min)
            public bool Forward;  // true: Forward to Animator(Output のパラメータへ)
            public string Output;
        }

        List<Rule> BuildRules()
        {
            var list = new List<Rule>();
            void A(string label, string shape, string expr) => list.Add(new Rule { Label = label, Shape = shape, Expr = expr });
            void M(string label, string shape, string expr) => list.Add(new Rule { Label = label, Shape = shape, Expr = expr, LimitMin = true });
            void F(string label, string output, string expr) => list.Add(new Rule { Label = label, Shape = "", Expr = expr, Forward = true, Output = output });
            string sq = squintLimit.ToString("0.###", CultureInfo.InvariantCulture);

            if (correctives)
            {
                foreach (var s in new[] { "Left", "Right" })
                {
                    A("補正", $"EyeClosedSquintCorrective{s}", $"min(EyeClosed{s}, EyeSquint{s}) * {sq}");
                    A("補正", $"EyeClosedBrowDownCorrective{s}", $"EyeClosed{s} * max(BrowLowerer{s}, BrowPinch{s})");
                    A("補正", $"EyeClosedBrowOuterUpCorrective{s}", $"EyeClosed{s} * BrowOuterUp{s}");
                }
                A("補正", "EyeClosedBrowInnerUpCorrective",
                  "((EyeClosedLeft + EyeClosedRight) / 2) * max(BrowInnerUpLeft, BrowInnerUpRight)");
            }

            // 共通の部品
            const string smile = "max(MouthCornerPullLeft, MouthCornerPullRight)";
            const string pucker = "max(max(LipPuckerUpperRight, LipPuckerUpperLeft), max(LipPuckerLowerRight, LipPuckerLowerLeft))";
            const string closed = "((EyeClosedLeft + EyeClosedRight) / 2)";
            const string browDown = "max(BrowLowererLeft, BrowLowererRight)";

            if (faceParts)
            {
                // FaceEmoの表情を0で上書きしないよう、すべて「最低でもこの値」(Limit Min)で上乗せする
                foreach (var s in new[] { "Left", "Right" })
                {
                    string side = s == "Left" ? "L" : "R";
                    // にっこり目: 笑顔で、かつ目を細めているとき
                    M("表情パーツ", $"eye_smile_{side}", $"clamp(min(MouthCornerPull{s}, EyeSquint{s}) * 1.5 - 0.3, 0, 1)");
                    // 怒り眉: 眉を強くひそめたとき
                    M("表情パーツ", $"eyebrow_angry_1_{side}", $"clamp((max(BrowLowerer{s}, BrowPinch{s}) - 0.4) / 0.6, 0, 1)");
                    // 困り眉: 眉の内側を上げたとき(笑顔のときは弱める)
                    M("表情パーツ", $"eyebrow_sad_1_{side}", $"clamp((BrowInnerUp{s} - 0.4) / 0.6, 0, 1) * (1 - {smile})");
                }
                // 頬染め: 強く笑う / 頬を膨らませる / キス(唇をすぼめる+目を閉じる)
                M("表情パーツ", "blushs_on",
                  $"max(max(clamp(({smile} - 0.6) / 0.4, 0, 1), max(CheekPuffLeft, CheekPuffRight)), min({pucker}, {closed}))");
                // ジト目: 目を半分閉じて、眉を下げたとき(まばたきの途中では眉が下がっていないので出ない)
                M("表情パーツ", "eye_jitome_1", $"min(clamp(1 - abs({closed} - 0.5) / 0.3, 0, 1), clamp(({browDown} - 0.3) / 0.5, 0, 1))");
                // ω口: 口をすぼめて、口角を上げたとき
                M("表情パーツ", "mouth_ω", $"min({pucker}, {smile})");
            }

            if ((linkEars || linkTail) && createToggle)
            {
                // 耳・しっぽ用にAnimatorへ渡す値(同期パラメータは使わない。各クライアントがトラッキングの値から計算する)
                F("連動", FtSmile, smile);
                F("連動", FtAngry, $"max({browDown}, max(BrowPinchLeft, BrowPinchRight))");
                if (linkEars) F("連動", FtWorry, $"max(BrowInnerUpLeft, BrowInnerUpRight) * (1 - {smile})");
            }

            if (assists)
            {
                // 補助の目細めも上限に合わせる(元は笑顔1.0で目細め0.5)
                string squintAssist = (0.5f * squintLimit).ToString("0.###", CultureInfo.InvariantCulture);
                foreach (var s in new[] { "Left", "Right" })
                {
                    M("補助", $"CheekSquint{s}", $"MouthCornerPull{s} * 0.5");
                    M("補助", $"EyeSquint{s}", $"MouthCornerPull{s} * {squintAssist}");
                    M("補助", $"BrowOuterUp{s}", $"EyeWide{s} * 0.33");
                }
            }
            return list;
        }

        // キー名からシェイプ名の候補を作る(Auto-Fill相当。見本のAuto-Fill結果と同じ割り当てになることを確認済み)
        static IEnumerable<string> Candidates(string key)
        {
            yield return key;
            string side = key.EndsWith("Left") ? "Left" : key.EndsWith("Right") ? "Right" : "";
            string body = side.Length > 0 ? key.Substring(0, key.Length - side.Length) : key;
            if (body == "BrowPinch" || body == "BrowLowerer") yield return "BrowDown" + side;
            if (body == "MouthCornerPull" || body == "MouthCornerSlant") yield return "MouthSmile" + side;
            yield return body; // MouthPressLeft → MouthPress
            foreach (var part in new[] { "Upper", "Lower" })
                if (body.EndsWith(part))
                {
                    string b2 = body.Substring(0, body.Length - part.Length);
                    yield return b2 + side; // MouthUpperRight → MouthRight
                    yield return b2;        // LipFunnelUpperRight → LipFunnel
                }
        }

        // 大文字小文字・「_」「-」「.」・空白の違いを無視して、キーの候補と同じ名前のシェイプを探す
        static string Normalize(string n) => Regex.Replace(n ?? "", @"[\s_\-\.]", "").ToLowerInvariant();
        static string LooseMatch(string key, HashSet<string> shapes)
        {
            var byNorm = new Dictionary<string, string>();
            foreach (var sh in shapes)
            {
                var k = Normalize(sh);
                if (!byNorm.ContainsKey(k)) byNorm[k] = sh;
            }
            foreach (var c in Candidates(key))
                if (byNorm.TryGetValue(Normalize(c), out var hit)) return hit;
            return "";
        }

        static readonly HashSet<string> Functions = new HashSet<string> { "abs", "min", "max", "clamp" };

        static IEnumerable<string> IdentifiersIn(string expr)
        {
            return Regex.Matches(expr, @"[A-Za-z_][A-Za-z0-9_]*")
                .Cast<Match>().Select(m => m.Value)
                .Where(v => !Functions.Contains(v)).Distinct();
        }

        // ---------------------------------------------------------------- 顔のメッシュ

        static int KeyHits(SkinnedMeshRenderer smr, HashSet<string> keys)
        {
            if (smr == null || smr.sharedMesh == null || keys == null) return 0;
            int hits = 0;
            for (int b = 0; b < smr.sharedMesh.blendShapeCount; b++)
                if (keys.Contains(smr.sharedMesh.GetBlendShapeName(b))) hits++;
            return hits;
        }

        static bool Usable(SkinnedMeshRenderer smr, VRCAvatarDescriptor d)
        {
            return smr != null && smr.sharedMesh != null && smr.sharedMesh.blendShapeCount > 0 &&
                   smr.transform.IsChildOf(d.transform);
        }

        // 顔のメッシュを探す。見つかった場所をログに出す
        // 1. Face Tracking Meshes に入っているメッシュ  2. Viseme Skinned Mesh  3. まぶたのメッシュ
        // 4. 旧VRCFTプレハブのアニメーションが動かしていたメッシュ  5. トラッキングキーと同名のシェイプを多く持つメッシュ
        // 6. アバター直下の「Body」(FaceEmoと同じ探し方)
        SkinnedMeshRenderer FindFaceMesh(VRCAvatarDescriptor d, SerializedObject so, SerializedProperty meshes,
            GameObject oldRoot, string[] keyNames, bool log)
        {
            var keys = new HashSet<string>((keyNames ?? new string[0]).Where(n => !string.IsNullOrEmpty(n)));

            if (meshes != null)
            {
                SkinnedMeshRenderer best = null; int bestHits = -1;
                for (int i = 0; i < meshes.arraySize; i++)
                {
                    var smr = meshes.GetArrayElementAtIndex(i).objectReferenceValue as SkinnedMeshRenderer;
                    if (!Usable(smr, d)) continue;
                    int h = KeyHits(smr, keys);
                    if (h > bestHits) { best = smr; bestHits = h; }
                }
                if (best != null) { if (log) Add(MessageType.Info, $"顔のメッシュ: {best.name}(Face Tracking Meshes に登録済み)"); return best; }
            }

            var viseme = so.FindProperty("VisemeSkinnedMesh")?.objectReferenceValue as SkinnedMeshRenderer;
            if (Usable(viseme, d)) { if (log) Add(MessageType.Info, $"顔のメッシュ: {viseme.name}(Viseme Skinned Mesh から)"); return viseme; }

            var lids = so.FindProperty("customEyeLookSettings.eyelidsSkinnedMesh")?.objectReferenceValue as SkinnedMeshRenderer;
            if (Usable(lids, d)) { if (log) Add(MessageType.Info, $"顔のメッシュ: {lids.name}(まぶたのメッシュから)"); return lids; }

            if (oldRoot != null)
            {
                var fromOld = MeshAnimatedByOldPrefab(d, oldRoot);
                if (Usable(fromOld, d)) { if (log) Add(MessageType.Info, $"顔のメッシュ: {fromOld.name}(旧VRCFTプレハブが動かしていたメッシュ)"); return fromOld; }
            }

            {
                SkinnedMeshRenderer best = null; int bestHits = 0;
                foreach (var smr in d.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    int h = KeyHits(smr, keys);
                    if (h > bestHits) { best = smr; bestHits = h; }
                }
                if (best != null && bestHits >= 10)
                {
                    if (log) Add(MessageType.Info, $"顔のメッシュ: {best.name}(トラッキングキーと同名のシェイプが {bestHits} 個)");
                    return best;
                }
            }

            for (int i = 0; i < d.transform.childCount; i++)
            {
                var c = d.transform.GetChild(i);
                if (c.name != "Body") continue;
                var smr = c.GetComponent<SkinnedMeshRenderer>();
                if (Usable(smr, d)) { if (log) Add(MessageType.Info, $"顔のメッシュ: {smr.name}(アバター直下の Body)"); return smr; }
            }

            if (log) Add(MessageType.Warning,
                "顔のメッシュを自動で見つけられませんでした。Face Tracking Meshes か Viseme Skinned Mesh に顔のメッシュを入れてから実行してください。");
            return null;
        }

        // 旧プレハブのアニメーションがブレンドシェイプを動かしていたメッシュのうち、一番多く動かされていたもの
        static SkinnedMeshRenderer MeshAnimatedByOldPrefab(VRCAvatarDescriptor d, GameObject oldRoot)
        {
            var counts = new Dictionary<string, int>();
            var controllers = new HashSet<RuntimeAnimatorController>();
            foreach (var mb in oldRoot.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                var p = new SerializedObject(mb).FindProperty("animator");
                if (p != null && p.propertyType == SerializedPropertyType.ObjectReference &&
                    p.objectReferenceValue is RuntimeAnimatorController rac)
                    controllers.Add(rac);
            }
            foreach (var c in controllers)
                foreach (var clip in c.animationClips.Distinct())
                {
                    if (clip == null) continue;
                    foreach (var b in AnimationUtility.GetCurveBindings(clip))
                    {
                        if (b.type != typeof(SkinnedMeshRenderer) || !b.propertyName.StartsWith("blendShape.")) continue;
                        counts.TryGetValue(b.path, out int n);
                        counts[b.path] = n + 1;
                    }
                }
            foreach (var kv in counts.OrderByDescending(x => x.Value))
            {
                // パスはアバター直下からの相対パス(MAのMerge Animatorの既定)、だめなら旧プレハブからの相対パスとして探す
                var t = d.transform.Find(kv.Key) ?? oldRoot.transform.Find(kv.Key);
                if (t == null)
                {
                    string last = kv.Key.Split('/').Last();
                    t = d.GetComponentsInChildren<Transform>(true).FirstOrDefault(x => x.name == last);
                }
                var smr = t != null ? t.GetComponent<SkinnedMeshRenderer>() : null;
                if (smr != null && smr.sharedMesh != null) return smr;
            }
            return null;
        }

        void EnsureMeshRegistered(SerializedProperty meshes, SkinnedMeshRenderer smr)
        {
            for (int i = 0; i < meshes.arraySize; i++)
                if (meshes.GetArrayElementAtIndex(i).objectReferenceValue == smr) return;
            if (meshes.arraySize >= 16)
            {
                Add(MessageType.Warning, $"Face Tracking Meshes が上限(16)のため {smr.name} を登録できませんでした");
                return;
            }
            meshes.arraySize++;
            meshes.GetArrayElementAtIndex(meshes.arraySize - 1).objectReferenceValue = smr;
            Add(MessageType.Info, $"Face Tracking Meshes に {smr.name} を登録しました");
        }

        // Viseme Skinned Mesh が空(または参照が外れている)なら顔のメッシュを入れる。
        // LipSyncがFace Trackingのときは使われないが、FaceEmoなどのツールが顔を探す手がかりになる
        void SetVisemeMeshIfEmpty(SerializedObject so, SkinnedMeshRenderer smr)
        {
            var p = so.FindProperty("VisemeSkinnedMesh");
            if (p == null) return;
            var cur = p.objectReferenceValue as SkinnedMeshRenderer;
            if (cur == smr) return;
            if (cur != null)
            {
                Add(MessageType.Info, $"Viseme Skinned Mesh には {cur.name} が入っているので、そのままにしました");
                return;
            }
            p.objectReferenceValue = smr;
            Add(MessageType.Info, $"Viseme Skinned Mesh に {smr.name} を入れました");
        }

        // ---------------------------------------------------------------- FaceEmo編集用の切り替え

        static bool IsSceneInstance(VRCAvatarDescriptor d)
        {
            if (d == null || EditorUtility.IsPersistent(d)) return false;
            if (PrefabStageUtility.GetCurrentPrefabStage() != null &&
                PrefabStageUtility.GetPrefabStage(d.gameObject) != null) return false;
            return PrefabUtility.IsPartOfPrefabInstance(d);
        }

        static string LipSyncName(SerializedProperty lip)
        {
            if (lip == null || lip.propertyType != SerializedPropertyType.Enum) return "?";
            var n = lip.enumDisplayNames;
            return lip.enumValueIndex >= 0 && lip.enumValueIndex < n.Length ? n[lip.enumValueIndex] : "?";
        }

        static bool IsFaceTrackingLipSync(SerializedProperty lip)
        {
            if (lip == null || lip.propertyType != SerializedPropertyType.Enum || lip.enumValueIndex < 0) return false;
            var n = lip.enumNames[lip.enumValueIndex].Replace(" ", "").ToLowerInvariant();
            return n.Contains("viseme") && n.Contains("facetracking");
        }

        void DrawFaceEmoSwitch()
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("FaceEmo編集用の切り替え", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "FaceEmoは、LipSyncが「Viseme Blend Shape」のときだけ Viseme Skinned Mesh を顔のメッシュとして使います。\n" +
                "FaceEmoを開く前に「FaceEmo編集用に切り替える」を押し、FaceEmoで編集・適用が終わったら「Face Trackingに戻す」を押してください。\n" +
                "FaceEmo編集用のままアップロードすると、口の動きがFace Trackingになりません。",
                MessageType.None);

            if (avatar == null) return;
            var so = new SerializedObject(avatar);
            var lip = so.FindProperty("lipSync");
            bool ft = IsFaceTrackingLipSync(lip);
            EditorGUILayout.LabelField("いまのLipSync", LipSyncName(lip) + (ft ? "(Face Tracking用)" : ""));
            if (!ft && lip != null)
                EditorGUILayout.HelpBox("Face Tracking用になっていません。FaceEmoの作業が終わったら「Face Trackingに戻す」を押してください。", MessageType.Warning);

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("FaceEmo編集用に切り替える", GUILayout.Height(24)))
                {
                    log.Clear();
                    SwitchLipSync(false);
                }
                if (GUILayout.Button("Face Trackingに戻す", GUILayout.Height(24)))
                {
                    log.Clear();
                    SwitchLipSync(true);
                }
            }
        }

        void SwitchLipSync(bool toFaceTracking)
        {
            if (avatar == null) return;
            var so = new SerializedObject(avatar);
            var lip = so.FindProperty("lipSync");
            if (lip == null || lip.propertyType != SerializedPropertyType.Enum)
            {
                Add(MessageType.Error, "LipSyncの項目が見つかりません。");
                return;
            }

            if (toFaceTracking)
            {
                if (!SetEnumByName(lip, n => n.Contains("viseme") && n.Contains("facetracking")))
                {
                    Add(MessageType.Error, "「Viseme Blend Shape Face Tracking」が見つかりません。Avatars SDK 3.10.6以降か確認してください。");
                    return;
                }
                so.ApplyModifiedProperties();
                Add(MessageType.Info, "LipSync → Viseme Blend Shape Face Tracking(Face Tracking用に戻しました)");
                return;
            }

            // FaceEmo編集用: 顔のメッシュを Viseme Skinned Mesh に入れてから Viseme Blend Shape にする
            var face = FindFaceMesh(avatar, so, so.FindProperty("faceTrackingMeshes"), FindOldPrefab(avatar, avatar), GetTrackingKeyNames(avatar), true);
            if (face == null)
            {
                Add(MessageType.Error, "顔のメッシュが見つからないため、切り替えませんでした。");
                return;
            }
            var vm = so.FindProperty("VisemeSkinnedMesh");
            if (vm != null && vm.objectReferenceValue != face)
            {
                if (vm.objectReferenceValue != null)
                    Add(MessageType.Info, $"Viseme Skinned Mesh を {((SkinnedMeshRenderer)vm.objectReferenceValue).name} から {face.name} に変えました");
                vm.objectReferenceValue = face;
            }
            if (!SetEnumByName(lip, n => n == "visemeblendshape"))
            {
                Add(MessageType.Error, "「Viseme Blend Shape」が見つかりません。");
                return;
            }
            so.ApplyModifiedProperties();
            Add(MessageType.Info, $"LipSync → Viseme Blend Shape(顔のメッシュ: {face.name})。FaceEmoで編集・適用したら「Face Trackingに戻す」を押してください。");
        }

        // ---------------------------------------------------------------- SDKのデータ操作

        // SDKのトラッキングキーから「値(= Blendshapes Setの配列位置)→名前」の表を作る。
        // 方法1: SerializedPropertyで一時的に要素を作り、enumの名前を読む(変更は保存しない)
        // 方法2: リフレクション(親クラスまでさかのぼって探す)
        string[] GetTrackingKeyNames(VRCAvatarDescriptor d)
        {
            var names = KeyNamesFromSerialized(d);
            if (names != null) return names;
            names = KeyNamesFromReflection(d);
            if (names != null) return names;
            LogDiagnostics(d);
            names = KeyNamesBuiltIn(d);
            if (names != null)
                Add(MessageType.Info, "トラッキングキーの一覧は、ツール内蔵の一覧(公式ドキュメントと同じ並び順)を使います。");
            return names;
        }

        static string[] KeyNamesFromSerialized(VRCAvatarDescriptor d)
        {
            var so = new SerializedObject(d); // ApplyModifiedPropertiesしないので、アバターは変わらない
            var behs = so.FindProperty("faceTrackingParameterBehaviors");
            var sets = so.FindProperty("faceTrackingBlendshapesSetList");
            if (behs == null) return null;

            int slotCount = 0;
            if (sets != null && sets.arraySize > 0)
            {
                var n = sets.GetArrayElementAtIndex(0).FindPropertyRelative("faceTrackingBlendshapeNames");
                if (n != null) slotCount = n.arraySize;
            }
            if (slotCount == 0) return null;

            behs.arraySize++;
            var e = behs.GetArrayElementAtIndex(behs.arraySize - 1);
            var keys = e.FindPropertyRelative("inputTrackingKeys");
            if (keys == null) return null;
            keys.arraySize = 1;
            var k = keys.GetArrayElementAtIndex(0);
            if (k.propertyType != SerializedPropertyType.Enum) return null;

            var enumNames = k.enumNames;
            var result = new string[slotCount];
            for (int i = 0; i < slotCount; i++)
            {
                k.intValue = i; // 値で設定し、対応する名前を読む
                int idx = k.enumValueIndex;
                result[i] = (idx >= 0 && idx < enumNames.Length) ? enumNames[idx] : null;
            }
            return result.Count(x => !string.IsNullOrEmpty(x)) > 0 ? result : null;
        }

        // 内蔵の一覧(Unified Expressionsの102キー。見本のPrefabのAuto-Fill結果と並び順が一致することを確認済み)
        static readonly string[] BuiltInKeys = (
            "EyeLookOutRight EyeLookInRight EyeLookUpRight EyeLookDownRight EyeLookOutLeft EyeLookInLeft EyeLookUpLeft EyeLookDownLeft " +
            "EyeClosedRight EyeClosedLeft EyeDilationRight EyeDilationLeft EyeConstrictRight EyeConstrictLeft " +
            "EyeSquintRight EyeSquintLeft EyeWideRight EyeWideLeft " +
            "BrowPinchRight BrowPinchLeft BrowLowererRight BrowLowererLeft BrowInnerUpRight BrowInnerUpLeft BrowOuterUpRight BrowOuterUpLeft " +
            "NasalDilationRight NasalDilationLeft NasalConstrictRight NasalConstrictLeft " +
            "CheekSquintRight CheekSquintLeft CheekPuffRight CheekPuffLeft CheekSuckRight CheekSuckLeft " +
            "JawOpen JawRight JawLeft JawForward JawBackward JawClench JawMandibleRaise MouthClosed " +
            "LipSuckUpperRight LipSuckUpperLeft LipSuckLowerRight LipSuckLowerLeft LipSuckCornerRight LipSuckCornerLeft " +
            "LipFunnelUpperRight LipFunnelUpperLeft LipFunnelLowerRight LipFunnelLowerLeft " +
            "LipPuckerUpperRight LipPuckerUpperLeft LipPuckerLowerRight LipPuckerLowerLeft " +
            "MouthUpperUpRight MouthUpperUpLeft MouthUpperDeepenRight MouthUpperDeepenLeft NoseSneerRight NoseSneerLeft " +
            "MouthLowerDownRight MouthLowerDownLeft MouthUpperRight MouthUpperLeft MouthLowerRight MouthLowerLeft " +
            "MouthCornerPullRight MouthCornerPullLeft MouthCornerSlantRight MouthCornerSlantLeft " +
            "MouthFrownRight MouthFrownLeft MouthStretchRight MouthStretchLeft MouthDimpleRight MouthDimpleLeft " +
            "MouthRaiserUpper MouthRaiserLower MouthPressRight MouthPressLeft MouthTightenerRight MouthTightenerLeft " +
            "TongueOut TongueUp TongueDown TongueRight TongueLeft TongueRoll TongueBendDown TongueCurlUp TongueSquish TongueFlat " +
            "TongueTwistRight TongueTwistLeft SoftPalateClose ThroatSwallow NeckFlexRight NeckFlexLeft").Split(' ');

        static string[] KeyNamesBuiltIn(VRCAvatarDescriptor d)
        {
            var sets = new SerializedObject(d).FindProperty("faceTrackingBlendshapesSetList");
            if (sets == null) return null;
            if (sets.arraySize == 0) return BuiltInKeys;
            var n = sets.GetArrayElementAtIndex(0).FindPropertyRelative("faceTrackingBlendshapeNames");
            if (n == null) return null;
            if (n.arraySize != 0 && n.arraySize != BuiltInKeys.Length) return null; // 配列の長さが違えば使わない
            return BuiltInKeys;
        }

        static FieldInfo FindFieldInHierarchy(Type t, string name)
        {
            const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            for (; t != null; t = t.BaseType)
            {
                var f = t.GetField(name, F);
                if (f != null) return f;
            }
            return null;
        }

        static string[] KeyNamesFromReflection(VRCAvatarDescriptor d)
        {
            var bf = FindFieldInHierarchy(d.GetType(), "faceTrackingParameterBehaviors");
            var behType = ElementType(bf?.FieldType);
            var kf = behType == null ? null : FindFieldInHierarchy(behType, "inputTrackingKeys");
            var keyType = ElementType(kf?.FieldType);
            if (keyType == null || !keyType.IsEnum) return null;

            var pairs = Enum.GetValues(keyType).Cast<object>()
                .Select(v => new { Value = Convert.ToInt32(v), Name = Enum.GetName(keyType, v) })
                .Where(p => p.Value >= 0).ToList();
            if (pairs.Count == 0) return null;
            var names = new string[pairs.Max(p => p.Value) + 1];
            foreach (var p in pairs) names[p.Value] = p.Name;
            return names;
        }

        // 失敗したときに原因を調べるための情報をConsoleに出す
        void LogDiagnostics(VRCAvatarDescriptor d)
        {
            var sb = new System.Text.StringBuilder("[FT Migrator] 診断情報\n");
            for (var t = d.GetType(); t != null; t = t.BaseType)
            {
                foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                    if (f.Name.IndexOf("face", StringComparison.OrdinalIgnoreCase) >= 0)
                        sb.AppendLine($"  {t.Name}.{f.Name} : {f.FieldType.FullName}");
            }
            var so = new SerializedObject(d);
            var behs = so.FindProperty("faceTrackingParameterBehaviors");
            sb.AppendLine("  faceTrackingParameterBehaviors: " + (behs == null ? "なし" : behs.propertyType + " / size " + behs.arraySize));
            if (behs != null)
            {
                behs.arraySize++;
                var e = behs.GetArrayElementAtIndex(behs.arraySize - 1);
                var it = e.Copy();
                var end = e.GetEndProperty();
                while (it.NextVisible(true) && !SerializedProperty.EqualContents(it, end))
                    sb.AppendLine($"    {it.propertyPath} : {it.propertyType} ({it.type})");
            }
            Debug.Log(sb.ToString());

        }

        static Type ElementType(Type t)
        {
            if (t == null) return null;
            if (t.IsArray) return t.GetElementType();
            if (t.IsGenericType) return t.GetGenericArguments()[0];
            return t;
        }

        static void SetBool(SerializedObject so, string name, bool v)
        {
            var p = so.FindProperty(name);
            if (p != null) p.boolValue = v;
        }

        static int CountMapped(SerializedProperty set)
        {
            var names = set.FindPropertyRelative("faceTrackingBlendshapeNames");
            if (names == null) return 0;
            int n = 0;
            for (int i = 0; i < names.arraySize; i++)
                if (!string.IsNullOrEmpty(names.GetArrayElementAtIndex(i).stringValue)) n++;
            return n;
        }

        // 強さの配列が名前の配列より短い場合だけ、1で埋めて揃える
        static void SyncMultipliers(SerializedProperty names, SerializedProperty mults)
        {
            if (mults != null && mults.arraySize < names.arraySize)
            {
                int old = mults.arraySize;
                mults.arraySize = names.arraySize;
                for (int i = old; i < mults.arraySize; i++) mults.GetArrayElementAtIndex(i).floatValue = 1f;
            }
        }

        // 空の欄(何も入っていない)は詰める。参照が外れている欄(Missing)は消さずに警告だけ出す
        // (読み込みの都合などで一時的に外れているだけの場合に、顔の設定ごと消してしまわないため)
        void CleanEmptyMeshSlots(SerializedProperty meshes)
        {
            int missing = 0;
            for (int i = meshes.arraySize - 1; i >= 0; i--)
            {
                var e = meshes.GetArrayElementAtIndex(i);
                if (e.objectReferenceValue != null) continue;
                if (e.objectReferenceInstanceIDValue != 0) { missing++; continue; }
                meshes.DeleteArrayElementAtIndex(i);
            }
            if (missing > 0)
                Add(MessageType.Warning,
                    $"Face Tracking Meshes に参照が外れている欄(Missing)が {missing} 個あります。消さずに残しました。\n" +
                    "メッシュのFBXを Reimport するか、正しいメッシュを入れ直してください。不要な欄なら手で消してください。");
        }

        void RegisterMeshesHaving(VRCAvatarDescriptor d, SerializedProperty meshes, string[] shapeNames)
        {
            var registered = new HashSet<UnityEngine.Object>();
            for (int i = 0; i < meshes.arraySize; i++) registered.Add(meshes.GetArrayElementAtIndex(i).objectReferenceValue);

            foreach (var smr in d.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr.sharedMesh == null || registered.Contains(smr)) continue;
                bool has = shapeNames.Any(s => smr.sharedMesh.GetBlendShapeIndex(s) >= 0);
                if (!has) continue;
                if (meshes.arraySize >= 16)
                {
                    Add(MessageType.Warning, $"Face Tracking Meshes が上限(16)のため {smr.name} を追加できませんでした");
                    continue;
                }
                meshes.arraySize++;
                meshes.GetArrayElementAtIndex(meshes.arraySize - 1).objectReferenceValue = smr;
                registered.Add(smr);
                Add(MessageType.Info, $"Face Tracking Meshes に {smr.name} を追加しました(瞳孔のシェイプがあるため)");
            }
        }

        static HashSet<string> CollectShapes(SerializedProperty meshes)
        {
            var set = new HashSet<string>();
            for (int i = 0; i < meshes.arraySize; i++)
            {
                var smr = meshes.GetArrayElementAtIndex(i).objectReferenceValue as SkinnedMeshRenderer;
                if (smr == null || smr.sharedMesh == null) continue;
                for (int b = 0; b < smr.sharedMesh.blendShapeCount; b++) set.Add(smr.sharedMesh.GetBlendShapeName(b));
            }
            return set;
        }

        // Parameter Behaviorを1つ追加する
        static bool AddBehavior(SerializedProperty behs, Rule r)
        {
            int idx = behs.arraySize;
            behs.arraySize++;
            var e = behs.GetArrayElementAtIndex(idx);
            ResetChildren(e); // 直前の要素の値がコピーされるので初期化する

            var mode = e.FindPropertyRelative("targetMode");
            var combine = e.FindPropertyRelative("combineMode");
            if (mode == null || combine == null) { behs.arraySize--; return false; }

            int modeIdx = r.Forward
                ? FindEnum(mode, n => n.Contains("forward") || n.Contains("animator"), 0)
                : r.LimitMin
                ? FindEnum(mode, n => n.Contains("limit") && n.Contains("min"), 3)
                : FindEnum(mode, n => n.Contains("blendshape") && !n.Contains("limit") && !n.Contains("set") && !n.Contains("weight"), 2);
            int customIdx = FindEnum(combine, n => n.Contains("custom"), 4);
            if (modeIdx < 0 || customIdx < 0) { behs.arraySize--; return false; }
            SetEnum(mode, modeIdx);
            SetEnum(combine, customIdx);

            SetString(e, "outputParameterName", r.Forward ? r.Output : Prefix + r.Shape + (r.LimitMin ? "_Min" : ""));
            SetString(e, "targetBlendshapeName", r.Forward ? "" : r.Shape);
            // 見本のPrefabでは、Custom式はこの欄に保存されていた
            SetString(e, "weightBlendSetName", r.Expr);
            return true;
        }

        // enumの位置を名前で探す。enumとして見えない場合は既定値を使う
        static int FindEnum(SerializedProperty p, Func<string, bool> match, int fallback)
        {
            if (p.propertyType == SerializedPropertyType.Enum)
            {
                var names = p.enumNames;
                for (int i = 0; i < names.Length; i++)
                {
                    string n = names[i].Replace(" ", "").ToLowerInvariant();
                    if (match(n)) return i;
                }
                return -1;
            }
            return fallback;
        }

        static void SetEnum(SerializedProperty p, int idx)
        {
            if (p.propertyType == SerializedPropertyType.Enum) p.enumValueIndex = idx;
            else p.intValue = idx;
        }

        static void SetString(SerializedProperty parent, string name, string v)
        {
            var p = parent.FindPropertyRelative(name);
            if (p != null) p.stringValue = v;
        }

        static void ResetChildren(SerializedProperty e)
        {
            var it = e.Copy();
            var end = e.GetEndProperty();
            bool enter = true;
            while (it.Next(enter) && !SerializedProperty.EqualContents(it, end))
            {
                enter = true;
                if (it.isArray && it.propertyType != SerializedPropertyType.String)
                {
                    it.arraySize = 0;
                    enter = false;
                    continue;
                }
                switch (it.propertyType)
                {
                    case SerializedPropertyType.Integer: it.intValue = 0; break;
                    case SerializedPropertyType.Boolean: it.boolValue = false; break;
                    case SerializedPropertyType.Float: it.floatValue = 0f; break;
                    case SerializedPropertyType.String: it.stringValue = ""; break;
                    case SerializedPropertyType.Enum: it.enumValueIndex = 0; break;
                    case SerializedPropertyType.ObjectReference: it.objectReferenceValue = null; break;
                }
            }
        }

        // 新しい設定で動くシェイプ(Setの割り当て、ビセーム、Behaviorの対象)
        static HashSet<string> CoveredShapes(SerializedObject so)
        {
            var set = new HashSet<string>();
            var sets = so.FindProperty("faceTrackingBlendshapesSetList");
            for (int s = 0; s < sets.arraySize; s++)
            {
                foreach (var field in new[] { "faceTrackingBlendshapeNames", "visemeBlendshapeNames" })
                {
                    var arr = sets.GetArrayElementAtIndex(s).FindPropertyRelative(field);
                    if (arr == null) continue;
                    for (int i = 0; i < arr.arraySize; i++)
                    {
                        string v = arr.GetArrayElementAtIndex(i).stringValue;
                        if (!string.IsNullOrEmpty(v)) set.Add(v);
                    }
                }
            }
            var behs = so.FindProperty("faceTrackingParameterBehaviors");
            for (int i = 0; i < behs.arraySize; i++)
            {
                var t = behs.GetArrayElementAtIndex(i).FindPropertyRelative("targetBlendshapeName");
                if (t != null && !string.IsNullOrEmpty(t.stringValue)) set.Add(t.stringValue);
            }
            return set;
        }

        // ---------------------------------------------------------------- 旧プレハブ

        GameObject FindOldPrefab(VRCAvatarDescriptor source, VRCAvatarDescriptor target)
        {
            if (oldPrefabOverride != null)
            {
                // 複製した場合は、複製側の同じ位置のオブジェクトを使う
                if (oldPrefabOverride.transform.IsChildOf(target.transform)) return oldPrefabOverride;
                string rel = RelativePath(source.transform, oldPrefabOverride.transform);
                if (rel != null)
                {
                    var t = target.transform.Find(rel);
                    if (t != null) return t.gameObject;
                }
                Add(MessageType.Warning, "指定された旧プレハブがアバターの中にありません。自動検出を使います。");
            }

            foreach (Transform t in target.GetComponentsInChildren<Transform>(true))
                if (t.name.StartsWith(OldPrefabNameHint)) return t.gameObject;

            // 名前で見つからない場合: FT/v2/ のパラメータを持つMA Parametersを探す
            foreach (var mb in target.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null || mb.GetType().Name != "ModularAvatarParameters") continue;
                var p = new SerializedObject(mb).FindProperty("parameters");
                if (p == null) continue;
                for (int i = 0; i < p.arraySize; i++)
                {
                    var n = p.GetArrayElementAtIndex(i).FindPropertyRelative("nameOrPrefix");
                    if (n != null && n.stringValue.StartsWith("FT/v2/")) return mb.gameObject;
                }
            }
            return null;
        }

        static string RelativePath(Transform root, Transform t)
        {
            if (!t.IsChildOf(root)) return null;
            var parts = new List<string>();
            while (t != root) { parts.Add(t.name); t = t.parent; }
            parts.Reverse();
            return string.Join("/", parts);
        }

        // 旧プレハブのアニメーターが、値0より大きく動かしていたブレンドシェイプを集める
        static HashSet<string> CollectAnimatedShapes(GameObject oldRoot)
        {
            var result = new HashSet<string>();
            var controllers = new HashSet<RuntimeAnimatorController>();
            foreach (var mb in oldRoot.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                var p = new SerializedObject(mb).FindProperty("animator");
                if (p != null && p.propertyType == SerializedPropertyType.ObjectReference &&
                    p.objectReferenceValue is RuntimeAnimatorController rac)
                    controllers.Add(rac);
            }
            foreach (var c in controllers)
            {
                foreach (var clip in c.animationClips.Distinct())
                {
                    if (clip == null) continue;
                    foreach (var b in AnimationUtility.GetCurveBindings(clip))
                    {
                        if (b.type != typeof(SkinnedMeshRenderer) || !b.propertyName.StartsWith("blendShape.")) continue;
                        var curve = AnimationUtility.GetEditorCurve(clip, b);
                        if (curve == null || !curve.keys.Any(k => k.value > 0.001f)) continue;
                        result.Add(b.propertyName.Substring("blendShape.".Length));
                    }
                }
            }
            return result;
        }
    }
}
#endif
