using System;
using System.Collections.Generic;
using Project.Rendering.Pixel;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Pool;
using UnityEngine.SceneManagement;

/// <summary>Prefab別の弾をシーン単位で共有し、使用中の弾だけを描画側に公開する。</summary>
internal sealed class ProjectilePoolStorage : MonoBehaviour
{
    private static readonly Dictionary<int, ProjectilePoolStorage> Scenes = new();

    private readonly Dictionary<Component, object> pools = new();
    private readonly Dictionary<GameObject, Renderer[]> activeProjectiles = new();

    internal IReadOnlyDictionary<GameObject, Renderer[]> ActiveProjectiles => activeProjectiles;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetScenes() => Scenes.Clear();

    internal static ProjectilePoolStorage Find(Scene scene) =>
        Scenes.TryGetValue(scene.handle, out var storage) ? storage : null;

    internal static ProjectilePool<T> GetPool<T>(
        Scene scene, T prefab, int reserve, Action<T> prepare) where T : MonoBehaviour
    {
        var storage = Find(scene);
        if (storage == null)
        {
            var container = new GameObject("Projectile Pool");
            SceneManager.MoveGameObjectToScene(container, scene);
            storage = container.AddComponent<ProjectilePoolStorage>();
            Scenes.Add(scene.handle, storage);
        }

        if (!storage.pools.TryGetValue(prefab, out object entry))
        {
            var pool = new ProjectilePool<T>(storage, prefab, reserve, prepare);
            storage.pools.Add(prefab, pool);
            return pool;
        }

        return (ProjectilePool<T>)entry;
    }

    internal void Activate(GameObject projectile, Renderer[] renderers)
    {
        activeProjectiles.Add(projectile, renderers);
        projectile.SetActive(true);
        PixelRenderLayerManager.NotifyHierarchyChanged(projectile.transform);
    }

    internal bool Deactivate(GameObject projectile)
    {
        if (!activeProjectiles.Remove(projectile, out Renderer[] renderers))
            return false;

        projectile.SetActive(false);
        PixelRenderLayerManager.NotifyProjectileReturned(projectile.transform, renderers);
        return true;
    }

    private void OnDestroy()
    {
        if (ReferenceEquals(Find(gameObject.scene), this))
            Scenes.Remove(gameObject.scene.handle);
    }
}

/// <summary>発射時の再設定と返却フックは各Projectileが持つ。</summary>
internal sealed class ProjectilePool<T> where T : MonoBehaviour
{
    private const int MaxRetained = 1024;
    private static readonly ProfilerMarker PrewarmMarker = new("ProjectilePool.Prewarm");
    private static readonly ProfilerMarker CreateMarker = new("ProjectilePool.Create");

    private readonly ProjectilePoolStorage storage;
    private readonly Transform inactiveRoot;
    private readonly T prefab;
    private readonly Action<T> prepare;
    private readonly ObjectPool<T> available;
    private readonly Dictionary<T, (Rigidbody Body, Renderer[] Renderers)> components = new();

    internal ProjectilePool(ProjectilePoolStorage storage, T prefab, int reserve, Action<T> prepare)
    {
        this.storage = storage;
        this.prefab = prefab;
        this.prepare = prepare;
        var staging = new GameObject(prefab.name + " Creation");
        staging.SetActive(false);
        inactiveRoot = staging.transform;
        inactiveRoot.SetParent(storage.transform, false);

        available = new ObjectPool<T>(Create, actionOnDestroy: Discard, collectionCheck: false,
            defaultCapacity: reserve, maxSize: MaxRetained);
        using (PrewarmMarker.Auto())
        using (ListPool<T>.Get(out var initial))
        {
            // Getを先にまとめて行い、全個体を生成してから返す。
            for (int i = 0; i < reserve; i++)
                initial.Add(available.Get());

            foreach (T projectile in initial)
                available.Release(projectile);
        }
    }

    internal T Rent(Vector3 position, Quaternion rotation)
    {
        T projectile;
        do
        {
            projectile = available.Get();
        }
        while (projectile == null);

        var cached = components[projectile];
        projectile.transform.SetPositionAndRotation(position, rotation);
        foreach (Renderer renderer in cached.Renderers)
        {
            if (renderer is TrailRenderer trail)
                trail.Clear();
        }
        storage.Activate(projectile.gameObject, cached.Renderers);
        // Transformの自動同期が無効でも、次の物理ステップは新しい銃口位置から始める。
        cached.Body.position = position;
        cached.Body.rotation = rotation;
        return projectile;
    }

    internal void Return(T projectile)
    {
        if (storage != null && storage.Deactivate(projectile.gameObject))
            available.Release(projectile);
    }

    private T Create()
    {
        using var sample = CreateMarker.Auto();
        // 非アクティブ階層で生成し、初回の発射まで描画や物理を有効にしない。
        T projectile = UnityEngine.Object.Instantiate(prefab, inactiveRoot);
        projectile.gameObject.SetActive(false);
        projectile.transform.SetParent(storage.transform, false);
        prepare(projectile);
        components.Add(projectile,
            (projectile.GetComponent<Rigidbody>(), projectile.GetComponentsInChildren<Renderer>(true)));
        return projectile;
    }

    private void Discard(T projectile)
    {
        components.Remove(projectile);
        if (projectile != null)
            UnityEngine.Object.Destroy(projectile.gameObject);
    }
}
