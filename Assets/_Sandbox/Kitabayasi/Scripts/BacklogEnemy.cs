using UnityEngine;

/// <summary>
/// Playerの移動履歴を再生する。ステージ上のトリガーと出現位置は移動させない。
/// </summary>
[DisallowMultipleComponent]
public sealed class BacklogEnemy : MonoBehaviour
{
    private enum State { Waiting, Appearing, Tracking, Disappearing }

    [Tooltip("有効時は配置後に自動で記録を開始し、遅延時間後に再生位置で表示します。無効時はステージのトリガーを使用します。")]
    [SerializeField] private bool autoStart = true;
    [SerializeField] private Transform spawnPoint;
    [SerializeField] private Animator modelAnimator;
    [SerializeField] private CapsuleCollider attackCollider;
    [SerializeField, Min(0f)] private float delaySeconds = 1.5f;
    [SerializeField, Min(0f)] private float attackPower = 50f;

    private const double ShowDelay = 0.5;
    private const double AppearanceDuration = 1.0;
    private const double DisappearanceDuration = 1.0;
    private static readonly int Idle = Animator.StringToHash("Base Layer.Idle");
    private static readonly int Run = Animator.StringToHash("Base Layer.Run");
    private static readonly int Jump = Animator.StringToHash("Base Layer.Jump");
    private static readonly int DoubleJump = Animator.StringToHash("Base Layer.Doublejump");
    private static readonly int KickJump = Animator.StringToHash("Base Layer.Kickjump");
    private static readonly int Landing = Animator.StringToHash("Base Layer.Landing");

    private struct Sample
    {
        public double Time;
        public Vector3 Position;
        public Quaternion Rotation;
        public float Facing;
        public int Motion;
        public float NormalizedTime;
    }

    private static BacklogEnemy activeEnemy;
    private readonly EnemyPlayerReference player = new EnemyPlayerReference();
    private readonly Sample[] history = new Sample[2048];
    private int first;
    private int count;
    private State state;
    private double stateStart;
    private Animator playerAnimator;
    private PlayerHealth health;
    private PlayerRespawn respawn;
    private EnemyAttackHitData hit;
    private bool autoStartPending;

    public bool AutoStart => autoStart;

    private void Awake()
    {
        modelAnimator.fireEvents = false;
        ResetEnemy();
    }

    private void OnDisable()
    {
        ResetEnemy();
    }

    public void RequestSpawn()
    {
        if (!isActiveAndEnabled || state != State.Waiting || activeEnemy != null ||
            (!autoStart && spawnPoint == null) || !player.TryGetPlayerTransform(out Transform root))
            return;

        playerAnimator = root.GetComponent<Animator>();
        health = root.GetComponentInChildren<PlayerHealth>();
        respawn = root.GetComponent<PlayerRespawn>();
        if (!CanRecord())
        {
            ResetEnemy();
            return;
        }

        activeEnemy = this;
        health.Died += ResetEnemy;
        health.HealthRestored += ResetEnemy;
        autoStartPending = false;
        state = autoStart ? State.Tracking : State.Appearing;
        stateStart = Time.timeAsDouble;
        Record(stateStart);
    }

    public void RequestDespawn()
    {
        if (state != State.Appearing && state != State.Tracking) return;

        state = State.Disappearing;
        stateStart = Time.timeAsDouble;
        attackCollider.enabled = false;
        modelAnimator.speed = 0f;
    }

    private bool CanRecord()
    {
        return playerAnimator != null && playerAnimator.isActiveAndEnabled &&
            health != null && !health.IsDead && (respawn == null || !respawn.IsRespawning);
    }

    private void ResetEnemy()
    {
        if (health != null)
        {
            health.Died -= ResetEnemy;
            health.HealthRestored -= ResetEnemy;
        }
        if (activeEnemy == this) activeEnemy = null;
        state = State.Waiting;
        autoStartPending = autoStart;
        attackCollider.enabled = false;
        modelAnimator.gameObject.SetActive(false);
        first = count = 0;
        playerAnimator = null;
        health = null;
        respawn = null;
        player.Clear();
    }

    private void LateUpdate()
    {
        if (state == State.Waiting)
        {
            if (autoStartPending) RequestSpawn();
            return;
        }
        if (!CanRecord())
        {
            ResetEnemy();
            return;
        }

        // PauseとHitStopで止まる同じ時計で記録、再生、出現・消滅を進める。
        if (Time.deltaTime <= 0f) return;
        double now = Time.timeAsDouble;
        double elapsed = now - stateStart;
        if (state == State.Disappearing)
        {
            if (elapsed >= DisappearanceDuration)
            {
                ResetEnemy();
                autoStartPending = false;
            }
            return;
        }

        Record(now);
        if (state == State.Appearing)
        {
            if (elapsed < ShowDelay) return;
            if (!modelAnimator.gameObject.activeSelf)
            {
                transform.SetPositionAndRotation(spawnPoint.position, spawnPoint.rotation);
                transform.localScale = Vector3.one;
                modelAnimator.gameObject.SetActive(true);
                modelAnimator.speed = 1f;
                modelAnimator.Play(Idle, 0, 0f);
                modelAnimator.Update(0f);
            }

            if (elapsed < ShowDelay + AppearanceDuration) return;
            state = State.Tracking;
            modelAnimator.speed = 0f;
        }

        // 長い遅延の初回は履歴が揃うまで出現位置で待つ。
        double target = now - delaySeconds;
        if (target < history[first].Time)
        {
            attackCollider.enabled = false;
            return;
        }

        Replay(target);
        attackCollider.enabled = true;
    }

    private Sample At(int offset) => history[(first + offset) % history.Length];

    private void Record(double now)
    {
        AnimatorStateInfo motion = playerAnimator.IsInTransition(0)
            ? playerAnimator.GetNextAnimatorStateInfo(0)
            : playerAnimator.GetCurrentAnimatorStateInfo(0);
        int hash = motion.fullPathHash;
        Transform source = playerAnimator.transform;
        Sample sample = new Sample
        {
            Time = now,
            Position = source.position,
            Rotation = source.rotation,
            Facing = Mathf.Sign(source.localScale.x),
            Motion = hash,
            NormalizedTime = motion.normalizedTime
        };

        // 攻撃、食い込み、被弾などの間も移動だけを表現する。
        if (hash != Idle && hash != Run && hash != Jump && hash != DoubleJump &&
            hash != KickJump && hash != Landing)
        {
            Sample previous = count == 0 ? sample : At(count - 1);
            Vector3 delta = sample.Position - previous.Position;
            // 床ダッシュ開始時の接地補正で一瞬だけ落下姿勢に切り替わるのを防ぐ。
            float horizontal = Mathf.Abs(delta.x);
            if (Mathf.Abs(delta.y) > Mathf.Max(horizontal, 0.001f))
                sample.Motion = delta.y > 0f ? Jump : Landing;
            else
                sample.Motion = horizontal > 0.001f ? Run : Idle;
            sample.NormalizedTime = previous.Motion == sample.Motion
                ? previous.NormalizedTime + (float)(now - previous.Time)
                : 0f;
        }

        // 最新点は毎フレーム更新し、遅延区間が容量を超える高FPS時だけ間引く。
        double minInterval = delaySeconds / (history.Length - 2);
        if ((count > 0 && now <= At(count - 1).Time) ||
            (count >= 2 && At(count - 1).Time - At(count - 2).Time < minInterval))
        {
            count--;
        }
        if (count == history.Length)
        {
            first = (first + 1) % history.Length;
            count--;
        }
        history[(first + count) % history.Length] = sample;
        count++;
    }

    private void Replay(double target)
    {
        int low = 0;
        int high = count - 1;
        while (high - low > 1)
        {
            int mid = (low + high) / 2;
            if (At(mid).Time <= target) low = mid;
            else high = mid;
        }

        Sample a = At(low);
        Sample b = At(high);
        float t = b.Time > a.Time ? Mathf.Clamp01((float)((target - a.Time) / (b.Time - a.Time))) : 0f;
        transform.SetPositionAndRotation(Vector3.Lerp(a.Position, b.Position, t),
            Quaternion.Slerp(a.Rotation, b.Rotation, t));

        // 左右反転とステート切替は記録時刻で切り替え、同一モーション内だけ補間する。
        Sample pose = t >= 1f ? b : a;
        transform.localScale = new Vector3(pose.Facing, 1f, 1f);
        if (a.Motion == b.Motion && a.NormalizedTime <= b.NormalizedTime)
            pose.NormalizedTime = Mathf.Lerp(a.NormalizedTime, b.NormalizedTime, t);

        if (!modelAnimator.gameObject.activeSelf)
        {
            modelAnimator.gameObject.SetActive(true);
            modelAnimator.speed = 0f;
        }
        modelAnimator.Play(pose.Motion, 0, pose.NormalizedTime);
        modelAnimator.Update(0f);
    }

    private void OnTriggerEnter(Collider other) => TryAttack(other);
    private void OnTriggerStay(Collider other) => TryAttack(other);

    private void TryAttack(Collider other)
    {
        if (!isActiveAndEnabled || state != State.Tracking || !attackCollider.enabled ||
            Time.timeScale <= 0f || !CanRecord() ||
            other.isTrigger || !player.IsPlayerCollider(other) ||
            !player.TryGetAttackHitReceiver(true, out IAttackHitReceiver receiver, out _))
            return;

        // 被弾可否と無敵時間はPlayerAttackHitReceiverが判定する。
        if (hit == null || hit.Damage != attackPower)
            hit = new EnemyAttackHitData(null, attackPower);
        receiver.ReceiveAttackHit(hit);
    }
}
