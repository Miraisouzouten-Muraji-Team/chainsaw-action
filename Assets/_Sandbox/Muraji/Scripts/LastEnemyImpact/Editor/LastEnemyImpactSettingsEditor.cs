using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

// 再生順をドラッグで編集し、各区間の開始・終了フレームを確認する専用Inspector。
[CustomEditor(typeof(LastEnemyImpactSettings))]
public sealed class LastEnemyImpactSettingsEditor : Editor
{
    private ReorderableList steps;
    private SerializedProperty sequence;
    private SerializedProperty delay;

    // 編集する配列と各行の表示を設定する。
    private void OnEnable()
    {
        sequence = serializedObject.FindProperty("sequence");
        delay = serializedObject.FindProperty("delayFrames");
        steps = new ReorderableList(serializedObject, sequence, true, true, true, true);
        steps.drawHeaderCallback = rect => EditorGUI.LabelField(rect, "再生順（命中フレームを0として表示）");
        steps.drawElementCallback = DrawStep;
        steps.onAddCallback = list =>
        {
            int index = sequence.arraySize++;
            SerializedProperty item = sequence.GetArrayElementAtIndex(index);
            item.FindPropertyRelative("kind").enumValueIndex = 0;
            item.FindPropertyRelative("frames").intValue = 1;
            list.index = index;
        };
    }

    // 参照・開始タイミングと並べ替え可能な再生順を描画する。
    public override void OnInspectorGUI()
    {
        serializedObject.Update();
        DrawPropertiesExcluding(serializedObject, "m_Script", "sequence");
        steps.DoLayoutList();
        serializedObject.ApplyModifiedProperties();
    }

    // 指定区間の開始番号・種類・表示フレーム数を一行に表示する。
    private void DrawStep(Rect rect, int index, bool active, bool focused)
    {
        int start = delay.intValue;
        for (int i = 0; i < index; i++)
            start += Mathf.Max(1, sequence.GetArrayElementAtIndex(i).FindPropertyRelative("frames").intValue);
        SerializedProperty item = sequence.GetArrayElementAtIndex(index);
        SerializedProperty duration = item.FindPropertyRelative("frames");
        rect.height = EditorGUIUtility.singleLineHeight;
        float width = rect.width;
        rect.width = width * 0.33f;
        EditorGUI.LabelField(rect, $"{start}～{start + Mathf.Max(1, duration.intValue) - 1} F");
        rect.x += rect.width;
        rect.width = width * 0.44f;
        EditorGUI.PropertyField(rect, item.FindPropertyRelative("kind"), GUIContent.none);
        rect.x += rect.width + 3f;
        rect.width = width * 0.23f - 3f;
        duration.intValue = Mathf.Max(1, EditorGUI.IntField(rect, duration.intValue));
    }
}
