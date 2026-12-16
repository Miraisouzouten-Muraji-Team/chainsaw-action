using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>ボスの撃破演出が終わったときにギミックを解除する。</summary>
    [DisallowMultipleComponent]
    public sealed class BossDefeatedCondition : GimmickConditionBase
    {
        [SerializeField] private BossController boss;

        private void Update()
        {
            if (boss == null || !boss.IsDefeatComplete)
                return;

            CompleteCondition();
            enabled = false;
        }
    }
}
