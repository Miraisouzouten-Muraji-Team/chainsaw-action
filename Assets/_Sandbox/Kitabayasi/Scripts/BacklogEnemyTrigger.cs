using UnityEngine;

/// <summary>
/// Playerの身体が通過したときだけ、指定したバックログに通知する。
/// </summary>
[RequireComponent(typeof(BoxCollider))]
public sealed class BacklogEnemyTrigger : MonoBehaviour
{
    private enum Action { Spawn, Despawn }

    [SerializeField] private BacklogEnemy enemy;
    [SerializeField] private Action action;

    private void OnTriggerEnter(Collider other)
    {
        // 武器やセンサーによる先行検知を避け、Mid_Colliderの進入を一度だけ拾う。
        if (enemy == null || enemy.AutoStart || other.isTrigger || !other.TryGetComponent<PlayerHealth>(out _)) return;

        if (action == Action.Spawn)
            enemy.RequestSpawn();
        else
            enemy.RequestDespawn();
    }
}
