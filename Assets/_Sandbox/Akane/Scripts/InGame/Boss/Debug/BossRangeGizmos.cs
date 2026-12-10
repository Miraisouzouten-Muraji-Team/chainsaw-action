using System.Collections.Generic;
using UnityEngine;

#if UNITY_EDITOR
using UnityEditor;
#endif

namespace Project.InGame.Boss
{
    /// <summary>
    /// ボスの最大射程、適正射程、抽選された目標距離を可視化する。
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(BossController))]
    public sealed class BossRangeGizmos : MonoBehaviour
    {
        public enum DisplayMode
        {
            CurrentAttack,
            PreviewAttack,
            AllAttacks
        }

        [Header("表示設定")]
        [SerializeField]
        private bool showGizmos = true;

        [SerializeField]
        private bool onlyWhenSelected = true;

        [SerializeField]
        private DisplayMode displayMode = DisplayMode.CurrentAttack;

        [SerializeField]
        private BossAttackType previewAttack = BossAttackType.Thrust;

        [Tooltip("無効の場合はプレイヤーがいる方向のみ表示する。")]
        [SerializeField]
        private bool showBothSides = true;

        [Header("表示内容")]
        [SerializeField] private bool showAttackRange = true;
        [SerializeField] private bool showPreferredRange = true;
        [SerializeField] private bool showTooCloseRange = true;
        [SerializeField] private bool showTargetDistance = true;
        [SerializeField] private bool showCurrentDistance = true;
        [SerializeField] private bool showLabels = true;

        [Header("表示サイズ")]
        [SerializeField, Min(0.01f)]
        private float gizmoHeight = 1f;

        [SerializeField, Min(0.01f)]
        private float gizmoDepth = 0.05f;

        [SerializeField]
        private float verticalOffset = 0f;

        [SerializeField, Min(0f)]
        private float attackSpacing = 0.5f;

        [Header("表示色")]
        [SerializeField]
        private Color attackRangeColor = new Color(1f, 1f, 1f, 0.6f);

        [SerializeField]
        private Color preferredRangeColor = new Color(0.1f, 1f, 0.3f, 1f);

        [SerializeField]
        private Color tooCloseColor = new Color(1f, 0.2f, 0.2f, 1f);

        [SerializeField]
        private Color targetDistanceColor = new Color(1f, 0.85f, 0.1f, 1f);

        [SerializeField]
        private Color currentDistanceColor = new Color(0.2f, 0.8f, 1f, 1f);

        [SerializeField, Range(0f, 1f)]
        private float fillAlpha = 0.12f;

#if UNITY_EDITOR

        private BossController boss;

        private readonly List<Collider> playerColliders = new();

        private void OnDrawGizmos()
        {
            if (showGizmos && !onlyWhenSelected)
            {
                DrawRanges();
            }
        }

        private void OnDrawGizmosSelected()
        {
            if (showGizmos && onlyWhenSelected)
            {
                DrawRanges();
            }
        }

        /// <summary>
        /// 表示モードに応じて射程を描画する。
        /// </summary>
        private void DrawRanges()
        {
            if (boss == null)
            {
                boss = GetComponent<BossController>();
            }

            if (boss == null)
            {
                return;
            }

            var definitions = boss.AttackDefinitions;

            if (definitions == null || definitions.Count == 0)
            {
                return;
            }

            Color previousColor = Gizmos.color;
            Matrix4x4 previousMatrix = Gizmos.matrix;

            Gizmos.matrix = Matrix4x4.identity;

            Bounds bossBounds = GetBossBounds();

            BossAttackDefinition currentAttack =
                Application.isPlaying
                    ? boss.SelectedAttack?.Definition
                    : null;

            switch (displayMode)
            {
                case DisplayMode.CurrentAttack:

                    // 待機中や編集時はプレビュー対象を表示する。
                    DrawSingleAttack(
                        currentAttack ??
                        FindAttack(previewAttack),
                        currentAttack,
                        bossBounds);

                    break;

                case DisplayMode.PreviewAttack:

                    DrawSingleAttack(
                        FindAttack(previewAttack),
                        currentAttack,
                        bossBounds);

                    break;

                case DisplayMode.AllAttacks:

                    DrawAllAttacks(
                        currentAttack,
                        bossBounds);

                    break;
            }

            if (showCurrentDistance &&
                Application.isPlaying &&
                boss.Player != null)
            {
                DrawCurrentDistance(bossBounds);
            }

            Gizmos.color = previousColor;
            Gizmos.matrix = previousMatrix;
        }

        /// <summary>
        /// 指定された攻撃の設定を取得する。
        /// </summary>
        private BossAttackDefinition FindAttack(
            BossAttackType attackType)
        {
            foreach (var definition in boss.AttackDefinitions)
            {
                if (definition != null &&
                    definition.Type == attackType)
                {
                    return definition;
                }
            }

            return null;
        }

        /// <summary>
        /// 単一の攻撃射程を描画する。
        /// </summary>
        private void DrawSingleAttack(
            BossAttackDefinition definition,
            BossAttackDefinition currentAttack,
            Bounds bossBounds)
        {
            if (definition == null)
            {
                return;
            }

            DrawAttack(
                definition,
                currentAttack,
                bossBounds,
                verticalOffset);
        }

        /// <summary>
        /// 全攻撃の射程を高さ方向にずらして描画する。
        /// </summary>
        private void DrawAllAttacks(
            BossAttackDefinition currentAttack,
            Bounds bossBounds)
        {
            int index = 0;

            foreach (var definition in boss.AttackDefinitions)
            {
                if (definition == null)
                {
                    continue;
                }

                float offset =
                    verticalOffset +
                    index * (gizmoHeight + attackSpacing);

                DrawAttack(
                    definition,
                    currentAttack,
                    bossBounds,
                    offset);

                index++;
            }
        }

        /// <summary>
        /// ボスの外周Colliderを基準に射程を描画する。
        /// </summary>
        private void DrawAttack(
            BossAttackDefinition definition,
            BossAttackDefinition currentAttack,
            Bounds bossBounds,
            float offsetY)
        {
            float y = bossBounds.center.y + offsetY;
            float z = bossBounds.center.z;

            Vector3 rightOrigin = new Vector3(
                bossBounds.max.x,
                y,
                z);

            Vector3 leftOrigin = new Vector3(
                bossBounds.min.x,
                y,
                z);

            bool isCurrent =
                currentAttack != null &&
                currentAttack == definition;

            if (showBothSides)
            {
                DrawAttackSide(
                    definition,
                    rightOrigin,
                    1f,
                    isCurrent);

                DrawAttackSide(
                    definition,
                    leftOrigin,
                    -1f,
                    isCurrent);
            }
            else
            {
                float direction = GetPlayerDirection();

                Vector3 origin = direction > 0f
                    ? rightOrigin
                    : leftOrigin;

                DrawAttackSide(
                    definition,
                    origin,
                    direction,
                    isCurrent);
            }

            if (showLabels)
            {
                DrawAttackLabel(
                    definition,
                    bossBounds,
                    offsetY,
                    isCurrent);
            }
        }

        /// <summary>
        /// 指定方向の最大射程・適正射程を描画する。
        /// </summary>
        private void DrawAttackSide(
            BossAttackDefinition definition,
            Vector3 origin,
            float direction,
            bool isCurrent)
        {
            if (showAttackRange)
            {
                DrawDistanceBand(
                    origin,
                    direction,
                    0f,
                    definition.Range,
                    attackRangeColor,
                    false);
            }

            if (definition.UsePreferredDistance)
            {
                if (showTooCloseRange &&
                    definition.MinPreferredDistance > 0f)
                {
                    DrawDistanceBand(
                        origin,
                        direction,
                        0f,
                        definition.MinPreferredDistance,
                        tooCloseColor,
                        true);
                }

                if (showPreferredRange)
                {
                    DrawDistanceBand(
                        origin,
                        direction,
                        definition.MinPreferredDistance,
                        definition.MaxPreferredDistance,
                        preferredRangeColor,
                        true);
                }

                if (showTargetDistance && isCurrent)
                {
                    DrawTargetLine(
                        origin,
                        direction,
                        boss.TargetAttackDistance);
                }
            }
        }

        /// <summary>
        /// 指定された距離範囲をボックスとして描画する。
        /// </summary>
        private void DrawDistanceBand(
            Vector3 origin,
            float direction,
            float minDistance,
            float maxDistance,
            Color color,
            bool fill)
        {
            float width = Mathf.Max(
                0.01f,
                maxDistance - minDistance);

            float centerDistance =
                (minDistance + maxDistance) * 0.5f;

            Vector3 center =
                origin +
                Vector3.right *
                direction *
                centerDistance;

            Vector3 size = new Vector3(
                width,
                gizmoHeight,
                gizmoDepth);

            if (fill)
            {
                Gizmos.color = new Color(
                    color.r,
                    color.g,
                    color.b,
                    fillAlpha);

                Gizmos.DrawCube(center, size);
            }

            Gizmos.color = color;
            Gizmos.DrawWireCube(center, size);
        }

        /// <summary>
        /// 抽選された目標距離を線で描画する。
        /// </summary>
        private void DrawTargetLine(
            Vector3 origin,
            float direction,
            float targetDistance)
        {
            Vector3 center = origin + Vector3.right * direction * targetDistance;

            Vector3 bottom = center - Vector3.up * gizmoHeight * 0.5f;

            Vector3 top = center + Vector3.up * gizmoHeight * 0.5f;

            Gizmos.color = targetDistanceColor;

            Gizmos.DrawLine(bottom, top);

            Gizmos.DrawSphere(top, Mathf.Min(gizmoHeight * 0.05f, 0.05f));
        }

        /// <summary>
        /// 攻撃名称と射程情報を表示する。
        /// </summary>
        private void DrawAttackLabel(
            BossAttackDefinition definition,
            Bounds bossBounds,
            float offsetY,
            bool isCurrent)
        {
            Vector3 position = bossBounds.center + Vector3.up * (offsetY + gizmoHeight * 0.5f + 0.1f);

            string label = $"{definition.Type} | Range: {definition.Range:F2}";

            if (definition.UsePreferredDistance)
            {
                label +=
                    $" | Preferred: " +
                    $"{definition.MinPreferredDistance:F2}" +
                    $" - {definition.MaxPreferredDistance:F2}";
            }

            if (isCurrent)
            {
                label = "[Current] " + label;

                if (definition.UsePreferredDistance)
                {
                    label +=
                        $" | Target: {boss.TargetAttackDistance:F2}";
                }
            }

            Handles.Label(position, label);
        }

        /// <summary>
        /// プレイヤーとの現在距離を描画する。
        /// </summary>
        private void DrawCurrentDistance(Bounds bossBounds)
        {
            float direction = GetPlayerDirection();
            float distance = boss.DistanceToPlayer;

            if (float.IsInfinity(distance) ||
                float.IsNaN(distance))
            {
                return;
            }

            float originX = direction > 0f ? bossBounds.max.x : bossBounds.min.x;

            Vector3 start = new Vector3(originX, bossBounds.min.y - 0.3f, bossBounds.center.z);

            Vector3 end = start + Vector3.right * direction * distance;

            Gizmos.color = currentDistanceColor;

            Gizmos.DrawLine(start, end);

            Gizmos.DrawSphere(start, 0.04f);
            Gizmos.DrawSphere(end, 0.04f);

            if (showLabels)
            {
                Handles.Label(
                    (start + end) * 0.5f,
                    $"Distance: {distance:F2}");
            }
        }

        /// <summary>
        /// 実際の距離計算と同じ外周Colliderを取得する。
        /// </summary>
        private Bounds GetBossBounds()
        {
            Collider outerCollider = GetComponent<Collider>();

            if (outerCollider == null)
            {
                return new Bounds(
                    transform.position,
                    Vector3.zero);
            }

            // Player側に有効なColliderがない場合、
            // BossControllerはTransform間距離を使用する。
            if (boss.Player != null)
            {
                playerColliders.Clear();

                boss.Player.GetComponentsInChildren(true, playerColliders);

                bool hasValidCollider = false;

                foreach (Collider playerCollider in playerColliders)
                {
                    if (playerCollider == null ||
                        playerCollider.isTrigger ||
                        !playerCollider.enabled ||
                        !playerCollider.gameObject.activeInHierarchy)
                    {
                        continue;
                    }

                    hasValidCollider = true;
                    break;
                }

                if (!hasValidCollider)
                {
                    return new Bounds(transform.position, Vector3.zero);
                }
            }

            return outerCollider.bounds;
        }

        /// <summary>
        /// プレイヤーがボスの左右どちらにいるかを返す。
        /// </summary>
        private float GetPlayerDirection()
        {
            if (boss.Player == null)
            {
                return 1f;
            }

            return boss.Player.position.x >= transform.position.x
                ? 1f
                : -1f;
        }

#endif
    }
}
