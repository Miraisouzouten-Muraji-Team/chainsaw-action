using UnityEditor;
using UnityEngine;

[CustomEditor(typeof(EnemyCutPieceBurst))]
[CanEditMultipleObjects]
public sealed class EnemyCutPieceBurstEditor : Editor
{
    private bool showLegacySettings;

    public override void OnInspectorGUI()
    {
        serializedObject.Update();
        using (new EditorGUI.DisabledScope(true))
        {
            EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Script"));
        }

        SerializedProperty mode = DrawField("burstMode", "吹き飛ばし方式");
        if (!mode.hasMultipleDifferentValues)
        {
            if ((EnemyCutPieceBurstMode)mode.intValue == EnemyCutPieceBurstMode.Standard)
            {
                DrawStandardSettings();
            }
            else
            {
                DrawLaunchSettings((EnemyCutPieceBurstMode)mode.intValue);
            }
        }

        serializedObject.ApplyModifiedProperties();
    }

    private void DrawStandardSettings()
    {
        SerializedProperty enhancement = DrawField("enhanceStandardBurst", "通常攻撃時の回転・飛散を調整");
        DrawLegacyFlight();
        if (enhancement.hasMultipleDifferentValues)
        {
            return;
        }

        if (enhancement.boolValue)
        {
            DrawSpinAndVariation();
            showLegacySettings = EditorGUILayout.Foldout(showLegacySettings, "弱攻撃食い込み時の回転", true);
            if (showLegacySettings)
            {
                DrawLegacyTorque();
            }
        }
        else
        {
            DrawLegacyTorque();
        }
    }

    private void DrawLaunchSettings(EnemyCutPieceBurstMode mode)
    {
        DrawField("launchImpulse", "飛散インパルス");
        DrawField("launchAngle", "飛散角度（度）");
        DrawField("upwardImpulse", "追加の上向きインパルス");
        DrawField("maximumLaunchSpeed", "飛散初速上限（m/s）");
        if (mode == EnemyCutPieceBurstMode.UpperBodyLaunch)
        {
            DrawField("toppleAngularSpeed", "下半身の転倒開始角速度（rad/s）");
        }
        else
        {
            DrawField("facingRoot", "正面の基準");
        }

        DrawSpinAndVariation();

        EditorGUILayout.Space();
        showLegacySettings = EditorGUILayout.Foldout(showLegacySettings, "弱攻撃食い込み・追加死亡 Piece の設定", true);
        if (showLegacySettings)
        {
            DrawLegacyFlight();
            DrawLegacyTorque();
        }
    }

    private void DrawSpinAndVariation()
    {
        EditorGUILayout.Space();
        EditorGUILayout.LabelField("初期回転", EditorStyles.boldLabel);
        DrawField("minimumAngularSpeed", "最小目標角速度（rad/s）");
        DrawField("maximumAngularSpeed", "最大目標角速度（rad/s）");
        DrawField("angularSpeedLimit", "角速度上限（rad/s）");

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("ランダム幅", EditorStyles.boldLabel);
        DrawField("launchAngleVariation", "飛散角度の幅（±度）");
        DrawField("launchImpulseVariation", "飛散インパルスの幅（割合）");
        DrawField("angularSpeedVariation", "角速度の幅（割合）");
        DrawField("spinAxisVariation", "回転軸の最大傾き（度）");
    }

    private void DrawLegacyFlight()
    {
        DrawField("burstImpulse", "従来の飛散インパルス");
        DrawField("burstVelocityDecayDuration", "飛散速度の減衰時間（秒）");
        DrawField("burstVelocityDecayCurve", "飛散速度の減衰カーブ");
    }

    private void DrawLegacyTorque()
    {
        DrawField("minimumTorqueImpulse", "従来の最小回転インパルス");
        DrawField("maximumTorqueImpulse", "従来の最大回転インパルス");
    }

    private SerializedProperty DrawField(string name, string label)
    {
        SerializedProperty property = serializedObject.FindProperty(name);
        EditorGUILayout.PropertyField(property, new GUIContent(label, property.tooltip), true);
        return property;
    }
}
