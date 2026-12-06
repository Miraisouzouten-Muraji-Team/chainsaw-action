using System;
using UnityEngine;

/// <summary>
/// Enemy共通の死亡State。
/// 具体的な死亡演出をIEnemyDeathStrategyへ委譲する。
/// </summary>
/// <remarks>
/// 責務:
/// ・死亡StateのEnter / Update / Exitを管理する。
/// ・死亡処理をIEnemyDeathStrategyへ委譲する。
/// ・Strategyの完了を受けてStateMachineへ死亡完了を通知する。
///
/// 担当しない責務:
/// ・HPの保持や死亡判定。
/// ・メッシュ分割や縮小の具体処理。
/// ・Enemy GameObjectの破棄。
/// ・実際のState切り替え。
/// </remarks>
public sealed class EnemyDeathState : IEnemyState
{
    private readonly IEnemyDeathStrategy deathStrategy;
    private readonly Action requestDeathCompletion;

    private bool hasRequestedDeathCompletion;
    private bool hasFailedDeathEffect;

    public EnemyDeathState(
        IEnemyDeathStrategy deathStrategy,
        Action requestDeathCompletion)
    {
        this.deathStrategy = deathStrategy
            ?? throw new ArgumentNullException(nameof(deathStrategy));

        this.requestDeathCompletion = requestDeathCompletion
            ?? throw new ArgumentNullException(nameof(requestDeathCompletion));
    }

    public void Enter()
    {
        hasRequestedDeathCompletion = false;
        hasFailedDeathEffect = false;

        try
        {
            deathStrategy.BeginDeath();
        }
        catch (Exception exception) when (EnemyDeathException.IsRecoverable(exception))
        {
            // 開始に失敗した演出の完了を待たず、通常の死亡完了経路に進む。
            hasFailedDeathEffect = true;
            Debug.LogException(exception);
        }
    }

    public void Update()
    {
        if (hasRequestedDeathCompletion)
        {
            return;
        }

        try
        {
            if (!hasFailedDeathEffect && !deathStrategy.UpdateDeath())
                return;
        }
        catch (Exception exception) when (EnemyDeathException.IsRecoverable(exception))
        {
            Debug.LogException(exception);
        }

        hasRequestedDeathCompletion = true;

        requestDeathCompletion.Invoke();
    }

    public void Exit()
    {
        try
        {
            deathStrategy.EndDeath();
        }
        catch (Exception exception) when (EnemyDeathException.IsRecoverable(exception))
        {
            Debug.LogException(exception);
        }
    }
}

// 死亡通知と演出で同じ例外境界を使う。ランタイムの致命的な障害は伝播させる。
internal static class EnemyDeathException
{
    internal static bool IsRecoverable(Exception exception) =>
        exception is not (OutOfMemoryException or StackOverflowException or
            System.Runtime.InteropServices.SEHException or
            AppDomainUnloadedException or System.Threading.ThreadAbortException);
}
