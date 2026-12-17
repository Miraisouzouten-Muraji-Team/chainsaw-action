using UnityEngine;

/// <summary>ゲーム画面内にいるとき、Animatorの左右の接地イベントを敵本体へ渡す。</summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Animator))]
[DefaultExecutionOrder(21001)] // カメラ更新と休止・復帰の判定後に、同じフレームで再生する。
public sealed class ChargeEnemyFootstepEvents : MonoBehaviour
{
    [SerializeField] private EnemySound enemySound;
    [SerializeField] private EnemyActivityGate activityGate;

    private bool rightFootstepPending;
    private bool leftFootstepPending;

    public void OnRightFootstep() => rightFootstepPending = isActiveAndEnabled;
    public void OnLeftFootstep() => leftFootstepPending = isActiveAndEnabled;

    private void LateUpdate()
    {
        if (!rightFootstepPending && !leftFootstepPending)
        {
            return;
        }

        bool playRight = rightFootstepPending;
        bool playLeft = leftFootstepPending;
        ClearPendingFootsteps();

        if (enemySound == null || !enemySound.isActiveAndEnabled)
        {
            return;
        }

        if (activityGate == null)
        {
            activityGate = enemySound.GetComponent<EnemyActivityGate>();
        }

        if (activityGate == null || !activityGate.IsInGameView())
        {
            return;
        }

        if (playRight) enemySound.PlayRightFootstep();
        if (playLeft) enemySound.PlayLeftFootstep();
    }

    private void OnDisable() => ClearPendingFootsteps();

    private void ClearPendingFootsteps()
    {
        rightFootstepPending = false;
        leftFootstepPending = false;
    }
}
