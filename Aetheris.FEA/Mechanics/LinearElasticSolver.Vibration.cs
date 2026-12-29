using Aetheris.Continuum.Cir;
using Aetheris.Continuum.Lattice;
using Aetheris.FEA.Analysis;
using Aetheris.Kernel.Core.Math;
using Aetheris.Sparse;

namespace Aetheris.FEA.Mechanics;

public static partial class LinearElasticSolver
{
    /// <summary>
    /// The lowest natural modes on one grid. The stiffness and the mass of every cell, cut ones too, are integrated over the
    /// same occupied volume, so a body that floats free has exactly six motions without stiffness; they are taken out by hand.
    /// The rest come from block inverse iteration: each step solves with <c>K + sM</c>, and the modes are the best
    /// combinations of everything solved so far. A block finds modes that share a frequency, such as those of a round disc.
    /// </summary>
    internal static VibrationSolve? Vibrate(LinearElasticAnalysisIr analysis, LatticeSpec lattice, int count, List<AnalysisDiagnostic> diagnostics)
    {
        AnalysisDiagnostic Error(string code, string message) => new(code, AnalysisDiagnosticSeverity.Error, message, analysis.Provenance);
        var material = analysis.Materials.Single();
        if (Discretize(analysis with { Lattice = lattice }, new(CellOrder: SolidCellOrder.Quadratic), 0, diagnostics) is not { } body) return null;
        var size = 3 * body.BasisPlan.EffectiveNodeCount;
        var stiffness = new SparseSymmetricMatrix(size);
        AddVolume(body, stiffness);
        var held = new Dictionary<int, double>();
        if (analysis.Constraints.Count > 0)
        {
            var nothing = new double[size];
            AddLoads(body, nothing, diagnostics);
            if (diagnostics.Any(d => d.Severity == AnalysisDiagnosticSeverity.Error)) return null;
            AddConstraints(body, stiffness, nothing, held, diagnostics);
            if (diagnostics.Any(d => d.Severity == AnalysisDiagnosticSeverity.Error)) return null;
        }
        var density = material.DensityKilogramsPerCubicMeter!.Value;
        var mass = Mass(body, size, density);

        // Between nothing and the first tone, so that the system can be factored and still tells the low modes apart.
        var extent = body.Active.Select(item => item.Cell.Bounds).Aggregate((Min: new Point3D(1e9, 1e9, 1e9), Max: new Point3D(-1e9, -1e9, -1e9)), (box, cell) => (
            new(Math.Min(box.Min.X, cell.Min.X), Math.Min(box.Min.Y, cell.Min.Y), Math.Min(box.Min.Z, cell.Min.Z)), new(Math.Max(box.Max.X, cell.Max.X), Math.Max(box.Max.Y, cell.Max.Y), Math.Max(box.Max.Z, cell.Max.Z))));
        double[] sides = [extent.Max.X - extent.Min.X, extent.Max.Y - extent.Min.Y, extent.Max.Z - extent.Min.Z];
        var wave = double.Sqrt(material.YoungsModulusPascal / density);
        var shift = Square(double.Tau * .1 * wave * sides.Min() / Square(sides.Max()));
        var shifted = stiffness.Copy();
        for (var row = 0; row < size; row++) foreach (var item in mass.Rows[row]) shifted.Add(row, item.Key, shift * item.Value);
        shifted.ApplyDirichlet(held, new double[size]);
        var elements = body.Active.Select(item => (body.NodeId.CellKeys(item.Cell.Index).SelectMany(key => body.BasisPlan.NodeMappings[body.NodeId[key]]).Select(m => m.EffectiveNode).Distinct().ToArray(), Center(item.Cell.Bounds))).ToArray();
        if (SparseCholeskyPreconditioner.TryCreate(shifted.ToCsr(), out var refusal, elements: elements) is not { } factor)
        {
            diagnostics.Add(Error("vibration-factor", $"The system could not be factored. {refusal}"));
            return null;
        }
        var m = mass.ToCsr(); var k = stiffness.ToCsr();
        double[] Times(CsrMatrix matrix, double[] x) { var y = new double[size]; matrix.Multiply(x, y); return y; }
        var free = held.Count == 0 && analysis.Constraints.Count == 0;

        var basis = new List<double[]>(); var weighted = new List<double[]>();
        // Mass-orthogonal to everything so far, twice over; null when nothing is left.
        double[]? Admit(double[] x)
        {
            var start = double.Sqrt(Math.Max(0, DenseKernel.Dot(x, Times(m, x))));
            for (var pass = 0; pass < 2; pass++)
                for (var i = 0; i < basis.Count; i++) DenseKernel.SubtractScaled(basis[i], DenseKernel.Dot(x, weighted[i]), x);
            var mx = Times(m, x); var norm = double.Sqrt(Math.Max(0, DenseKernel.Dot(x, mx)));
            if (!(norm > 1e-10 * start) || !(norm > 0)) return null;
            for (var j = 0; j < size; j++) { x[j] /= norm; mx[j] /= norm; }
            basis.Add(x); weighted.Add(mx);
            return x;
        }
        var rigid = 0;
        if (free)
        {
            var nodes = body.Nodes.Where(n => body.BasisPlan.IsRetained(n.Id)).Select(n => n.Position).ToArray();
            var middle = Center(new(extent.Min, extent.Max));
            foreach (var motion in new Func<Vector3D, Vector3D>[] { _ => new(1, 0, 0), _ => new(0, 1, 0), _ => new(0, 0, 1), r => new(0, -r.Z, r.Y), r => new(r.Z, 0, -r.X), r => new(-r.Y, r.X, 0) })
            {
                var x = new double[size];
                for (var n = 0; n < nodes.Length; n++) { var v = motion(nodes[n] - middle); x[3 * n] = v.X; x[3 * n + 1] = v.Y; x[3 * n + 2] = v.Z; }
                Admit(x);
            }
            rigid = basis.Count;
        }
        const int block = 4;
        var random = new Random(1);
        var solved = new List<double[]>();
        var fresh = new List<double[]>();
        double[] Solve(double[] right) { foreach (var i in held.Keys) right[i] = 0; var y = new double[size]; factor.Apply(right, y); return y; }
        for (var i = 0; i < block; i++) if (Admit(Solve(Enumerable.Range(0, size).Select(_ => random.NextDouble() - .5).ToArray())) is { } x) fresh.Add(x);
        // The inverse in the basis: entry (i, j) is what basis vector i sees of the solve started from j.
        double[] previous = [];
        for (var step = 0; step < 60; step++)
        {
            var answers = fresh.Select(x => Solve(Times(m, x))).ToArray();
            solved.AddRange(answers.Select(a => (double[])a.Clone()));
            var n = solved.Count;
            var inverse = new double[n, n];
            for (var i = 0; i < n; i++) for (var j = 0; j <= i; j++)
                inverse[i, j] = inverse[j, i] = (DenseKernel.Dot(weighted[rigid + i], solved[j]) + DenseKernel.Dot(weighted[rigid + j], solved[i])) / 2;
            var (values, vectors) = SymmetricEigen(inverse);
            var lowest = Enumerable.Range(0, n).Where(i => values[i] > 0).OrderByDescending(i => values[i]).Take(count).ToArray();
            var now = lowest.Select(i => 1 / values[i] - shift).ToArray();
            var settled = now.Length == count && previous.Length == count && now.Zip(previous).All(p => double.Abs(p.First - p.Second) <= 1e-9 * (double.Abs(p.First) + shift));
            previous = now;
            fresh.Clear();
            if (!settled) foreach (var a in answers) if (Admit(a) is { } x) fresh.Add(x);
            if (settled || fresh.Count == 0)
            {
                if (now.Length < count) break;
                if (now[0] < 1e-6 * shift)
                {
                    diagnostics.Add(Error("vibration-loose", free ? "The body has a motion without stiffness beside the six of a free part. It is in separate pieces." : "The body can still move freely. Hold it more firmly, or leave out every Fixed to let it float."));
                    return null;
                }
                var shapes = lowest.Select(i =>
                {
                    var x = new double[size];
                    for (var j = 0; j < n; j++) DenseKernel.SubtractScaled(basis[rigid + j], -vectors[j, i], x);
                    var length = double.Sqrt(DenseKernel.Dot(x, Times(m, x)));
                    for (var d = 0; d < size; d++) x[d] /= length;
                    return x;
                }).ToArray();
                // Read the frequency back from the shape: its elastic energy over its kinetic one.
                var tones = shapes.Select(x => double.Sqrt(Math.Max(0, DenseKernel.Dot(x, Times(k, x)))) / double.Tau).ToArray();
                return new(body, tones, shapes.Select(x => ExpandSolution(x, body.Nodes.Length, body.BasisPlan.NodeMappings)).ToArray(),
                    density * body.Active.Sum(item => item.Plan.IntegratedVolume), size);
            }
        }
        diagnostics.Add(Error("vibration-not-converged", $"{count} tones could not be found on this grid. Ask for fewer, or use a finer grid."));
        return null;
    }

    private static double Square(double x) => x * x;

    private static SparseSymmetricMatrix Mass(BodySystem body, int size, double density)
    {
        var (_, _, _, _, _, _, basis, _, active, nodeId, _, _, plan, _, _) = body.Parts;
        var cells = new double[active.Count][,];
        Parallel.For(0, active.Count, index =>
        {
            var local = new double[3 * basis.Count, 3 * basis.Count];
            foreach (var point in active[index].Plan.Points)
            {
                var shape = basis.Shape(point.Xi, point.Eta, point.Zeta);
                for (var a = 0; a < shape.Length; a++) for (var b = 0; b < shape.Length; b++)
                {
                    var value = density * point.Weight * shape[a] * shape[b];
                    for (var c = 0; c < 3; c++) local[3 * a + c, 3 * b + c] += value;
                }
            }
            cells[index] = local;
        });
        var mass = new SparseSymmetricMatrix(size);
        for (var index = 0; index < active.Count; index++)
            AddTransformedMatrix(mass, nodeId.CellKeys(active[index].Cell.Index).Select(key => nodeId[key]).ToArray(), cells[index], plan.NodeMappings);
        return mass;
    }

    /// <summary>Jacobi rotations. The columns of the second result are the vectors.</summary>
    private static (double[] Values, double[,] Vectors) SymmetricEigen(double[,] source)
    {
        var n = source.GetLength(0); var a = (double[,])source.Clone(); var v = new double[n, n];
        for (var i = 0; i < n; i++) v[i, i] = 1;
        for (var sweep = 0; sweep < 60; sweep++)
        {
            double off = 0, on = 0;
            for (var i = 0; i < n; i++) { on += a[i, i] * a[i, i]; for (var j = 0; j < i; j++) off += a[i, j] * a[i, j]; }
            if (off <= 1e-30 * on) break;
            for (var p = 0; p < n; p++) for (var q = p + 1; q < n; q++)
            {
                if (a[p, q] == 0) continue;
                var theta = (a[q, q] - a[p, p]) / (2 * a[p, q]);
                var t = (theta < 0 ? -1 : 1) / (double.Abs(theta) + double.Sqrt(theta * theta + 1));
                var c = 1 / double.Sqrt(t * t + 1); var s = t * c;
                for (var i = 0; i < n; i++) (a[i, p], a[i, q]) = (c * a[i, p] - s * a[i, q], s * a[i, p] + c * a[i, q]);
                for (var i = 0; i < n; i++) (a[p, i], a[q, i]) = (c * a[p, i] - s * a[q, i], s * a[p, i] + c * a[q, i]);
                for (var i = 0; i < n; i++) (v[i, p], v[i, q]) = (c * v[i, p] - s * v[i, q], s * v[i, p] + c * v[i, q]);
            }
        }
        return (Enumerable.Range(0, n).Select(i => a[i, i]).ToArray(), v);
    }

    /// <summary>One grid's modes. Shapes are scaled to unit modal mass, so a tap of one newton second moves mode n at its value there.</summary>
    internal sealed class VibrationSolve
    {
        private readonly BodySystem body;
        private readonly double[][] shapes;
        private readonly Dictionary<CellIndex, List<CellIndex>> cells;

        // The system type is private to the solver, so only the solver can make one.
        internal VibrationSolve(object body, double[] hertz, double[][] shapes, double mass, int unknowns)
        {
            this.body = (BodySystem)body; Hertz = hertz; this.shapes = shapes; MassKilograms = mass; Unknowns = unknowns;
            cells = this.body.Active.GroupBy(item => item.Cell.Index with { Piece = 0 }).ToDictionary(g => g.Key, g => g.Select(item => item.Cell.Index).ToList());
        }

        /// <summary>These modes alone, in this order.</summary>
        public VibrationSolve Only(IReadOnlyList<int> modes) => new(body, [.. modes.Select(i => Hertz[i])], [.. modes.Select(i => shapes[i])], MassKilograms, Unknowns);

        /// <summary>The largest motion of each mode at a node of the body.</summary>
        public double[] Reach()
        {
            var inside = body.Nodes.Where(n => body.Parts.Item4.Classify(n.Position) != ContinuumPointClassification.Outside).Select(n => 3 * n.Id).ToArray();
            return [.. shapes.Select(x => double.Sqrt(inside.Max(i => x[i] * x[i] + x[i + 1] * x[i + 1] + x[i + 2] * x[i + 2])))];
        }

        public double[] Hertz { get; }
        public double MassKilograms { get; }
        public int Unknowns { get; }
        public IEnumerable<Point3D> NodesInside => body.Nodes.Select(n => n.Position).Where(p => body.Parts.Item4.Classify(p) != ContinuumPointClassification.Outside);

        /// <summary>How each mode moves a point of the body, in metres.</summary>
        public Vector3D[] At(Point3D point)
        {
            var lattice = body.Parts.Item5; var min = lattice.Bounds.Min; var cell = lattice.CellSize;
            double[] at = [(point.X - min.X) / cell.X, (point.Y - min.Y) / cell.Y, (point.Z - min.Z) / cell.Z];
            int[] counts = [lattice.CountX, lattice.CountY, lattice.CountZ];
            var home = at.Select((v, axis) => Math.Clamp((int)double.Floor(v), 0, counts[axis] - 1)).ToArray();
            // A point on the skin can sit on the wall of an empty cell; the material is then next door.
            var best = (from dx in Near from dy in Near from dz in Near
                let index = new CellIndex(home[0] + dx, home[1] + dy, home[2] + dz)
                where cells.ContainsKey(index)
                let far = Outside(at[0], index.I) + Outside(at[1], index.J) + Outside(at[2], index.K)
                orderby far select index).FirstOrDefault(new CellIndex(-1, -1, -1));
            if (best.I < 0) return new Vector3D[shapes.Length];
            var pieces = cells[best];
            var chosen = pieces[0];
            if (pieces.Count > 1 && body.Parts.Item6.Pieces.GetValueOrDefault(body.Mesh.KeyOf(best)) is { } several) chosen = best with { Piece = several.At(point) };
            var shape = body.Parts.Item7.Shape(2 * (at[0] - best.I) - 1, 2 * (at[1] - best.J) - 1, 2 * (at[2] - best.K) - 1);
            var ids = body.NodeId.CellKeys(pieces.Contains(chosen) ? chosen : pieces[0]).Select(key => body.NodeId[key]).ToArray();
            return [.. shapes.Select(x =>
            {
                double ux = 0, uy = 0, uz = 0;
                for (var n = 0; n < ids.Length; n++) { ux += shape[n] * x[3 * ids[n]]; uy += shape[n] * x[3 * ids[n] + 1]; uz += shape[n] * x[3 * ids[n] + 2]; }
                return new Vector3D(ux, uy, uz);
            })];
            static double Outside(double v, int i) => Math.Max(0, Math.Max(i - v, v - i - 1));
        }
        private static readonly int[] Near = [0, -1, 1];
    }
}
