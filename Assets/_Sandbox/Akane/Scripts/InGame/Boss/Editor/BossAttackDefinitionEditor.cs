using UnityEditor;
using UnityEngine;

namespace Project.InGame.Boss.Editor
{
    /// <summary>
    /// 攻撃種類に応じた設定をInspectorへ表示する。
    /// </summary>
    [CustomEditor(typeof(BossAttackDefinition))]
    public sealed class BossAttackDefinitionEditor : UnityEditor.Editor
    {
        private SerializedProperty typeProperty;
        private SerializedProperty rangeProperty;
        private SerializedProperty usePreferredDistanceProperty;
        private SerializedProperty minPreferredDistanceProperty;
        private SerializedProperty maxPreferredDistanceProperty;
        private SerializedProperty distanceToleranceProperty;
        private SerializedProperty recoveryTimeProperty;
        private SerializedProperty knockbackPowerProperty;

        private SerializedProperty animatorStateProperty;
        private SerializedProperty noShieldAnimatorStateProperty;
        private SerializedProperty useAnimationEventsProperty;
        private SerializedProperty parametersProperty;
        private SerializedProperty preparationEffectProperty;
        private SerializedProperty activeEffectProperty;

        private void OnEnable()
        {
            typeProperty =
                serializedObject.FindProperty("type");

            rangeProperty =
                serializedObject.FindProperty("range");

            usePreferredDistanceProperty =
                serializedObject.FindProperty("usePreferredDistance");

            minPreferredDistanceProperty =
                serializedObject.FindProperty("minPreferredDistance");

            maxPreferredDistanceProperty =
                serializedObject.FindProperty("maxPreferredDistance");

            distanceToleranceProperty =
                serializedObject.FindProperty("distanceTolerance");

            recoveryTimeProperty =
                serializedObject.FindProperty("recoveryTime");
            knockbackPowerProperty = serializedObject.FindProperty("knockbackPower");

            animatorStateProperty =
                serializedObject.FindProperty("animatorState");

            noShieldAnimatorStateProperty =
                serializedObject.FindProperty("noShieldAnimatorState");
            useAnimationEventsProperty = serializedObject.FindProperty("useAnimationEvents");

            parametersProperty =
                serializedObject.FindProperty("parameters");

            preparationEffectProperty = serializedObject.FindProperty("preparationEffect");
            activeEffectProperty = serializedObject.FindProperty("activeEffect");
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            EditorGUI.BeginChangeCheck();

            EditorGUILayout.PropertyField(
                typeProperty,
                new GUIContent("攻撃種類"));

            bool typeChanged = EditorGUI.EndChangeCheck();

            BossAttackType selectedType =
                (BossAttackType)typeProperty.enumValueIndex;

            // 攻撃種類と専用設定を一致させる。
            if (typeChanged)
            {
                parametersProperty.managedReferenceValue =
                    BossAttackParameters.Create(selectedType);
            }
            else if (parametersProperty.managedReferenceValue
                     is not BossAttackParameters current ||
                     current.Type != selectedType)
            {
                EditorGUILayout.HelpBox(
                    "攻撃固有の設定が未作成、または種類と一致していません。",
                    MessageType.Warning);

                if (GUILayout.Button("現在の種類の設定を作成"))
                {
                    parametersProperty.managedReferenceValue =
                        BossAttackParameters.Create(selectedType);
                }
            }

            DrawRangeSettings();

            EditorGUILayout.Space();

            EditorGUILayout.LabelField(
                "共通設定",
                EditorStyles.boldLabel);

            EditorGUILayout.PropertyField(
                recoveryTimeProperty,
                new GUIContent("攻撃後硬直時間"));
            EditorGUILayout.PropertyField(knockbackPowerProperty, new GUIContent("ノックバックの強さ",
                "プレイヤーが命中情報から参照する値です。0はノックバックなし。"));

            EditorGUILayout.Space();

            EditorGUILayout.LabelField(
                "アニメーション設定",
                EditorStyles.boldLabel);

            EditorGUILayout.PropertyField(
                animatorStateProperty,
                new GUIContent("通常ステート"));

            EditorGUILayout.PropertyField(useAnimationEventsProperty,
                new GUIContent("Animation Eventで同期", "クリップの OnBossAnimationEvent で攻撃の進行を制御します。"));

            bool requiresShield =
                selectedType == BossAttackType.ShieldBash ||
                selectedType == BossAttackType.ShieldThrow;

            if (!requiresShield)
            {
                EditorGUILayout.PropertyField(
                    noShieldAnimatorStateProperty,
                    new GUIContent("盾なしステート"));
            }

            EditorGUILayout.HelpBox(
                "通常ステートが空欄の場合は仮モーションを使用します。\n" +
                "盾なしステートが空欄の場合は通常ステートを使用します。",
                MessageType.Info);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("エフェクト", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(preparationEffectProperty, new GUIContent("準備開始"), true);
            string activeEffectLabel = selectedType switch
            {
                BossAttackType.ShieldBash => "落下開始",
                BossAttackType.ShieldThrow => "盾を放した時",
                BossAttackType.Laser => "レーザー発射ごと",
                _ => "攻撃開始"
            };
            EditorGUILayout.PropertyField(activeEffectProperty, new GUIContent(activeEffectLabel), true);

            if (parametersProperty.managedReferenceValue != null)
            {
                EditorGUILayout.Space();

                EditorGUILayout.LabelField(
                    "攻撃固有の設定",
                    EditorStyles.boldLabel);

                SerializedProperty version = parametersProperty.FindPropertyRelative("tuningVersion");
                if (version != null && version.intValue < 1)
                    EditorGUILayout.HelpBox("旧Prefabの設定が優先されます。Tools/Boss/Migrate Selected Boss Tuning で移行してください。", MessageType.Warning);

                if (selectedType == BossAttackType.VerticalSlash)
                    DrawVerticalSlashParameters();
                else
                    EditorGUILayout.PropertyField(parametersProperty, GUIContent.none, true);
            }

            serializedObject.ApplyModifiedProperties();
        }

        /// <summary>
        /// 射程と適正距離の設定を表示する。
        /// </summary>
        private void DrawVerticalSlashParameters()
        {
            SerializedProperty current = parametersProperty.Copy();
            SerializedProperty end = current.GetEndProperty();
            SerializedProperty mode = parametersProperty.FindPropertyRelative("dropMode");
            bool enterChildren = true;
            while (current.NextVisible(enterChildren) && !SerializedProperty.EqualContents(current, end))
            {
                enterChildren = false;
                if (current.name == "dropDistance" && mode != null && mode.enumValueIndex == (int)VerticalSlashDropMode.Anchor)
                    EditorGUILayout.PropertyField(current, new GUIContent("Anchor未設定時の距離"), true);
                else
                    EditorGUILayout.PropertyField(current, true);
            }
            if (mode != null && mode.enumValueIndex == (int)VerticalSlashDropMode.Anchor)
                EditorGUILayout.HelpBox("下端AnchorはPrefab側の参照を使用します。未設定の場合は距離設定を使用します。", MessageType.Info);
        }

        private void DrawRangeSettings()
        {
            EditorGUILayout.Space();

            EditorGUILayout.LabelField(
                "射程と移動",
                EditorStyles.boldLabel);

            EditorGUILayout.PropertyField(
                rangeProperty,
                new GUIContent("最大射程"));

            rangeProperty.floatValue = Mathf.Max(
                0.01f,
                rangeProperty.floatValue);

            EditorGUILayout.PropertyField(
                usePreferredDistanceProperty,
                new GUIContent("適正射程を使用"));

            if (!usePreferredDistanceProperty.boolValue)
            {
                EditorGUILayout.HelpBox(
                    "最大射程に入るまで接近します。\n" +
                    "射程内での距離調整や後退は行いません。",
                    MessageType.Info);

                return;
            }

            EditorGUI.indentLevel++;

            EditorGUILayout.PropertyField(
                minPreferredDistanceProperty,
                new GUIContent("適正射程の下限"));

            EditorGUILayout.PropertyField(
                maxPreferredDistanceProperty,
                new GUIContent("適正射程の上限"));

            float range = rangeProperty.floatValue;

            float minDistance = Mathf.Clamp(
                minPreferredDistanceProperty.floatValue,
                0f,
                range);

            float maxDistance = Mathf.Clamp(
                maxPreferredDistanceProperty.floatValue,
                minDistance,
                range);

            EditorGUILayout.MinMaxSlider(
                new GUIContent("適正射程範囲"),
                ref minDistance,
                ref maxDistance,
                0f,
                range);

            minPreferredDistanceProperty.floatValue =
                minDistance;

            maxPreferredDistanceProperty.floatValue =
                maxDistance;

            EditorGUILayout.PropertyField(
                distanceToleranceProperty,
                new GUIContent("到達許容誤差"));

            distanceToleranceProperty.floatValue = Mathf.Max(
                0.01f,
                distanceToleranceProperty.floatValue);

            EditorGUI.indentLevel--;

            DrawRangePreview(
                range,
                minDistance,
                maxDistance);

            EditorGUILayout.HelpBox(
                $"攻撃選択時に {minDistance:F2} ～ " +
                $"{maxDistance:F2} の範囲で目標距離を抽選します。",
                MessageType.Info);
        }

        /// <summary>
        /// 最大射程と適正射程の関係を表示する。
        /// </summary>
        private void DrawRangePreview(
            float range,
            float minDistance,
            float maxDistance)
        {
            Rect rect = GUILayoutUtility.GetRect(
                10f,
                20f,
                GUILayout.ExpandWidth(true));

            EditorGUI.DrawRect(
                rect,
                new Color(0.25f, 0.25f, 0.25f));

            float minRatio = minDistance / range;
            float maxRatio = maxDistance / range;

            Rect preferredRect = new Rect(
                rect.x + rect.width * minRatio,
                rect.y,
                Mathf.Max(
                    1f,
                    rect.width * (maxRatio - minRatio)),
                rect.height);

            EditorGUI.DrawRect(
                preferredRect,
                new Color(0.18f, 0.65f, 0.35f));

            GUI.Label(
                rect,
                $"{minDistance:F2} ～ {maxDistance:F2} / {range:F2}",
                EditorStyles.centeredGreyMiniLabel);
        }
    }
}
