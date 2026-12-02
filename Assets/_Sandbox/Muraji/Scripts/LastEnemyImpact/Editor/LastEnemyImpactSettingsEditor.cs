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
        steps.elementHeightCallback = index =>
        {
            var item = sequence.GetArrayElementAtIndex(index);
            return Rows(item) * (EditorGUIUtility.singleLineHeight + EditorGUIUtility.standardVerticalSpacing) + 5f;
        };
        steps.onAddCallback = list =>
        {
            int index = sequence.arraySize++;
            SerializedProperty item = sequence.GetArrayElementAtIndex(index);
            item.FindPropertyRelative("kind").enumValueIndex = 0;
            item.FindPropertyRelative("frames").intValue = 1;
            item.FindPropertyRelative("selectSubjects").boolValue = false;
            item.FindPropertyRelative("subjects").intValue = (int)LastEnemyImpactDisplay.DEFAULT_SUBJECTS;
            item.FindPropertyRelative("filterLayers").boolValue = false;
            item.FindPropertyRelative("visibleLayers").intValue = -1;
            item.FindPropertyRelative("zoomIn").boolValue = false;
            item.FindPropertyRelative("zoomMultiplier").floatValue = 1.25f;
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

    // 対象の形が映るコマだけに、選択とレイヤー設定を表示する。
    private static bool HasMask(SerializedProperty item)
    {
        var kind = (LastEnemyImpactDisplay.FrameKind)item.FindPropertyRelative("kind").intValue;
        return LastEnemyImpactDisplay.UsesSubjects(kind);
    }

    // 開いている設定に合わせて並べ替えリストの各行に高さを確保する。
    private static int Rows(SerializedProperty item)
    {
        int rows = 1;
        bool mask = HasMask(item);
        if (mask)
        {
            rows++;
            if (item.FindPropertyRelative("selectSubjects").boolValue) rows++;
        }
        if (mask || LastEnemyImpactDisplay.UsesGameplayView((LastEnemyImpactDisplay.FrameKind)item.FindPropertyRelative("kind").intValue))
        {
            rows += item.FindPropertyRelative("filterLayers").boolValue ? 2 : 1;
            rows += item.FindPropertyRelative("zoomIn").boolValue ? 2 : 1;
        }
        return rows;
    }

    // 再生順、描画フレーム数、対象、拡大率を同じコマの中で編集する。
    private void DrawStep(Rect rect, int index, bool active, bool focused)
    {
        int start = delay.intValue;
        for (int i = 0; i < index; i++)
            start += Mathf.Max(1, sequence.GetArrayElementAtIndex(i).FindPropertyRelative("frames").intValue);
        var item = sequence.GetArrayElementAtIndex(index);
        var duration = item.FindPropertyRelative("frames");
        rect.y += 2f;
        rect.height = EditorGUIUtility.singleLineHeight;
        Rect field = rect;
        field.width = rect.width * 0.27f;
        EditorGUI.LabelField(field, $"{start}～{start + Mathf.Max(1, duration.intValue) - 1} F");
        field.x += field.width;
        field.width = rect.width * 0.50f;
        EditorGUI.PropertyField(field, item.FindPropertyRelative("kind"), GUIContent.none);
        field.x += field.width + 3f;
        field.width = rect.width * 0.23f - 3f;
        duration.intValue = Mathf.Max(1, EditorGUI.IntField(field, duration.intValue));

        // 次の行にラベル付きの設定欄を描く。
        SerializedProperty Next(string name, string label, string hint)
        {
            rect.y += rect.height + EditorGUIUtility.standardVerticalSpacing;
            var property = item.FindPropertyRelative(name);
            EditorGUI.PropertyField(rect, property, new GUIContent(label, hint));
            return property;
        }

        bool mask = HasMask(item);
        if (mask)
        {
            bool wasSelecting = item.FindPropertyRelative("selectSubjects").boolValue;
            if (Next("selectSubjects", "表示対象を指定", "オフでは従来のキャラクター・エフェクト・追加対象を表示します。").boolValue)
            {
                var groups = item.FindPropertyRelative("subjects");
                if (!wasSelecting && groups.intValue == 0)
                    groups.intValue = (int)LastEnemyImpactDisplay.DEFAULT_SUBJECTS;
                Next("subjects", "表示対象", "このコマに映すグループを選びます。");
            }
        }
        if (mask || LastEnemyImpactDisplay.UsesGameplayView((LastEnemyImpactDisplay.FrameKind)item.FindPropertyRelative("kind").intValue))
        {
            bool wasFiltering = item.FindPropertyRelative("filterLayers").boolValue;
            if (Next("filterLayers", "レイヤーで絞る", "描画するオブジェクトのレイヤーを選べます。").boolValue)
            {
                var layers = item.FindPropertyRelative("visibleLayers");
                if (!wasFiltering && layers.intValue == 0) layers.intValue = -1;
                Next("visibleLayers", "表示レイヤー", "Rendererが付いたオブジェクトのLayerを使います。");
            }
            var zoom = item.FindPropertyRelative("zoomIn");
            bool previous = zoom.boolValue;
            if (Next("zoomIn", "ズームイン", "このコマを画面中央に向けて拡大します。").boolValue)
            {
                var factor = item.FindPropertyRelative("zoomMultiplier");
                if (!previous && factor.floatValue < 1f) factor.floatValue = 1.25f;
                Next("zoomMultiplier", "拡大率", "1で等倍、1.5で1.5倍です。");
            }
        }
    }
}
