using Aetheris.Continuum.Cir;
using Aetheris.Continuum.Lattice;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

public static partial class LinearElasticSolver
{
    /// <summary>
    /// SPIKE, not product (docs/development/proposals/fea-named-regions-and-assembly-analysis.md, spike 1).
    /// Several bodies, each on its own cut-cell lattice, coupled across planar contact surfaces by a symmetric
    /// two-sided Nitsche term restricted to a projector P of continuous components: Bonded is P = I, Sliding is
    /// P = n nᵀ. Volume stiffness, fitted cut-cell quadrature and aggregation are the production solver's own;
    /// only the surface terms are new. Surfaces are convex planar polygons split along both lattices' cell planes
    /// and integrated with collapsed Gauss exact to degree 8, so every Nitsche integrand is exact piecewise.
    /// </summary>
    internal static class ContactSpike
    {
        internal const double Gamma = 100;

        internal sealed record Body(string Name, IContinuumRegion Region, LatticeSpec Lattice, double YoungsModulusPascal, double PoissonRatio);

        /// <summary>A convex planar polygon. For a coupling, the normal points from body A into body B; for a
        /// support or traction, it is the body's outward normal.</summary>
        internal sealed record Surface(IReadOnlyList<Point3D> Vertices, Vector3D Normal);

        internal sealed record Coupling(string Name, int A, int B, Surface Surface, Func<Vector3D, double[,]> Projector);
        internal sealed record Support(string Name, int Body, Surface Surface, Func<Vector3D, double[,]> Projector);
        internal sealed record Traction(int Body, Surface Surface, Vector3D TractionPascal);

        internal static double[,] Bonded(Vector3D _) => new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
        internal static double[,] Sliding(Vector3D n) => Outer(n, n);
        internal static Func<Vector3D, double[,]> Component(Vector3D axis) => _ => Outer(axis, axis);

        private sealed class Discrete
        {
            public required Body Body;
            public required LeafMesh Mesh;
            public required List<(ContinuumCell Cell, MechanicsQuadraturePlan Plan)> Active;
            public required Dictionary<CellIndex, ContinuumCell> ActiveByIndex;
            public required NodeTable NodeId;
            public required MechanicsNode[] Nodes;
            public required BasisLoweringPlan Basis;
            public required double[,] D;
            public required ElementStrains Strains;
            public required int Offset;   // first effective node of this body in the global system
            public double MinimumEdge => double.Min(Body.Lattice.CellSize.X, double.Min(Body.Lattice.CellSize.Y, Body.Lattice.CellSize.Z));
            public IReadOnlyList<(int Node, double Weight)> Map(int raw) => Basis.NodeMappings[raw].Select(m => (Offset + m.EffectiveNode, m.Weight)).ToArray();
        }

        internal sealed class Result
        {
            internal required bool Converged;
            internal required bool? PositiveDefinite;
            internal required string Method;
            internal required IReadOnlyList<Func<Point3D, Vector3D>> Displacement;
            internal required IReadOnlyList<Func<Point3D, double[]>> Stress;
            internal required IReadOnlyDictionary<string, (Vector3D Force, Func<Point3D, Vector3D> MomentAbout, double Area)> ContactForce;
            internal required IReadOnlyDictionary<string, Vector3D> SupportReaction;
            internal required IReadOnlyList<int> SkippedSurfacePieces;
            internal required int Dofs;
        }

        internal static Result Solve(IReadOnlyList<Body> bodies, IReadOnlyList<Coupling> couplings, IReadOnlyList<Support> supports,
            IReadOnlyList<Traction> tractions, MechanicsSolveOptions? options = null, bool checkDefiniteness = false)
        {
            options ??= new MechanicsSolveOptions();
            var discrete = new List<Discrete>();
            var offset = 0;
            foreach (var body in bodies)
            {
                var item = Discretize(body, options, offset);
                discrete.Add(item);
                offset += item.Basis.EffectiveNodeCount;
            }
            var dofs = 3 * offset;
            var matrix = new SparseSymmetricMatrix(dofs);
            var load = new double[dofs];
            foreach (var body in discrete)
                foreach (var (cell, plan) in body.Active)
                {
                    var ids = body.NodeId.CellKeys(cell.Index).Select(key => body.NodeId[key]).ToArray();
                    var local = CellStiffness(cell.Bounds, plan, body.D, options.IncompatibleModes ? body.Strains : null, cell.Index);
                    Add(matrix, ids.Select(body.Map).ToArray(), local);
                }
            var skipped = new List<int>();

            // Couplings: -[v]ᵀP{σ(u)n} - [u]ᵀP{σ(v)n} + γE/h [u]ᵀP[v], with [u] = u_A - u_B and {σn} the average.
            foreach (var coupling in couplings)
            {
                var a = discrete[coupling.A]; var b = discrete[coupling.B];
                var penalty = Gamma * double.Max(a.Body.YoungsModulusPascal, b.Body.YoungsModulusPascal) / double.Min(a.MinimumEdge, b.MinimumEdge);
                var count = 0;
                foreach (var (point, weight, cellA, cellB) in TwoSidedPoints(coupling.Surface, a, b, () => count++))
                {
                    var n = coupling.Surface.Normal;
                    var (na, ta, idsA) = Trace(a, cellA, point, n);
                    var (nb, tb, idsB) = Trace(b, cellB, point, n);
                    var p = coupling.Projector(n);
                    // Rows: 48 local dofs, A's 24 then B's 24. Jump J and average flux F are 3 x 48.
                    var jump = new double[3, 48]; var flux = new double[3, 48];
                    for (var i = 0; i < 24; i++)
                    {
                        jump[i % 3, i] = na[i / 3]; jump[i % 3, 24 + i] = -nb[i / 3];
                        for (var c = 0; c < 3; c++) { flux[c, i] = 0.5 * Get(ta[i], c); flux[c, 24 + i] = 0.5 * Get(tb[i], c); }
                    }
                    var local = new double[48, 48];
                    for (var i = 0; i < 48; i++)
                        for (var j = 0; j < 48; j++)
                        {
                            var value = 0d;
                            for (var r = 0; r < 3; r++)
                                for (var s = 0; s < 3; s++)
                                    value += p[r, s] * (-jump[r, i] * flux[s, j] - flux[r, i] * jump[s, j] + penalty * jump[r, i] * jump[s, j]);
                            local[i, j] = value * weight;
                        }
                    Add(matrix, idsA.Select(a.Map).Concat(idsB.Select(b.Map)).ToArray(), local);
                }
                skipped.Add(count);
            }

            // One-sided supports with zero prescribed value, the production Nitsche form restricted to P.
            foreach (var support in supports)
            {
                var body = discrete[support.Body];
                var penalty = Gamma * body.Body.YoungsModulusPascal / body.MinimumEdge;
                foreach (var (point, weight, cell) in OneSidedPoints(support.Surface, body))
                {
                    var (shape, traction, ids) = Trace(body, cell, point, support.Surface.Normal);
                    var p = support.Projector(support.Surface.Normal);
                    var local = new double[24, 24];
                    for (var i = 0; i < 24; i++)
                        for (var j = 0; j < 24; j++)
                        {
                            int ci = i % 3, cj = j % 3; double ni = shape[i / 3], nj = shape[j / 3];
                            local[i, j] = (-ni * Dot(Row(p, ci), traction[j]) - nj * Dot(Row(p, cj), traction[i]) + penalty * ni * nj * p[ci, cj]) * weight;
                        }
                    Add(matrix, ids.Select(body.Map).ToArray(), local);
                }
            }

            foreach (var traction in tractions)
            {
                var body = discrete[traction.Body];
                foreach (var (point, weight, cell) in OneSidedPoints(traction.Surface, body))
                {
                    var (shape, _, ids) = Trace(body, cell, point, traction.Surface.Normal);
                    for (var node = 0; node < 8; node++)
                        foreach (var (effective, w) in body.Map(ids[node]))
                        {
                            load[3 * effective] += w * shape[node] * traction.TractionPascal.X * weight;
                            load[3 * effective + 1] += w * shape[node] * traction.TractionPascal.Y * weight;
                            load[3 * effective + 2] += w * shape[node] * traction.TractionPascal.Z * weight;
                        }
                }
            }

            bool? definite = checkDefiniteness ? matrix.IsPositiveDefiniteByDenseCholesky() : null;
            var csr = matrix.ToCsr();
            var direct = SparseCholeskyPreconditioner.TryCreate(csr, out _);
            var (solution, convergence) = PreconditionedConjugateGradient.Run(csr, load,
                direct is not null ? direct.Apply : new Aetheris.Sparse.Jacobi(csr).Apply, options.RelativeResidualTolerance, options.MaximumIterations);

            var raw = discrete.Select(body =>
            {
                var values = new double[body.Nodes.Length * 3];
                for (var node = 0; node < body.Nodes.Length; node++)
                    foreach (var (effective, w) in body.Map(node))
                        for (var c = 0; c < 3; c++) values[3 * node + c] += w * solution[3 * effective + c];
                return values;
            }).ToArray();

            Vector3D Value(int index, ContinuumCell cell, Point3D point)
            {
                var body = discrete[index];
                var natural = Natural(cell.Bounds, point);
                var shape = Shape(natural);
                var ids = body.NodeId.CellKeys(cell.Index).Select(key => body.NodeId[key]).ToArray();
                var value = Vector3D.Zero;
                for (var node = 0; node < 8; node++) value += new Vector3D(raw[index][3 * ids[node]], raw[index][3 * ids[node] + 1], raw[index][3 * ids[node] + 2]) * shape[node];
                return value;
            }
            double[] StressAt(int index, ContinuumCell cell, Point3D point)
            {
                var body = discrete[index];
                var natural = Natural(cell.Bounds, point);
                var bm = BMatrix(cell.Bounds, natural.X, natural.Y, natural.Z);
                var ids = body.NodeId.CellKeys(cell.Index).Select(key => body.NodeId[key]).ToArray();
                var strain = new double[6];
                for (var i = 0; i < 6; i++) for (var j = 0; j < 24; j++) strain[i] += bm[i, j] * raw[index][3 * ids[j / 3] + j % 3];
                var stress = new double[6];
                for (var i = 0; i < 6; i++) for (var j = 0; j < 6; j++) stress[i] += body.D[i, j] * strain[j];
                return stress;
            }
            Vector3D TractionAt(int index, ContinuumCell cell, Point3D point, Vector3D n)
            {
                var s = StressAt(index, cell, point);
                return new(s[0] * n.X + s[3] * n.Y + s[5] * n.Z, s[3] * n.X + s[1] * n.Y + s[4] * n.Z, s[5] * n.X + s[4] * n.Y + s[2] * n.Z);
            }

            // Contact force: the Nitsche numerical flux P({σn} - γE/h [u]), the traction B exerts on A. With rigid
            // motions of B in the discrete space, it balances B's applied loads exactly up to the solver residual.
            var contact = new Dictionary<string, (Vector3D, Func<Point3D, Vector3D>, double)>(StringComparer.Ordinal);
            foreach (var coupling in couplings)
            {
                var a = discrete[coupling.A]; var b = discrete[coupling.B];
                var penalty = Gamma * double.Max(a.Body.YoungsModulusPascal, b.Body.YoungsModulusPascal) / double.Min(a.MinimumEdge, b.MinimumEdge);
                var samples = new List<(Point3D Point, Vector3D Force)>();
                foreach (var (point, weight, cellA, cellB) in TwoSidedPoints(coupling.Surface, a, b, () => { }))
                {
                    var n = coupling.Surface.Normal;
                    var average = (TractionAt(coupling.A, cellA, point, n) + TractionAt(coupling.B, cellB, point, n)) * 0.5;
                    var flux = average - (Value(coupling.A, cellA, point) - Value(coupling.B, cellB, point)) * penalty;
                    samples.Add((point, Apply(coupling.Projector(n), flux) * weight));
                }
                var area = TwoSidedPoints(coupling.Surface, a, b, () => { }).Sum(item => item.Weight);
                var total = samples.Aggregate(Vector3D.Zero, (sum, item) => sum + item.Force);
                contact[coupling.Name] = (total, origin => samples.Aggregate(Vector3D.Zero, (sum, item) => sum + (item.Point - origin).Cross(item.Force)), area);
            }
            var reactions = new Dictionary<string, Vector3D>(StringComparer.Ordinal);
            foreach (var support in supports)
            {
                var body = discrete[support.Body]; var penalty = Gamma * body.Body.YoungsModulusPascal / body.MinimumEdge;
                var total = Vector3D.Zero;
                foreach (var (point, weight, cell) in OneSidedPoints(support.Surface, body))
                {
                    var p = support.Projector(support.Surface.Normal);
                    total += Apply(p, TractionAt(support.Body, cell, point, support.Surface.Normal) - Value(support.Body, cell, point) * penalty) * weight;
                }
                reactions[support.Name] = total;
            }

            return new Result
            {
                Converged = convergence.Converged,
                PositiveDefinite = definite,
                Method = direct?.Name ?? "Jacobi",
                Dofs = dofs,
                Displacement = discrete.Select((_, index) => (Func<Point3D, Vector3D>)(point => Locate(discrete[index], point) is { } cell ? Value(index, cell, point) : throw new ArgumentException("point outside body"))).ToArray(),
                Stress = discrete.Select((_, index) => (Func<Point3D, double[]>)(point => Locate(discrete[index], point) is { } cell ? StressAt(index, cell, point) : throw new ArgumentException("point outside body"))).ToArray(),
                ContactForce = contact,
                SupportReaction = reactions,
                SkippedSurfacePieces = skipped,
            };
        }

        private static Discrete Discretize(Body body, MechanicsSolveOptions options, int offset)
        {
            var region = body.Region; var lattice = body.Lattice;
            var grid = ContinuumGridClassifier.Classify(region, lattice, 2);
            var mesh = LeafMesh.Uniform(lattice, grid);
            var candidates = mesh.Leaves.Where(item => item.Classification != CellClassification.Outside).ToArray();
            var plans = new MechanicsQuadraturePlan[candidates.Length];
            Parallel.For(0, candidates.Length, index => plans[index] = CreateQuadrature(region, candidates[index], options.CutCellQuadraturePerAxis));
            var active = new List<(ContinuumCell, MechanicsQuadraturePlan)>();
            for (var index = 0; index < candidates.Length; index++) if (plans[index].IntegratedVolume > 0) active.Add((candidates[index], plans[index]));
            var nodeKeys = active.SelectMany(item => mesh.Keys(item.Item1.Index)).Distinct().OrderBy(k => k.K).ThenBy(k => k.J).ThenBy(k => k.I).ToArray();
            var nodeId = new NodeTable(mesh, nodeKeys.Select((key, id) => (key, id)).ToDictionary(item => item.key, item => item.id));
            var nodes = nodeKeys.Select((key, id) => new MechanicsNode(id, NodePosition(mesh.Fine, key))).ToArray();
            var basis = ImmersedNumericalLowering.PlanBasis(active, nodeId, nodes, NaturalSigns, new Dictionary<int, (int[], double[])>());
            var d = Constitutive(body.YoungsModulusPascal, body.PoissonRatio);
            return new Discrete
            {
                Body = body, Mesh = mesh, Active = active, ActiveByIndex = active.ToDictionary(item => item.Item1.Index, item => item.Item1),
                NodeId = nodeId, Nodes = nodes, Basis = basis, D = d, Strains = new ElementStrains(d), Offset = offset,
            };
        }

        /// <summary>The active cell containing a point, or null.</summary>
        private static ContinuumCell? Locate(Discrete body, Point3D point)
        {
            var l = body.Body.Lattice; var size = l.CellSize;
            int Index(double value, double min, double step, int count) => Math.Clamp((int)Math.Floor((value - min) / step), 0, count - 1);
            var index = new CellIndex(Index(point.X, l.Bounds.Min.X, size.X, l.CountX), Index(point.Y, l.Bounds.Min.Y, size.Y, l.CountY), Index(point.Z, l.Bounds.Min.Z, size.Z, l.CountZ));
            return body.ActiveByIndex.TryGetValue(index, out var cell) ? cell : null;
        }

        private static IEnumerable<(Point3D Point, double Weight, ContinuumCell Cell)> OneSidedPoints(Surface surface, Discrete body)
        {
            foreach (var piece in Split(surface.Vertices.ToList(), body.Body.Lattice))
            {
                // A surface on a lattice plane belongs to the cell on its material side.
                if (Locate(body, Centroid(piece) - surface.Normal * (1e-7 * body.MinimumEdge)) is not { } cell) continue;
                foreach (var (point, weight) in Integrate(piece)) yield return (point, weight, cell);
            }
        }

        private static IEnumerable<(Point3D Point, double Weight, ContinuumCell A, ContinuumCell B)> TwoSidedPoints(Surface surface, Discrete a, Discrete b, Action skipped)
        {
            foreach (var coarse in Split(surface.Vertices.ToList(), a.Body.Lattice))
                foreach (var piece in Split(coarse, b.Body.Lattice))
                {
                    var centroid = Centroid(piece);
                    var nudge = 1e-7 * double.Min(a.MinimumEdge, b.MinimumEdge);
                    if (Locate(a, centroid - surface.Normal * nudge) is not { } cellA || Locate(b, centroid + surface.Normal * nudge) is not { } cellB) { skipped(); continue; }
                    foreach (var (point, weight) in Integrate(piece)) yield return (point, weight, cellA, cellB);
                }
        }

        private static (double[] Shape, Vector3D[] Traction, int[] Ids) Trace(Discrete body, ContinuumCell cell, Point3D point, Vector3D normal)
        {
            var natural = Natural(cell.Bounds, point);
            var bm = BMatrix(cell.Bounds, natural.X, natural.Y, natural.Z);
            var ids = body.NodeId.CellKeys(cell.Index).Select(key => body.NodeId[key]).ToArray();
            return (Shape(natural), TractionColumns(bm, body.D, normal), ids);
        }

        private static double[] Shape((double X, double Y, double Z) natural) =>
            NaturalSigns.Select(s => (1 + s.Xi * natural.X) * (1 + s.Eta * natural.Y) * (1 + s.Zeta * natural.Z) / 8).ToArray();

        /// <summary>Split a convex polygon along every cell plane of a lattice so each piece lies in one cell.</summary>
        private static List<List<Point3D>> Split(List<Point3D> polygon, LatticeSpec lattice)
        {
            var pieces = new List<List<Point3D>> { polygon };
            var axes = new[] { (new Vector3D(1, 0, 0), lattice.Bounds.Min.X, lattice.CellSize.X, lattice.CountX),
                (new Vector3D(0, 1, 0), lattice.Bounds.Min.Y, lattice.CellSize.Y, lattice.CountY),
                (new Vector3D(0, 0, 1), lattice.Bounds.Min.Z, lattice.CellSize.Z, lattice.CountZ) };
            foreach (var (axis, min, step, count) in axes)
                for (var k = 1; k < count; k++)
                {
                    var next = new List<List<Point3D>>();
                    foreach (var piece in pieces)
                    {
                        var (below, above) = Cut(piece, axis, min + k * step);
                        if (below.Count >= 3 && Area(below) > 0) next.Add(below);
                        if (above.Count >= 3 && Area(above) > 0) next.Add(above);
                    }
                    pieces = next;
                }
            return pieces;
        }

        private static (List<Point3D> Below, List<Point3D> Above) Cut(List<Point3D> polygon, Vector3D axis, double level)
        {
            double F(Point3D p) => p.X * axis.X + p.Y * axis.Y + p.Z * axis.Z - level;
            var below = new List<Point3D>(); var above = new List<Point3D>();
            // A polygon lying in the plane is not split; it stays whole.
            if (polygon.All(p => double.Abs(F(p)) <= 1e-12)) { below.AddRange(polygon); return (below, above); }
            for (var i = 0; i < polygon.Count; i++)
            {
                var p = polygon[i]; var q = polygon[(i + 1) % polygon.Count]; double fp = F(p), fq = F(q);
                if (fp <= 0) below.Add(p);
                if (fp >= 0) above.Add(p);
                if ((fp < 0 && fq > 0) || (fp > 0 && fq < 0))
                {
                    var t = fp / (fp - fq); var x = p + (q - p) * t;
                    below.Add(x); above.Add(x);
                }
            }
            return (below, above);
        }

        private static readonly (double X, double W)[] Gauss5 =
        [
            (-0.9061798459386640, 0.2369268850561891), (-0.5384693101056831, 0.4786286704993665), (0, 0.5688888888888889),
            (0.5384693101056831, 0.4786286704993665), (0.9061798459386640, 0.2369268850561891),
        ];

        /// <summary>Collapsed 5 x 5 Gauss over a convex polygon fanned into triangles; exact to degree 8.</summary>
        private static IEnumerable<(Point3D Point, double Weight)> Integrate(List<Point3D> polygon)
        {
            var origin = polygon[0];
            for (var t = 1; t + 1 < polygon.Count; t++)
            {
                var e1 = polygon[t] - origin; var e2 = polygon[t + 1] - origin;
                var area2 = e1.Cross(e2).Length;
                if (area2 == 0) continue;
                foreach (var (ga, wa) in Gauss5) foreach (var (gb, wb) in Gauss5)
                {
                    double a = (ga + 1) / 2, b = (gb + 1) / 2, s = a, r = b * (1 - a);
                    yield return (origin + e1 * s + e2 * r, wa * wb / 4 * (1 - a) * area2);
                }
            }
        }

        private static double Area(List<Point3D> polygon)
        {
            var total = Vector3D.Zero;
            for (var t = 1; t + 1 < polygon.Count; t++) total += (polygon[t] - polygon[0]).Cross(polygon[t + 1] - polygon[0]);
            return total.Length / 2;
        }

        private static Point3D Centroid(List<Point3D> polygon)
        {
            var sum = Vector3D.Zero; foreach (var p in polygon) sum += new Vector3D(p.X, p.Y, p.Z);
            sum /= polygon.Count; return new(sum.X, sum.Y, sum.Z);
        }

        /// <summary>The convex polygon where a plane meets an axis-aligned box.</summary>
        internal static Surface PlaneInBox(BoundingBox3D box, Point3D origin, Vector3D normal)
        {
            normal /= normal.Length;
            var u = (double.Abs(normal.X) < 0.9 ? new Vector3D(1, 0, 0) : new Vector3D(0, 1, 0)).Cross(normal); u /= u.Length;
            var v = normal.Cross(u);
            var size = 10 * (box.Max - box.Min).Length;
            var polygon = new List<Point3D> { origin - u * size - v * size, origin + u * size - v * size, origin + u * size + v * size, origin - u * size + v * size };
            foreach (var (axis, min, max) in new[] { (new Vector3D(1, 0, 0), box.Min.X, box.Max.X), (new Vector3D(0, 1, 0), box.Min.Y, box.Max.Y), (new Vector3D(0, 0, 1), box.Min.Z, box.Max.Z) })
            {
                polygon = Cut(polygon, axis, max).Below;
                polygon = Cut(polygon, axis * -1, -min).Below;
            }
            return new(polygon, normal);
        }

        private static void Add(SparseSymmetricMatrix matrix, IReadOnlyList<(int Node, double Weight)>[] map, double[,] local)
        {
            var size = map.Length * 3;
            for (var a = 0; a < size; a++) foreach (var ma in map[a / 3])
                for (var b = 0; b < size; b++) foreach (var mb in map[b / 3])
                    matrix.Add(3 * ma.Node + a % 3, 3 * mb.Node + b % 3, ma.Weight * local[a, b] * mb.Weight);
        }

        private static double[,] Outer(Vector3D a, Vector3D b) => new double[,]
            { { a.X * b.X, a.X * b.Y, a.X * b.Z }, { a.Y * b.X, a.Y * b.Y, a.Y * b.Z }, { a.Z * b.X, a.Z * b.Y, a.Z * b.Z } };
        private static Vector3D Row(double[,] m, int r) => new(m[r, 0], m[r, 1], m[r, 2]);
        private static Vector3D Apply(double[,] m, Vector3D v) => new(Dot(Row(m, 0), v), Dot(Row(m, 1), v), Dot(Row(m, 2), v));
        private static double Dot(Vector3D a, Vector3D b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        private static double Get(Vector3D v, int c) => c switch { 0 => v.X, 1 => v.Y, _ => v.Z };
    }
}
