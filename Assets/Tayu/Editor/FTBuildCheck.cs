// FTBuildCheck.cs
// Build & Test / アップロードの直前に、ネイティブFace Trackingの設定が壊れていないか確認する(再発防止用)。
// 壊れていたらダイアログを出し、「中止」を選ぶとビルドを止める。
//   確認すること: 顔のメッシュ(Face Tracking Meshes)が有効か / Blendshapes Set に実在するシェイプが割り当てられているか /
//                 LipSync が Face Tracking 用か(FaceEmo編集用のまま戻し忘れていないか) / Use All Tracking Keys
// Face Tracking が無効のアバターは何もしない。
// NDMFやModular Avatarの処理より前(元のアバターの状態)で確認する。
//
// このスクリプトはUnityエディタ内でアバターを読むだけです。VRChatクライアントやWeb APIには触れません。

#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase.Editor.BuildPipeline;

namespace Tayu.FTMigration
{
    public class FTBuildCheck : IVRCSDKPreprocessAvatarCallback
    {
        // NDMF(-11000)より前に動かす
        public int callbackOrder => -12000;

        public bool OnPreprocessAvatar(GameObject avatarGameObject)
        {
            var d = avatarGameObject != null ? avatarGameObject.GetComponent<VRCAvatarDescriptor>() : null;
            if (d == null) return true;
            var so = new SerializedObject(d);
            var enable = so.FindProperty("enableFaceTracking");
            if (enable == null || !enable.boolValue) return true;

            var problems = new List<string>();

            var useAll = so.FindProperty("useAllTrackingKeys");
            if (useAll != null && !useAll.boolValue)
                problems.Add("・Use All Tracking Keys がオフです(OSC・カメラのトラッキングが届きません)");

            var shapes = new HashSet<string>();
            int validMeshes = 0;
            var meshes = so.FindProperty("faceTrackingMeshes");
            if (meshes != null)
                for (int i = 0; i < meshes.arraySize; i++)
                {
                    var smr = meshes.GetArrayElementAtIndex(i).objectReferenceValue as SkinnedMeshRenderer;
                    if (smr == null || smr.sharedMesh == null) continue;
                    validMeshes++;
                    for (int b = 0; b < smr.sharedMesh.blendShapeCount; b++) shapes.Add(smr.sharedMesh.GetBlendShapeName(b));
                }
            if (validMeshes == 0)
                problems.Add("・Face Tracking Meshes に使える顔のメッシュがありません(空・参照切れ・メッシュなし)");

            int assigned = 0, real = 0;
            var sets = so.FindProperty("faceTrackingBlendshapesSetList");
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
            if (assigned == 0)
                problems.Add("・Blendshapes Set にシェイプが割り当てられていません");
            else if (validMeshes > 0 && real == 0)
                problems.Add("・Blendshapes Set のシェイプ名が、顔のメッシュに1つもありません");

            var lip = so.FindProperty("lipSync");
            if (lip != null && lip.propertyType == SerializedPropertyType.Enum && !FTDoctor.IsFtLipSync(lip))
                problems.Add("・LipSync が Face Tracking 用ではありません(FaceEmo編集用のままの可能性)");

            if (problems.Count == 0) return true;

            string msg = $"「{d.name}」のフェイストラッキング設定に問題があります。このままでは顔が動かない可能性があります。\n\n" +
                         string.Join("\n", problems) +
                         "\n\n「Tools → Tayu → FT Doctor」で点検・修正できます。";
            Debug.LogWarning("[FT Build Check] " + msg);
            if (Application.isBatchMode) return true; // 対話できない環境では止めない(警告だけ)
            bool proceed = EditorUtility.DisplayDialog("フェイストラッキングの確認", msg, "このまま続ける", "中止");
            return proceed;
        }
    }
}
#endif
