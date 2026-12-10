using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

[CustomEditor(typeof(AttackHitDetectionParameter))]
public sealed class WeakAttackTrajectoryEditor : Editor
{
    // 設定の編集と、選択したPrefabからの軌跡再生成を提供する。
    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();
        if (!GUILayout.Button("Prefabから攻撃軌跡を再生成")) return;
        try { Bake((AttackHitDetectionParameter)target); }
        catch (Exception error) { Debug.LogError(error.Message, target); }
    }

    // 隔離したPrefabで実際のAnimator・Avatar・武器階層を評価し、成功時だけ保存する。
    private static void Bake(AttackHitDetectionParameter data)
    {
        string path = AssetDatabase.GetAssetPath(data.playerPrefab);
        if (!path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Player Prefabを指定してください。");
        GameObject root = PrefabUtility.LoadPrefabContents(path);
        try
        {
            var owner = root.GetComponentInChildren<PlayerAnimator>(true);
            if (!owner) throw new InvalidOperationException("PlayerAnimatorがありません。");
            var source = new SerializedObject(owner);
            var animator = owner.GetComponent<Animator>();
            var attack = source.FindProperty("attackHitBox").objectReferenceValue as ChainsawAttack;
            if (!attack || !animator || !animator.runtimeAnimatorController)
                throw new InvalidOperationException("AnimatorとAttack Hit Boxの参照を確認してください。");
            var blade = new SerializedObject(attack).FindProperty("hitBox").objectReferenceValue as CapsuleCollider;
            if (!blade) throw new InvalidOperationException("Hit BoxにCapsuleColliderを設定してください。");
            animator.fireEvents = false;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.Rebind();
            int hash = Animator.StringToHash(data.statePath);
            if (!animator.HasState(0, hash)) throw new InvalidOperationException("ステートが見つかりません。");
            animator.Play(hash, 0, 0f);
            animator.Update(0f);
            var infos = animator.GetCurrentAnimatorClipInfo(0);
            if (infos.Length != 1) throw new InvalidOperationException("単一クリップの攻撃ステートを指定してください。");
            AnimationClip clip = infos[0].clip;
            var windows = new List<Vector2>();
            float start = -1f;
            foreach (AnimationEvent e in clip.events)
            {
                float time = Mathf.Clamp01(e.time / clip.length);
                if (e.functionName == "EnableAttackHitBox" || e.functionName == "OnWeakAttackSwing")
                {
                    if (start < 0f) start = time;
                }
                else if (e.functionName == "DisableAttackHitBox" && start >= 0f)
                {
                    windows.Add(new Vector2(start, time));
                    start = -1f;
                }
            }
            if (start >= 0f) windows.Add(new Vector2(start, 1f));
            if (windows.Count == 0) throw new InvalidOperationException("判定開始イベントがありません。");
            int count = Mathf.Max(1, Mathf.CeilToInt(clip.length * Mathf.Max(1, data.sampleRate)));
            var samples = new AttackHitDetectionParameter.PoseSample[count + 1];
            Transform origin = owner.transform;
            for (int i = 0; i <= count; i++)
            {
                float time = (float)i / count;
                animator.Play(hash, 0, time);
                animator.Update(0f);
                AttackHitDetectionParameter.ReadCapsule(blade, out var a, out var b, out float radius);
                samples[i] = new AttackHitDetectionParameter.PoseSample {
                    position = origin.InverseTransformPoint(blade.transform.position),
                    rotation = Quaternion.Inverse(origin.rotation) * blade.transform.rotation,
                    center = origin.InverseTransformPoint((a + b) * 0.5f),
                    a = origin.InverseTransformPoint(a), b = origin.InverseTransformPoint(b),
                    radius = radius, normalized = time, seconds = time * clip.length
                };
            }
            Undo.RecordObject(data, "弱攻撃軌跡を更新");
            data.samples = samples;
            data.windows = windows.ToArray();
            data.clip = clip;
            data.controller = animator.runtimeAnimatorController;
            data.bakedPath = data.statePath;
            EditorUtility.SetDirty(data);
            AssetDatabase.SaveAssets();
        }
        finally { PrefabUtility.UnloadPrefabContents(root); }
    }
}
