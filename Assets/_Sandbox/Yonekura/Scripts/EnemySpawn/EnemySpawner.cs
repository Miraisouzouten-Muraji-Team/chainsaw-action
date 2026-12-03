using System;
using System.Collections.Generic;
using UnityEngine;
using Cysharp.Threading.Tasks;

/// <summary>
/// 敵ごとの生成位置や配置方法、出現演出を管理する。
/// </summary>
[Serializable]
public class EnemySpawnEntry
{
    /// <summary>
    /// 敵の配置方法。
    /// </summary>
    public enum PlacementMode
    {
        Simple,      // スポナーからの相対位置を指定
        Detailed     // 専用のスポーンポイントを指定
    }

    /// <summary>
    /// 敵ごとの出現演出
    /// <summary>
    public enum AppearanceType
    {
        None,        // 演出なし
        Dissolve     // ディゾルブ演出
    }

    [Header("敵の設定")]
    [Tooltip("この枠で生成する敵のPrefabを設定してください。")]
    public GameObject enemyPrefab;

    [Tooltip("このエネミーに適用する出現演出を設定してください。")]
    public AppearanceType appearanceType = AppearanceType.Dissolve;

    [Header("配置設定")]
    [Tooltip("簡易配置または詳細配置を選択してください。")]
    public PlacementMode placementMode = PlacementMode.Simple;

    [Tooltip("スポナー位置からのX・Y方向のずれを設定してください。")]
    public Vector2 offset = Vector2.zero;

    [Tooltip("詳細配置で使用するスポーンポイントを設定してください。")]
    public Transform spawnPoint;
}

/// <summary>
/// 敵の生成位置や生成数、生成間隔を管理し、敵の生成と出現演出を制御する。
/// <summary>
[DefaultExecutionOrder(-9999)] // Layer初期化マネージャーの後、敵のAwakeより前に保存する。
public class EnemySpawner : MonoBehaviour
{
    [Header("ディゾルブ設定")]
    [Tooltip("エネミーの出現時に使用するディゾルブ用マテリアル")]
    [SerializeField] private Material dissolveMaterial;

    [Header("スポーン設定")]
    [Tooltip("生成するエネミーの数")]
    [SerializeField, Min(1)] private int enemyCount = 1;

    [Tooltip("生成する敵を1体ずつ登録")]
    [SerializeField]
    private List<EnemySpawnEntry> enemies =
        new List<EnemySpawnEntry>();

    [Header("時間差スポーン")]
    [Tooltip("ONにすると、敵を1体ずつ時間差で生成する")]
    [SerializeField] private bool useSpawnDelay = false;

    [Tooltip("敵を1体生成してから次の敵を生成するまでの秒数")]
    [SerializeField, Min(0f)] private float spawnInterval = 0.5f;

    [Tooltip("敵が完成するまでの時間")]
    [SerializeField, Min(0f)] private float appearanceDuration = 1.0f;

    // 同じスポナーからの重複生成を防ぐ
    private bool hasSpawned;
    private readonly Dictionary<EnemySpawnEntry, GameObject> initialSceneSources = new();
    private GameObject sceneSourceStorage;

    // 外部のスクリプトから生成設定を参照するためのプロパティ
    public int EnemyCount => enemyCount;
    public List<EnemySpawnEntry> Enemies => enemies;

    private void Awake()
    {
        if (enemies == null) return;

        for (int i = 0; i < Mathf.Min(enemyCount, enemies.Count); i++)
        {
            EnemySpawnEntry entry = enemies[i];
            GameObject source = entry?.enemyPrefab;
            if (source == null || !source.scene.IsValid()) continue;

            if (sceneSourceStorage == null)
            {
                sceneSourceStorage = new GameObject("Initial Enemy Spawn Sources");
                sceneSourceStorage.SetActive(false);
                sceneSourceStorage.hideFlags = HideFlags.HideInHierarchy;

                // 復活マネージャー自身の配下は、既存のLayerリセット対象から除外される。
                EnemyRespawnManager respawnManager = EnemyRespawnManager.FindForScene(gameObject.scene);
                Transform storageParent = respawnManager != null ? respawnManager.transform : transform;
                sceneSourceStorage.transform.SetParent(storageParent, false);
            }

            // Sceneの個体設定と子の巡回点を、敵のAwakeや活動休止の前に保存する。
            // 親が非アクティブなため、保存用コピーのAwakeは実行されない。
            GameObject initialSource = Instantiate(source, sceneSourceStorage.transform, false);
            initialSource.name = source.name;
            initialSceneSources[entry] = initialSource;
        }
    }

    private void OnDestroy()
    {
        if (sceneSourceStorage != null)
        {
            Destroy(sceneSourceStorage);
        }
    }

    /// <summary>
    /// EnemySpawnAreaから呼び出される
    /// </summary>
    public void SpawnOnce()
    {
        // すでに生成済みなら何もしない
        if (hasSpawned)
        {
            return;
        }

        // 敵の設定数が不足している場合は生成を開始しない
        if (enemies == null || enemies.Count < enemyCount)
        {
            Debug.LogError(
                $"{name}: 敵の登録数が足りません。",
                this);
            return;
        }

        hasSpawned = true;

        // 同時生成・時間差生成の処理を開始
        SpawnEnemiesAsync().Forget();
    }

    // 登録された敵を順番に生成
    private async UniTask SpawnEnemiesAsync()
    {
        // 実際に1体以上生成できたかを記録
        bool hasSpawnedAny = false;

        for (int i = 0; i < enemyCount; i++)
        {
            EnemySpawnEntry entry = enemies[i];

            // Prefabアセットは直接使い、Scene参照は開始時に保存したコピーから生成する。
            GameObject initialSource = entry != null && initialSceneSources.TryGetValue(entry, out GameObject snapshot)
                ? snapshot
                : null;
            GameObject source = initialSource != null ? initialSource : entry?.enemyPrefab;
            if (source == null)
            {
                Debug.LogWarning(
                    $"{name}: エネミー {i + 1} のPrefabが未設定です。",
                    this);
                continue;
            }

            // デフォルトの生成位置と向きはスポナーに合わせる
            Vector3 spawnPosition = transform.position;
            Quaternion spawnRotation = transform.rotation;

            // 1体目は必ずスポナーの位置から生成
            if (i > 0)
            {
                if (entry.placementMode ==
                    EnemySpawnEntry.PlacementMode.Simple)
                {
                    // スポナー位置からX・Yだけずらす
                    spawnPosition = transform.position +
                        new Vector3(
                            entry.offset.x,
                            entry.offset.y,
                            0f);
                }
                else
                {
                    // 詳細配置では指定した位置を使用
                    if (entry.spawnPoint == null)
                    {
                        Debug.LogWarning(
                            $"{name}: エネミー {i + 1} の" +
                            "スポーンポイントが未設定です。",
                            this);
                        continue;
                    }

                    // X・Yは指定位置、Zはスポナーの位置を使用
                    spawnPosition = new Vector3(
                        entry.spawnPoint.position.x,
                        entry.spawnPoint.position.y,
                        transform.position.z);

                    spawnRotation = entry.spawnPoint.rotation;
                }
            }

            // 2体目以降は、時間差設定がONの場合のみ待機する
            // 最初に生成できた敵は待たずに生成する
            if (useSpawnDelay && hasSpawnedAny && spawnInterval > 0f)
            {
                await UniTask.Delay(
                    TimeSpan.FromSeconds(spawnInterval));
            }

            GameObject spawnedEnemy;
            if (initialSource != null)
            {
                spawnedEnemy = Instantiate(initialSource, sceneSourceStorage.transform, false);
                spawnedEnemy.SetActive(false);
                spawnedEnemy.transform.SetParent(null, false);
                spawnedEnemy.transform.SetPositionAndRotation(spawnPosition, spawnRotation);

                // 元のActive設定に戻す前に配置を確定し、Awakeには生成先の座標を渡す。
                spawnedEnemy.SetActive(initialSource.activeSelf);
            }
            else
            {
                spawnedEnemy = Instantiate(source, spawnPosition, spawnRotation);
            }

            hasSpawnedAny = true;

            // ディゾルブ演出が選択されている場合だけ再生
            if (entry.appearanceType ==
                EnemySpawnEntry.AppearanceType.Dissolve &&
                dissolveMaterial != null)
            {
                EnemyDissolveManager.Instance
                    .PlayAppearAsync(
                        spawnedEnemy,
                        dissolveMaterial,
                        appearanceDuration)
                    .Forget();
            }
        }
    }
}
