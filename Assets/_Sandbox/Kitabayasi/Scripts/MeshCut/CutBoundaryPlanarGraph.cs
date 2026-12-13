using System;
using System.Buffers;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Pool;
using BoundaryEdge = CutPieceBoundaryUpdater.BoundaryEdge;

/// <summary>元部品単位の切断線分を2D制約グラフへ変換し、方向付き境界を保持する。</summary>
internal sealed class CutBoundaryPlanarGraph
{
    private const int MAX_SOURCE_EDGES = 12000;
    private const int MAX_NODES = 48000;
    private const int MAX_PAIR_TESTS = 2000000;
    private const int MAX_FOLD_FACES = 3;
    private const double MAX_FOLD_AREA_RATIO = 0.005;

    internal readonly struct Node
    {
        public readonly double2 Point;
        public readonly Vector3 Position;
        public Node(double2 point, Vector3 position) { Point = point; Position = position; }
    }

    internal readonly struct Edge
    {
        public readonly int A, B, IdA, IdB;
        public Edge(int a, int b, int idA, int idB) { A = a; B = b; IdA = idA; IdB = idB; }
    }

    internal readonly List<Node> Nodes = new List<Node>();
    internal readonly List<Edge> Edges = new List<Edge>();
    internal List<BoundaryEdge> SourceEdges { get; private set; }
    private readonly Dictionary<int, int> nodeById = new Dictionary<int, int>();
    private readonly Dictionary<double2, int> nodeByPoint = new Dictionary<double2, int>();
    private readonly Dictionary<long, Edge> constraints = new();
    private bool constraintsReady;
    private Vector3 origin, axisU, axisV;
    private float positionTolerance;
    private static readonly Stack<CutBoundaryPlanarGraph> Pool = new();
    internal int IntersectionCount { get; private set; }

    private struct SweepEdge : IComparable<SweepEdge>
    {
        public int A, B, Index;
        public double MinX, MaxX, MinY, MaxY;
        public int CompareTo(SweepEdge other) => MinX.CompareTo(other.MinX);
    }

    private static CutBoundaryPlanarGraph Rent(List<BoundaryEdge> source, Vector3 u, Vector3 v, float epsilon,
        List<CutBoundaryPlanarGraph> ownedGraphs)
    {
        var graph = ownedGraphs != null && Pool.Count > 0 ? Pool.Pop() : new CutBoundaryPlanarGraph();
        ownedGraphs?.Add(graph);
        graph.SourceEdges = source;
        graph.origin = source[0].First;
        graph.axisU = u;
        graph.axisV = v;
        graph.positionTolerance = epsilon;
        return graph;
    }

    internal void ReturnToPool()
    {
        SourceEdges = null;
        Nodes.Clear();
        Edges.Clear();
        nodeById.Clear();
        nodeByPoint.Clear();
        constraints.Clear();
        constraintsReady = false;
        IntersectionCount = 0;
        if (Pool.Count < 24)
            Pool.Push(this);
    }

    private double2 Project(Vector3 p)
    {
        double x = (double)p.x - origin.x, y = (double)p.y - origin.y, z = (double)p.z - origin.z;
        return new double2(x * axisU.x + y * axisU.y + z * axisU.z,
            x * axisV.x + y * axisV.y + z * axisV.z);
    }

    internal static double Cross(double2 a, double2 b) => a.x * b.y - a.y * b.x;
    internal static double Orient(double2 a, double2 b, double2 c) => Cross(b - a, c - a);
    private static bool Finite(double x) => !double.IsNaN(x) && !double.IsInfinity(x);

    private bool TryAddEndpoint(int id, Vector3 position, out int index)
    {
        double2 point = Project(position);
        if (!Finite(point.x) || !Finite(point.y)) { index = -1; return false; }
        if (nodeById.TryGetValue(id, out index)) return Nodes[index].Position.Equals(position);
        // CDTの幾何頂点は共有するが、Connectivity IDは元の辺ごとに保持する。
        // Capの頂点fan検証で、別IDを接続する必要がある領域を拒否する。
        if (nodeByPoint.TryGetValue(point, out index))
        {
            if (!Nodes[index].Position.Equals(position)) return false;
            nodeById.Add(id, index);
            return true;
        }
        if (Nodes.Count >= MAX_NODES) return false;
        index = Nodes.Count;
        Nodes.Add(new Node(point, position));
        nodeById.Add(id, index);
        nodeByPoint.Add(point, index);
        return true;
    }

    internal static bool TryBuild(List<BoundaryEdge> source, Vector3 axisU, Vector3 axisV,
        float epsilon, ref int nextId, out CutBoundaryPlanarGraph graph, out string reason,
        List<CutBoundaryPlanarGraph> ownedGraphs)
    {
        graph = null; reason = null;
        if (source.Count < 3 || source.Count > MAX_SOURCE_EDGES)
        { reason = $"制約辺数が安全範囲外です。Count={source.Count}, Allowed=[3, {MAX_SOURCE_EDGES}]"; return false; }
        var g = Rent(source, axisU, axisV, epsilon, ownedGraphs);
        foreach (var edge in source)
        {
            if (!g.TryAddEndpoint(edge.FirstId, edge.First, out int a) ||
                !g.TryAddEndpoint(edge.SecondId, edge.Second, out int b) || a == b)
            { reason = "同一Connectivity IDの座標不一致、別IDの同一点接触、または縮退辺です。"; return false; }
            edge.Splits ??= new List<(double, int, int)>(2);
            edge.Splits.Clear(); edge.Splits.Add((0, a, edge.FirstId)); edge.Splits.Add((1, b, edge.SecondId));
        }
        // 交差点で辺を細分しても各既存頂点の入出次数の差は変化しない。
        // 開いた方向付き境界はCDTや交差探索を実行する前に棄却する。
        if (!g.TryValidateEndpointBalance(out reason)) return false;
        if (!g.TryResolveIntersections(true, ref nextId, out reason)) return false;
        g.constraintsReady = true;
        g.constraints.EnsureCapacity(source.Count);
        var incoming = new int[g.Nodes.Count]; var outgoing = new int[g.Nodes.Count];
        foreach (var edge in source)
        {
            edge.Splits.Sort((a, b) => a.T.CompareTo(b.T));
            for (int i = 0; i + 1 < edge.Splits.Count; i++)
            {
                int a = edge.Splits[i].Node, b = edge.Splits[i + 1].Node;
                var constraint = new Edge(a, b, edge.Splits[i].Id, edge.Splits[i + 1].Id);
                if (a == b || !g.constraints.TryAdd(CutPieceBoundaryUpdater.EdgeKey(a, b), constraint))
                { reason = "分割後の制約辺が重複または縮退しています。"; return false; }
                g.Edges.Add(constraint); outgoing[a]++; incoming[b]++;
            }
        }
        for (int i = 0; i < g.Nodes.Count; i++)
        {
            if (incoming[i] == 0 || incoming[i] != outgoing[i])
            { reason = $"方向付き境界が閉じていません（In={incoming[i]}, Out={outgoing[i]}）。"; return false; }
        }
        graph = g;
        return true;
    }

    private bool TryValidateEndpointBalance(out string reason)
    {
        int nodeCount = Nodes.Count;
        int[] balances = ArrayPool<int>.Shared.Rent(nodeCount);
        try
        {
            Array.Clear(balances, 0, nodeCount);
            foreach (var edge in SourceEdges)
            {
                balances[edge.Splits[0].Node]--;
                balances[edge.Splits[1].Node]++;
            }
            for (int node = 0; node < nodeCount; node++)
            {
                if (balances[node] == 0) continue;
                reason = $"方向付き境界が閉じていません（事前検証: Node={node}, In-Out={balances[node]}, Edges={SourceEdges.Count}）。";
                return false;
            }
            reason = null;
            return true;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(balances);
        }
    }

    internal static bool TryBuildSimple(List<BoundaryEdge> source, Vector3 axisU, Vector3 axisV,
        float epsilon, out CutBoundaryPlanarGraph graph, out string reason, List<CutBoundaryPlanarGraph> ownedGraphs)
    {
        graph = null;
        reason = null;
        if (source.Count < 3 || source.Count > MAX_SOURCE_EDGES)
        { reason = "EdgeCount"; return false; }
        graph = Rent(source, axisU, axisV, epsilon, ownedGraphs);
        var degrees = ArrayPool<byte>.Shared.Rent(source.Count * 2);
        try
        {
            Array.Clear(degrees, 0, source.Count * 2);
            // 点を投影してIDとの1対1対応とIn/Out各1本を確認する。自己交差は別途同じ精度で確認する。
            double shortEdge = epsilon * 0.01;
            foreach (var edge in source)
            {
                if (!graph.TryAddEndpoint(edge.FirstId, edge.First, out int a) ||
                    !graph.TryAddEndpoint(edge.SecondId, edge.Second, out int b))
                { reason = "EndpointMismatch"; return false; }
                double2 difference = graph.Nodes[a].Point - graph.Nodes[b].Point;
                if (!(math.lengthsq(difference) > shortEdge * shortEdge))
                { reason = "ShortEdge"; return false; }
                if ((degrees[a] & 1) != 0 || (degrees[b] & 2) != 0)
                { reason = "BranchOrDuplicateEdge"; return false; }
                degrees[a] |= 1;
                degrees[b] |= 2;
                graph.Edges.Add(new Edge(a, b, edge.FirstId, edge.SecondId));
            }
            if (graph.Nodes.Count != source.Count || graph.nodeById.Count != graph.Nodes.Count)
            { reason = "OpenOrTouchingBoundary"; return false; }
            for (int i = 0; i < graph.Nodes.Count; i++)
                if (degrees[i] != 3) { reason = "OpenBoundary"; return false; }

            int unusedId = 0;
            return graph.TryResolveIntersections(false, ref unusedId, out reason);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(degrees);
        }
    }

    private bool TryResolveIntersections(bool allowRepair, ref int nextId, out string reason)
    {
        reason = null;
        int count = SourceEdges.Count;
        int pairTests = 0;
        var order = ArrayPool<SweepEdge>.Shared.Rent(count);
        try
        {
            // X/Yの範囲は辺ごとに1回だけ求める。高速経路でも端点接触と共線重複を検出する。
            for (int i = 0; i < count; i++)
            {
                int a = allowRepair ? SourceEdges[i].Splits[0].Node : Edges[i].A;
                int b = allowRepair ? SourceEdges[i].Splits[1].Node : Edges[i].B;
                var p = Nodes[a].Point;
                var q = Nodes[b].Point;
                order[i] = new SweepEdge { A = a, B = b, Index = i,
                    MinX = Math.Min(p.x, q.x), MaxX = Math.Max(p.x, q.x),
                    MinY = Math.Min(p.y, q.y), MaxY = Math.Max(p.y, q.y) };
            }
            Array.Sort(order, 0, count);
            for (int i = 0; i < count; i++)
            {
                var first = order[i];
                var a = Nodes[first.A].Point;
                var r = Nodes[first.B].Point - a;
                for (int j = i + 1; j < count; j++)
                {
                    var second = order[j];
                    if (second.MinX > first.MaxX) break;
                    if (++pairTests > MAX_PAIR_TESTS) { reason = "境界交差判定の安全上限を超えました。"; return false; }
                    if (second.MinY > first.MaxY || first.MinY > second.MaxY) continue;
                    var c = Nodes[second.A].Point;
                    var d = Nodes[second.B].Point;
                    double2 s = d - c;
                    double determinant = Cross(r, s);
                    // Geometry Epsilonによる近接辺の交差扱いは行わない。
                    if (determinant == 0)
                    {
                        if (Cross(c - a, r) != 0) continue;
                        bool useX = Math.Abs(r.x) >= Math.Abs(r.y);
                        double t0 = useX ? (c.x - a.x) / r.x : (c.y - a.y) / r.y;
                        double t1 = useX ? (d.x - a.x) / r.x : (d.y - a.y) / r.y;
                        if (Math.Max(0, Math.Min(t0, t1)) < Math.Min(1, Math.Max(t0, t1)))
                        { reason = "同一元部品の共線重複辺は表面の重複を安全に解消できません。"; return false; }
                        continue;
                    }
                    if (first.A == second.A || first.A == second.B || first.B == second.A || first.B == second.B) continue;
                    double t = Cross(c - a, s) / determinant;
                    double u = Cross(c - a, r) / determinant;
                    if (t < 0 || t > 1 || u < 0 || u > 1) continue;
                    if (!allowRepair) { reason = "Intersection"; return false; }
                    if (!TryNodeIntersection(SourceEdges[first.Index], SourceEdges[second.Index], t, u, a + t * r, ref nextId))
                    { reason = "交差点の3D対応またはConnectivityを安全に確定できません。"; return false; }
                    IntersectionCount++;
                }
            }
            return true;
        }
        finally
        {
            ArrayPool<SweepEdge>.Shared.Return(order);
        }
    }

    private bool TryNodeIntersection(BoundaryEdge first, BoundaryEdge second, double t, double u,
        double2 point, ref int nextId)
    {
        int firstEndpoint = t == 0 ? first.Splits[0].Node : t == 1 ? first.Splits[1].Node : -1;
        int secondEndpoint = u == 0 ? second.Splits[0].Node : u == 1 ? second.Splits[1].Node : -1;
        if (firstEndpoint >= 0 && secondEndpoint >= 0 && firstEndpoint != secondEndpoint) return false;
        Vector3 p = Vector3.LerpUnclamped(first.First, first.Second, (float)t);
        Vector3 q = Vector3.LerpUnclamped(second.First, second.Second, (float)u);
        if ((p - q).sqrMagnitude > positionTolerance * positionTolerance) return false;
        int node = firstEndpoint >= 0 ? firstEndpoint : secondEndpoint;
        if (node < 0 && !nodeByPoint.TryGetValue(point, out node))
        {
            if (Nodes.Count >= MAX_NODES || nextId == int.MaxValue) return false;
            node = Nodes.Count;
            Nodes.Add(new Node(point, p)); nodeByPoint.Add(point, node);
        }
        if ((Nodes[node].Position - p).sqrMagnitude > positionTolerance * positionTolerance ||
            (Nodes[node].Position - q).sqrMagnitude > positionTolerance * positionTolerance) return false;
        return AddSplit(first, t, node, ref nextId) && AddSplit(second, u, node, ref nextId);
    }

    private static bool AddSplit(BoundaryEdge edge, double t, int node, ref int nextId)
    {
        foreach (var split in edge.Splits)
        {
            if (split.Node == node) return true;
            if (split.T == t) return false;
        }
        if (t <= 0 || t >= 1 || nextId == int.MaxValue) return false;
        // 交差する別Surfaceとは新規Connectivity IDを共有しない。
        edge.Splits.Add((t, node, nextId++)); return true;
    }

    internal IReadOnlyDictionary<long, Edge> GetConstraints()
    {
        if (!constraintsReady)
        {
            constraints.Clear();
            constraints.EnsureCapacity(Edges.Count);
            foreach (var edge in Edges) constraints.Add(CutPieceBoundaryUpdater.EdgeKey(edge.A, edge.B), edge);
            constraintsReady = true;
        }
        return constraints;
    }

    // CDTのFaceを方向付き制約辺から分類する。Bridgeや単純Polygon化は不要。
    internal bool TryClassify(IReadOnlyList<int> triangles, List<int> selected, out int[] repairWinding, out string reason)
    {
        repairWinding = null;
        reason = null;
        var constraints = GetConstraints();
        int count = triangles.Count / 3;
        using var incidentLease = DictionaryPool<long, (int Face, int Slot, int Direction)>.Get(out var incident);
        incident.EnsureCapacity(triangles.Count);
        int edgeSlotCount = triangles.Count;
        var faceInfo = ArrayPool<int>.Shared.Rent(count * 2);
        var edgeInfo = ArrayPool<int>.Shared.Rent(edgeSlotCount * 2);
        try
        {
            var neighbor = edgeInfo.AsSpan(0, edgeSlotCount);
            var delta = edgeInfo.AsSpan(edgeSlotCount, edgeSlotCount);
            neighbor.Fill(-1);
            delta.Clear();
            int usedConstraints = 0;
            for (int f = 0; f < count; f++)
            for (int slot = 0; slot < 3; slot++)
            {
                int at = f * 3 + slot;
                int a = triangles[at], b = triangles[f * 3 + (slot + 1) % 3];
                long key = CutPieceBoundaryUpdater.EdgeKey(a, b);
                int direction = a < b ? 1 : -1;
                bool constrained = constraints.TryGetValue(key, out Edge constraint);
                if (constrained)
                    delta[at] = direction * (constraint.A < constraint.B ? 1 : -1);
                if (incident.TryGetValue(key, out var old))
                {
                    if (neighbor[old.Face * 3 + old.Slot] >= 0 || old.Direction == direction)
                    { reason = "CDT Faceの辺接続が不正です。"; return false; }
                    neighbor[at] = old.Face; neighbor[old.Face * 3 + old.Slot] = f;
                }
                else
                {
                    incident.Add(key, (f, slot, direction));
                    if (constrained) usedConstraints++;
                }
            }
            if (usedConstraints != constraints.Count) { reason = "CDTが制約辺を保持していません。"; return false; }
            var winding = faceInfo.AsSpan(0, count);
            winding.Fill(int.MinValue);
            var queue = faceInfo.AsSpan(count, count);
            int read = 0, write = 0;
            for (int at = 0; at < neighbor.Length; at++)
            {
                if (neighbor[at] >= 0) continue;
                int f = at / 3;
                if (winding[f] == int.MinValue) { winding[f] = delta[at]; queue[write++] = f; }
                else if (winding[f] != delta[at]) { reason = "外部FaceのWindingが矛盾しています。"; return false; }
            }
            while (read < write)
            {
                int f = queue[read++];
                for (int slot = 0; slot < 3; slot++)
                {
                    int at = f * 3 + slot, n = neighbor[at]; if (n < 0) continue;
                    int expected = winding[f] - delta[at];
                    if (winding[n] == int.MinValue) { winding[n] = expected; queue[write++] = n; }
                    else if (winding[n] != expected) { reason = "Face間のWindingが矛盾しています。"; return false; }
                }
            }
            int minWinding = 0, maxWinding = 0, negativeFaces = 0, overlappingFaces = 0;
            for (int f = 0; f < count; f++)
            {
                if (winding[f] == int.MinValue) { reason = "外部と接続しないCDT Faceです。"; return false; }
                minWinding = Math.Min(minWinding, winding[f]);
                maxWinding = Math.Max(maxWinding, winding[f]);
                if (winding[f] < 0) negativeFaces++;
                if (winding[f] > 1) overlappingFaces++;
            }
            // 別Surfaceの重なりは呼び出し側で成分分離済み。同一Surface内に残った
            // 反転・重複はCapだけで消すと境界が欠落するため、引き続き失敗として返す。
            if (negativeFaces > 0 || overlappingFaces > 0)
            {
                if (negativeFaces == 0 && maxWinding == 2 && overlappingFaces > 0)
                    repairWinding = winding.ToArray();
                reason = $"元Surfaceの向きまたは重複領域を安全に閉じられません。" +
                    $" WindingMin={minWinding}, WindingMax={maxWinding}, NegativeFaces={negativeFaces}, OverlappingFaces={overlappingFaces}";
                return false;
            }
            for (int f = 0; f < count; f++)
                if (winding[f] == 1) { selected.Add(triangles[f * 3]); selected.Add(triangles[f * 3 + 1]); selected.Add(triangles[f * 3 + 2]); }
            if (selected.Count == 0) { reason = "有効な断面領域がありません。"; return false; }
            return true;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(edgeInfo);
            ArrayPool<int>.Shared.Return(faceInfo);
        }
    }

    internal bool TryFindOverlappingFold(IReadOnlyList<int> triangles, int[] winding,
        out (List<BoundaryEdge> Arc, int Intersection, HashSet<int> InteriorNodes) repair)
    {
        repair = default;
        if (IntersectionCount != 1) return false;
        BoundaryEdge entry = null, exit = null;
        foreach (var edge in SourceEdges)
        {
            if (edge.Splits.Count == 2) continue;
            if (edge.Splits.Count != 3 || exit != null) return false;
            if (entry == null) entry = edge;
            else exit = edge;
        }
        if (entry == null || exit == null) return false;
        var crossing = entry.Splits[1];
        if (crossing.Node != exit.Splits[1].Node || crossing.Id == exit.Splits[1].Id) return false;

        // Winding=2のFaceが、交差点に戻る同じ輪郭上の小さな枝だけを覆うことを確認する。
        // 二つの輪郭の貫通、ネストした輪郭、Hole、別の交差点がある場合は対象外となる。
        if (!TryGetOverlapPerimeter(triangles, winding, out var perimeter, out int overlapFaces)) return false;
        if (!TryFindFoldArc(entry, exit, crossing.Node, perimeter, out var arc, out var interiorNodes))
        {
            (entry, exit) = (exit, entry);
            if (!TryFindFoldArc(entry, exit, crossing.Node, perimeter, out arc, out interiorNodes)) return false;
        }
        repair = (arc, crossing.Node, interiorNodes);
        return true;
    }

    internal bool TryFindOverlappingContact(IReadOnlyList<int> triangles, int[] winding,
        out (BoundaryEdge Before, BoundaryEdge After) first, out (BoundaryEdge Before, BoundaryEdge After) second)
    {
        first = default;
        second = default;
        if (IntersectionCount != 2 || !TryGetOverlapPerimeter(triangles, winding, out var perimeter, out int faces) ||
            faces != 2 || perimeter.Count != 4)
            return false;

        var incoming = new List<BoundaryEdge>(2);
        var outgoing = new List<BoundaryEdge>(2);
        foreach (var edge in SourceEdges)
        {
            if (edge.Splits.Count == 2) continue;
            if (edge.Splits.Count != 3) return false;
            int a = edge.Splits[0].Node, crossing = edge.Splits[1].Node, b = edge.Splits[2].Node;
            bool atStart = perimeter.Contains(DirectedKey(a, crossing));
            bool atEnd = perimeter.Contains(DirectedKey(crossing, b));
            if (atStart == atEnd) return false;
            if (atEnd) incoming.Add(edge);
            else outgoing.Add(edge);
        }
        if (incoming.Count != 2 || outgoing.Count != 2) return false;
        if (incoming[0].SecondId != outgoing[0].FirstId)
            (outgoing[0], outgoing[1]) = (outgoing[1], outgoing[0]);
        if (incoming[0].SecondId != outgoing[0].FirstId || incoming[1].SecondId != outgoing[1].FirstId ||
            incoming[0].Splits[1].Node != outgoing[1].Splits[1].Node ||
            incoming[1].Splits[1].Node != outgoing[0].Splits[1].Node)
            return false;

        // 同じ有向輪郭内で往復できることをConnectivityで確認する。
        // 同じSourceSurfaceに属する別輪郭の貫通はこの修復の対象外。
        var nextById = new Dictionary<int, BoundaryEdge>(SourceEdges.Count);
        foreach (var edge in SourceEdges)
        {
            if (!nextById.TryAdd(edge.FirstId, edge))
                nextById[edge.FirstId] = null;
        }
        if (nextById[outgoing[0].FirstId] != outgoing[0] || nextById[outgoing[1].FirstId] != outgoing[1] ||
            !Reaches(outgoing[0], incoming[1]) || !Reaches(outgoing[1], incoming[0]))
            return false;

        first = (incoming[0], outgoing[0]);
        second = (incoming[1], outgoing[1]);
        return true;

        bool Reaches(BoundaryEdge start, BoundaryEdge finish)
        {
            var current = start;
            for (int i = 0; i < SourceEdges.Count; i++)
            {
                if (!nextById.TryGetValue(current.SecondId, out current) || current == null) return false;
                if (current == finish) return true;
                if (current == start) return false;
            }
            return false;
        }
    }

    internal bool TrySeparateContact((BoundaryEdge Before, BoundaryEdge After) moving,
        (BoundaryEdge Before, BoundaryEdge After) stationary, Plane plane, out Vector3 target)
    {
        target = default;
        Vector3 first = moving.Before.First, current = moving.Before.Second, last = moving.After.Second;
        Vector3 chord = last - first;
        float t = Vector3.Dot(current - first, chord) / chord.sqrMagnitude;
        if (!(t > 0 && t < 1)) return false;
        Vector3 end = plane.ClosestPointOnPlane(Vector3.LerpUnclamped(first, last, t));
        var a = Project(first);
        var b = Project(last);
        var c = Project(stationary.Before.First);
        var d = Project(stationary.Before.Second);
        var e = Project(stationary.After.Second);
        if (!IsSeparated(end)) return false;

        // 弦に向かって移動し、二つの交差が消える近傍を探す。境界は既存のPlane上で更新する。
        float low = 0, high = 1;
        for (int i = 0; i < 16; i++)
        {
            float middle = (low + high) * 0.5f;
            if (IsSeparated(Vector3.LerpUnclamped(current, end, middle))) high = middle;
            else low = middle;
        }
        target = plane.ClosestPointOnPlane(Vector3.LerpUnclamped(current, end, Mathf.Min(1, high + 0.01f)));
        return IsSeparated(target) &&
            (target - current).sqrMagnitude <= Mathf.Min((current - first).sqrMagnitude, (current - last).sqrMagnitude);

        bool IsSeparated(Vector3 position)
        {
            double2 p = Project(position);
            return !Intersects(a, p, c, d) && !Intersects(a, p, d, e) &&
                !Intersects(p, b, c, d) && !Intersects(p, b, d, e);
        }
    }

    private static bool Intersects(double2 a, double2 b, double2 c, double2 d)
    {
        return Math.Max(a.x, b.x) >= Math.Min(c.x, d.x) && Math.Max(c.x, d.x) >= Math.Min(a.x, b.x) &&
            Math.Max(a.y, b.y) >= Math.Min(c.y, d.y) && Math.Max(c.y, d.y) >= Math.Min(a.y, b.y) &&
            Math.Sign(Orient(a, b, c)) * Math.Sign(Orient(a, b, d)) <= 0 &&
            Math.Sign(Orient(c, d, a)) * Math.Sign(Orient(c, d, b)) <= 0;
    }

    private bool TryGetOverlapPerimeter(IReadOnlyList<int> triangles, int[] winding,
        out HashSet<long> perimeter, out int overlapFaces)
    {
        perimeter = new HashSet<long>();
        overlapFaces = 0;
        double filledArea = 0, overlapArea = 0;
        for (int f = 0; f < winding.Length; f++)
        {
            if (winding[f] == 0) continue;
            int offset = f * 3;
            int a = triangles[offset], b = triangles[offset + 1], c = triangles[offset + 2];
            double area = Orient(Nodes[a].Point, Nodes[b].Point, Nodes[c].Point);
            if (winding[f] == 2)
            {
                if (++overlapFaces > MAX_FOLD_FACES) return false;
                overlapArea += area;
                AddPerimeterSide(perimeter, a, b);
                AddPerimeterSide(perimeter, b, c);
                AddPerimeterSide(perimeter, c, a);
            }
            else
            {
                filledArea += area;
            }
        }
        return overlapFaces > 0 && overlapArea <= filledArea * MAX_FOLD_AREA_RATIO;
    }

    private static void AddPerimeterSide(HashSet<long> perimeter, int a, int b)
    {
        if (!perimeter.Remove(DirectedKey(b, a))) perimeter.Add(DirectedKey(a, b));
    }

    private static long DirectedKey(int a, int b) => ((long)a << 32) | (uint)b;

    private bool TryFindFoldArc(BoundaryEdge entry, BoundaryEdge exit, int crossing, HashSet<long> perimeter,
        out List<BoundaryEdge> arc, out HashSet<int> interiorNodes)
    {
        arc = null;
        interiorNodes = null;
        int node = entry.Splits[2].Node, end = exit.Splits[0].Node;
        if (node == end || !perimeter.Contains(DirectedKey(crossing, node)) ||
            !perimeter.Contains(DirectedKey(end, crossing)))
            return false;

        var path = new List<BoundaryEdge>(perimeter.Count) { entry };
        var interior = new HashSet<int>();
        Vector3 target = Nodes[crossing].Position;
        float firstLength = (entry.First - target).sqrMagnitude;
        float lastLength = (exit.Second - target).sqrMagnitude;
        float limit = perimeter.Count == 3 ? Mathf.Max(firstLength, lastLength) : Mathf.Min(firstLength, lastLength);
        while (path.Count < perimeter.Count)
        {
            if (node == crossing || !interior.Add(node) || (Nodes[node].Position - target).sqrMagnitude > limit)
                return false;
            if (node == end) break;

            BoundaryEdge next = null;
            foreach (var edge in SourceEdges)
            {
                if (edge.FirstId != path[path.Count - 1].SecondId) continue;
                if (next != null || edge.Splits.Count != 2) return false;
                next = edge;
            }
            if (next == null || !perimeter.Contains(DirectedKey(node, next.Splits[1].Node))) return false;
            path.Add(next);
            node = next.Splits[1].Node;
        }
        if (node != end || path[path.Count - 1].SecondId != exit.FirstId || path.Count + 1 != perimeter.Count)
            return false;
        path.Add(exit);
        foreach (var edge in SourceEdges)
        {
            if (path.Contains(edge)) continue;
            int a = edge.Splits[0].Node, b = edge.Splits[edge.Splits.Count - 1].Node;
            if (a == crossing || b == crossing || interior.Contains(a) || interior.Contains(b))
                return false;
        }
        arc = path;
        interiorNodes = interior;
        return true;
    }

    internal void RemoveOverlappingFold(int repairedId, int crossing, HashSet<int> interiorNodes)
    {
        // 折り返しの頂点はCDT内に残るが、修復後のSurface制約には含めない。
        constraintsReady = false;
        Edges.RemoveAll(edge => interiorNodes.Contains(edge.A) || interiorNodes.Contains(edge.B));
        for (int i = 0; i < Edges.Count; i++)
        {
            var edge = Edges[i];
            if (edge.A == crossing) Edges[i] = new Edge(edge.A, edge.B, repairedId, edge.IdB);
            else if (edge.B == crossing) Edges[i] = new Edge(edge.A, edge.B, edge.IdA, repairedId);
        }
    }
}
