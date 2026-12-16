using System;
using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// Rigidbodyを使用したボスの横移動・上昇・落下を管理する。
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Rigidbody))]
    public sealed class BossPhysicsMotor : MonoBehaviour
    {
        private enum MotionMode
        {
            None,
            Horizontal,
            Ascending,
            Holding,
            Falling
        }

        private Rigidbody body;
        [SerializeField] private Collider bodyCollider;
        [SerializeField, HideInInspector, Min(0f)] private float overheadClearance = 1f;
        private MotionMode motionMode;

        private float targetX;
        private float moveSpeed;

        private Vector3 ascentTarget;
        private float ascentRemaining;
        private float fallSpeed;
        private int stageLayer;
        private Vector3? lastGroundContact;

        public bool IsGrounded { get; private set; }
        internal Vector3 LastLandingPoint { get; private set; }
        private BossParameters parameters;
        public event Action Landed;

        /// <summary>
        /// 上昇中かどうか。
        /// </summary>
        public bool IsAscending => motionMode == MotionMode.Ascending;

        /// <summary>
        /// 上昇が障害物によって中断されたか。
        /// </summary>
        public bool AscentBlocked { get; private set; }

        private void Awake()
        {
            body = GetComponent<Rigidbody>();
            parameters = GetComponent<BossController>()?.Parameters;
            bodyCollider ??= GetComponent<Collider>();
            stageLayer = LayerMask.NameToLayer("StageCollider");
        }

        /// <summary>
        /// プレイヤーとの目標距離まで横方向に移動する。
        /// </summary>
        public void SetHorizontalTarget(float x, float speed)
        {
            if (motionMode == MotionMode.Ascending ||
                motionMode == MotionMode.Holding ||
                motionMode == MotionMode.Falling)
                return;

            targetX = x;
            moveSpeed = Mathf.Max(0f, speed);
            motionMode = MotionMode.Horizontal;
        }

        public void StopHorizontal()
        {
            if (motionMode != MotionMode.Horizontal)
                return;

            motionMode = MotionMode.None;

            Vector3 velocity = body.linearVelocity;
            velocity.x = 0f;
            body.linearVelocity = velocity;
        }

        /// <summary>
        /// 盾打ち込みで指定した高さへ上昇する。
        /// </summary>
        public void BeginAscent(float x, float height, float duration)
        {
            body.useGravity = false;
            IsGrounded = false;

            AscentBlocked = false;

            ascentTarget = new Vector3(x, body.position.y + Mathf.Max(0f, height), body.position.z);

            ascentRemaining = Mathf.Max(Time.fixedDeltaTime, duration);
            motionMode = MotionMode.Ascending;
        }

        /// <summary>
        /// ボス外周の底面がPlayerの頭上へ来る位置まで上昇する。
        /// </summary>
        public void BeginAscentAbove(Transform target, float duration, float minVerticalSpeed = 0f)
        {
            if (target == null || bodyCollider == null) { return; }

            Collider[] targetColliders = target.GetComponentsInChildren<Collider>(true);
            float targetTop = target.position.y;
            bool foundCollider = false;

            AscentBlocked = false;

            foreach (Collider targetCollider in targetColliders)
            {
                if (targetCollider == null || targetCollider.isTrigger ||
                    !targetCollider.enabled)
                {
                    continue;
                }

                targetTop = foundCollider ? Mathf.Max(targetTop, targetCollider.bounds.max.y) : targetCollider.bounds.max.y;
                foundCollider = true;
            }

            float rootToBottom = body.position.y - bodyCollider.bounds.min.y;
            float clearance = parameters != null ? parameters.OverheadClearance : overheadClearance;
            float targetY = Mathf.Max(body.position.y, targetTop + clearance + rootToBottom);
            float ascentHeight = targetY - body.position.y;
            if (minVerticalSpeed > 0f && ascentHeight > 0f)
                duration = Mathf.Min(duration, ascentHeight / minVerticalSpeed);

            body.useGravity = false;
            IsGrounded = false;
            ascentTarget = new Vector3(target.position.x, targetY, body.position.z);
            ascentRemaining = Mathf.Max(Time.fixedDeltaTime, duration);
            motionMode = MotionMode.Ascending;
        }

        /// <summary>
        /// 上空で停止する。
        /// </summary>
        public void HoldInAir()
        {
            motionMode = MotionMode.Holding;
            body.linearVelocity = Vector3.zero;
        }

        /// <summary>
        /// 指定した速度で地面へ落下する。
        /// </summary>
        public void BeginFall(float speed)
        {
            fallSpeed = Mathf.Max(0f, speed);
            IsGrounded = false;
            motionMode = MotionMode.Falling;
        }

        internal Vector3 ResolveGroundPoint(Vector3 anchor, Vector3 fallback)
        {
            Vector3 origin = anchor;
            origin.y = Mathf.Max(anchor.y, fallback.y) + 0.1f;
            if (stageLayer >= 0 && Physics.Raycast(
                origin, Vector3.down, out RaycastHit hit, 100f,
                1 << stageLayer, QueryTriggerInteraction.Ignore))
                return hit.point;

            return fallback;
        }

        internal Vector3 ResolveDefeatGroundPoint()
        {
            Bounds bounds = bodyCollider != null
                ? bodyCollider.bounds : new Bounds(transform.position, Vector3.zero);
            var feet = new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
            return ResolveGroundPoint(bounds.center, lastGroundContact ?? feet);
        }

        /// <summary>
        /// 攻撃終了時に通常の物理移動へ戻す。
        /// </summary>
        public void EndScriptedMotion()
        {
            if (body == null) { return; }

            motionMode = MotionMode.None;
            body.useGravity = true;

            Vector3 velocity = body.linearVelocity;
            velocity.x = 0f;
            velocity.y = 0f;
            body.linearVelocity = velocity;
        }

        private void FixedUpdate()
        {
            Vector3 velocity = body.linearVelocity;

            switch (motionMode)
            {
                case MotionMode.Horizontal:
                    {
                        float difference = targetX - body.position.x;
                        float maxSpeed = Mathf.Min(
                            moveSpeed,
                            Mathf.Abs(difference) / Time.fixedDeltaTime);

                        velocity.x = Mathf.Sign(difference) * maxSpeed;
                        body.linearVelocity = velocity;
                        break;
                    }

                case MotionMode.Ascending:
                    {
                        // 前の物理更新で最後の移動を終えてから停止させる。
                        if (ascentRemaining <= 0f)
                        {
                            HoldInAir();
                            break;
                        }

                        float remaining = Mathf.Max(Time.fixedDeltaTime, ascentRemaining);

                        velocity.x = (ascentTarget.x - body.position.x) / remaining;
                        velocity.y = (ascentTarget.y - body.position.y) / remaining;
                        body.linearVelocity = velocity;

                        ascentRemaining -= Time.fixedDeltaTime;
                        break;
                    }

                case MotionMode.Holding:
                    body.linearVelocity = Vector3.zero;
                    break;

                case MotionMode.Falling:
                    velocity.x = 0f;
                    velocity.y = -fallSpeed;
                    body.linearVelocity = velocity;
                    break;
            }
        }

        private void OnCollisionEnter(Collision collision)
        {
            CheckCeilingContact(collision);
            CheckGroundContact(collision);
        }

        private void OnCollisionStay(Collision collision)
        {
            CheckCeilingContact(collision);
            CheckGroundContact(collision);
        }

        /// <summary>
        /// StageColliderとの接触法線から着地を判定する。
        /// </summary>
        private void CheckGroundContact(Collision collision)
        {
            if (collision.gameObject.layer != stageLayer)
                return;

            for (int i = 0; i < collision.contactCount; i++)
            {
                ContactPoint contact = collision.GetContact(i);
                if (contact.normal.y <= 0.5f)
                    continue;

                bool wasFalling = motionMode == MotionMode.Falling;
                IsGrounded = true;
                lastGroundContact = contact.point;

                if (wasFalling)
                {
                    LastLandingPoint = contact.point;
                    EndScriptedMotion();
                    Landed?.Invoke();
                }

                return;
            }
        }

        /// <summary>
        /// 天井に衝突した場合は上昇を中断したことを記録する。
        /// </summary>
        private void CheckCeilingContact(Collision collision)
        {
            if (motionMode != MotionMode.Ascending)
            {
                return;
            }

            for (int i = 0; i < collision.contactCount; i++)
            {
                if (collision.GetContact(i).normal.y >= -0.5f)
                {
                    continue;
                }

                AscentBlocked = true;
                HoldInAir();
                return;
            }
        }


        private void OnDisable()
        {
            if (body != null)
                EndScriptedMotion();
        }
    }
}
