using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>Owns enemy projectile instances for one scene, independently of their shooters.</summary>
[DisallowMultipleComponent]
internal sealed class EnemyProjectilePool : MonoBehaviour
{
    // Per prefab and scene. Bursts beyond this retention budget still fire in full.
    private const int MaxRetainedPerPrefab = 128;

    private static readonly Dictionary<int, EnemyProjectilePool> scenes = new();
    private static readonly List<EnemyProjectileShooter> pendingSceneLoad = new();

    private readonly Dictionary<EnemyProjectile, PrefabPool> prefabs = new();
    private Transform inactiveCreationRoot;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetRegistry()
    {
        scenes.Clear();
        pendingSceneLoad.Clear();
        SceneManager.sceneLoaded -= RegisterLoadedSceneShooters;
        SceneManager.sceneLoaded += RegisterLoadedSceneShooters;
    }

    internal static PrefabPool Register(EnemyProjectileShooter shooter)
    {
        Scene scene = shooter.gameObject.scene;
        if (!scene.IsValid())
            return null;

        if (!scene.isLoaded)
        {
            // Awake can run while Unity is still loading an additive scene.
            if (!pendingSceneLoad.Contains(shooter))
                pendingSceneLoad.Add(shooter);
            return null;
        }

        if (!scenes.TryGetValue(scene.handle, out EnemyProjectilePool pool) || pool == null)
        {
            var root = new GameObject("Enemy Projectile Pool");
            SceneManager.MoveGameObjectToScene(root, scene);
            pool = root.AddComponent<EnemyProjectilePool>();
            var creationRoot = new GameObject("Inactive Projectile Creation");
            creationRoot.SetActive(false);
            creationRoot.transform.SetParent(root.transform, false);
            pool.inactiveCreationRoot = creationRoot.transform;
            scenes[scene.handle] = pool;
        }

        EnemyProjectile prefab = shooter.ProjectilePrefab;
        if (!pool.prefabs.TryGetValue(prefab, out PrefabPool prefabPool))
        {
            prefabPool = new PrefabPool(pool, prefab);
            pool.prefabs.Add(prefab, prefabPool);
        }

        prefabPool.Register(shooter);
        return prefabPool;
    }

    private static void RegisterLoadedSceneShooters(Scene scene, LoadSceneMode mode)
    {
        for (int i = pendingSceneLoad.Count - 1; i >= 0; i--)
        {
            EnemyProjectileShooter shooter = pendingSceneLoad[i];
            if (shooter != null && shooter.gameObject.scene != scene)
                continue;

            pendingSceneLoad.RemoveAt(i);
            if (shooter != null)
                shooter.ConnectProjectilePool();
        }

        if (scenes.TryGetValue(scene.handle, out EnemyProjectilePool pool))
            pool.WarmRegisteredPrefabs();
    }

    private void Start() => WarmRegisteredPrefabs();

    private void WarmRegisteredPrefabs()
    {
        foreach (PrefabPool prefab in prefabs.Values)
            prefab.WarmIfNeeded();
    }

    private void LateUpdate()
    {
        bool hasActiveProjectiles = false;
        double now = Time.timeAsDouble;
        foreach (PrefabPool prefab in prefabs.Values)
        {
            prefab.Advance(now);
            hasActiveProjectiles |= prefab.HasActiveProjectiles;
        }

        // Register and Fire resume this component when there is work to do.
        enabled = hasActiveProjectiles;
    }

    private void OnDestroy()
    {
        int sceneHandle = gameObject.scene.handle;
        if (scenes.TryGetValue(sceneHandle, out EnemyProjectilePool pool) && pool == this)
            scenes.Remove(sceneHandle);

        // Both leased and stored projectiles are children of this scene-local root.
        prefabs.Clear();
    }

    internal sealed class PrefabPool
    {
        private readonly EnemyProjectilePool owner;
        private readonly EnemyProjectile prefab;
        private readonly Stack<EnemyProjectile> inactive = new();
        private readonly List<EnemyProjectile> active = new();
        private readonly List<EnemyProjectileShooter> shooters = new();
        private readonly List<FiringArea> firingAreas = new();

        private bool needsWarmup;
        private int warmTarget;
        private int retainedLimit;

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        internal int Prewarmed { get; private set; }
        internal int Rented { get; private set; }
        internal int Returned { get; private set; }
        internal int OverflowCreated { get; private set; }
        internal int PeakActive { get; private set; }
#endif
        internal bool HasActiveProjectiles => active.Count != 0;
        internal bool IsFor(Scene scene, EnemyProjectile projectilePrefab) =>
            owner != null && owner.gameObject.scene == scene && prefab == projectilePrefab;

        internal PrefabPool(EnemyProjectilePool owner, EnemyProjectile prefab)
        {
            this.owner = owner;
            this.prefab = prefab;
        }

        internal void Register(EnemyProjectileShooter shooter)
        {
            if (shooters.Contains(shooter))
                return;

            shooters.Add(shooter);
            needsWarmup = true;
            owner.enabled = true;
        }

        internal void Unregister(EnemyProjectileShooter shooter) => shooters.Remove(shooter);

        internal void WarmIfNeeded()
        {
            if (!needsWarmup)
                return;

            needsWarmup = false;
            firingAreas.Clear();
            int largestBurst = 0;
            foreach (EnemyProjectileShooter shooter in shooters)
            {
                if (shooter == null)
                    continue;

                FiringArea area = shooter.GetFiringArea(prefab.LifeTime);
                firingAreas.Add(area);
                largestBurst = Math.Max(largestBurst, Math.Min(MaxRetainedPerPrefab, shooter.EffectiveShotCount));
            }

            warmTarget = Math.Max(warmTarget, EstimateEncounterPeak(firingAreas));
            retainedLimit = Math.Max(retainedLimit, warmTarget + Math.Max(largestBurst, warmTarget / 4));
            retainedLimit = Math.Min(retainedLimit, MaxRetainedPerPrefab);
            active.Capacity = Math.Max(active.Capacity, warmTarget);

            while (active.Count + inactive.Count < warmTarget)
            {
                inactive.Push(Create());
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                Prewarmed++;
#endif
            }
        }

        internal void Fire(Vector3 position, Vector3 direction, ScriptableObject attackData, float damage,
            EnemyPlayerReference playerReference, Collider[] ownerColliders)
        {
            EnemyProjectile projectile = null;
            while (inactive.Count > 0 && projectile == null)
                projectile = inactive.Pop();

            if (projectile == null)
            {
                projectile = Create();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                OverflowCreated++;
#endif
            }

            try
            {
                projectile.Launch(position, prefab.transform.rotation, direction, attackData, damage,
                    playerReference, ownerColliders);
            }
            catch
            {
                Store(projectile);
                throw;
            }

            active.Add(projectile);
            owner.enabled = true;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            Rented++;
            PeakActive = Math.Max(PeakActive, active.Count);
#endif
        }

        internal void Advance(double now)
        {
            WarmIfNeeded();
            for (int i = active.Count - 1; i >= 0; i--)
            {
                EnemyProjectile projectile = active[i];
                if (projectile != null && !projectile.IsReadyToReturn(now))
                    continue;

                int lastIndex = active.Count - 1;
                active[i] = active[lastIndex];
                active.RemoveAt(lastIndex);
                if (projectile == null)
                    continue;

                Store(projectile);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                Returned++;
#endif
            }
        }

        private EnemyProjectile Create()
        {
            EnemyProjectile projectile = Instantiate(prefab, owner.inactiveCreationRoot, false);
            projectile.gameObject.SetActive(false);
            projectile.transform.SetParent(owner.transform, false);
            projectile.CacheComponents();
            return projectile;
        }

        private void Store(EnemyProjectile projectile)
        {
            if (projectile == null)
                return;

            projectile.ResetForPool();
            if (inactive.Count < retainedLimit)
                inactive.Push(projectile);
            else
                Destroy(projectile.gameObject);
        }

        private static int EstimateEncounterPeak(List<FiringArea> areas)
        {
            int peak = 0;
            foreach (FiringArea anchor in areas)
            {
                int overlappingDemand = 0;
                // A group that can see the same XY position must overlap each of its members' ranges.
                // Taking the largest such neighborhood allows nearby or successive encounters to share inventory.
                foreach (FiringArea candidate in areas)
                {
                    float combinedRadius = anchor.Radius + candidate.Radius;
                    if ((anchor.Center - candidate.Center).sqrMagnitude <= combinedRadius * combinedRadius)
                        overlappingDemand += candidate.Demand;
                    if (overlappingDemand >= MaxRetainedPerPrefab)
                        return MaxRetainedPerPrefab;
                }

                peak = Math.Max(peak, overlappingDemand);
            }

            return peak;
        }
    }

    internal readonly struct FiringArea
    {
        internal readonly Vector2 Center;
        internal readonly float Radius;
        internal readonly int Demand;

        internal FiringArea(Vector2 center, float radius, int shotCount, float shotInterval,
            float preparationDuration, float lifeTime)
        {
            Center = center;
            Radius = Mathf.Max(0f, radius);
            double step = Math.Max(Time.fixedDeltaTime, 0.0001);
            double spacing = Math.Max(0f, shotInterval);
            double preparation = Math.Max(step, preparationDuration);
            double period = (shotCount - 1) * spacing + preparation;
            double window = Math.Max(0f, lifeTime) + step;
            double periods = Math.Floor(window / period);
            double remaining = window - periods * period;
            double partialBurst = spacing == 0 ? shotCount : Math.Min(shotCount, 1 + Math.Floor(remaining / spacing));
            Demand = (int)Math.Min(MaxRetainedPerPrefab, periods * shotCount + partialBurst);
        }
    }
}
