using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

internal static class PlayerAutoRecoveryVolumeRepair
{
    private const string PREFAB_NAME = "PlayerAutoRecoveryVolume";
    private const string MENU_PATH = "Tools/Muraji/Repair Player Auto Recovery Volume";

    // 選択した回復専用Prefabのスクリプト参照を、現在のプロジェクトの型から再設定する。
    [MenuItem(MENU_PATH)]
    private static void RepairSelected()
    {
        string assetPath = GetSelectedPath();
        if (string.IsNullOrEmpty(assetPath))
            return;

        GameObject root = PrefabUtility.LoadPrefabContents(assetPath);
        try
        {
            var volume = root.GetComponent<Volume>();
            var driver = root.GetComponent<PlayerAutoRecoveryScreenVolume>();
            int expectedMissing = (volume == null ? 1 : 0) + (driver == null ? 1 : 0);
            if (GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(root) > expectedMissing)
            {
                Debug.LogError("回復専用Prefabのルートに、回復用以外の欠損スクリプトもあります。Prefabを開いて確認してください。");
                return;
            }

            VolumeProfile profile = volume != null ? volume.sharedProfile : null;
            if (!IsRecoveryProfile(profile))
                profile = CreateRecoveryProfile(assetPath);

            GameObjectUtility.RemoveMonoBehavioursWithMissingScript(root);
            if (volume == null)
            {
                volume = root.AddComponent<Volume>();
                volume.priority = 110f;
            }
            if (driver == null)
                root.AddComponent<PlayerAutoRecoveryScreenVolume>();

            volume.sharedProfile = profile;
            volume.isGlobal = true;
            volume.weight = 0f;

            GameObject saved = PrefabUtility.SaveAsPrefabAsset(root, assetPath, out bool succeeded);
            if (succeeded)
                Debug.Log("回復Volumeの参照を修復しました。シーン上のPlayer Healthを確認してください。", saved);
            else
                Debug.LogError($"回復VolumeのPrefabを保存できませんでした。{assetPath}");
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    // プロジェクト内の配布対象Prefabを選んでいるときだけメニューを使えるようにする。
    [MenuItem(MENU_PATH, true)]
    private static bool ValidateRepairSelected() => !string.IsNullOrEmpty(GetSelectedPath());

    // Murajiの回復専用Prefabに対象を絞り、シーン上のオブジェクトには干渉しない。
    private static string GetSelectedPath()
    {
        if (!(Selection.activeObject is GameObject selected) ||
            PrefabUtility.GetPrefabAssetType(selected) != PrefabAssetType.Regular)
            return null;

        string path = AssetDatabase.GetAssetPath(selected);
        return path.StartsWith("Assets/_Sandbox/Muraji/", System.StringComparison.Ordinal) &&
            Path.GetFileNameWithoutExtension(path) == PREFAB_NAME ? path : null;
    }

    // 参照が有効な専用Profileは再利用し、既存のIntensityを維持する。
    private static bool IsRecoveryProfile(VolumeProfile profile) =>
        profile != null && profile.components.Count == 1 &&
        profile.components[0] is PlayerAutoRecoveryScreenOverride recovery && recovery != null;

    // 欠損したProfileは残し、現在の型を使って新しい回復専用Profileを保存する。
    private static VolumeProfile CreateRecoveryProfile(string prefabPath)
    {
        string folder = Path.GetDirectoryName(prefabPath).Replace('\\', '/');
        string path = AssetDatabase.GenerateUniqueAssetPath($"{folder}/PlayerAutoRecoveryScreenProfile.asset");
        var profile = ScriptableObject.CreateInstance<VolumeProfile>();
        AssetDatabase.CreateAsset(profile, path);

        var recovery = profile.Add<PlayerAutoRecoveryScreenOverride>(true);
        recovery.intensity.value = 1f;
        AssetDatabase.AddObjectToAsset(recovery, profile);
        EditorUtility.SetDirty(profile);
        AssetDatabase.SaveAssetIfDirty(profile);
        return profile;
    }
}
