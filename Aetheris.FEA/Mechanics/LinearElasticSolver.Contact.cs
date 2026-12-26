using Aetheris.Continuum.Lattice;
using Aetheris.FEA.Analysis;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

public static partial class LinearElasticSolver
{
    /// <summary>
    /// Joins two bodies on their own lattices by a symmetric Nitsche term over the contact:
    /// <c>-[v]·P{σ(u)n} - [u]·P{σ(v)n} + β[u]·P[v]</c>, with <c>[u] = u_A - u_B</c> and P the projection on the
    /// directions the contact passes. The average leans toward the softer
    /// body, so a stiff partner does not lock it. Whatever the weights, what one body gives the other receives, so each
    /// body's own balance closes to the solver's residual.
    /// </summary>
    private sealed class ContactTerm
    {
        /// <summary>A cell with less material than this has no say in a contact; the next one in does.</summary>
        private const double LeastMaterial = 1e-3;
        private static readonly (double X, double W)[] Four = CellBasis.Gauss(4), Three = CellBasis.Gauss(3);
        private readonly record struct Sample(Point3D Point, Vector3D Normal, double Weight);
        private sealed record Group(CellIndex CellA, CellIndex? CellB, List<Sample> Samples);

        private readonly ContactCoupling coupling;
        private readonly Side a;
        private readonly Side? b;
        private readonly List<Group> groups = [];

        /// <summary>One body as the contact sees it.</summary>
        private sealed class Side
        {
            public readonly BodySystem Body;
            private readonly Dictionary<CellIndex, BoundingBox3D> bounds;
            private readonly HashSet<CellIndex> carriers;
            private readonly double smallest;
            public Side(BodySystem body)
            {
                Body = body;
                bounds = body.Active.ToDictionary(item => item.Cell.Index, item => item.Cell.Bounds);
                carriers = body.Active.Where(item => item.Plan.IntegratedVolume >= LeastMaterial * CellVolume(item.Cell.Bounds)).Select(item => item.Cell.Index).ToHashSet();
                smallest = bounds.Values.Min(Edge);
            }
            private static double Edge(BoundingBox3D b) => Math.Min(b.Max.X - b.Min.X, Math.Min(b.Max.Y - b.Min.Y, b.Max.Z - b.Min.Z));
            public double Young => Body.Parts.Item3.YoungsModulusPascal;
            public double Smallest => smallest;
            public double Stiffness(CellIndex cell) => Young / NitscheLength(Body.Mesh, bounds[cell], smallest);
            public double EdgeAt(Point3D point) => Body.Mesh.Locate(point) is { } leaf ? Edge(Body.Mesh.BoundsOf(leaf)) : smallest;
            public BoundingBox3D? LeafAt(Point3D point) => Body.Mesh.Locate(point) is { } leaf ? Body.Mesh.BoundsOf(leaf) : null;
            /// <summary>The cell whose field stands for the body at a point of its surface: just under it, or further in where the material there is a sliver.</summary>
            public CellIndex? Carrier(Point3D point, Vector3D inward)
            {
                foreach (var depth in new[] { 1e-6, 1e-3, .03, .1, .3, .6, 1 })
                    if (Body.Mesh.Locate(point + inward * (depth * smallest)) is { } leaf && carriers.Contains(leaf)) return leaf;
                return null;
            }
            public int[] Ids(CellIndex cell) => Body.NodeId.CellKeys(cell).Select(key => Body.NodeId[key]).ToArray();
            public (double[] Shape, Vector3D[] Traction) Trace(CellIndex cell, Sample s)
            {
                var box = bounds[cell]; var (x, y, z) = Natural(box, s.Point); var basis = Body.Mesh.Basis;
                return (basis.Shape(x, y, z), TractionColumns(basis, box, (x, y, z), Body.Constitutive, s.Normal));
            }
            public int First(CellIndex cell) => Ids(cell).SelectMany(id => Body.BasisPlan.NodeMappings[id]).First(m => m.Weight != 0).EffectiveNode;
        }

        private ContactTerm(ContactCoupling coupling, Side a, Side? b) => (this.coupling, this.a, this.b) = (coupling, a, b);

        public static ContactTerm? Create(ContactCoupling coupling, IReadOnlyList<BodySystem> bodies, List<AnalysisDiagnostic> diagnostics)
        {
            var term = new ContactTerm(coupling, new(bodies[coupling.A]), coupling.B is { } other ? new(bodies[other]) : null);
            var found = new Dictionary<(CellIndex, CellIndex?), List<Sample>>(); double missed = 0, area = 0;
            foreach (var patch in coupling.Patches) foreach (var (sample, inA, inB) in patch.Radius is null ? term.Flat(patch) : term.Round(patch))
            {
                area += sample.Weight;
                if (inA is not { } cell || term.b is not null && inB is null) { missed += sample.Weight; continue; }
                if (!found.TryGetValue((cell, inB), out var samples)) found[(cell, inB)] = samples = [];
                samples.Add(sample);
            }
            if (!(area > 0) || missed > 1e-3 * area)
            {
                diagnostics.Add(new("fea-contact-grid", AnalysisDiagnosticSeverity.Error, $"Contact '{coupling.Name}' lies partly where a body has no solved cell. Use a finer grid.", bodies[coupling.A].Analysis.Provenance));
                return null;
            }
            foreach (var ((cellA, cellB), samples) in found.OrderBy(g => Order(g.Key.Item1)).ThenBy(g => g.Key.Item2 is { } at ? Order(at) : default)) term.groups.Add(new(cellA, cellB, samples));
            foreach (var group in term.groups)
            {
                var box = (new Point3D(group.Samples.Min(s => s.Point.X), group.Samples.Min(s => s.Point.Y), group.Samples.Min(s => s.Point.Z)),
                    new Point3D(group.Samples.Max(s => s.Point.X), group.Samples.Max(s => s.Point.Y), group.Samples.Max(s => s.Point.Z)));
                term.a.Body.ContactBoxes.Add(box); term.b?.Body.ContactBoxes.Add(box);
            }
            return term;
            static (int, int, int) Order(CellIndex c) => (c.K, c.J, c.I);
        }

        // Flat: each polygon is cut along both lattices' cells, so every integrand is one polynomial and the rule is exact.
        private IEnumerable<(Sample, CellIndex?, CellIndex?)> Flat(ContactPatch patch)
        {
            foreach (var polygon in patch.Polygons)
            {
                var normal = patch.At(polygon[0].U, polygon[0].V).Normal;
                foreach (var (coarse, inA) in Pieces(a, polygon.Select(p => patch.At(p.U, p.V).Point).ToList(), normal * -1))
                    foreach (var (piece, inB) in b is null ? [(coarse, null)] : Pieces(b, coarse, normal))
                        for (var i = 1; i + 1 < piece.Count; i++)
                        {
                            Vector3D e1 = piece[i] - piece[0], e2 = piece[i + 1] - piece[0]; var twice = e1.Cross(e2).Length;
                            foreach (var (s, ws) in Four) foreach (var (t, wt) in Four)
                            {
                                double u = (1 + s) / 2, v = (1 + t) / 2 * (1 - u);
                                yield return (new(piece[0] + e1 * u + e2 * v, normal, ws * wt / 4 * (1 - u) * twice), inA, inB);
                            }
                        }
            }
        }

        private static IEnumerable<(List<Point3D> Piece, CellIndex? Cell)> Pieces(Side side, List<Point3D> polygon, Vector3D inward)
        {
            var open = new Stack<List<Point3D>>([polygon]); var least = 1e-10 * side.Smallest * side.Smallest;
            // A contact can lie in a side of the cells, give or take rounding.
            var close = 2e-6 * side.Smallest;
            while (open.TryPop(out var piece))
            {
                if (piece.Count < 3 || Area(piece) <= least) continue;
                if (side.LeafAt(Centre(piece) + inward * (1e-6 * side.Smallest)) is not { } box) { yield return (piece, null); continue; }
                foreach (var (axis, limit) in new[] { (new Vector3D(1, 0, 0), box.Max.X), (new(0, 1, 0), box.Max.Y), (new(0, 0, 1), box.Max.Z), (new(-1, 0, 0), -box.Min.X), (new(0, -1, 0), -box.Min.Y), (new(0, 0, -1), -box.Min.Z) })
                {
                    double Beyond(Point3D p) => p.X * axis.X + p.Y * axis.Y + p.Z * axis.Z - limit;
                    if (piece.All(p => Beyond(p) <= close) || piece.All(p => Beyond(p) >= -close)) continue;
                    var (keep, rest) = Cut(piece, Beyond);
                    if (rest.Count > 2) open.Push(rest);
                    piece = keep;
                }
                if (Area(piece) > least) yield return (piece, side.Carrier(Centre(piece), inward));
            }
        }

        private static (List<Point3D> Keep, List<Point3D> Left) Cut(List<Point3D> polygon, Func<Point3D, double> beyond)
        {
            var keep = new List<Point3D>(); var rest = new List<Point3D>();
            for (var i = 0; i < polygon.Count; i++)
            {
                var p = polygon[i]; var q = polygon[(i + 1) % polygon.Count]; double fp = beyond(p), fq = beyond(q);
                if (fp <= 0) keep.Add(p);
                if (fp >= 0) rest.Add(p);
                if (fp < 0 && fq > 0 || fp > 0 && fq < 0) { var x = p + (q - p) * (fp / (fp - fq)); keep.Add(x); rest.Add(x); }
            }
            return (keep, rest);
        }

        private static Point3D Centre(List<Point3D> p) => new(p.Average(x => x.X), p.Average(x => x.Y), p.Average(x => x.Z));
        private static double Area(List<Point3D> p)
        {
            var sum = Vector3D.Zero;
            for (var i = 1; i + 1 < p.Count; i++) sum += (p[i] - p[0]).Cross(p[i + 1] - p[0]);
            return sum.Length / 2;
        }

        // Round: triangles in the unrolled surface, halved until they are small beside the cells of both bodies.
        private IEnumerable<(Sample, CellIndex?, CellIndex?)> Round(ContactPatch patch)
        {
            // The strips of the faces' own triangles give far more points than a cell needs. Each part of a pair of cells
            // gets one 4 x 4 rule instead, whose weights integrate every bicubic as the many points do.
            double[] x = new double[4], y = new double[4];
            foreach (var pair in Raw(patch).GroupBy(r => (r.InA, r.InB)))
            {
                var all = pair.ToArray(); var middle = patch.At(all[0].U, all[0].V).Point;
                var half = (b is null ? a.EdgeAt(middle) : Math.Min(a.EdgeAt(middle), b.EdgeAt(middle))) / 2;
                double u0 = all.Min(r => r.U), v0 = all.Min(r => r.V), du = all.Max(r => r.U) - u0, dv = all.Max(r => r.V) - v0;
                int nu = Math.Max(1, (int)Math.Ceiling(du / half)), nv = Math.Max(1, (int)Math.Ceiling(dv / half));
                foreach (var part in all.GroupBy(r => (Math.Min(nu - 1, (int)((r.U - u0) / du * nu)), Math.Min(nv - 1, (int)((r.V - v0) / dv * nv)))))
                {
                    double lu = part.Min(r => r.U), hu = part.Max(r => r.U), lv = part.Min(r => r.V), hv = part.Max(r => r.V); var weights = new double[4, 4];
                    if (part.Count() > 16 && hu > lu && hv > lv)
                        foreach (var r in part)
                        {
                            Lagrange((2 * r.U - lu - hu) / (hu - lu), x); Lagrange((2 * r.V - lv - hv) / (hv - lv), y);
                            for (var i = 0; i < 4; i++) for (var j = 0; j < 4; j++) weights[i, j] += r.Weight * x[i] * y[j];
                        }
                    if (weights.Cast<double>().Any(w => w <= 0)) foreach (var r in part) yield return At(r.U, r.V, r.Weight);
                    else for (var i = 0; i < 4; i++) for (var j = 0; j < 4; j++) yield return At((lu + hu + (hu - lu) * Four[i].X) / 2, (lv + hv + (hv - lv) * Four[j].X) / 2, weights[i, j]);
                }
                (Sample, CellIndex?, CellIndex?) At(double u, double v, double weight) { var (point, normal) = patch.At(u, v); return (new(point, normal, weight), pair.Key.InA, pair.Key.InB); }
            }
            static void Lagrange(double x, Span<double> values)
            {
                for (var i = 0; i < 4; i++)
                {
                    values[i] = 1;
                    for (var j = 0; j < 4; j++) if (j != i) values[i] *= (x - Four[j].X) / (Four[i].X - Four[j].X);
                }
            }
        }

        private IEnumerable<(double U, double V, double Weight, CellIndex? InA, CellIndex? InB)> Raw(ContactPatch patch)
        {
            foreach (var polygon in patch.Polygons)
                for (var i = 1; i + 1 < polygon.Count; i++)
                {
                    var open = new Stack<((double U, double V) A, (double U, double V) B, (double U, double V) C)>([(polygon[0], polygon[i], polygon[i + 1])]);
                    while (open.TryPop(out var t))
                    {
                        double ab = Length(t.A, t.B), bc = Length(t.B, t.C), ca = Length(t.C, t.A), longest = Math.Max(ab, Math.Max(bc, ca));
                        var middle = patch.At((t.A.U + t.B.U + t.C.U) / 3, (t.A.V + t.B.V + t.C.V) / 3).Point;
                        var cell = b is null ? a.EdgeAt(middle) : Math.Min(a.EdgeAt(middle), b.EdgeAt(middle));
                        if (longest > Math.Min(cell / 2, patch.Radius!.Value * Math.PI / 12))
                        {
                            if (ab == longest) { var m = Mid(t.A, t.B); open.Push((t.A, m, t.C)); open.Push((m, t.B, t.C)); }
                            else if (bc == longest) { var m = Mid(t.B, t.C); open.Push((t.A, t.B, m)); open.Push((t.A, m, t.C)); }
                            else { var m = Mid(t.C, t.A); open.Push((t.A, t.B, m)); open.Push((m, t.B, t.C)); }
                            continue;
                        }
                        var twice = Math.Abs((t.B.U - t.A.U) * (t.C.V - t.A.V) - (t.B.V - t.A.V) * (t.C.U - t.A.U)) * patch.Stretch;
                        if (twice == 0) continue;
                        // Sides much shorter than a cell come from the faces' own triangles and need few points.
                        foreach (var (u, v, w) in longest < cell / 12 ? One : longest < cell / 5 ? Middles : Nine)
                        {
                            double s = t.A.U + (t.B.U - t.A.U) * u + (t.C.U - t.A.U) * v, z = t.A.V + (t.B.V - t.A.V) * u + (t.C.V - t.A.V) * v;
                            var (point, normal) = patch.At(s, z);
                            yield return (s, z, w * twice, a.Carrier(point, normal * -1), b?.Carrier(point, normal));
                        }
                    }
                }
            static double Length((double U, double V) p, (double U, double V) q) => Math.Sqrt((p.U - q.U) * (p.U - q.U) + (p.V - q.V) * (p.V - q.V));
            static (double, double) Mid((double U, double V) p, (double U, double V) q) => ((p.U + q.U) / 2, (p.V + q.V) / 2);
        }

        private static readonly (double, double, double)[] One = [(1d / 3, 1d / 3, .5)], Middles = [(.5, 0, 1d / 6), (0, .5, 1d / 6), (.5, .5, 1d / 6)],
            Nine = (from s in Three from t in Three let u = (1 + s.X) / 2 select (u, (1 + t.X) / 2 * (1 - u), s.W * t.W / 4 * (1 - u))).ToArray();

        /// <summary>The first body's share of the average traction, and the penalty.</summary>
        private (double ShareA, double Penalty) Weights(Group group)
        {
            var ka = a.Stiffness(group.CellA);
            if (b is null) return (1, 100 * ka);
            var kb = b.Stiffness(group.CellB!.Value);
            return (kb / (ka + kb), 100 * 2 * ka * kb / (ka + kb));
        }

        public void Add(SparseSymmetricMatrix matrix)
        {
            var shift = a.Body.Nodes.Length; var mappings = new Dictionary<int, IReadOnlyList<(int EffectiveNode, double Weight)>>(a.Body.BasisPlan.NodeMappings);
            if (b is not null) foreach (var (id, mapped) in b.Body.BasisPlan.NodeMappings) mappings[shift + id] = mapped;
            var locals = new (int[] Ids, double[,] Local)[groups.Count];
            Parallel.For(0, groups.Count, g =>
            {
                var group = groups[g]; var (share, penalty) = Weights(group);
                var idsA = a.Ids(group.CellA); var idsB = b is null ? [] : b.Ids(group.CellB!.Value);
                int inA = 3 * idsA.Length, size = inA + 3 * idsB.Length, nodes = size / 3;
                // given[i, j] = ∫ jump_i · P flux_j, and squares[m, n] = ∫ jump_m jump_n, one component being like another
                // when everything passes. Otherwise there is one such sum for each entry of P.
                var given = new double[size * size]; var squares = (coupling.Passes is null ? [0] : Enumerable.Range(0, 6)).Select(_ => new double[nodes * nodes]).ToArray();
                var jump = new double[nodes]; var flux = new[] { new double[size], new double[size], new double[size] }; var passed = new double[3, 3];
                foreach (var sample in group.Samples)
                {
                    Load(a.Trace(group.CellA, sample), 0, 1, share);
                    if (b is not null) Load(b.Trace(group.CellB!.Value, sample), inA, -1, 1 - share);
                    if (coupling.Passes is { } passes)
                    {
                        Array.Clear(passed);
                        foreach (var d in passes(sample.Normal)) for (var r = 0; r < 3; r++) for (var c = 0; c < 3; c++) passed[r, c] += Part(d, r) * Part(d, c);
                        for (var i = 0; i < size; i++)
                        {
                            double x = flux[0][i], y = flux[1][i], z = flux[2][i];
                            for (var r = 0; r < 3; r++) flux[r][i] = passed[r, 0] * x + passed[r, 1] * y + passed[r, 2] * z;
                        }
                    }
                    for (var m = 0; m < nodes; m++)
                    {
                        var by = jump[m] * sample.Weight;
                        for (var c = 0; c < 3; c++) AddTo(given.AsSpan((3 * m + c) * size, size), flux[c], by);
                        if (squares.Length == 1) AddTo(squares[0].AsSpan(m * nodes, nodes), jump, by);
                        else for (var r = 0; r < 3; r++) for (var c = r; c < 3; c++) if (passed[r, c] != 0) AddTo(squares[Entry(r, c)].AsSpan(m * nodes, nodes), jump, by * passed[r, c]);
                    }
                }
                var local = new double[size, size];
                for (var i = 0; i < size; i++) for (var j = 0; j < size; j++)
                    local[i, j] = penalty * (squares.Length == 6 ? squares[Entry(i % 3, j % 3)][i / 3 * nodes + j / 3] : i % 3 == j % 3 ? squares[0][i / 3 * nodes + j / 3] : 0) - given[i * size + j] - given[j * size + i];
                locals[g] = (idsA.Concat(idsB.Select(id => shift + id)).ToArray(), local);

                void Load((double[] Shape, Vector3D[] Traction) trace, int from, double sign, double weight)
                {
                    for (var i = 0; i < trace.Shape.Length; i++) jump[from / 3 + i] = sign * trace.Shape[i];
                    for (var i = 0; i < trace.Traction.Length; i++) (flux[0][from + i], flux[1][from + i], flux[2][from + i]) = (weight * trace.Traction[i].X, weight * trace.Traction[i].Y, weight * trace.Traction[i].Z);
                }
            });
            foreach (var (ids, local) in locals) AddTransformedMatrix(matrix, ids, local, mappings);
        }

        private static double Part(Vector3D v, int c) => c == 0 ? v.X : c == 1 ? v.Y : v.Z;
        private static int Entry(int r, int c) => r > c ? Entry(c, r) : r == 0 ? c : r + c + 1;

        private static void AddTo(Span<double> sum, ReadOnlySpan<double> values, double by)
        {
            var wide = System.Numerics.Vector<double>.Count; var i = 0; var times = new System.Numerics.Vector<double>(by);
            for (; i <= sum.Length - wide; i += wide) (new System.Numerics.Vector<double>(sum[i..]) + new System.Numerics.Vector<double>(values[i..]) * times).CopyTo(sum[i..]);
            for (; i < sum.Length; i++) sum[i] += values[i] * by;
        }

        /// <summary>The unknown nodes each pair of cells couples, and where.</summary>
        public IEnumerable<(int[] Nodes, Point3D At)> Elements()
        {
            IEnumerable<int> Unknowns(Side side, CellIndex cell) => side.Ids(cell).SelectMany(id => side.Body.BasisPlan.NodeMappings[id]).Select(m => m.EffectiveNode);
            return groups.Select(g => (Unknowns(a, g.CellA).Concat(b is null ? [] : Unknowns(b, g.CellB!.Value)).Distinct().ToArray(), g.Samples[0].Point));
        }

        /// <summary>A bond passes on every rigid motion; one without a second body stops them all. Any other contact says which it stops.</summary>
        public void Join(SupportRank rank, List<int> clamped)
        {
            if (coupling.Passes is { } passes)
                rank.Link(coupling.Name, a.First(groups[0].CellA), b?.First(groups[0].CellB!.Value),
                    groups.SelectMany(g => g.Samples).SelectMany(s => passes(s.Normal).Select(d => (s.Point, d, s.Weight))));
            else if (b is null) clamped.Add(a.First(groups[0].CellA));
            else foreach (var group in groups) rank.Connect(a.First(group.CellA), b.First(group.CellB!.Value));
        }

        /// <summary>The traction the solved system passes through the contact, added up.</summary>
        public ContactResult Carry(double[] solution)
        {
            Vector3D force = Vector3D.Zero, torque = Vector3D.Zero, first = Vector3D.Zero, mean = Vector3D.Zero; double area = 0, slip = 0, pull = 0, push = 0;
            foreach (var group in groups)
            {
                var (share, penalty) = Weights(group);
                var ua = Values(a, group.CellA); var ub = b is null ? [] : Values(b, group.CellB!.Value);
                foreach (var sample in group.Samples)
                {
                    var (jump, flux) = At(a.Trace(group.CellA, sample), ua); flux *= share;
                    if (b is not null) { var (other, given) = At(b.Trace(group.CellB!.Value, sample), ub); jump -= other; flux += given * (1 - share); }
                    if (coupling.Passes is { } passes) (jump, flux) = passes(sample.Normal).Aggregate((Vector3D.Zero, Vector3D.Zero), (sum, d) => (sum.Item1 + d * jump.Dot(d), sum.Item2 + d * flux.Dot(d)));
                    var part = (flux - jump * penalty) * sample.Weight; var pressed = part.Dot(sample.Normal); pull += Math.Max(0, pressed); push += Math.Max(0, -pressed); var arm = AnalysisChecks.Arm(sample.Point);
                    force += part; torque += arm.Cross(part); first += arm * sample.Weight; mean += sample.Normal * sample.Weight; area += sample.Weight; slip = Math.Max(slip, jump.Length);
                }
            }
            foreach (var body in b is null ? new[] { a.Body } : [a.Body, b.Body]) { body.ContactForces += force.Length; body.ContactMoments += torque.Length; }
            a.Body.ContactForce += force; a.Body.ContactMoment += torque;
            if (b is not null) { b.Body.ContactForce -= force; b.Body.ContactMoment -= torque; }
            var centre = first * (1 / area); var moment = torque - centre.Cross(force);
            var axis = coupling.Axis ?? mean; axis /= axis.Length;
            return new(coupling.Name, coupling.Kind, coupling.Idealization, force, moment, Point3D.Origin + centre, area, force.Dot(axis), (force - axis * force.Dot(axis)).Length, moment.Dot(axis), slip, pull, push);

            double[] Values(Side side, CellIndex cell)
            {
                var ids = side.Ids(cell); var values = new double[3 * ids.Length];
                for (var n = 0; n < ids.Length; n++) foreach (var (node, weight) in side.Body.BasisPlan.NodeMappings[ids[n]])
                    for (var c = 0; c < 3; c++) values[3 * n + c] += weight * solution[3 * node + c];
                return values;
            }
            static (Vector3D Value, Vector3D Traction) At((double[] Shape, Vector3D[] Traction) trace, double[] u)
            {
                Vector3D value = Vector3D.Zero, traction = Vector3D.Zero;
                for (var n = 0; n < trace.Shape.Length; n++) value += new Vector3D(u[3 * n], u[3 * n + 1], u[3 * n + 2]) * trace.Shape[n];
                for (var i = 0; i < u.Length; i++) traction += trace.Traction[i] * u[i];
                return (value, traction);
            }
        }
    }
}
