#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

// ギミックの設定を、実行時に読み込める配置と型に戻す。
internal static class GimmickSoundDataRepair
{
    private const string ROOT = "Assets/_Sandbox/Muraji";
    private const string RESOURCE_KEY = "Muraji/Audio/GimmickSoundData";
    private const string DESTINATION = ROOT + "/Resources/" + RESOURCE_KEY + ".asset";
    private const string ORIGINAL_SCRIPT_GUID = "24d6de0d660145ea8456336cdf6d39a9";
    private const string MENU = "Tools/Muraji/SE/ギミックSE設定を復旧";

    // 編集モードでだけアセットを移動・作成する。
    [MenuItem(MENU, true)]
    private static bool CanRepair() => !EditorApplication.isPlayingOrWillChangePlaymode;

    // 既存の設定を優先して復旧し、見つからない場合は同梱の音源を割り当てる。
    [MenuItem(MENU)]
    private static void Repair()
    {
        var allPaths = AssetDatabase.GetAllAssetPaths();
        string suffix = "/Resources/" + RESOURCE_KEY + ".asset";
        var resourceMatches = allPaths.Where(path => path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (resourceMatches.Length > 1)
        {
            Debug.LogError("[GimmickSE] 読み込み名が重複しています。使用しない設定をResourcesの外へ移してください。\n" +
                string.Join("\n", resourceMatches));
            return;
        }

        var current = Resources.Load<GimmickSoundData>(RESOURCE_KEY);
        if (current)
        {
            SelectAndReport(current);
            return;
        }

        string existingPath = FindExistingAsset(allPaths);
        if (existingPath == null) return;

        GimmickSoundData data;
        if (existingPath.Length > 0)
        {
            data = LoadOrRepairScriptReference(existingPath);
            if (!data) return;

            if (existingPath != DESTINATION)
            {
                EnsureAssetFolder(Path.GetDirectoryName(DESTINATION).Replace('\\', '/'));
                string error = AssetDatabase.MoveAsset(existingPath, DESTINATION);
                if (!string.IsNullOrEmpty(error))
                {
                    Debug.LogError($"[GimmickSE] 設定を移動できませんでした。{error}", data);
                    return;
                }
            }
        }
        else
        {
            if (File.Exists(DESTINATION) || resourceMatches.Length > 0)
            {
                Debug.LogError("[GimmickSE] 有効な設定を作成できません。既にある次のファイルをInspectorで確認してください。\n" +
                    (resourceMatches.Length > 0 ? resourceMatches[0] : DESTINATION));
                return;
            }
            data = CreateDefaultAsset();
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.ImportAsset(DESTINATION, ImportAssetOptions.ForceSynchronousImport);
        SelectAndReport(data);
    }

    // 既定の場所を優先し、同じ名前の設定が複数あるときは選択中のものを使う。
    private static string FindExistingAsset(string[] allPaths)
    {
        if (File.Exists(DESTINATION)) return DESTINATION;

        string selectedPath = AssetDatabase.GetAssetPath(Selection.activeObject);
        if (Selection.activeObject is GimmickSoundData && selectedPath.StartsWith(ROOT + "/", StringComparison.Ordinal))
            return selectedPath;

        var candidates = allPaths.Where(path => path.StartsWith(ROOT + "/", StringComparison.Ordinal) &&
            Path.GetFileName(path).Equals("GimmickSoundData.asset", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (candidates.Length == 1) return candidates[0];
        if (candidates.Length == 0) return "";

        Debug.LogError("[GimmickSE] 設定候補が複数あります。使う設定をProjectで選び、復旧メニューをもう一度実行してください。\n" +
            string.Join("\n", candidates));
        return null;
    }

    // ScriptのGUIDだけが外れている既存アセットを直す。Clip・音量・アセット自身のGUIDを保持する。
    private static GimmickSoundData LoadOrRepairScriptReference(string path)
    {
        var data = AssetDatabase.LoadAssetAtPath<GimmickSoundData>(path);
        if (data) return data;

        string yaml = File.ReadAllText(path);
        const string scriptPattern = @"(?m)^  m_Script: \{[^\r\n]*\}";
        var matches = Regex.Matches(yaml, scriptPattern);
        bool hasDataName = Regex.IsMatch(yaml, @"(?m)^  m_Name: GimmickSoundData\r?$");
        bool hasType = yaml.Contains("::GimmickSoundData") ||
            (matches.Count == 1 && matches[0].Value.Contains(ORIGINAL_SCRIPT_GUID));
        if (matches.Count != 1 || !hasDataName || !hasType ||
            !yaml.Contains("  battleAreaEntry:") || !yaml.Contains("  damageFloorContact:"))
        {
            Debug.LogError($"[GimmickSE] 設定の形式を確認できなかったため保存内容を保持しました。{path}");
            return null;
        }

        string scriptGuid = FindScriptGuid();
        if (string.IsNullOrEmpty(scriptGuid))
        {
            Debug.LogError("[GimmickSE] クラスに対応するGimmickSoundData.csが見つかりません。");
            return null;
        }

        string replacement = $"  m_Script: {{fileID: 11500000, guid: {scriptGuid}, type: 3}}";
        var match = matches[0];
        File.WriteAllText(path, yaml.Substring(0, match.Index) + replacement + yaml.Substring(match.Index + match.Length));
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
        data = AssetDatabase.LoadAssetAtPath<GimmickSoundData>(path);
        if (!data)
        {
            File.WriteAllText(path, yaml);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            Debug.LogError($"[GimmickSE] Script参照を書き直しても読み込めなかったため、元の内容を復元しました。{path}");
        }
        return data;
    }

    // ファイル名が同じ別の型を拾わないよう、Unityが認識したクラスを確認する。
    private static string FindScriptGuid()
    {
        foreach (string guid in AssetDatabase.FindAssets("GimmickSoundData t:MonoScript", new[] { ROOT }))
        {
            var script = AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(guid));
            if (script && script.GetClass() == typeof(GimmickSoundData)) return guid;
        }
        return null;
    }

    // アセットが一つもない場合に限り、UnityのAPIで正しいScript参照を持つ設定を作る。
    private static GimmickSoundData CreateDefaultAsset()
    {
        EnsureAssetFolder(Path.GetDirectoryName(DESTINATION).Replace('\\', '/'));
        var data = ScriptableObject.CreateInstance<GimmickSoundData>();
        var serialized = new SerializedObject(data);
        SetDefault(serialized, "battleAreaEntry", ROOT + "/Sound/SE/BattelArea/SE_Stage_AlartAmbienceLoop.wav");
        SetDefault(serialized, "doorOpen", ROOT + "/Sound/SE/Gimmick/SE_Gimmick_DoorOpen.wav");
        SetDefault(serialized, "doorClose", ROOT + "/Sound/SE/Gimmick/SE_Gimmick_DoorClose.wav");
        SetDefault(serialized, "damageFloorContact", ROOT + "/Sound/SE/Gimmick/SE_Gimmick_DamageFloorContact.wav");
        SetDefault(serialized, "goal", ROOT + "/Sound/SE/Gimmick/SE_Gimmick_Goal.wav");
        serialized.ApplyModifiedPropertiesWithoutUndo();
        AssetDatabase.CreateAsset(data, DESTINATION);
        return data;
    }

    // 同梱音源が読み込める場合だけClip欄を設定する。個別の音量は初期値を使う。
    private static void SetDefault(SerializedObject data, string field, string path)
    {
        var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(path);
        if (clip)
            data.FindProperty(field).FindPropertyRelative("clip").objectReferenceValue = clip;
        else
            Debug.LogWarning($"[GimmickSE] Clipが見つかりません。{path}");
    }

    // Unity上でまだ存在しない親フォルダだけを追加する。
    private static void EnsureAssetFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureAssetFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
    }

    // 実行時と同じキーで読めることを確認してから結果を表示する。
    private static void SelectAndReport(GimmickSoundData data)
    {
        Selection.activeObject = data;
        EditorGUIUtility.PingObject(data);
        var loaded = Resources.Load<GimmickSoundData>(RESOURCE_KEY);
        if (loaded != data)
        {
            Debug.LogError("[GimmickSE] アセットは確認できましたが、Resourcesからの読み込みを確認できません。パスと重複を確認してください。", data);
            return;
        }

        var serialized = new SerializedObject(data);
        var fields = new[] { "battleAreaEntry", "doorOpen", "doorClose", "damageFloorContact", "goal" };
        int playable = fields.Count(field =>
        {
            var cue = serialized.FindProperty(field);
            return cue.FindPropertyRelative("clip").objectReferenceValue != null &&
                cue.FindPropertyRelative("volume").floatValue > 0f;
        });
        Debug.Log($"[GimmickSE] 読み込み確認OK。再生できるClip {playable}/{fields.Length}。{AssetDatabase.GetAssetPath(data)}", data);
    }
}
#endif
