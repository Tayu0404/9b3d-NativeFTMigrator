// FTDoctor.cs
// ネイティブFace Trackingの設定を点検し、壊れているところを直すツール。
//   メニュー: Tools/Tayu/FT Doctor(フェイストラッキング点検)
//
// 点検する内容(アバターごと):
//   ・Face Tracking が有効か / Use All Tracking Keys が有効か
//   ・Face Tracking Meshes が空・参照切れ(Missing)になっていないか
//   ・顔のメッシュにメッシュデータが入っているか(シーンの上書きで「なし」にされていないか)
//   ・Blendshapes Set の1つ目に、顔のメッシュに実在するシェイプが割り当てられているか
//   ・LipSync が Face Tracking 用になっているか(FaceEmo編集用のまま戻し忘れていないか)
//   ・Viseme Skinned Mesh が入っているか(FaceEmoなどが顔を探す手がかり)
//   ・「FT Mode Toggle」が残っているか
//
// 直せるもの:
//   ・顔のメッシュの登録(Face Tracking Meshes と Viseme Skinned Mesh)
//   ・LipSync を Face Tracking 用に戻す
//   ・シーン上で付いた「メッシュなし」の上書きを元に戻す(Revert)
//   ・Variantで付いたFace Tracking設定の上書きを元に戻す(大元の設定を使う)
//   Blendshapes Set が空のときは、移行ツール(Native Face Tracking Migrator)の実行を案内する。
//
// このツールはUnityエディタ内のデータだけを読み書きします。VRChatクライアントやWeb APIには触れません。

#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace Tayu.FTMigration
{
    public class FTDoctor : EditorWindow
    {
        const string FolderPrefKey = "Tayu.FTDoctor.Folder";
        string folder = "Assets";
        const string ToggleObjectName = "FT Mode Toggle";

        enum Level { OK, Info, Warning, Error }

        class Finding
        {
            public Level Level;
            public string Text;
            public Action Fix;       // nullなら自動では直せない
            public string FixLabel;
        }

        class Report
        {
            public string Title;
            public UnityEngine.Object Target;   // クリックで選択するもの
            public List<Finding> Items = new List<Finding>();
            public Level Worst => Items.Count == 0 ? Level.OK : Items.Max(i => i.Level);
        }

        VRCAvatarDescriptor avatar;
        readonly List<Report> reports = new List<Report>();
        Vector2 scroll;

        [MenuItem("Tools/Tayu/FT Doctor(フェイストラッキング点検)")]
        static void Open() => GetWindow<FTDoctor>("FT Doctor");

        void OnEnable() => folder = EditorUserSettings.GetConfigValue(FolderPrefKey) ?? folder;

        // ---------------------------------------------------------------- GUI

        void OnGUI()
        {
            EditorGUILayout.LabelField("フェイストラッキング点検・修正", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "シーンやPrefab Modeのアバターを1体点検するか、指定したフォルダ内のアバターPrefab(とVariantの大元)をまとめて点検します。\n" +
                "Prefabファイルの修正は大元にだけ行い、Variantには「上書きを元に戻す」だけを行います。",
                MessageType.Info);

            avatar = (VRCAvatarDescriptor)EditorGUILayout.ObjectField("アバター", avatar, typeof(VRCAvatarDescriptor), true);
            using (new EditorGUI.DisabledScope(avatar == null))
                if (GUILayout.Button("このアバターを点検", GUILayout.Height(26))) CheckOne(avatar);

            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                folder = EditorGUILayout.TextField(new GUIContent("フォルダ", "この中(サブフォルダを含む)のアバターPrefabを点検します"), folder);
                if (GUILayout.Button("選択", GUILayout.Width(50)))
                {
                    string abs = EditorUtility.OpenFolderPanel("点検するフォルダ", Application.dataPath, "");
                    string root = Application.dataPath.Substring(0, Application.dataPath.Length - "Assets".Length);
                    if (!string.IsNullOrEmpty(abs))
                    {
                        abs = abs.Replace('\\', '/');
                        if (abs.StartsWith(root + "Assets")) folder = abs.Substring(root.Length);
                        else EditorUtility.DisplayDialog("FT Doctor", "プロジェクトの Assets 以下のフォルダを選んでください。", "OK");
                    }
                    GUI.FocusControl(null);
                }
                if (EditorGUI.EndChangeCheck()) EditorUserSettings.SetConfigValue(FolderPrefKey, folder);
            }
            if (GUILayout.Button("フォルダ内のアバターPrefabを点検", GUILayout.Height(26))) CheckFolder();

            scroll = EditorGUILayout.BeginScrollView(scroll);
            foreach (var r in reports.ToList())
            {
                EditorGUILayout.Space();
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUILayout.LabelField($"{Mark(r.Worst)} {r.Title}", EditorStyles.boldLabel);
                        if (r.Target != null && GUILayout.Button("選択", GUILayout.Width(50)))
                        {
                            Selection.activeObject = r.Target;
                            EditorGUIUtility.PingObject(r.Target);
                        }
                    }
                    foreach (var f in r.Items)
                    {
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            EditorGUILayout.HelpBox(f.Text, ToMessageType(f.Level));
                            if (f.Fix != null && GUILayout.Button(f.FixLabel ?? "直す", GUILayout.Width(120), GUILayout.Height(38)))
                            {
                                try { f.Fix(); }
                                catch (Exception ex)
                                {
                                    Debug.LogException(ex);
                                    EditorUtility.DisplayDialog("FT Doctor", "修正に失敗しました: " + ex.Message, "OK");
                                }
                                Recheck();
                                GUIUtility.ExitGUI();
                            }
                        }
                    }
                }
            }
            EditorGUILayout.EndScrollView();
        }

        static string Mark(Level l) => l == Level.Error ? "✖" : l == Level.Warning ? "▲" : "●";

        static MessageType ToMessageType(Level l) =>
            l == Level.Error ? MessageType.Error : l == Level.Warning ? MessageType.Warning :
            l == Level.Info ? MessageType.Info : MessageType.None;

        Action lastCheck;
        void Recheck() => lastCheck?.Invoke();

        // ---------------------------------------------------------------- 点検の入口

        void CheckOne(VRCAvatarDescriptor d)
        {
            lastCheck = () => CheckOne(d);
            reports.Clear();
            if (d == null) return;
            var r = new Report { Title = d.name + Where(d), Target = d.gameObject };
            Inspect(d, r, inScene: !EditorUtility.IsPersistent(d));
            reports.Add(r);
            Repaint();
        }

        void CheckFolder()
        {
            lastCheck = CheckFolder;
            reports.Clear();
            string f = (folder ?? "").Trim().Replace('\\', '/').TrimEnd('/');
            if (!AssetDatabase.IsValidFolder(f))
            {
                reports.Add(new Report
                {
                    Title = string.IsNullOrEmpty(f) ? "(フォルダ未指定)" : f,
                    Items = { new Finding { Level = Level.Warning, Text = "フォルダが見つかりません。Assets/ から始まるフォルダを指定してください。" } }
                });
                Repaint();
                return;
            }
            var guids = AssetDatabase.FindAssets("t:Prefab", new[] { f });
            var bases = new HashSet<string>();
            int idx = 0;
            try
            {
            foreach (var g in guids)
            {
                var path = AssetDatabase.GUIDToAssetPath(g);
                if (EditorUtility.DisplayCancelableProgressBar("FT Doctor", path, (float)idx++ / Math.Max(1, guids.Length))) break;
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                var d = go != null ? go.GetComponent<VRCAvatarDescriptor>() : null;
                if (d == null) continue;

                // Variantでないアバター(大元)は、大元として1回だけ点検する
                if (PrefabUtility.GetPrefabAssetType(go) != PrefabAssetType.Variant)
                {
                    if (bases.Add(path))
                    {
                        var br0 = new Report { Title = "大元: " + path, Target = go };
                        Inspect(d, br0, inScene: false, isBase: true, basePath: path);
                        reports.Insert(0, br0);
                    }
                    continue;
                }
                var r = new Report { Title = System.IO.Path.GetFileNameWithoutExtension(path), Target = go };
                Inspect(d, r, inScene: false);
                InspectVariantOverrides(go, r);
                reports.Add(r);

                // 大元(Variantの親)も1回だけ点検する
                var src = PrefabUtility.GetCorrespondingObjectFromSource(go);
                while (src != null && PrefabUtility.GetPrefabAssetType(src) == PrefabAssetType.Variant)
                    src = PrefabUtility.GetCorrespondingObjectFromSource(src);
                if (src != null)
                {
                    var bp = AssetDatabase.GetAssetPath(src);
                    if (!string.IsNullOrEmpty(bp) && bases.Add(bp))
                    {
                        var bd = src.GetComponent<VRCAvatarDescriptor>();
                        if (bd != null)
                        {
                            var br = new Report { Title = "大元: " + bp, Target = src };
                            Inspect(bd, br, inScene: false, isBase: true, basePath: bp);
                            reports.Insert(0, br);
                        }
                    }
                }
            }
            }
            finally { EditorUtility.ClearProgressBar(); }
            if (reports.Count == 0)
                reports.Add(new Report
                {
                    Title = f,
                    Items = { new Finding { Level = Level.Warning, Text = "アバターのPrefabが見つかりませんでした。" } }
                });
            Repaint();
        }

        static string Where(VRCAvatarDescriptor d)
        {
            var stage = PrefabStageUtility.GetPrefabStage(d.gameObject);
            if (stage != null) return $"(Prefab Mode: {stage.assetPath})";
            if (PrefabUtility.IsPartOfPrefabInstance(d)) return "(シーン上のPrefab)";
            return "(シーン)";
        }

        // ---------------------------------------------------------------- 点検の本体

        void Inspect(VRCAvatarDescriptor d, Report r, bool inScene, bool isBase = false, string basePath = null)
        {
            var so = new SerializedObject(d);
            var enable = so.FindProperty("enableFaceTracking");
            if (enable == null)
            {
                r.Items.Add(new Finding { Level = Level.Error, Text = "Descriptorに Face Tracking の項目がありません。Avatars SDK 3.10.6以降か確認してください。" });
                return;
            }
            if (!enable.boolValue)
            {
                r.Items.Add(new Finding { Level = Level.Warning, Text = "Face Tracking が無効です(このアバターはフェイストラッキングを使わない設定です)。" });
                return;
            }

            // 直す処理: Prefabファイルなら中身を開いて直して保存、シーン/Prefab Modeならそのまま直す
            Action<Action<VRCAvatarDescriptor>> edit = action =>
            {
                if (!inScene && !string.IsNullOrEmpty(basePath)) EditPrefab(basePath, action);
                else
                {
                    Undo.RecordObject(d, "FT Doctor");
                    action(d);
                    MarkDirty(d);
                }
            };
            bool canFix = inScene || isBase;

            var useAll = so.FindProperty("useAllTrackingKeys");
            if (useAll != null && !useAll.boolValue)
                r.Items.Add(new Finding
                {
                    Level = Level.Error,
                    Text = "Use All Tracking Keys がオフです。OSCやカメラからのトラッキングが届きません。",
                    Fix = canFix ? () => edit(x => SetBool(x, "useAllTrackingKeys", true)) : (Action)null,
                    FixLabel = "オンにする",
                });

            // 顔のメッシュ
            var meshes = so.FindProperty("faceTrackingMeshes");
            int valid = 0, missing = 0, noMesh = 0;
            var validSmrs = new List<SkinnedMeshRenderer>();
            for (int i = 0; i < meshes.arraySize; i++)
            {
                var e = meshes.GetArrayElementAtIndex(i);
                var smr = e.objectReferenceValue as SkinnedMeshRenderer;
                if (smr == null) { if (e.objectReferenceInstanceIDValue != 0) missing++; continue; }
                if (smr.sharedMesh == null) { noMesh++; continue; }
                valid++;
                validSmrs.Add(smr);
            }
            var face = FindFace(d, so);
            if (valid == 0)
            {
                string why = missing > 0 ? $"参照が外れています(Missing {missing} 個)"
                           : noMesh > 0 ? "メッシュのデータが入っていません(シーンの上書きやFBXの読み込み失敗の可能性)"
                           : "空です";
                r.Items.Add(new Finding
                {
                    Level = Level.Error,
                    Text = $"Face Tracking Meshes が{why}。このままでは顔が動きません。" +
                           (face != null ? $"\n顔のメッシュ候補: {Path(d, face)}" : "\n顔のメッシュを自動で見つけられませんでした。FBXを Reimport してから点検し直してください。"),
                    Fix = canFix && face != null ? () => edit(x => RegisterFace(x)) : (Action)null,
                    FixLabel = "顔のメッシュを登録",
                });
            }
            else if (missing > 0)
            {
                r.Items.Add(new Finding { Level = Level.Warning, Text = $"Face Tracking Meshes に参照が外れた欄(Missing)が {missing} 個あります。FBXの Reimport か、手で削除してください。" });
            }

            // シーンの上書きでメッシュが「なし」になっていないか
            if (inScene && PrefabUtility.IsPartOfPrefabInstance(d))
            {
                foreach (var smr in d.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    if (smr.sharedMesh != null) continue;
                    var p = new SerializedObject(smr).FindProperty("m_Mesh");
                    if (p == null || !p.prefabOverride) continue;
                    var target = smr;
                    r.Items.Add(new Finding
                    {
                        Level = validSmrs.Contains(smr) || smr == face ? Level.Error : Level.Warning,
                        Text = $"{Path(d, smr)} のメッシュが、シーンの上書きで「なし」になっています(EreMorphなどのプレビューが保存されたもの)。",
                        Fix = () =>
                        {
                            var pp = new SerializedObject(target).FindProperty("m_Mesh");
                            PrefabUtility.RevertPropertyOverride(pp, InteractionMode.UserAction);
                        },
                        FixLabel = "上書きを戻す",
                    });
                }
            }

            // Blendshapes Set の1つ目
            var shapes = new HashSet<string>();
            foreach (var smr in validSmrs)
                for (int b = 0; b < smr.sharedMesh.blendShapeCount; b++) shapes.Add(smr.sharedMesh.GetBlendShapeName(b));
            var sets = so.FindProperty("faceTrackingBlendshapesSetList");
            int assigned = 0, real = 0;
            if (sets != null && sets.arraySize > 0)
            {
                var names = sets.GetArrayElementAtIndex(0).FindPropertyRelative("faceTrackingBlendshapeNames");
                if (names != null)
                    for (int i = 0; i < names.arraySize; i++)
                    {
                        var n = names.GetArrayElementAtIndex(i).stringValue;
                        if (string.IsNullOrEmpty(n)) continue;
                        assigned++;
                        if (shapes.Contains(n)) real++;
                    }
            }
            if (sets == null || sets.arraySize == 0 || assigned == 0)
                r.Items.Add(new Finding
                {
                    Level = Level.Error,
                    Text = "Blendshapes Set にシェイプが割り当てられていません。顔のメッシュを登録したあと、Native Face Tracking Migrator を実行するか、SDKの「Auto-Fill」を押してください。",
                    Fix = OpenMigrator, FixLabel = "移行ツールを開く",
                });
            else if (valid > 0 && real == 0)
                r.Items.Add(new Finding
                {
                    Level = Level.Error,
                    Text = $"Blendshapes Set に {assigned} 個割り当てがありますが、顔のメッシュに同じ名前のシェイプが1つもありません(メッシュが違う可能性)。移行ツールを実行し直してください。",
                    Fix = OpenMigrator, FixLabel = "移行ツールを開く",
                });
            else if (valid > 0 && real < assigned)
                r.Items.Add(new Finding { Level = Level.Warning, Text = $"Blendshapes Set の割り当て {assigned} 個のうち {assigned - real} 個は、顔のメッシュにないシェイプ名です。" });
            else if (valid > 0)
                r.Items.Add(new Finding { Level = Level.OK, Text = $"Blendshapes Set: {assigned} 個のシェイプを割り当て済み" });

            // LipSync
            var lip = so.FindProperty("lipSync");
            if (lip != null && lip.propertyType == SerializedPropertyType.Enum && !IsFtLipSync(lip))
                r.Items.Add(new Finding
                {
                    Level = Level.Error,
                    Text = $"LipSync が「{EnumLabel(lip)}」です。FaceEmo編集用に切り替えたまま戻し忘れていると、口がトラッキングで動きません。",
                    Fix = canFix ? () => edit(x => SetLipSyncFt(x)) : (Action)null,
                    FixLabel = "Face Trackingに戻す",
                });

            // Viseme Skinned Mesh
            var vm = so.FindProperty("VisemeSkinnedMesh");
            if (vm != null && vm.objectReferenceValue == null && face != null)
                r.Items.Add(new Finding
                {
                    Level = Level.Info,
                    Text = "Viseme Skinned Mesh が空です。FaceEmoが顔のメッシュを見つける手がかりになるので、入れておくのがおすすめです。",
                    Fix = canFix ? () => edit(x => RegisterFace(x)) : (Action)null,
                    FixLabel = "顔のメッシュを入れる",
                });

            // FT Mode Toggle
            var toggle = d.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == ToggleObjectName);
            if (toggle == null)
                r.Items.Add(new Finding { Level = Level.Warning, Text = "「FT Mode Toggle」がありません。トグルを使う場合は移行ツールを実行してください。" });
            else if (!toggle.gameObject.activeSelf || toggle.CompareTag("EditorOnly"))
                r.Items.Add(new Finding { Level = Level.Warning, Text = "「FT Mode Toggle」が非アクティブ、またはEditorOnlyになっています。" });

            if (r.Items.All(i => i.Level == Level.OK))
                r.Items.Add(new Finding { Level = Level.OK, Text = "問題は見つかりませんでした。" });
        }

        // Variantで付いたFace Tracking関係の上書き(大元の設定を隠してしまうもの)
        void InspectVariantOverrides(GameObject variant, Report r)
        {
            if (PrefabUtility.GetPrefabAssetType(variant) != PrefabAssetType.Variant) return;
            var mods = PrefabUtility.GetPropertyModifications(variant);
            if (mods == null) return;
            var ft = mods.Where(m => m.target is VRCAvatarDescriptor && IsFtProperty(m.propertyPath)).ToList();
            if (ft.Count == 0) return;
            var path = AssetDatabase.GetAssetPath(variant);
            r.Items.Add(new Finding
            {
                Level = Level.Warning,
                Text = $"このVariantは、Face Trackingの設定を {ft.Count} か所上書きしています(大元の設定が反映されません)。\n" +
                       string.Join(", ", ft.Select(m => m.propertyPath.Split('.')[0]).Distinct().Take(6)),
                Fix = () => RevertFtOverrides(path),
                FixLabel = "大元に合わせる",
            });
        }

        static bool IsFtProperty(string p) =>
            p.StartsWith("faceTracking") || p == "enableFaceTracking" || p == "useAllTrackingKeys" ||
            p == "lipSync" || p.StartsWith("VisemeSkinnedMesh") || p.StartsWith("customEyeLookSettings.eyelid");

        static void RevertFtOverrides(string variantPath)
        {
            var root = PrefabUtility.LoadPrefabContents(variantPath);
            try
            {
                var d = root.GetComponent<VRCAvatarDescriptor>();
                var so = new SerializedObject(d);
                var it = so.GetIterator();
                var props = new List<SerializedProperty>();
                bool enter = true;
                while (it.Next(enter))
                {
                    enter = true;
                    if (IsFtProperty(it.propertyPath) && it.prefabOverride && !it.propertyPath.Contains(".Array.data["))
                    {
                        props.Add(it.Copy());
                        enter = false;
                    }
                }
                foreach (var p in props) PrefabUtility.RevertPropertyOverride(p, InteractionMode.AutomatedAction);
                PrefabUtility.SaveAsPrefabAsset(root, variantPath);
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }

        // ---------------------------------------------------------------- 修正の処理

        static void EditPrefab(string path, Action<VRCAvatarDescriptor> action)
        {
            var root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                var d = root.GetComponent<VRCAvatarDescriptor>();
                if (d == null) throw new InvalidOperationException("Prefabのルートに VRC Avatar Descriptor がありません。");
                action(d);
                PrefabUtility.SaveAsPrefabAsset(root, path);
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }

        static void MarkDirty(VRCAvatarDescriptor d)
        {
            if (PrefabUtility.IsPartOfPrefabInstance(d)) PrefabUtility.RecordPrefabInstancePropertyModifications(d);
            EditorUtility.SetDirty(d);
            var stage = PrefabStageUtility.GetPrefabStage(d.gameObject);
            if (stage != null) EditorSceneManager.MarkSceneDirty(stage.scene);
            else if (d.gameObject.scene.IsValid()) EditorSceneManager.MarkSceneDirty(d.gameObject.scene);
        }

        static void SetBool(VRCAvatarDescriptor d, string prop, bool v)
        {
            var so = new SerializedObject(d);
            var p = so.FindProperty(prop);
            if (p != null) { p.boolValue = v; so.ApplyModifiedPropertiesWithoutUndo(); }
        }

        static void RegisterFace(VRCAvatarDescriptor d)
        {
            var so = new SerializedObject(d);
            var face = FindFace(d, so);
            if (face == null) throw new InvalidOperationException("顔のメッシュが見つかりません。FBXを Reimport してから点検し直してください。");
            var meshes = so.FindProperty("faceTrackingMeshes");
            // 空の欄だけ詰める(参照切れの欄は残す)
            for (int i = meshes.arraySize - 1; i >= 0; i--)
            {
                var e = meshes.GetArrayElementAtIndex(i);
                if (e.objectReferenceValue == null && e.objectReferenceInstanceIDValue == 0) meshes.DeleteArrayElementAtIndex(i);
            }
            bool has = false;
            for (int i = 0; i < meshes.arraySize; i++) if (meshes.GetArrayElementAtIndex(i).objectReferenceValue == face) has = true;
            if (!has && meshes.arraySize < 16)
            {
                meshes.arraySize++;
                meshes.GetArrayElementAtIndex(meshes.arraySize - 1).objectReferenceValue = face;
            }
            var vm = so.FindProperty("VisemeSkinnedMesh");
            if (vm != null && vm.objectReferenceValue == null) vm.objectReferenceValue = face;
            so.ApplyModifiedPropertiesWithoutUndo();
            Debug.Log($"[FT Doctor] 顔のメッシュ {face.name} を登録しました({d.name})");
        }

        static void SetLipSyncFt(VRCAvatarDescriptor d)
        {
            var so = new SerializedObject(d);
            var lip = so.FindProperty("lipSync");
            var names = lip.enumNames;
            for (int i = 0; i < names.Length; i++)
            {
                var n = names[i].Replace(" ", "").ToLowerInvariant();
                if (n.Contains("viseme") && n.Contains("facetracking"))
                {
                    lip.enumValueIndex = i;
                    so.ApplyModifiedPropertiesWithoutUndo();
                    return;
                }
            }
            throw new InvalidOperationException("「Viseme Blend Shape Face Tracking」が見つかりません。");
        }

        static void OpenMigrator()
        {
            if (!EditorApplication.ExecuteMenuItem("Tools/Tayu/Native Face Tracking Migrator"))
                EditorUtility.DisplayDialog("FT Doctor", "Native Face Tracking Migrator が見つかりません。NativeFTMigrator.cs がプロジェクトの Editor フォルダに入っているか確認してください。", "OK");
        }

        // ---------------------------------------------------------------- 共通

        internal static bool IsFtLipSync(SerializedProperty lip)
        {
            if (lip == null || lip.propertyType != SerializedPropertyType.Enum || lip.enumValueIndex < 0) return false;
            var n = lip.enumNames[lip.enumValueIndex].Replace(" ", "").ToLowerInvariant();
            return n.Contains("viseme") && n.Contains("facetracking");
        }

        static string EnumLabel(SerializedProperty p)
        {
            var n = p.enumDisplayNames;
            return p.enumValueIndex >= 0 && p.enumValueIndex < n.Length ? n[p.enumValueIndex] : "?";
        }

        static bool Usable(SkinnedMeshRenderer smr, VRCAvatarDescriptor d) =>
            smr != null && smr.sharedMesh != null && smr.sharedMesh.blendShapeCount > 0 && smr.transform.IsChildOf(d.transform);

        // 顔のメッシュを探す(移行ツールと同じ順番。旧プレハブは見ない)
        internal static SkinnedMeshRenderer FindFace(VRCAvatarDescriptor d, SerializedObject so)
        {
            var meshes = so.FindProperty("faceTrackingMeshes");
            if (meshes != null)
                for (int i = 0; i < meshes.arraySize; i++)
                {
                    var smr = meshes.GetArrayElementAtIndex(i).objectReferenceValue as SkinnedMeshRenderer;
                    if (Usable(smr, d)) return smr;
                }
            var vm = so.FindProperty("VisemeSkinnedMesh")?.objectReferenceValue as SkinnedMeshRenderer;
            if (Usable(vm, d)) return vm;
            var lids = so.FindProperty("customEyeLookSettings.eyelidsSkinnedMesh")?.objectReferenceValue as SkinnedMeshRenderer;
            if (Usable(lids, d)) return lids;

            // Unified Expressionsの代表的なキー名を多く持つメッシュ
            var keys = new HashSet<string>
            {
                "EyeClosedLeft","EyeClosedRight","EyeSquintLeft","EyeSquintRight","EyeWideLeft","EyeWideRight",
                "JawOpen","JawLeft","JawRight","JawForward","MouthClosed","LipFunnelUpperLeft","LipPuckerUpperLeft",
                "MouthSmileLeft","MouthSmileRight","MouthFrownLeft","MouthFrownRight","CheekPuffLeft","CheekPuffRight",
                "BrowDownLeft","BrowDownRight","BrowInnerUpLeft","BrowOuterUpLeft","TongueOut","NoseSneerLeft",
            };
            SkinnedMeshRenderer best = null; int bestHits = 0;
            foreach (var smr in d.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr.sharedMesh == null) continue;
                int h = 0;
                for (int b = 0; b < smr.sharedMesh.blendShapeCount; b++) if (keys.Contains(smr.sharedMesh.GetBlendShapeName(b))) h++;
                if (h > bestHits) { best = smr; bestHits = h; }
            }
            if (best != null && bestHits >= 5) return best;

            for (int i = 0; i < d.transform.childCount; i++)
            {
                var c = d.transform.GetChild(i);
                if (c.name != "Body") continue;
                var smr = c.GetComponent<SkinnedMeshRenderer>();
                if (Usable(smr, d)) return smr;
            }
            return null;
        }

        static string Path(VRCAvatarDescriptor d, Component c)
        {
            var parts = new List<string>();
            for (var t = c.transform; t != null && t != d.transform; t = t.parent) parts.Add(t.name);
            parts.Reverse();
            return string.Join("/", parts);
        }
    }
}
#endif
