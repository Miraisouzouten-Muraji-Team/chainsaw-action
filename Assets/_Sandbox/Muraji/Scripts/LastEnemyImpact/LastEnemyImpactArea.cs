using System;
using System.Collections.Generic;
using Project.InGame.Boss;
using UnityEngine;
using UnityEngine.SceneManagement;

// エリアに登録された敵の致死打を検知し、命中フレームの描画を依頼する。
[DisallowMultipleComponent]
[DefaultExecutionOrder(31000)]
public sealed class LastEnemyImpactArea : MonoBehaviour
{
    private const string BOSS_STAGE_SCENE = "BossStage";

    [Tooltip("この戦闘で使う3DのエリアColliderです。未指定なら同じオブジェクトから取得します。")]
    [SerializeField] private Collider area;
    [Tooltip("インパクトの表示順と長さを設定したシーン内の表示担当です。")]
    [SerializeField] private LastEnemyImpactDisplay display;
    [Tooltip("時間差の増援がある場合は初期敵と増援を合わせた総撃破数を指定します。0なら登録済みの敵が全滅した時点で表示します。")]
    [SerializeField, Min(0)] private int requiredKills;

    private static event Action<EnemyHealth> LethalHit;
    private static event Action<GameObject> EffectSpawned;
    private readonly Dictionary<EnemyHealth, Action<int, int>> handlers = new();
    private readonly Dictionary<BossHealth, Action<float, float>> bossHandlers = new();
    private readonly HashSet<Component> defeated = new();
    private bool bossStageOnly;
    private bool pending;
    private bool completed;

    // スクリプトの再読み込みを省略する設定でも前回の通知先を消す。
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ClearEvents()
    {
        LethalHit = null;
        EffectSpawned = null;
    }

    // チェーンソーの実ダメージでHPが0になったことを通知する。
    public static void NotifyLethalHit(EnemyHealth enemy) => LethalHit?.Invoke(enemy);

    // 生成された命中・撃破エフェクトを、撮影待ちのエリアへ通知する。
    public static void NotifyEffect(GameObject effect) => EffectSpawned?.Invoke(effect);

    // BossStageで既存の表示担当を使い、ボス撃破を監視するエリアをシーン内に一つ用意する。
    internal static void EnsureBossStageTracker(LastEnemyImpactDisplay target)
    {
        var scene = target.gameObject.scene;
        if (scene.name != BOSS_STAGE_SCENE) return;
        foreach (LastEnemyImpactArea tracker in FindObjectsByType<LastEnemyImpactArea>(FindObjectsSortMode.None))
            if (tracker.bossStageOnly && tracker.gameObject.scene == scene) return;

        var root = new GameObject("Boss Impact Tracker");
        root.SetActive(false);
        if (root.scene != scene) SceneManager.MoveGameObjectToScene(root, scene);
        root.transform.SetParent(target.transform, false);
        var trackerForStage = root.AddComponent<LastEnemyImpactArea>();
        trackerForStage.bossStageOnly = true;
        trackerForStage.display = target;
        root.SetActive(true);
    }

    // エリアと表示担当の設定を確認する。
    private void Awake()
    {
        if (bossStageOnly && display != null) return;
        if (area == null) area = GetComponent<Collider>();
        if (area != null && display != null &&
            (area is BoxCollider || area is SphereCollider || area is CapsuleCollider ||
             (area is MeshCollider mesh && mesh.convex))) return;
        Debug.LogError("最後の敵の演出にはBox・Sphere・Capsule・Convex MeshのエリアColliderと表示担当が必要です。", this);
        enabled = false;
    }

    // 初期配置を登録し、生成直後の命中とリスポーンを監視する。
    private void OnEnable()
    {
        LethalHit += OnLethalHit;
        EffectSpawned += OnEffect;
        EnemyRespawnManager.LayerObjectsReset += OnReset;
        Scan();
    }

    // エリアに入った敵を同一個体につき一度登録する。
    private void OnTriggerEnter(Collider other)
    {
        if (!bossStageOnly) Track(ResolveHealth(other));
    }

    // ボスの子にシールド表示用のEnemyHealthがあっても、本体のHPを選ぶ。
    private static Component ResolveHealth(Collider other)
    {
        BossHealth boss = other.GetComponentInParent<BossHealth>();
        if (boss != null) return boss;
        return other.GetComponentInParent<EnemyHealth>();
    }

    // トリガーの通知がまだ届いていない配置も検索する。通常フレームでは実行しない。
    private void Scan()
    {
        if (bossStageOnly)
        {
            foreach (BossHealth boss in FindObjectsByType<BossHealth>(FindObjectsSortMode.None))
                Track(boss);
            return;
        }
        if (area == null || !area.enabled || !area.gameObject.activeInHierarchy) return;
        Bounds bounds = area.bounds;
        foreach (Collider other in Physics.OverlapBox(bounds.center, bounds.extents, Quaternion.identity,
                     ~0, QueryTriggerInteraction.Collide))
        {
            if (other == area || other.gameObject.scene != gameObject.scene) continue;
            Component enemy = ResolveHealth(other);
            if (enemy == null || IsTracked(enemy)) continue;
            if (Contains(enemy.transform.position) || Physics.ComputePenetration(area, area.transform.position,
                    area.transform.rotation, other, other.transform.position, other.transform.rotation, out _, out _))
                Track(enemy);
        }
    }

    // 敵が生成された位置がエリア内にあるか実形状で確認する。
    private bool Contains(Vector3 position) => area != null && area.enabled && area.gameObject.activeInHierarchy &&
        area.bounds.Contains(position) && (area.ClosestPoint(position) - position).sqrMagnitude <= 0.000001f;

    // HP変更を死亡演出より前に受け取り、エリア外へ動いた登録敵も追跡する。
    private void Track(Component target)
    {
        if (completed || target == null || target.gameObject.scene != gameObject.scene || IsTracked(target)) return;
        if (target is BossHealth boss)
        {
            // BossHealthは変更後のHPと最大HPを渡す。死亡処理の前に現在HPを受け取る。
            void OnBossHealthChanged(float current, float _)
            {
                if (current <= 0f && (!bossStageOnly || !HasConfiguredBossArea(boss)))
                    ConfirmDefeat(boss);
            }
            bossHandlers.Add(boss, OnBossHealthChanged);
            boss.HealthChanged += OnBossHealthChanged;
            return;
        }

        if (target is not EnemyHealth enemy || bossStageOnly || enemy.GetComponentInParent<BossHealth>() != null) return;
        void OnHealthChanged(int before, int after)
        {
            if (before > 0 && after == 0) OnLethalHit(enemy);
        }
        handlers.Add(enemy, OnHealthChanged);
        enemy.HealthChanged += OnHealthChanged;
    }

    // 監視を開始したHPコンポーネントを一度だけ登録する。
    private bool IsTracked(Component target) => target is BossHealth boss
        ? bossHandlers.ContainsKey(boss)
        : target is EnemyHealth enemy && handlers.ContainsKey(enemy);

    // ボスがエリアに登録済みなら、そのエリアのクリア条件と演出設定を優先する。
    private static bool HasConfiguredBossArea(BossHealth boss)
    {
        foreach (LastEnemyImpactArea tracker in FindObjectsByType<LastEnemyImpactArea>(FindObjectsSortMode.None))
            if (!tracker.bossStageOnly && !tracker.completed && tracker.isActiveAndEnabled &&
                tracker.display != null && tracker.display.isActiveAndEnabled && tracker.bossHandlers.ContainsKey(boss))
                return true;
        return false;
    }

    // 通常敵の致死打を受け取り、接触通知より先に倒れた場合も同じエリアの敵として扱う。
    private void OnLethalHit(EnemyHealth enemy)
    {
        if (bossStageOnly || completed || enemy == null || enemy.gameObject.scene != gameObject.scene ||
            defeated.Contains(enemy) || enemy.GetComponentInParent<BossHealth>() != null) return;
        if (!handlers.ContainsKey(enemy))
        {
            Scan();
            if (!handlers.ContainsKey(enemy) && !Contains(enemy.transform.position)) return;
            Track(enemy);
        }
        ConfirmDefeat(enemy);
    }

    // どちらのHPでも撃破は一体につき一度。全滅を確認して姿勢を撮影する。
    private void ConfirmDefeat(Component enemy)
    {
        if (completed || enemy == null || !defeated.Add(enemy)) return;
        if (defeated.Count < requiredKills) return;
        Scan();
        if (HasLivingEnemy()) return;
        pending = display != null && display.CaptureHit(this, enemy);
    }

    // 同じ敵にColliderが複数あっても生存判定は一度だけ行う。
    private bool HasLivingEnemy()
    {
        foreach (EnemyHealth enemy in handlers.Keys)
            if (enemy != null && enemy.gameObject.activeInHierarchy && !enemy.IsDead) return true;
        foreach (BossHealth boss in bossHandlers.Keys)
            if (boss != null && boss.gameObject.activeInHierarchy && !boss.IsDead) return true;
        return false;
    }

    // 命中と同じフレームで生成されたエフェクトを撮影対象に加える。
    private void OnEffect(GameObject effect)
    {
        if (pending && effect != null && effect.scene == gameObject.scene) display.AddEffect(this, effect);
    }

    // 同期生成の増援と命中エフェクトが揃ってから、描画前に再生を確定する。
    private void LateUpdate()
    {
        if (!pending) return;
        pending = false;
        Scan();
        if (HasLivingEnemy()) display.Cancel(this);
        else completed = display.Play(this);
    }

    // 同じシーンの敵がリスポーンしたら新しい戦闘として数え直す。
    private void OnReset(EnemyRespawnManager manager)
    {
        if (manager.gameObject.scene != gameObject.scene) return;
        ClearEncounter();
        Scan();
    }

    // エリアの購読と撮影待ちを解除する。
    private void OnDisable()
    {
        LethalHit -= OnLethalHit;
        EffectSpawned -= OnEffect;
        EnemyRespawnManager.LayerObjectsReset -= OnReset;
        ClearEncounter();
    }

    // 旧個体の通知と撃破数を破棄し、再登録できる状態に戻す。
    private void ClearEncounter()
    {
        foreach (var pair in handlers)
            if (pair.Key != null) pair.Key.HealthChanged -= pair.Value;
        foreach (var pair in bossHandlers)
            if (pair.Key != null) pair.Key.HealthChanged -= pair.Value;
        handlers.Clear();
        bossHandlers.Clear();
        defeated.Clear();
        if (display != null) display.Cancel(this);
        pending = false;
        completed = false;
    }
}
