using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// エリア内の敵の生存状態を管理し、初期配置された敵が全滅したときにスポナーを起動する。
/// </summary>
public class EnemySpawnArea : MonoBehaviour
{
    [Header("初期配置された敵")]
    [Tooltip("このエリアに最初から配置されている敵を設定してください。")]
    [SerializeField] private List<EnemyHealth> initialEnemies = new();

    [Header("このエリアのスポナー")]
    [Tooltip("初期配置された敵が全滅したときに起動するスポナーを設定してください。")]
    [SerializeField] private List<EnemySpawner> spawners = new();

    // 現在生存している敵
    private readonly HashSet<EnemyHealth> aliveEnemies = new();

    // 死亡イベントを登録済みの敵
    private readonly HashSet<EnemyHealth> subscribedEnemies = new();

    // 敵ごとの死亡イベント処理
    private readonly Dictionary<EnemyHealth, System.Action> deathHandlers = new();


    // 初期配置された敵が存在するか
    private bool hasInitialEnemies;

    // スポナーの起動が完了しているか
    private bool hasTriggered;


    // 有効化されたとき
    private void OnEnable()
    {
        RegisterInitialEnemies();
    }

    // 初期化
    private void Start()
    {
        CheckAllEnemiesDefeated();
    }

    // 無効化されたとき
    private void OnDisable()
    {
        // 登録した死亡イベントを解除
        foreach (var pair in deathHandlers)
        {
            if (pair.Key != null)
            {
                pair.Key.Died -= pair.Value;
            }
        }

        deathHandlers.Clear();
        subscribedEnemies.Clear();
        aliveEnemies.Clear();
    }

    // 初期配置された敵を登録
    private void RegisterInitialEnemies()
    {
        hasInitialEnemies = false;

        foreach (EnemyHealth enemy in initialEnemies)
        {
            if (enemy == null)
            {
                continue;
            }

            hasInitialEnemies = true;

            // 死亡イベントを登録
            if (subscribedEnemies.Add(enemy))
            {
                System.Action handler = () => HandleEnemyDied(enemy);
                deathHandlers.Add(enemy, handler);
                enemy.Died += handler;
            }

            // 生存している敵を登録
            if (!enemy.IsDead)
            {
                aliveEnemies.Add(enemy);
            }
        }
    }

    // 敵が死亡したとき
    private void HandleEnemyDied(EnemyHealth enemy)
    {
        aliveEnemies.Remove(enemy);

        // 全滅しているか確認
        CheckAllEnemiesDefeated();
    }

    // 初期配置された敵が全滅しているか確認
    private void CheckAllEnemiesDefeated()
    {
        // 起動済み、敵が未設定、または生存している敵がいる場合は処理しない
        if (hasTriggered || !hasInitialEnemies || aliveEnemies.Count > 0)
        {
            return;
        }

        // スポナーの重複起動を防止
        hasTriggered = true;

        // 登録されたスポナーを起動
        foreach (EnemySpawner spawner in spawners)
        {
            if (spawner != null)
            {
                spawner.SpawnOnce();
            }
        }

        Debug.Log($"{name}: 初期配置敵の全滅を検知しました。", this);
    }
}
