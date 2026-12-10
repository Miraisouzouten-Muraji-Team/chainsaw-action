using System;
using System.Collections.Generic;
using UnityEngine;

public partial class ChainsawAttack
{
    [Serializable]
    private struct TraceBinding
    {
        [Tooltip("特定の攻撃データだけに適用します。空欄ならステート名で選びます。")] public AttackData attack;
        [Tooltip("生成済みの軌跡と弱攻撃判定設定です。")] public AttackHitDetectionParameter parameter;
    }

    [SerializeField, Tooltip("攻撃ステートごとの設定です。専用の攻撃データ設定を優先します。")]
    private TraceBinding[] traceBindings;
    [SerializeField, Tooltip("プレイヤー直下に配置した右向き用の補助Boxです。")]
    private BoxCollider attackAssistSensor;
    [SerializeField, Tooltip("実行中に採用した補助対象です。")] private MonoBehaviour assistTarget;
    [SerializeField, Tooltip("武器本体、軌跡、補助で成立した累計回数です。")] private Vector3Int weakHitCounts;
    [SerializeField, Tooltip("最後に命中した秒数と正規化時刻です。")] private Vector2 weakHitTime;
    [SerializeField, Tooltip("直近の評価区間のサンプル数です。")] private int traceSamples;
    [SerializeField, Tooltip("直近の描画FPSです。")] private float traceFps;
    [SerializeField, Tooltip("現在の仮想半径倍率です。")] private float traceExpansion;

    private const float CONTACT_EPSILON = 0.001f;
    private AttackHitDetectionParameter traceData;
    private float traceTime;
    private double traceClock, assistSeen;
    private Vector3 previousPosition;
    private Quaternion previousRotation;
    private float previousFacing;
    private CapsuleCollider bladeCapsule;
    private Collider[] traceOverlaps = new Collider[32];
    private readonly List<Body> traceBodies = new();
    private readonly HashSet<Collider> seenShapes = new();
    private readonly List<Vector3> debugTrail = new();
    private Blade debugBlade, debugExpanded, debugHit;
    private Vector3 debugPoint, debugSensorCenter, debugSensorSize;
    private Quaternion debugSensorRotation;
    private bool hasDebugHit;

    private readonly List<Contact> physicalContacts = new();

    private struct Body
    {
        public Collider collider;
        public MonoBehaviour enemy;
        public WeakAttackMovingTarget moving;
    }
    private struct Blade
    {
        public Vector3 a, b;
        public float radius;
        public Vector3 Center => (a + b) * 0.5f;
    }
    private struct Contact
    {
        public Collider collider;
        public Vector3 point;
        public Blade blade;
        public float time;
        public int kind;
    }

    // 現在のステート・攻撃データ・コントローラと一致するベイクを選ぶ。
    internal void BeginWeakTrace(string statePath, Animator animator, AttackData attack)
    {
        if (!weakAttackDigging || !attackPrepared || traceBindings == null || !weakAttackController || !(hitBox is CapsuleCollider capsule)) return;
        foreach (TraceBinding binding in traceBindings)
        {
            var data = binding.parameter;
            if (!data || !data.useTrajectory || data.bakedPath != statePath || data.statePath != statePath ||
                data.controller != animator.runtimeAnimatorController || !data.clip || data.samples == null ||
                data.samples.Length < 2 || data.windows == null || data.windows.Length == 0 ||
                data.enemyLayers.value == 0 || (binding.attack && binding.attack != attack)) continue;
            traceData = data;
            if (binding.attack == attack) break;
        }
        if (!traceData) return;
        bladeCapsule = capsule;
        CacheTraceBounds();
        previousPosition = weakAttackController.transform.position;
        previousRotation = weakAttackController.transform.rotation;
        previousFacing = weakAttackController.FacingDirection;
        traceClock = Time.timeAsDouble;
        traceTime = 0f;
        hasDebugHit = false;
        if (traceData.useAssist && attackAssistSensor) PrimeAssist();
    }

    private struct RootPose
    {
        public double time;
        public Vector3 position;
        public Quaternion rotation;
        public float facing;
    }
    private readonly List<RootPose> rootHistory = new();
    private SensorPlayerController traceOwner;

    // 物理更新の移動履歴を保存し、入力猶予より古い不要な区間を取り除く。
    private void RecordTraceRoot()
    {
        if (traceBindings == null || traceBindings.Length == 0) return;
        if (!traceOwner) traceOwner = GetComponentInParent<SensorPlayerController>();
        if (!traceOwner) return;
        double now = Time.fixedTimeAsDouble;
        float grace = 0f;
        foreach (var binding in traceBindings)
            if (binding.parameter) grace = Mathf.Max(grace, binding.parameter.beforeInput);
        double oldest = now - grace;
        if (traceData && !weakAttackContactAccepted) oldest = Math.Min(oldest, traceClock);
        int drop = 0;
        while (drop + 1 < rootHistory.Count && rootHistory[drop + 1].time < oldest) drop++;
        if (drop > 0) rootHistory.RemoveRange(0, drop);
        rootHistory.Add(new RootPose { time = now, position = traceOwner.transform.position,
            rotation = traceOwner.transform.rotation, facing = traceOwner.FacingDirection });
    }

    // 指定した時刻を挟む物理姿勢の間を補間する。反転は記録された時刻に切り替える。
    private RootPose RootAt(double clock, RootPose start, RootPose end)
    {
        RootPose left = start, right = end;
        foreach (var pose in rootHistory)
        {
            if (pose.time <= start.time || pose.time >= end.time) continue;
            if (pose.time <= clock) left = pose;
            else { right = pose; break; }
        }
        float blend = right.time > left.time ? Mathf.Clamp01((float)((clock-left.time)/(right.time-left.time))) : 1f;
        return new RootPose {time = clock, position = Vector3.Lerp(left.position,right.position,blend),
            rotation = Quaternion.Slerp(left.rotation,right.rotation,blend), facing = blend >= 1f ? right.facing : left.facing};
    }

    // 入力前の実測経路を入力時にまとめて調べる。待機中は物理照会を行わない。
    private void PrimeAssist()
    {
        Physics.SyncTransforms();
        RootPose end = new RootPose {time=traceClock,position=previousPosition,rotation=previousRotation,facing=previousFacing};
        RootPose start = rootHistory.Count > 0 ? rootHistory[0] : end;
        double begin = Math.Max(start.time, end.time - traceData.beforeInput);
        RootPose previous = RootAt(begin,start,end);
        foreach (var pose in rootHistory)
        {
            if (pose.time <= begin || pose.time >= end.time) continue;
            ScanAssistSegment(previous,pose);
            previous=pose;
        }
        ScanAssistSegment(previous,end);
    }

    // センサーの通過区間に重なる敵だけを集めて前方の最寄り対象を選ぶ。
    private void ScanAssistSegment(RootPose from, RootPose to, float fromTime = 0f, float toTime = 0f)
    {
        GetSensor(to.position,to.rotation,to.facing,out var center,out _,out var half);
        Bounds bounds = new Bounds(from.position,Vector3.zero);
        bounds.Encapsulate(to.position);
        bounds.Expand(2f*((center-to.position).magnitude+half.magnitude));
        CollectTraceBodies(bounds);
        int steps=Mathf.Max(1,Mathf.CeilToInt((to.position-from.position).magnitude/
            Mathf.Max(0.01f,Mathf.Min(half.x,half.y)*0.5f)));
        for (int i=0;i<=steps;i++)
        {
            float k=(float)i/steps;
            Vector3 pos=Vector3.Lerp(from.position,to.position,k);
            Quaternion rot=Quaternion.Slerp(from.rotation,to.rotation,k);
            float facing=i==steps?to.facing:from.facing;
            SelectAssist(WorldBlade(Mathf.Lerp(fromTime,toTime,k),pos,rot,facing),pos,rot,facing,from.time+(to.time-from.time)*k);
        }
    }

    // 攻撃終了・中断・無効化で対象と前回姿勢を解放する。
    private void ClearTrace()
    {
        physicalContacts.Clear();
        traceData = null;
        assistTarget = null;
        assistSeen = double.NegativeInfinity;
        traceBodies.Clear();
        seenShapes.Clear();
        debugTrail.Clear();
    }

    // 物理イベントでは候補だけ保存し、履歴を調べた後で命中時刻を比較する。
    private void RecordBladeContact(Collider other)
    {
        if (!traceData || !other || !hitWindowOpen || !bladeCapsule.enabled ||
            weakAttackContactAccepted || weakDigHolding || !ChainsawContactZone.AllowsAttack(other) ||
            (traceData.enemyLayers.value & (1 << other.gameObject.layer)) == 0 ||
            !weakAttackAnimator.TryGetAttackProgress(out float time) || !IsActiveTraceTime(time)) return;
        var receiver=SensorChainsawContactDetector.FindAttackReceiver(other);
        if (!SensorChainsawContactDetector.CanReceiveEnemyHit(receiver) ||
            (!(receiver is EnemyAttackHitReceiver) && !weakAttackDigging.IsEnemyHitLayer(other))) return;
        foreach (var candidate in physicalContacts)
            if (candidate.collider==other && candidate.time<=time) return;
        Blade blade=default;
        AttackHitDetectionParameter.ReadCapsule(bladeCapsule,out blade.a,out blade.b,out blade.radius);
        physicalContacts.Add(new Contact {collider=other,time=time,blade=blade,kind=0,
            point=other is MeshCollider mesh && !mesh.convex ? other.bounds.ClosestPoint(blade.Center) : other.ClosestPoint(blade.Center)});
    }

    // 保存した局所姿勢を補間し、現在の左右向きと移動経路に変換する。
    private Blade WorldBlade(float time, Vector3 pos, Quaternion rotation, float facing)
    {
        var samples = traceData.samples;
        float index = Mathf.Clamp01(time) * (samples.Length - 1);
        int i = Mathf.Min(samples.Length - 2, Mathf.FloorToInt(index));
        float k = index - i;
        var first = samples[i];
        var last = samples[i+1];
        Vector3 scale = weakAttackController.transform.lossyScale;
        scale.x = Mathf.Abs(scale.x) * (facing < 0f ? -1f : 1f);
        return new Blade {
            a = pos + rotation * Vector3.Scale(Vector3.Lerp(first.a,last.a,k),scale),
            b = pos + rotation * Vector3.Scale(Vector3.Lerp(first.b,last.b,k),scale),
            radius = Mathf.Lerp(first.radius,last.radius,k)
        };
    }

    // 右向きの手動配置をプレイヤー基準で左右反転し、武器ボーンの姿勢から独立させる。
    private void GetSensor(Vector3 pos, Quaternion rot, float facing, out Vector3 center, out Quaternion orientation, out Vector3 half)
    {
        Transform box = attackAssistSensor.transform;
        Transform root = weakAttackController.transform;
        Vector3 local = root.InverseTransformPoint(box.TransformPoint(attackAssistSensor.center));
        local.x = Mathf.Abs(local.x) * (facing < 0f ? -1f : 1f);
        Vector3 scale = root.lossyScale;
        scale.x = Mathf.Abs(scale.x);
        center = pos + rot * Vector3.Scale(local, scale);
        Quaternion relative = Quaternion.Inverse(root.rotation) * box.rotation;
        if (facing < 0f) relative = new Quaternion(relative.x,-relative.y,-relative.z,relative.w);
        orientation = rot * relative;
        Vector3 size = Vector3.Scale(box.lossyScale,attackAssistSensor.size);
        half = new Vector3(Mathf.Abs(size.x),Mathf.Abs(size.y),Mathf.Abs(size.z)) * 0.5f;
        debugSensorCenter = center;
        debugSensorSize = half * 2f;
        debugSensorRotation = orientation;
    }

    // 時間区間の周囲だけを照会し、移動する敵は登録された経路の範囲でも候補に加える。
    private void CollectTraceBodies(Bounds bounds)
    {
        traceBodies.Clear();
        seenShapes.Clear();
        int count;
        do
        {
            count = Physics.OverlapBoxNonAlloc(bounds.center,bounds.extents,traceOverlaps,Quaternion.identity,
                traceData.enemyLayers,QueryTriggerInteraction.Collide);
            if (count < traceOverlaps.Length) break;
            Array.Resize(ref traceOverlaps, traceOverlaps.Length * 2);
        } while (true);
        for (int i=0; i<count; i++) AddTraceBody(traceOverlaps[i]);
        foreach (var moving in WeakAttackMovingTarget.Active)
        {
            if (!moving) continue;
            foreach (var shape in moving.Shapes)
            {
                if (!shape || !shape.enabled) continue;
                Bounds sweep = shape.bounds;
                float reach = (sweep.center - moving.transform.position).magnitude + sweep.extents.magnitude;
                sweep = new Bounds(moving.transform.position, Vector3.one * (reach * 2f));
                sweep.Encapsulate(new Bounds(moving.PreviousPosition, Vector3.one * (reach * 2f)));
                if (bounds.Intersects(sweep)) AddTraceBody(shape);
            }
        }
    }

    // 武器の既存レイヤー・部位・無敵条件に合う候補だけを区間内で再利用する。
    private void AddTraceBody(Collider shape)
    {
        if (!shape || (shape is MeshCollider mesh && !mesh.convex) || !shape.enabled || !shape.gameObject.activeInHierarchy || !seenShapes.Add(shape) ||
            (traceData.enemyLayers.value & (1 << shape.gameObject.layer)) == 0 ||
            shape.transform.IsChildOf(weakAttackController.transform) ||
            Physics.GetIgnoreLayerCollision(hitBox.gameObject.layer,shape.gameObject.layer) ||
            Physics.GetIgnoreCollision(hitBox,shape) || !ChainsawContactZone.AllowsAttack(shape)) return;
        var receiver = SensorChainsawContactDetector.FindAttackReceiver(shape);
        if (!SensorChainsawContactDetector.CanReceiveEnemyHit(receiver)) return;
        if (!(receiver is EnemyAttackHitReceiver) && !weakAttackDigging.IsEnemyHitLayer(shape)) return;
        traceBodies.Add(new Body {collider=shape,enemy=receiver,moving=shape.GetComponentInParent<WeakAttackMovingTarget>()});
    }

    // 履歴姿勢のクエリ点を現在のCollider座標に移し、物理オブジェクトの位置を変更せず距離を測る。
    private static Vector3 Closest(Body body, Vector3 point, double clock)
    {
        var m = body.moving;
        if (!m) return body.collider.ClosestPoint(point);
        float ratio = Time.timeAsDouble > m.PreviousTime
            ? Mathf.Clamp01((float)((clock - m.PreviousTime)/(Time.timeAsDouble - m.PreviousTime))) : 1f;
        Transform t = m.transform;
        Vector3 pos = Vector3.Lerp(m.PreviousPosition,t.position,ratio);
        Quaternion rotation = Quaternion.Slerp(m.PreviousRotation,t.rotation,ratio);
        Quaternion delta = t.rotation * Quaternion.Inverse(rotation);
        Vector3 now = t.position + delta * (point-pos);
        return pos + Quaternion.Inverse(delta) * (body.collider.ClosestPoint(now)-t.position);
    }

    // 凸Colliderと刃の中心線の最近点を求め、Capsule表面までの距離を返す。
    private static float Gap(Body body, Blade blade, double clock, out Vector3 point)
    {
        Vector3 line = blade.b - blade.a;
        float lo=0f, hi=1f;
        for (int i=0; i<16 && (hi-lo)*line.magnitude > CONTACT_EPSILON*0.25f; i++)
        {
            float mid=(lo+hi)*0.5f;
            Vector3 p=blade.a+line*mid;
            Vector3 offset=p-Closest(body,p,clock);
            if (offset.sqrMagnitude < 1e-10f) { lo=hi=mid; break; }
            if (Vector3.Dot(offset,line)>0f) hi=mid; else lo=mid;
        }
        Vector3 onBlade=blade.a+line*((lo+hi)*0.5f);
        point=Closest(body,onBlade,clock);
        return Vector3.Distance(onBlade,point)-blade.radius;
    }

    // 前方Boxに重なる候補から、武器表面までの距離が最小の敵1体を選ぶ。
    private void SelectAssist(Blade blade, Vector3 pos, Quaternion rot, float facing, double clock)
    {
        GetSensor(pos,rot,facing,out var center,out var rotation,out var half);
        Vector3 boxOrigin=center-rotation*Vector3.Scale(attackAssistSensor.center,attackAssistSensor.transform.lossyScale);
        MonoBehaviour selected=null;
        float best=float.PositiveInfinity;
        foreach (var body in traceBodies)
        {
            Vector3 near=Closest(body,center,clock);
            if ((near.x-pos.x)*facing < 0f) continue;
            Transform target=body.collider.transform;
            Vector3 shapePos=target.position;
            Quaternion shapeRot=target.rotation;
            var m=body.moving;
            if (m && Time.timeAsDouble > m.PreviousTime)
            {
                float t=Mathf.Clamp01((float)((clock-m.PreviousTime)/(Time.timeAsDouble-m.PreviousTime)));
                Quaternion historical=Quaternion.Slerp(m.PreviousRotation,m.transform.rotation,t);
                Quaternion delta=historical*Quaternion.Inverse(m.transform.rotation);
                shapePos=Vector3.Lerp(m.PreviousPosition,m.transform.position,t)+delta*(shapePos-m.transform.position);
                shapeRot=delta*shapeRot;
            }
            if (!Physics.ComputePenetration(attackAssistSensor,boxOrigin,rotation,body.collider,shapePos,shapeRot,out _,out _)) continue;
            float gap=Gap(body,blade,clock,out var point);
            if (gap>=best || Blocked(pos,point)) continue;
            best=gap;
            selected=body.enemy;
        }
        if (selected) { assistTarget=selected; assistSeen=clock; }
        else if (clock-assistSeen>traceData.afterInput) assistTarget=null;
    }

    // プレイヤーから命中点までを地形が遮る場合は補助を拒否する。
    private bool Blocked(Vector3 pos,Vector3 point) => traceData.blockThroughWalls &&
        Physics.Linecast(pos,point,traceData.obstacleLayers,QueryTriggerInteraction.Ignore);

    // 現在までに横切った全有効区間を調べ、通常命中を優先して一度だけ既存処理へ渡す。
    internal void EvaluateWeakTrace()
    {
        if (!traceData || !attackPrepared || weakAttackContactAccepted || weakDigHolding ||
            !weakAttackController || weakAttackController.IsImpactFrameFrozen || Time.timeScale<=0f ||
            !weakAttackAnimator.TryGetAttackProgress(out float raw)) return;
        float end=Mathf.Clamp01(raw);
        if (end<traceTime || (end==traceTime && traceClock==Time.timeAsDouble)) return;
        Transform root=weakAttackController.transform;
        Vector3 destination=root.position;
        float facing=weakAttackController.FacingDirection;
        Quaternion rotation=root.rotation;
        RootPose startPose = new RootPose {time=traceClock,position=previousPosition,rotation=previousRotation,facing=previousFacing};
        RootPose endPose = new RootPose {time=Time.timeAsDouble,position=destination,rotation=rotation,facing=facing};
        float duration=end-traceTime;
        Vector3 travel=destination-previousPosition;
        double seconds=Time.timeAsDouble-traceClock;
        traceExpansion=Mathf.Clamp(traceData.expansion,1f,Mathf.Max(1f,traceData.maxExpansion));
        if (traceData.speedExpansion && seconds>0)
            traceExpansion=Mathf.Lerp(traceExpansion,Mathf.Max(1f,traceData.maxExpansion),
                Mathf.Clamp01(travel.magnitude/(float)seconds/Mathf.Max(0.01f,traceData.fullExpansionSpeed)));
        Contact direct=default, assisted=default;
        bool assist=traceData.useAssist && attackAssistSensor;
        traceSamples=0;
        debugTrail.Clear();
        if (assist && traceTime < traceData.windows[0].x)
        {
            float limit=Mathf.Min(end,traceData.windows[0].x);
            float k=duration>0f?(limit-traceTime)/duration:1f;
            RootPose before=startPose;
            float beforeTime=traceTime;
            RootPose until=RootAt(traceClock+seconds*k,startPose,endPose);
            Physics.SyncTransforms();
            foreach (var pose in rootHistory)
            {
                if (pose.time<=before.time || pose.time>=until.time) continue;
                float poseTime=seconds>0d ? traceTime+duration*(float)((pose.time-traceClock)/seconds) : traceTime;
                ScanAssistSegment(before,pose,beforeTime,poseTime);
                beforeTime=poseTime;
                before=pose;
            }
            ScanAssistSegment(before,until,beforeTime,limit);
        }
        foreach (var window in traceData.windows)
        {
            float begin=Mathf.Max(traceTime,window.x), finish=Mathf.Min(end,window.y);
            if (finish<begin) continue;
            Physics.SyncTransforms();
            // 全ベイク点を含む保守的な範囲で、移動や反転後も候補を落とさない。
            Bounds area=new Bounds(previousPosition,Vector3.zero);
            area.Encapsulate(destination);
            foreach (var pose in rootHistory) if (pose.time > traceClock) area.Encapsulate(pose.position);
            area.Expand(2f*(traceReach*MaxScale(root.lossyScale)+traceData.maxExpansion*traceRadius+CONTACT_EPSILON));
            if (assist)
            {
                GetSensor(destination,rotation,facing,out var c,out _,out var h);
                area.Expand(2f*((c-destination).magnitude+h.magnitude));
            }
            CollectTraceBodies(area);
            if (traceBodies.Count==0) continue;
            int intervals=traceData.samples.Length-1;
            float left=begin;
            do
            {
                float right=Mathf.Min(finish,(Mathf.FloorToInt(left*intervals+0.00001f)+1f)/intervals);
                if (right<=left) right=finish;
                foreach (var pose in rootHistory)
                {
                    if (seconds <= 0d || pose.time <= traceClock || pose.time >= endPose.time) continue;
                    float boundary = traceTime + duration*(float)((pose.time-traceClock)/seconds);
                    if (boundary > left && boundary < right) right = boundary;
                }
                float f0=duration>0f?(left-traceTime)/duration:0f;
                float f1=duration>0f?(right-traceTime)/duration:1f;
                RootPose from=RootAt(traceClock+seconds*f0,startPose,endPose);
                RootPose to=RootAt(traceClock+seconds*f1,startPose,endPose);
                Blade first=WorldBlade(left,from.position,from.rotation,from.facing);
                Blade last=WorldBlade(right,to.position,to.rotation,from.facing);
                float distance=Mathf.Max((last.a-first.a).magnitude,(last.b-first.b).magnitude);
                foreach (var body in traceBodies)
                    if (body.moving) distance=Mathf.Max(distance,
                        Mathf.Max((last.a-first.a).magnitude,(last.b-first.b).magnitude)+
                        ((body.moving.transform.position-body.moving.PreviousPosition).magnitude+
                         Quaternion.Angle(body.moving.transform.rotation,body.moving.PreviousRotation)*Mathf.Deg2Rad*
                         ((body.collider.bounds.center-body.moving.transform.position).magnitude+body.collider.bounds.extents.magnitude))*(f1-f0));
                int steps=Mathf.Max(1,Mathf.CeilToInt(distance/Mathf.Max(CONTACT_EPSILON,first.radius*0.2f)));
                Blade previousBlade = first;
                double previousClock = traceClock + seconds * f0;
                float previousTime = left;
                for (int j=0;j<=steps && !direct.collider;j++)
                {
                    float k=(float)j/steps;
                    float fraction=Mathf.Lerp(f0,f1,k), time=Mathf.Lerp(left,right,k);
                    Vector3 pos=Vector3.Lerp(from.position,to.position,k);
                    Quaternion rot=Quaternion.Slerp(from.rotation,to.rotation,k);
                    double clock=traceClock+seconds*fraction;
                    Blade blade=WorldBlade(time,pos,rot,from.facing);
                    traceSamples++;
                    if (traceData.debug) debugTrail.Add(blade.Center);
                    if (assist && !assisted.collider) SelectAssist(blade,pos,rot,from.facing,clock);
                    SweepNormal(previousBlade, blade, previousClock, clock, previousTime, time, ref direct);
                    previousBlade = blade;
                    previousClock = clock;
                    previousTime = time;
                    if (assist && !assisted.collider && assistTarget)
                    {
                        Blade expanded=blade;
                        expanded.radius*=traceExpansion;
                        Vector3 shift=Vector3.right*from.facing*(expanded.radius-blade.radius);
                        expanded.a+=shift; expanded.b+=shift;
                        debugExpanded=expanded;
                        TestBlade(expanded,pos,from.facing,clock,time,2,ref assisted);
                    }
                }
                left=right;
            } while (left<finish && !direct.collider);
            if (direct.collider) break;
        }
        if (!direct.collider && hitWindowOpen && bladeCapsule.enabled && IsActiveTraceTime(end))
        {
            Physics.SyncTransforms();
            AttackHitDetectionParameter.ReadCapsule(bladeCapsule,out debugBlade.a,out debugBlade.b,out debugBlade.radius);
            Bounds liveBounds=new Bounds(debugBlade.a,Vector3.zero);
            liveBounds.Encapsulate(debugBlade.b);
            liveBounds.Expand(2f*debugBlade.radius);
            CollectTraceBodies(liveBounds);
            TestBlade(debugBlade,destination,facing,Time.timeAsDouble,end,0,ref direct);
        }
        foreach (var physical in physicalContacts)
        {
            if (!physical.collider || !physical.collider.enabled || physical.time>end ||
                !SensorChainsawContactDetector.CanReceiveEnemyHit(SensorChainsawContactDetector.FindAttackReceiver(physical.collider))) continue;
            if (!direct.collider || physical.time <= direct.time) direct=physical;
        }
        physicalContacts.Clear();
        var hit=direct.collider?direct:assisted;
        traceClock=Time.timeAsDouble;
        traceTime=end;
        previousPosition=destination;
        previousRotation=rotation;
        previousFacing=facing;
        traceFps=Time.unscaledDeltaTime>0f?1f/Time.unscaledDeltaTime:0f;
        if (!hit.collider) return;
        float clipLength=traceData.clip.length;
        TryHitSlash(hit.collider,hit.point,hit.time);
        if (!weakAttackContactAccepted) return;
        debugHit=hit.blade;
        debugPoint=hit.point;
        hasDebugHit=true;
        weakHitTime=new Vector2(hit.time*clipLength,hit.time);
        weakHitCounts[hit.kind]++;
    }

    internal bool HasPendingTraceWindow => traceData && attackPrepared && !weakAttackContactAccepted &&
        traceTime < traceData.windows[traceData.windows.Length - 1].y;

    private float traceReach, traceRadius;

    // クリップの全サンプルから軌跡の最大距離を求める。
    private void CacheTraceBounds()
    {
        traceReach=traceRadius=0f;
        foreach (var pose in traceData.samples)
        {
            traceReach=Mathf.Max(traceReach,Mathf.Max(pose.a.magnitude,pose.b.magnitude));
            traceRadius=Mathf.Max(traceRadius,pose.radius);
        }
    }

    // 軌跡の境界計算に使う絶対スケールの最大成分を返す。
    private static float MaxScale(Vector3 scale) => Mathf.Max(Mathf.Abs(scale.x),Mathf.Max(Mathf.Abs(scale.y),Mathf.Abs(scale.z)));

    // 現在時刻が武器本体を使える区間に含まれるかを返す。
    private bool IsActiveTraceTime(float time)
    {
        foreach (var w in traceData.windows) if (time>=w.x && time<=w.y) return true;
        return false;
    }

    // 区間内を最近距離に応じて進め、回転・相対移動を含めて最初に触れた時刻を比較する。
    private void SweepNormal(Blade from, Blade to, double beginClock, double endClock,
        float beginTime, float endTime, ref Contact earliest)
    {
        float bladeTravel = Mathf.Max(Vector3.Distance(from.a,to.a), Vector3.Distance(from.b,to.b)) +
            Mathf.Abs(to.radius-from.radius);
        float best = float.PositiveInfinity;
        foreach (Body body in traceBodies)
        {
            float travel = bladeTravel;
            var moving = body.moving;
            if (moving && Time.timeAsDouble > moving.PreviousTime)
            {
                float fraction = Mathf.Clamp01((float)((endClock-beginClock)/(Time.timeAsDouble-moving.PreviousTime)));
                float arm = (body.collider.bounds.center-moving.transform.position).magnitude + body.collider.bounds.extents.magnitude;
                travel += fraction * (Vector3.Distance(moving.PreviousPosition,moving.transform.position) +
                    Quaternion.Angle(moving.PreviousRotation,moving.transform.rotation)*Mathf.Deg2Rad*arm);
            }
            float t = 0f;
            while (t <= 1f && t < best)
            {
                Blade blade = new Blade {
                    a = Vector3.Lerp(from.a,to.a,t), b = Vector3.Lerp(from.b,to.b,t),
                    radius = Mathf.Lerp(from.radius,to.radius,t)
                };
                float gap = Gap(body,blade,beginClock+(endClock-beginClock)*t,out Vector3 point);
                if (gap <= CONTACT_EPSILON)
                {
                    best = t;
                    earliest = new Contact {collider=body.collider,point=point,blade=blade,
                        time=Mathf.Lerp(beginTime,endTime,t),kind=1};
                    break;
                }
                if (travel <= CONTACT_EPSILON || t >= 1f) break;
                float step = (gap-CONTACT_EPSILON*0.25f)/travel;
                if (t + step > 1f && gap > (1f-t)*travel+CONTACT_EPSILON) break;
                t = Mathf.Min(1f,t+Mathf.Max(0.000001f,step));
            }
        }
    }

    // 同時刻の候補を比較し、補助は選ばれた前方の1体にだけ許可する。
    private void TestBlade(Blade blade,Vector3 pos,float facing,double clock,float time,int kind,ref Contact hit)
    {
        float best=float.PositiveInfinity;
        foreach (var body in traceBodies)
        {
            if (kind==2 && body.enemy!=assistTarget) continue;
            float gap=Gap(body,blade,clock,out var point);
            if (gap>CONTACT_EPSILON || gap>=best) continue;
            if (kind==2 && ((point.x-pos.x)*facing<0f || Blocked(pos,point))) continue;
            best=gap;
            hit=new Contact {collider=body.collider,point=point,time=time,blade=blade,kind=kind};
        }
    }

    // 両端の球と側面でCapsuleの位置・向きを表示する。
    private static void DrawBlade(Blade blade)
    {
        Gizmos.DrawWireSphere(blade.a,blade.radius);
        Gizmos.DrawWireSphere(blade.b,blade.radius);
        Gizmos.DrawLine(blade.a,blade.b);
    }

    // 既存Collider・軌跡・センサー・補助・命中を色別に表示する。
    private void OnDrawGizmosSelected()
    {
        if (!traceData || !traceData.debug || !bladeCapsule) return;
        AttackHitDetectionParameter.ReadCapsule(bladeCapsule,out debugBlade.a,out debugBlade.b,out debugBlade.radius);
        Gizmos.color=Color.yellow; DrawBlade(debugBlade);
        Gizmos.color=Color.green;
        for (int i=1;i<debugTrail.Count;i++) Gizmos.DrawLine(debugTrail[i-1],debugTrail[i]);
        Gizmos.color=Color.magenta; DrawBlade(debugExpanded);
        Gizmos.color=Color.blue;
        Matrix4x4 original=Gizmos.matrix;
        Gizmos.matrix=Matrix4x4.TRS(debugSensorCenter,debugSensorRotation,Vector3.one);
        Gizmos.DrawWireCube(Vector3.zero,debugSensorSize);
        Gizmos.matrix=original;
        if (hasDebugHit) { Gizmos.color=Color.red; DrawBlade(debugHit); Gizmos.DrawWireSphere(debugPoint,0.05f); }
    }
}
