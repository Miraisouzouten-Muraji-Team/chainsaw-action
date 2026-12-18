using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Project.InGame.Boss.Editor
{
    /// <summary>旧Prefabの実効値を専用の調整アセットに移す。共有元アセットは変更しない。</summary>
    public static class BossTuningMigrationEditor
    {
        private const string MENU = "Tools/Boss/Migrate Selected Boss Tuning";
        private const string DATA_FOLDER = "Assets/_Sandbox/Akane/Data";

        [MenuItem(MENU, true)]
        private static bool ValidateMigration()
        {
            return !EditorApplication.isPlayingOrWillChangePlaymode &&
                Selection.activeGameObject != null &&
                Selection.activeGameObject.GetComponentInParent<BossController>(true) != null;
        }

        [MenuItem(MENU)]
        private static void MigrateSelected()
        {
            BossController boss = Selection.activeGameObject.GetComponentInParent<BossController>(true);
            var pending = new List<ScriptableObject>();
            var createdPaths = new List<string>();
            bool assigned = false;
            try
            {
                var bossData = new SerializedObject(boss);
                var source = Property(bossData, "parameters").objectReferenceValue as BossParameters;
                if (source != null && source.HasMigratedTuning && AllAttacksMigrated(boss))
                {
                    EditorUtility.DisplayDialog("Boss Tuning", "このボスは移行済みです。", "OK");
                    return;
                }

                if (!EditorUtility.DisplayDialog("Boss Tuning",
                        "選択したボス専用の設定アセットを作成し、旧設定を転記します。共有元は変更しません。続行しますか？",
                        "移行", "キャンセル"))
                    return;

                BossParameters copy = source != null ? Object.Instantiate(source) : ScriptableObject.CreateInstance<BossParameters>();
                copy.name = boss.name + " Parameters";
                pending.Add(copy);
                var data = new SerializedObject(copy);
                if (source == null)
                    CopyLegacyBoss(boss, bossData, data);
                if (source == null || !source.HasMigratedTuning)
                    CopyAdditionalBoss(boss, bossData, data);

                var definitions = new List<BossAttackDefinition>(boss.AttackDefinitions);
                var migrated = new Dictionary<BossAttackDefinition, BossAttackDefinition>();
                for (int i = 0; i < definitions.Count; i++)
                {
                    BossAttackDefinition definition = definitions[i];
                    if (definition == null) continue;
                    if (!definition.IsConfigured)
                        throw new InvalidOperationException(definition.name + ": 攻撃固有設定がありません。");
                    var attackData = new SerializedObject(definition);
                    if (Property(attackData, "parameters").FindPropertyRelative("tuningVersion").intValue >= 1)
                        continue;
                    if (!migrated.TryGetValue(definition, out BossAttackDefinition attack))
                    {
                        attack = Object.Instantiate(definition);
                        attack.name = boss.name + " " + definition.name;
                        pending.Add(attack);
                        CopyAttack(boss, attack);
                        migrated.Add(definition, attack);
                    }
                    definitions[i] = attack;
                }

                // すべての値の読み取りに成功してからアセットを作成する。
                foreach (ScriptableObject asset in pending)
                {
                    string safeName = asset.name.Replace('/', '_').Replace('\\', '_');
                    string path = AssetDatabase.GenerateUniqueAssetPath(DATA_FOLDER + "/" + safeName + ".asset");
                    AssetDatabase.CreateAsset(asset, path);
                    createdPaths.Add(path);
                }
                data.Update();
                SerializedProperty list = Property(data, "attackDefinitions");
                list.arraySize = definitions.Count;
                for (int i = 0; i < definitions.Count; i++)
                    list.GetArrayElementAtIndex(i).objectReferenceValue = definitions[i];
                Property(data, "tuningVersion").intValue = 1;
                data.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(copy);
                AssetDatabase.SaveAssets();

                Undo.RecordObject(boss, "Migrate Boss Tuning");
                bossData.Update();
                Property(bossData, "parameters").objectReferenceValue = copy;
                bossData.ApplyModifiedProperties();
                assigned = true;
                PrefabUtility.RecordPrefabInstancePropertyModifications(boss);
                EditorUtility.SetDirty(boss);
                if (boss.gameObject.scene.IsValid())
                    EditorSceneManager.MarkSceneDirty(boss.gameObject.scene);
                AssetDatabase.SaveAssets();
                EditorUtility.DisplayDialog("Boss Tuning", "移行が完了しました。Prefabまたはシーンを保存してください。", "OK");
            }
            catch (Exception exception)
            {
                if (!assigned)
                {
                    foreach (string path in createdPaths)
                        AssetDatabase.DeleteAsset(path);
                    foreach (ScriptableObject asset in pending)
                        if (asset != null && !EditorUtility.IsPersistent(asset)) Object.DestroyImmediate(asset);
                }
                Debug.LogException(exception, boss);
            }
        }

        private static bool AllAttacksMigrated(BossController boss)
        {
            foreach (BossAttackDefinition definition in boss.AttackDefinitions)
            {
                if (definition == null) continue;
                if (!definition.IsConfigured ||
                    Property(new SerializedObject(definition), "parameters").FindPropertyRelative("tuningVersion").intValue < 1)
                    return false;
            }
            return true;
        }

        private static void CopyLegacyBoss(BossController boss, SerializedObject source, SerializedObject data)
        {
            foreach (string name in new[] { "attackPower", "idleDuration", "moveSpeed", "noShieldIdleDuration",
                         "noShieldMoveSpeed", "blockedMoveTime", "maxDistanceAdjustmentTime" })
                CopyFloat(Property(source, name), Property(data, name));
            CopyFloat(Property(ComponentData<BossHealth>(boss), "maxHealth"), Property(data, "maxHealth"));
            var shield = ComponentData<BossShieldController>(boss);
            CopyFloat(Property(shield, "maxHealth"), Property(data, "shieldMaxHealth"));
            CopyFloat(Property(shield, "respawnTime"), Property(data, "shieldRespawnTime"));
            CopyFloat(Property(ComponentData<BossPhysicsMotor>(boss), "overheadClearance"), Property(data, "overheadClearance"));
            SerializedProperty facing = Property(source, "facing");
            CopyFloat(facing.FindPropertyRelative("deadZone"), Property(data, "turnDeadZone"));
            foreach (string name in new[] { "oppositeHoldTime", "turnCooldown", "finalCorrectionTime" })
                CopyFloat(facing.FindPropertyRelative(name), Property(data, name));
            Property(data, "maxTurnsPerCycle").intValue = facing.FindPropertyRelative("maxTurnsPerCycle").intValue;
        }

        private static void CopyAdditionalBoss(BossController boss, SerializedObject source, SerializedObject data)
        {
            CopyFloat(Property(source, "defeatHideDelay"), Property(data, "defeatHideDelay"));
            CopyFloat(Property(ComponentData<BossAttackTelegraph>(boss), "coreWarningLeadTime"), Property(data, "attackWarningLeadTime"));
            CopyFloat(Property(ComponentData<BossShieldController>(boss), "dissolveDuration"), Property(data, "shieldDissolveDuration"));
            CopyFloat(Property(ComponentData<BossAnimationController>(boss), "eventTimeout"), Property(data, "animationEventTimeout"));
            BossWeaponSweepProbe[] probes = boss.GetComponentsInChildren<BossWeaponSweepProbe>(true);
            int? samples = null;
            foreach (BossWeaponSweepProbe probe in probes)
            {
                int value = Property(new SerializedObject(probe), "sampleCount").intValue;
                if (samples.HasValue && samples.Value != value)
                    throw new InvalidOperationException("WeaponSweepProbeごとに異なるサンプル数が設定されています。");
                samples = value;
            }
            if (samples.HasValue) Property(data, "weaponSweepSamples").intValue = samples.Value;
            data.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void CopyAttack(BossController boss, BossAttackDefinition definition)
        {
            var data = new SerializedObject(definition);
            SerializedProperty parameters = Property(data, "parameters");
            switch (definition.Type)
            {
                case BossAttackType.VerticalSlash:
                {
                    var hitboxes = ComponentData<BossAttackHitboxController>(boss);
                    var range = ReferenceData(hitboxes, "verticalSlashRange");
                    parameters.FindPropertyRelative("hitboxRadius").floatValue = Mathf.Max(0.01f, definition.Range * 0.5f);
                    parameters.FindPropertyRelative("hitboxOffset").vector3Value = Vector3.zero;
                    parameters.FindPropertyRelative("hitboxLocalForward").vector3Value = Property(range, "localForward").vector3Value;
                    parameters.FindPropertyRelative("dropMode").enumValueIndex = Property(range, "dropEndAnchor").objectReferenceValue != null
                        ? (int)VerticalSlashDropMode.Anchor : (int)VerticalSlashDropMode.Distance;
                    CopyFloat(Property(range, "dropDistance"), parameters.FindPropertyRelative("dropDistance"));
                    CopyFloat(Property(range, "rectangleWidthPadding"), parameters.FindPropertyRelative("rectangleWidthPadding"));
                    CopyFloat(Property(ComponentData<BossAttackVisualController>(boss), "verticalSlashTrailLifetime"), parameters.FindPropertyRelative("trailLifetime"));
                    break;
                }
                case BossAttackType.Thrust:
                {
                    var visuals = ComponentData<BossAttackVisualController>(boss);
                    foreach (string name in new[] { "maxThrustTilt", "thrustDistance", "thrustPullbackDistance" })
                        CopyFloat(Property(visuals, name), parameters.FindPropertyRelative(name));
                    break;
                }
                case BossAttackType.ShieldBash:
                {
                    var hitboxes = ComponentData<BossAttackHitboxController>(boss);
                    CopyBox(hitboxes, "shieldBashHitbox", parameters.FindPropertyRelative("attackBox"));
                    BoxCollider shockwave = HitBox(hitboxes, "shockwaveHitbox");
                    parameters.FindPropertyRelative("shockwaveHeight").floatValue = shockwave.size.y;
                    parameters.FindPropertyRelative("shockwaveDepth").floatValue = shockwave.size.z;
                    break;
                }
                case BossAttackType.ShieldThrow:
                {
                    var motion = ComponentData<BossShieldMotionController>(boss);
                    foreach (string name in new[] { "groundRayHeight", "groundRayDistance" })
                        CopyFloat(Property(motion, name), parameters.FindPropertyRelative(name));
                    CopyBox(motion, "attackHitbox", parameters.FindPropertyRelative("attackBox"));
                    break;
                }
                case BossAttackType.Laser:
                {
                    var laser = ComponentData<BossLaserController>(boss);
                    var projectile = ReferenceData(laser, "projectilePrefab");
                    var shape = Property(projectile, "projectileShape").objectReferenceValue as CapsuleCollider;
                    if (shape == null) shape = ((Component)projectile.targetObject).GetComponent<CapsuleCollider>();
                    if (shape != null)
                    {
                        parameters.FindPropertyRelative("capsuleRadius").floatValue = shape.radius;
                        parameters.FindPropertyRelative("capsuleHeight").floatValue = shape.height;
                    }
                    CopyFloat(Property(projectile, "sweepRadius"), parameters.FindPropertyRelative("sweepRadius"));
                    parameters.FindPropertyRelative("projectileTravelDistance").floatValue = definition.Range;
                    break;
                }
                default:
                    throw new InvalidOperationException("未対応の攻撃: " + definition.Type);
            }
            parameters.FindPropertyRelative("tuningVersion").intValue = 1;
            data.ApplyModifiedPropertiesWithoutUndo();
        }

        private static SerializedProperty Property(SerializedObject data, string name)
        {
            return data.FindProperty(name) ?? throw new InvalidOperationException(data.targetObject.name + ": " + name + " がありません。");
        }

        private static SerializedObject ComponentData<T>(BossController boss) where T : Component
        {
            T component = boss.GetComponentInChildren<T>(true);
            if (component == null) throw new InvalidOperationException(typeof(T).Name + " がありません。");
            return new SerializedObject(component);
        }

        private static SerializedObject ReferenceData(SerializedObject source, string name)
        {
            Object reference = Property(source, name).objectReferenceValue;
            if (reference == null) throw new InvalidOperationException(name + " が未設定です。");
            return new SerializedObject(reference);
        }

        private static BoxCollider HitBox(SerializedObject source, string name)
        {
            var hitbox = Property(source, name).objectReferenceValue as BossAttackHitbox;
            if (hitbox == null || hitbox.HitCollider == null)
                throw new InvalidOperationException(name + " のBoxColliderがありません。");
            return hitbox.HitCollider;
        }

        private static void CopyBox(SerializedObject source, string name, SerializedProperty destination)
        {
            BoxCollider collider = HitBox(source, name);
            destination.FindPropertyRelative("size").vector3Value = collider.size;
            destination.FindPropertyRelative("center").vector3Value = collider.center;
        }

        private static void CopyFloat(SerializedProperty source, SerializedProperty destination)
        {
            destination.floatValue = source.floatValue;
        }
    }

    [CustomEditor(typeof(BossParameters))]
    public sealed class BossParametersEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            if (((BossParameters)target).HasMigratedTuning) return;
            EditorGUILayout.HelpBox("旧Prefabの設定が優先されます。既存ボスは移行メニューを、新規アセットは下の有効化ボタンを使用してください。", MessageType.Warning);
            if (GUILayout.Button("新規アセットとして追加設定を有効化") &&
                EditorUtility.DisplayDialog("Boss Tuning", "旧Prefab値は転記されません。現在のアセット値を使いますか？", "有効化", "キャンセル"))
            {
                serializedObject.Update();
                serializedObject.FindProperty("tuningVersion").intValue = 1;
                serializedObject.ApplyModifiedProperties();
            }
        }
    }
}
