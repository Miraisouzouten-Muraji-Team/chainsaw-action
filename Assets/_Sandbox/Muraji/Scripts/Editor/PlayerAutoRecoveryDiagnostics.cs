using System;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

internal static class PlayerAutoRecoveryDiagnostics
{
    private const string FEATURE_NAME = "PlayerAutoRecoveryScreenFeature";
    private const string DRIVER_NAME = "PlayerAutoRecoveryScreenVolume";
    private const string OVERRIDE_NAME = "PlayerAutoRecoveryScreenOverride";

    // 実際のゲームカメラ・Renderer・回復Volumeを読み取り、表示までのどこで止まっているか出力する。
    [MenuItem("Tools/Muraji/診断 自動回復ポスプロ")]
    private static void Diagnose()
    {
        var report = new StringBuilder("自動回復ポスプロの診断\n");
        Camera camera = Camera.main;
        if (!Application.isPlaying)
            report.AppendLine("Play ModeでHPが増えている間に実行すると、実際のWeightも確認できます。");

        if (camera == null || !camera.TryGetComponent(out UniversalAdditionalCameraData cameraData))
        {
            Debug.LogWarning("自動回復ポスプロの診断。MainCameraタグの有効なURPカメラが見つかりません。");
            return;
        }

        report.AppendLine($"カメラ {camera.name} / {cameraData.renderType} / Post Processing {cameraData.renderPostProcessing}");
        if (cameraData.renderType != CameraRenderType.Base || !cameraData.renderPostProcessing)
            report.AppendLine("確認 → Main CameraをBase Cameraにし、Post Processingを有効にします。");

        ScriptableRendererData renderer = FindRenderer(cameraData);
        DescribeRenderer(renderer, report);
        DescribeVolumes(cameraData, report);
        Debug.Log(report.ToString(), renderer != null ? (UnityEngine.Object)renderer : camera);
    }

    // 現在のQuality設定を反映したURP Assetから、カメラが選ぶRenderer Dataを解決する。
    private static ScriptableRendererData FindRenderer(UniversalAdditionalCameraData cameraData)
    {
        if (!(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset pipeline))
            return null;

        var pipelineSettings = new SerializedObject(pipeline);
        var renderers = pipelineSettings.FindProperty("m_RendererDataList");
        var defaultIndex = pipelineSettings.FindProperty("m_DefaultRendererIndex");
        var selectedIndex = new SerializedObject(cameraData).FindProperty("m_RendererIndex");
        if (renderers == null || defaultIndex == null || selectedIndex == null)
            return null;

        ScriptableRendererData selected = ReadRenderer(renderers, selectedIndex.intValue);
        return selected != null ? selected : ReadRenderer(renderers, defaultIndex.intValue);
    }

    // Rendererのインデックスが範囲内の場合だけアセットを取得する。
    private static ScriptableRendererData ReadRenderer(SerializedProperty renderers, int index)
    {
        return index >= 0 && index < renderers.arraySize
            ? renderers.GetArrayElementAtIndex(index).objectReferenceValue as ScriptableRendererData
            : null;
    }

    // 描画Featureの登録、マテリアル、シェーダーの状態を確認する。
    private static void DescribeRenderer(ScriptableRendererData renderer, StringBuilder report)
    {
        if (renderer == null)
        {
            report.AppendLine("確認 → 現在のカメラが使うRenderer Dataを特定できませんでした。");
            return;
        }

        report.AppendLine($"使用中のRenderer {AssetDatabase.GetAssetPath(renderer)}");
        foreach (ScriptableRendererFeature feature in renderer.rendererFeatures)
        {
            if (feature == null || feature.GetType().Name != FEATURE_NAME)
                continue;

            var materialField = new SerializedObject(feature).FindProperty("effectMaterial");
            var material = materialField?.objectReferenceValue as Material;
            if (!feature.isActive)
                report.AppendLine("確認 → Player Auto Recovery Screen FeatureがOFFです。");
            if (material == null)
                report.AppendLine("確認 → FeatureのEffect MaterialにPlayerAutoRecoveryScreen.matが必要です。");
            else if (material.shader == null || material.shader.name != "Muraji/Player Auto Recovery Screen" ||
                !material.shader.isSupported || ShaderUtil.ShaderHasError(material.shader))
                report.AppendLine($"確認 → 回復用マテリアルのShader欄とConsoleのShader errorを確認してください。現在のShader {material.shader?.name}");
            else
                report.AppendLine($"回復FeatureのMaterial {material.name} / Shader {material.shader.name}");
            return;
        }

        report.AppendLine("確認 → 上のRenderer DataにAdd Renderer Feature → Player Auto Recovery Screenを追加してください。");
    }

    // シーン内の専用Volumeについて、プレイヤー参照・レイヤー・実行時Weightを確認する。
    private static void DescribeVolumes(UniversalAdditionalCameraData cameraData, StringBuilder report)
    {
        bool found = false;
        foreach (Volume volume in UnityEngine.Object.FindObjectsByType<Volume>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            MonoBehaviour driver = Array.Find(volume.GetComponents<MonoBehaviour>(),
                component => component != null && component.GetType().Name == DRIVER_NAME);
            VolumeProfile profile = volume.sharedProfile;
            VolumeComponent recovery = profile == null ? null : profile.components.Find(
                component => component != null && component.GetType().Name == OVERRIDE_NAME);
            if (driver == null && recovery == null && volume.name != "PlayerAutoRecoveryVolume")
                continue;

            found = true;
            GameObject owner = volume.gameObject;
            bool maskIncludesVolume = (cameraData.volumeLayerMask.value & (1 << owner.layer)) != 0;
            report.AppendLine($"回復Volume {owner.name} / 有効 {volume.isActiveAndEnabled} / Global {volume.isGlobal} / Weight {volume.weight:0.###} / カメラのLayer Mask対象 {maskIncludesVolume}");
            if (driver == null || !driver.isActiveAndEnabled)
                report.AppendLine("確認 → Player Auto Recovery Screen Volumeのコンポーネントが欠損または無効です。");
            if (recovery == null || !recovery.active)
                report.AppendLine("確認 → 回復専用ProfileのPlayer Auto Recovery Screen Overrideが欠損または無効です。");
            else
            {
                var settings = new SerializedObject(recovery);
                var value = settings.FindProperty("intensity.m_Value");
                var overridden = settings.FindProperty("intensity.m_OverrideState");
                if (value == null || overridden == null || !overridden.boolValue || value.floatValue <= 0f)
                    report.AppendLine("確認 → 回復ProfileのIntensityをONにして0より大きく設定してください。");
            }

            if (driver != null)
            {
                var binding = new SerializedObject(driver).FindProperty("playerHealth");
                Component health = binding?.objectReferenceValue as Component;
                if (health == null)
                    health = Array.Find(owner.GetComponentsInParent<MonoBehaviour>(true),
                        component => component != null && component.GetType().Name == "PlayerHealth");
                if (health == null)
                    report.AppendLine("確認 → 回復VolumeのPlayer Healthに実際のプレイヤーを割り当ててください。");
                else
                {
                    var hp = new SerializedObject(health).FindProperty("currentHealth");
                    report.AppendLine($"参照中のPlayerHealth {health.gameObject.name} / 現在HP {hp?.floatValue.ToString("0.###") ?? "不明"}");
                }
            }
        }

        if (!found)
            report.AppendLine("確認 → シーンにPlayerAutoRecoveryVolumeがありません。専用Volume版のPrefabを配置してください。");
    }
}
