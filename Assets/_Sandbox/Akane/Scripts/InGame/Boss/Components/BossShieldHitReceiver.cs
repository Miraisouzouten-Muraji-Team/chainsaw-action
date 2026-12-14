using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// ボスの盾への攻撃命中を受信する。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class BossShieldHitReceiver : MonoBehaviour, IAttackHitReceiver
    {
        [SerializeField] private BossShieldController shield;
        [SerializeField] private BossDamageFlash damageFlash;

        private BossShieldMotionController motion;
        private MeshFilter shieldMesh;
        private MeshRenderer shieldRenderer;
        private Vector3 lastPosition;
        private Vector3 flightVelocity;
        private MeshPlaneSplitter splitter;

        private void Awake()
        {
            if (shield == null)
            {
                shield = GetComponentInParent<BossShieldController>();
            }

            if (shield != null)
                motion = shield.GetComponent<BossShieldMotionController>();
            foreach (var candidate in GetComponentsInChildren<MeshRenderer>(true))
            {
                if (!candidate.enabled || !candidate.TryGetComponent(out MeshFilter filter) ||
                    filter.sharedMesh == null || !filter.sharedMesh.isReadable)
                    continue;
                shieldRenderer = candidate;
                shieldMesh = filter;
                break;
            }
            lastPosition = transform.position;
        }

        private void FixedUpdate()
        {
            Vector3 position = transform.position;
            flightVelocity = motion != null && motion.IsThrown
                ? (position - lastPosition) / Time.fixedDeltaTime
                : Vector3.zero;
            lastPosition = position;
        }

        /// <summary>
        /// プレイヤーからの攻撃を盾のHPへ反映する。
        /// </summary>
        public void ReceiveAttackHit(AttackHitData attackHitData)
        {
            if (!isActiveAndEnabled || shield == null || !shield.IsActive) { return; }

            if (attackHitData is not PlayerAttackHitData playerHit) { return; }

            if (playerHit.AttackData is not AttackData attackData) { return; }

            int damage = playerHit.DamageOverride ?? attackData.damage;
            if (damage <= 0) { return; }

            if (motion != null && motion.IsThrown &&
                TryCutThrownShield(playerHit.AttackVectorOverride ?? attackData.attackVector))
            {
                // 盾破壊と同じ処理で攻撃判定、帰還、再生成を同期する。
                shield.TakeDamage(shield.CurrentHealth);
                return;
            }

            // 本体とは独立した盾HPにダメージを与える。
            if (shield.TakeDamage(damage))
            {
                damageFlash?.Play();
            }
        }

        private bool TryCutThrownShield(Vector2 attackDirection)
        {
            if (shieldMesh == null || shieldRenderer == null)
                return false;

            Transform source = shieldMesh.transform;
            Mesh mesh = shieldMesh.sharedMesh;
            Vector3 worldNormal = attackDirection.sqrMagnitude > .001f
                ? new Vector3(-attackDirection.y, attackDirection.x, 0f).normalized
                : new Vector3(.45f, 1f, 0f).normalized;
            Vector3 normal = source.localToWorldMatrix.transpose.MultiplyVector(worldNormal).normalized;
            splitter ??= new MeshPlaneSplitter();
            Bounds bounds = mesh.bounds;
            Vector3 majorAxis = bounds.size.y >= Mathf.Max(bounds.size.x, bounds.size.z)
                ? Vector3.up : bounds.size.x >= bounds.size.z ? Vector3.right : Vector3.forward;
            // 盾は装飾の外殻に開放辺を含むため、既存の分割器で両側の表面を切り出す。
            if (!splitter.TrySplitOpenSurface(mesh, new Plane(normal, bounds.center), out Mesh first, out Mesh second) &&
                !splitter.TrySplitOpenSurface(mesh, new Plane(majorAxis, bounds.center), out first, out second))
                return false;

            Vector3 center = source.TransformPoint(bounds.center);
            SpawnFragment(first, center, worldNormal);
            SpawnFragment(second, center, -worldNormal);
            return true;
        }

        private void SpawnFragment(Mesh mesh, Vector3 cutCenter, Vector3 separation)
        {
            const float Lifetime = 6f;
            Transform source = shieldMesh.transform;
            Vector3 x = source.TransformVector(Vector3.right);
            Vector3 y = source.TransformVector(Vector3.up);
            Vector3 z = source.TransformVector(Vector3.forward);
            Quaternion rotation = Quaternion.LookRotation(z, y);
            Vector3 scale = new Vector3(Vector3.Dot(x, rotation * Vector3.right), y.magnitude, z.magnitude);

            var fragment = new GameObject("BossShieldCutPiece");
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(fragment, shield.gameObject.scene);
            int layer = LayerMask.NameToLayer("EnemyCutPiece");
            fragment.layer = layer >= 0 ? layer : gameObject.layer;
            Vector3 worldCenter = source.TransformPoint(mesh.bounds.center);
            fragment.transform.SetPositionAndRotation(worldCenter, rotation);

            var model = new GameObject("Shield Mesh");
            model.layer = shieldRenderer.gameObject.layer;
            model.transform.SetParent(fragment.transform, false);
            model.transform.localScale = scale;
            model.transform.localPosition = -Vector3.Scale(mesh.bounds.center, scale);
            model.AddComponent<MeshFilter>().sharedMesh = mesh;
            var materials = shieldRenderer.sharedMaterials;
            var fragmentMaterials = new Material[mesh.subMeshCount];
            for (int i = 0; i < fragmentMaterials.Length; i++)
                fragmentMaterials[i] = i < materials.Length ? materials[i] : shieldRenderer.sharedMaterial;
            model.AddComponent<MeshRenderer>().sharedMaterials = fragmentMaterials;

            Vector3 size = Vector3.Scale(mesh.bounds.size,
                new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            var box = fragment.AddComponent<BoxCollider>();
            box.size = Vector3.Max(size * .8f, Vector3.one * .04f);
            var body = fragment.AddComponent<Rigidbody>();
            body.mass = 1.2f;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            Vector3 outward = worldCenter - cutCenter;
            outward.z = 0f;
            Vector3 drift = outward.sqrMagnitude > .001f ? outward.normalized : separation;
            body.linearVelocity = Vector3.ClampMagnitude(flightVelocity, 10f) * .55f + drift * 2.4f + Vector3.up * 2f;
            body.angularVelocity = new Vector3(drift.y, 1f, -drift.x) * 4f;
            Destroy(fragment, Lifetime);
            Destroy(mesh, Lifetime);
        }
    }
}
