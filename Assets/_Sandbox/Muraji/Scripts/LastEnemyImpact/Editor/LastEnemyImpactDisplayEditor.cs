using UnityEditor;
using UnityEngine;

// シーンの参照を編集し、旧コンポーネントに保存された演出設定をアセットへ移す。
[CustomEditor(typeof(LastEnemyImpactDisplay))]
public sealed class LastEnemyImpactDisplayEditor : Editor
{
    // 設定アセットの参照を表示し、移行が必要なときだけ作成ボタンを出す。
    public override void OnInspectorGUI()
    {
        serializedObject.Update();
        DrawPropertiesExcluding(serializedObject, "opacityThreshold", "delayFrames", "sequence");
        serializedObject.ApplyModifiedProperties();

        SerializedProperty settings = serializedObject.FindProperty("settings");
        if (settings.objectReferenceValue != null) return;

        EditorGUILayout.HelpBox("このコンポーネントに保存されている設定を使用しています。シーンごとに調整するには、設定アセットを割り当ててください。",
            MessageType.Info);
        if (GUILayout.Button("現在の設定からアセットを作成して割り当て"))
            CreateSettings(settings);
    }

    // 現在のシーンに保存されたしきい値・待ち・再生順を、新規アセットへコピーする。
    private void CreateSettings(SerializedProperty settings)
    {
        var display = (LastEnemyImpactDisplay)target;
        string sceneName = display.gameObject.scene.name;
        string defaultName = string.IsNullOrEmpty(sceneName) ? "LastEnemyImpactSettings" : $"{sceneName}_LastEnemyImpactSettings";
        string path = EditorUtility.SaveFilePanelInProject("インパクトフレーム設定を作成", defaultName, "asset",
            "このシーンで使う設定アセットの保存先を選んでください。");
        if (string.IsNullOrEmpty(path)) return;

        var asset = CreateInstance<LastEnemyImpactSettings>();
        using (var assetProperties = new SerializedObject(asset))
        {
            assetProperties.CopyFromSerializedProperty(serializedObject.FindProperty("opacityThreshold"));
            assetProperties.CopyFromSerializedProperty(serializedObject.FindProperty("delayFrames"));

            SerializedProperty previousSteps = serializedObject.FindProperty("sequence");
            SerializedProperty assetSteps = assetProperties.FindProperty("sequence");
            assetSteps.arraySize = previousSteps.arraySize;
            for (int i = 0; i < previousSteps.arraySize; i++)
            {
                SerializedProperty from = previousSteps.GetArrayElementAtIndex(i);
                SerializedProperty to = assetSteps.GetArrayElementAtIndex(i);
                to.FindPropertyRelative("kind").intValue = from.FindPropertyRelative("kind").intValue;
                to.FindPropertyRelative("frames").intValue = from.FindPropertyRelative("frames").intValue;
            }
            assetProperties.ApplyModifiedPropertiesWithoutUndo();
        }

        AssetDatabase.CreateAsset(asset, AssetDatabase.GenerateUniqueAssetPath(path));
        settings.objectReferenceValue = asset;
        serializedObject.ApplyModifiedProperties();
        Selection.activeObject = asset;
    }
}
