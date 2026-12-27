using Aetheris.Continuum.Cir;
using Aetheris.Continuum.Lattice;
using Aetheris.FEA.Analysis;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

public static partial class LinearElasticSolver
{
    /// <summary>A stress field read from a solution, for reporting and for deciding where to refine.</summary>
    private interface IRecoveredStress
    {
        SymmetricTensor? At(Point3D point, IReadOnlyList<(ContinuumCell Cell, MechanicsQuadraturePlan Plan)> active);
        /// <summary>The largest stress anywhere, and the largest clear of the supports.</summary>
        (RecoveredStressPeak? Any, RecoveredStressPeak? Clear) Peak(IContinuumRegion region, IReadOnlyList<(ContinuumCell Cell, MechanicsQuadraturePlan Plan)> active, RefinementCache cache, SupportZone supports);
        IReadOnlyList<LeafErrorEvidence> Indicators(IReadOnlyList<(ContinuumCell Cell, MechanicsQuadraturePlan Plan)> active, NodeTable nodeId, double[] solution, double[,] d, ElementStrains strains, double young, double poisson);
    }

    /// <summary>
    /// The stress of quadratic cells, whose own field already varies through a cell. Each cell's stress is read directly.
    /// At a node inside the material the cells around it differ slightly, and their mean is used. A node of a cut cell can
    /// lie outside the material, and a cell with little material in it is a poor witness, so there a quadratic is fitted
    /// to the stress at the material points of the cells around it. The shape functions carry the node values through each
    /// cell. How far a cell's own stress is from this continuous field measures the error there.
    /// </summary>
    private sealed class AveragedStress : IRecoveredStress
    {
        private const int SurfaceSubdivisions = 4;
        /// <summary>Material around a node, in cells, below which its fit also takes the next cells out.</summary>
        private const double EnoughMaterial = 2;
        private const int Terms = 10;
        private readonly LeafMesh mesh;
        private readonly Dictionary<CellIndex, (BoundingBox3D Bounds, double[] Local, double Fraction)> cells;
        private readonly Dictionary<CellIndex, (Point3D Position, double Weight, double[] Stress)[]> samples = [];
        private readonly Dictionary<CellIndex, double[][]> nodal = [];
        private readonly Dictionary<CellIndex, double> leafPeaks = [];
        private readonly ElementStrains strains;

        public AveragedStress(IReadOnlyList<(ContinuumCell Cell, MechanicsQuadraturePlan Plan)> active, NodeTable nodeId, double[] solution, ElementStrains strains)
        {
            mesh = nodeId.Mesh;
            this.strains = strains;
            cells = active.ToDictionary(item => item.Cell.Index, item => (item.Cell.Bounds,
                Local(nodeId.CellKeys(item.Cell.Index).Select(key => nodeId[key]).ToArray(), solution), item.Plan.IntegratedVolume / CellVolume(item.Cell.Bounds)));
            var cut = active.Where(item => item.Cell.Classification == CellClassification.Cut).Select(item => item.Cell.Index).ToHashSet();
            var keys = nodeId.Keys.ToArray();
            var around = new CellIndex[keys.Length][];
            var fitted = new bool[keys.Length];
            Parallel.For(0, keys.Length, n =>
            {
                var touching = mesh.Around(keys[n]).Where(cells.ContainsKey).ToArray();
                fitted[n] = touching.Any(cut.Contains);
                around[n] = !fitted[n] || touching.Sum(cell => cells[cell].Fraction) >= EnoughMaterial ? touching
                    : touching.SelectMany(cell => mesh.Keys(cell)).Distinct().SelectMany(mesh.Around).Distinct().Where(cells.ContainsKey).ToArray();
            });
            var needed = keys.Select((_, n) => n).Where(n => fitted[n]).SelectMany(n => around[n]).ToHashSet();
            var sampled = active.Where(item => needed.Contains(item.Cell.Index)).ToArray();
            var read = new (Point3D, double, double[])[sampled.Length][];
            Parallel.For(0, sampled.Length, i => read[i] = Samples(sampled[i].Cell, sampled[i].Plan));
            for (int i = 0; i < sampled.Length; i++) samples[sampled[i].Cell.Index] = read[i];
            var means = new double[keys.Length][];
            Parallel.For(0, keys.Length, n =>
            {
                var position = NodePosition(mesh.NodeLattice, keys[n]);
                if (fitted[n]) { means[n] = Fit(around[n], position); return; }
                var mean = new double[6];
                foreach (var cell in around[n])
                {
                    var stress = Raw(cell, position);
                    for (int q = 0; q < 6; q++) mean[q] += stress[q] / around[n].Length;
                }
                means[n] = mean;
            });
            var byKey = new Dictionary<NodeKey, double[]>(keys.Length);
            for (int n = 0; n < keys.Length; n++) byKey[keys[n]] = means[n];
            foreach (var cell in cells.Keys) nodal[cell] = mesh.Keys(cell).Select(key => byKey[key]).ToArray();
        }

        // A full cell is read at its eight best points; a cut one wherever it has material.
        private (Point3D, double, double[])[] Samples(ContinuumCell cell, MechanicsQuadraturePlan plan)
        {
            if (cell.Classification != CellClassification.Inside) return plan.MaterialPoints.Select(p => (p.Position, p.Weight, Raw(cell.Index, p.Position))).ToArray();
            double g = 1 / Math.Sqrt(3), weight = CellVolume(cell.Bounds) / 8;
            return NaturalSigns.Select(s => ToPhysical(cell.Bounds, s.Xi * g, s.Eta * g, s.Zeta * g)).Select(p => (p, weight, Raw(cell.Index, p))).ToArray();
        }

        // The value at a point of the quadratic that best fits the samples round it, near ones counting more.
        private double[] Fit(CellIndex[] patch, Point3D at)
        {
            double scale = 0, total = 0;
            foreach (var cell in patch) scale = Math.Max(scale, (cells[cell].Bounds.Max - cells[cell].Bounds.Min).Length);
            Span<double> a = stackalloc double[Terms * Terms], b = stackalloc double[Terms * 6], f = stackalloc double[Terms], y = stackalloc double[Terms];
            a.Clear(); b.Clear();
            foreach (var cell in patch)
                foreach (var (position, weight, stress) in samples[cell])
                {
                    var r = (position - at) * (1 / scale);
                    f[0] = 1; f[1] = r.X; f[2] = r.Y; f[3] = r.Z;
                    f[4] = r.X * r.X; f[5] = r.Y * r.Y; f[6] = r.Z * r.Z; f[7] = r.X * r.Y; f[8] = r.Y * r.Z; f[9] = r.X * r.Z;
                    double w = weight * Math.Exp(-2 * r.LengthSquared);
                    total += w;
                    for (int i = 0; i < Terms; i++)
                    {
                        double wf = w * f[i];
                        for (int j = 0; j <= i; j++) a[i * Terms + j] += wf * f[j];
                        for (int q = 0; q < 6; q++) b[i * 6 + q] += wf * stress[q];
                    }
                }
            // Samples in one layer say nothing across it; this keeps the fit flat there.
            for (int i = 1; i < Terms; i++) a[i * Terms + i] += total * 1e-6;
            for (int i = 0; i < Terms; i++)
                for (int j = 0; j <= i; j++)
                {
                    double s = a[i * Terms + j];
                    for (int k = 0; k < j; k++) s -= a[i * Terms + k] * a[j * Terms + k];
                    a[i * Terms + j] = i == j ? Math.Sqrt(Math.Max(s, 1e-300)) : s / a[j * Terms + j];
                }
            var result = new double[6];
            for (int q = 0; q < 6; q++)
            {
                for (int i = 0; i < Terms; i++) { double s = b[i * 6 + q]; for (int k = 0; k < i; k++) s -= a[i * Terms + k] * y[k]; y[i] = s / a[i * Terms + i]; }
                for (int i = Terms - 1; i >= 0; i--) { double s = y[i]; for (int k = i + 1; k < Terms; k++) s -= a[k * Terms + i] * y[k]; y[i] = s / a[i * Terms + i]; }
                result[q] = y[0];
            }
            return result;
        }

        private double[] Raw(CellIndex cell, Point3D point)
        {
            var (bounds, local, _) = cells[cell];
            var (x, y, z) = Natural(bounds, point);
            var strain = strains.Strain(cell, bounds, x, y, z, local);
            var stress = new double[6];
            for (int i = 0; i < 6; i++) for (int j = 0; j < 6; j++) stress[i] += strains.Constitutive[i, j] * strain[j];
            return stress;
        }

        private double[] Mean(CellIndex cell, Point3D point)
        {
            var (x, y, z) = Natural(cells[cell].Bounds, point);
            var shape = mesh.Basis.Shape(x, y, z);
            var values = nodal[cell];
            var stress = new double[6];
            for (int n = 0; n < shape.Length; n++) for (int q = 0; q < 6; q++) stress[q] += shape[n] * values[n][q];
            return stress;
        }

        private static SymmetricTensor Tensor(double[] s) => new(s[0], s[1], s[2], s[3], s[4], s[5]);

        public SymmetricTensor? At(Point3D point, IReadOnlyList<(ContinuumCell Cell, MechanicsQuadraturePlan Plan)> active)
        {
            const double tolerance = 1e-12;
            foreach (var (cell, _) in active)
            {
                var b = cell.Bounds;
                if (point.X < b.Min.X - tolerance || point.X > b.Max.X + tolerance || point.Y < b.Min.Y - tolerance || point.Y > b.Max.Y + tolerance || point.Z < b.Min.Z - tolerance || point.Z > b.Max.Z + tolerance) continue;
                if (!mesh.IsAt(cell.Index, point)) continue;
                return Tensor(Mean(cell.Index, point));
            }
            return null;
        }

        public (RecoveredStressPeak? Any, RecoveredStressPeak? Clear) Peak(IContinuumRegion region, IReadOnlyList<(ContinuumCell Cell, MechanicsQuadraturePlan Plan)> active, RefinementCache cache, SupportZone supports)
        {
            var found = new (RecoveredStressPeak? Best, RecoveredStressPeak? Clear)[active.Count];
            Parallel.For(0, active.Count, n =>
            {
                var cell = active[n].Cell;
                RecoveredStressPeak? best = null, clear = null;
                bool near = supports.Reaches(cell.Bounds);
                var material = mesh.Material(region, cell.Index);
                void Offer(Point3D position, double[] stress)
                {
                    var tensor = Tensor(stress);
                    var value = tensor.VonMises();
                    if (best is null || value > best.VonMisesPascal) best = new(position, tensor, value);
                    if ((clear is null || value > clear.VonMisesPascal) && !(near && supports.Holds(position))) clear = new(position, tensor, value);
                }
                int node = 0;
                foreach (var key in mesh.Keys(cell.Index))
                {
                    var position = NodePosition(mesh.NodeLattice, key);
                    if (cell.Classification == CellClassification.Inside || material.Classify(position) != ContinuumPointClassification.Outside) Offer(position, nodal[cell.Index][node]);
                    node++;
                }
                if (cell.Classification != CellClassification.Inside)
                {
                    foreach (var point in active[n].Plan.MaterialPoints) Offer(point.Position, Mean(cell.Index, point.Position));
                    var surface = cache.SurfacePoints.GetOrAdd(mesh.KeyOf(cell.Index), _ => PatchRecovery.SurfacePoints(material, cell.Bounds, SurfaceSubdivisions));
                    foreach (var (xi, eta, zeta) in surface) { var position = ToPhysical(cell.Bounds, xi, eta, zeta); Offer(position, Mean(cell.Index, position)); }
                }
                found[n] = (best, clear);
            });
            RecoveredStressPeak? peak = null, away = null;
            for (int n = 0; n < found.Length; n++)
            {
                leafPeaks[active[n].Cell.Index] = found[n].Best?.VonMisesPascal ?? 0;
                if (found[n].Best is { } best && (peak is null || best.VonMisesPascal > peak.VonMisesPascal)) peak = best;
                if (found[n].Clear is { } clear && (away is null || clear.VonMisesPascal > away.VonMisesPascal)) away = clear;
            }
            return (peak, away);
        }

        public IReadOnlyList<LeafErrorEvidence> Indicators(IReadOnlyList<(ContinuumCell Cell, MechanicsQuadraturePlan Plan)> active, NodeTable nodeId, double[] solution, double[,] d, ElementStrains strains, double young, double poisson)
        {
            var result = new LeafErrorEvidence[active.Count];
            double shearModulus = young / (2 * (1 + poisson));
            double Density(double[] s) => (s[0] * s[0] + s[1] * s[1] + s[2] * s[2] - 2 * poisson * (s[0] * s[1] + s[1] * s[2] + s[0] * s[2])) / young
                + (s[3] * s[3] + s[4] * s[4] + s[5] * s[5]) / shearModulus;
            Parallel.For(0, active.Count, n =>
            {
                var (cell, plan) = active[n];
                double error = 0, energy = 0;
                foreach (var point in plan.MaterialPoints)
                {
                    var raw = Raw(cell.Index, point.Position);
                    energy += Density(raw) * point.Weight;
                    var difference = Mean(cell.Index, point.Position);
                    for (int q = 0; q < 6; q++) difference[q] -= raw[q];
                    error += Density(difference) * point.Weight;
                }
                result[n] = new(cell.Index, cell.Bounds, mesh.LevelOf(cell.Index), Math.Sqrt(error), Math.Sqrt(energy), leafPeaks.GetValueOrDefault(cell.Index))
                    { StressErrorPascal = Math.Sqrt(young * error / plan.IntegratedVolume), Volume = plan.IntegratedVolume };
            });
            return result;
        }
    }
}
