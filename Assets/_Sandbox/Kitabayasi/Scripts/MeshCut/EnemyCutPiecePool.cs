using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

/// <summary>同じシーンの通常切断とベイク済み破片で、表示・物理コンポーネントを共有する。</summary>
internal sealed class EnemyCutPiecePool
{
    // 2体分の破片が同時に飛散する状況を事前に収容する。超過時も全破片を表示する。
    private const int SimultaneousDeathsToReserve = 2;
    private static Dictionary<int, EnemyCutPiecePool> pools;
    private static Dictionary<int, int> pendingReservations;

    private readonly Stack<EnemyCutPieceShell> available = new();
    private readonly Transform root;
    private int reservedCount;
    private int leasedCount;

    private EnemyCutPiecePool(Scene scene)
    {
        var container = new GameObject("Enemy Cut Piece Pool");
        SceneManager.MoveGameObjectToScene(container, scene);
        root = container.transform;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetPools()
    {
        SceneManager.sceneLoaded -= CompleteReservation;
        SceneManager.sceneUnloaded -= RemoveScene;
        pools = null;
        pendingReservations = null;
    }

    private static void CompleteReservation(Scene scene, LoadSceneMode mode)
    {
        if (pendingReservations != null && pendingReservations.TryGetValue(scene.handle, out int piecesPerDeath))
        {
            pendingReservations.Remove(scene.handle);
            Reserve(scene, piecesPerDeath);
        }
    }

    private static void RemoveScene(Scene scene)
    {
        pools?.Remove(scene.handle);
        pendingReservations?.Remove(scene.handle);
    }

    private static void Initialize()
    {
        if (pools != null)
            return;
        pools = new Dictionary<int, EnemyCutPiecePool>();
        SceneManager.sceneLoaded += CompleteReservation;
        SceneManager.sceneUnloaded += RemoveScene;
    }

    private static EnemyCutPiecePool Get(Scene scene)
    {
        Initialize();
        if (!pools.TryGetValue(scene.handle, out var pool) || pool.root == null)
            pools[scene.handle] = pool = new EnemyCutPiecePool(scene);
        return pool;
    }

    internal static void Reserve(Scene scene, int piecesPerDeath)
    {
        if (!Application.isPlaying || !scene.IsValid())
            return;

        // 初期Awakeの時点ではAdditive Sceneなどがまだロード完了前の場合がある。
        if (!scene.isLoaded)
        {
            Initialize();
            pendingReservations ??= new Dictionary<int, int>();
            pendingReservations.TryGetValue(scene.handle, out int existing);
            pendingReservations[scene.handle] = Math.Max(existing, piecesPerDeath);
            return;
        }

        var pool = Get(scene);
        int required = piecesPerDeath * SimultaneousDeathsToReserve;
        if (required <= pool.reservedCount)
            return;

        pool.reservedCount = required;
        while (pool.available.Count + pool.leasedCount < required)
            pool.available.Push(pool.Create());
    }

    internal static EnemyCutPieceShell Rent(Scene scene)
    {
        // Editorの直接呼び出しは、シーンにプールを残さずに利用できる。
        if (!Application.isPlaying || !scene.isLoaded)
            return CreateShell(null);

        var pool = Get(scene);
        while (pool.available.TryPop(out var piece))
        {
            if (piece.IsUsable)
            {
                pool.leasedCount++;
                return piece;
            }
            DestroyShell(piece.Object);
        }

        var created = pool.Create();
        pool.leasedCount++;
        return created;
    }

    internal static void ReleaseAll(List<EnemyCutPieceShell> pieces, bool discard = false)
    {
        for (int i = pieces.Count - 1; i >= 0; i--)
        {
            var piece = pieces[i];
            pieces.RemoveAt(i);
            try
            {
                Release(piece, discard);
            }
            catch (Exception exception) when (EnemyDeathException.IsRecoverable(exception))
            {
                DestroyShell(piece.Object);
                Debug.LogException(exception);
            }
        }
    }

    private static void Release(EnemyCutPieceShell piece, bool discard)
    {
        var pool = piece.Pool;
        if (pool != null)
            pool.leasedCount--;

        if (discard || pool == null || pool.root == null ||
            pool.available.Count >= pool.reservedCount || !piece.IsUsable)
        {
            if (piece.Object != null && !discard)
                piece.Object.SetActive(false);
            DestroyShell(piece.Object);
            return;
        }

        // 無効化で既存のPhysics接触を終了し、再度有効にするまで親やColliderを変更する。
        piece.Object.SetActive(false);
        piece.PushReaction.ResetForPool();
        piece.CapsuleCollider.enabled = false;
        piece.BoxCollider.enabled = false;
        piece.Rigidbody.isKinematic = true;
        piece.Rigidbody.maxAngularVelocity = piece.InitialMaxAngularVelocity;
        piece.MeshFilter.sharedMesh = null;
        using (ListPool<Material>.Get(out var materials))
        {
            piece.MeshRenderer.GetSharedMaterials(materials);
            for (int slot = 0; slot < materials.Count; slot++)
                piece.MeshRenderer.SetPropertyBlock(null, slot);
        }
        piece.MeshRenderer.SetPropertyBlock(null);
        piece.MeshRenderer.sharedMaterials = Array.Empty<Material>();
        var pieceTransform = piece.Object.transform;
        pieceTransform.SetParent(pool.root, false);
        pieceTransform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
        pieceTransform.localScale = Vector3.one;
        pool.available.Push(piece);
    }

    private EnemyCutPieceShell Create() => CreateShell(this);

    private static EnemyCutPieceShell CreateShell(EnemyCutPiecePool pool)
    {
        var piece = new GameObject("Enemy Cut Piece");
        try
        {
            piece.SetActive(false);
            if (pool != null)
                piece.transform.SetParent(pool.root, false);
            var meshFilter = piece.AddComponent<MeshFilter>();
            var meshRenderer = piece.AddComponent<MeshRenderer>();
            var capsule = piece.AddComponent<CapsuleCollider>();
            var box = piece.AddComponent<BoxCollider>();
            capsule.enabled = false;
            box.enabled = false;
            var body = piece.AddComponent<Rigidbody>();
            EnemyCutPiecePlayerPushReaction.CreateForPiece(piece, out var reaction);
            return new EnemyCutPieceShell(pool, piece, meshFilter, meshRenderer, capsule, box, body, reaction);
        }
        catch
        {
            DestroyShell(piece);
            throw;
        }
    }

    private static void DestroyShell(GameObject piece)
    {
        if (piece == null)
            return;
        if (Application.isPlaying)
            Object.Destroy(piece);
        else
            Object.DestroyImmediate(piece);
    }
}
