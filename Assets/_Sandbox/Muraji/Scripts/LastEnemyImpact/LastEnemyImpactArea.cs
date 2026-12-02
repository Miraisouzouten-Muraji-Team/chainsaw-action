using System;
using System.Collections.Generic;
using UnityEngine;

// エリアに登録された敵の致死打を検知し、命中フレームの描画を依頼する。
[DisallowMultipleComponent]
[DefaultExecutionOrder(31000)]
public sealed class LastEnemyImpactArea : MonoBehaviour
{
    [Tooltip("この戦闘で使う3DのエリアColliderです。未指定なら同じオブジェクトから取得します。")]
    [SerializeField] private Collider area;
    [Tooltip("インパクトの表示順と長さを設定したシーン内の表示担当です。")]
    [SerializeField] private LastEnemyImpactDisplay display;
    [Tooltip("時間差の増援がある場合は初期敵と増援を合わせた総撃破数を指定します。0なら登録済みの敵が全滅した時点で表示します。")]
    [SerializeField, Min(0)] private int requiredKills;

    private static event Action<EnemyHealth> LethalHit;
    private static event Action<GameObject> EffectSpawned;
    private readonly Dictionary<EnemyHealth, Action<int, int>> handlers = new();
    private readonly HashSet<EnemyHealth> defeated = new();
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

    // エリアと表示担当の設定を確認する。
    private void Awake()
    {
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
    private void OnTriggerEnter(Collider other) => Track(other.GetComponentInParent<EnemyHealth>());

    // トリガーの通知がまだ届いていない配置も検索する。通常フレームでは実行しない。
    private void Scan()
    {
        if (area == null || !area.enabled || !area.gameObject.activeInHierarchy) return;
        Bounds bounds = area.bounds;
        foreach (Collider other in Physics.OverlapBox(bounds.center, bounds.extents, Quaternion.identity,
                     ~0, QueryTriggerInteraction.Collide))
        {
            if (other == area || other.gameObject.scene != gameObject.scene) continue;
            EnemyHealth enemy = other.GetComponentInParent<EnemyHealth>();
            if (enemy == null || handlers.ContainsKey(enemy)) continue;
            if (Contains(enemy.transform.position) || Physics.ComputePenetration(area, area.transform.position,
                    area.transform.rotation, other, other.transform.position, other.transform.rotation, out _, out _))
                Track(enemy);
        }
    }

    // 敵が生成された位置がエリア内にあるか実形状で確認する。
    private bool Contains(Vector3 position) => area != null && area.enabled && area.gameObject.activeInHierarchy &&
        area.bounds.Contains(position) && (area.ClosestPoint(position) - position).sqrMagnitude <= 0.000001f;

    // HP変更を死亡演出より前に受け取り、エリア外へ動いた登録敵も追跡する。
    private void Track(EnemyHealth enemy)
    {
        if (completed || enemy == null || enemy.gameObject.scene != gameObject.scene || handlers.ContainsKey(enemy)) return;
        void OnHealthChanged(int before, int after)
        {
            if (before > 0 && after == 0) OnLethalHit(enemy);
        }
        handlers.Add(enemy, OnHealthChanged);
        enemy.HealthChanged += OnHealthChanged;
    }

    // 残りの敵がいなければ、敵モデルが消える前に致死打の姿勢を保存する。
    private void OnLethalHit(EnemyHealth enemy)
    {
        if (completed || enemy == null || enemy.gameObject.scene != gameObject.scene || defeated.Contains(enemy)) return;
        if (!handlers.ContainsKey(enemy))
        {
            Scan();
            if (!handlers.ContainsKey(enemy) && !Contains(enemy.transform.position)) return;
            Track(enemy);
        }
        defeated.Add(enemy);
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
        handlers.Clear();
        defeated.Clear();
        if (display != null) display.Cancel(this);
        pending = false;
        completed = false;
    }
}
