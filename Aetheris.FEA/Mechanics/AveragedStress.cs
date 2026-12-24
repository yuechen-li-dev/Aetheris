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
        RecoveredStressPeak? Peak(IContinuumRegion region, IReadOnlyList<(ContinuumCell Cell, MechanicsQuadraturePlan Plan)> active, RefinementCache? cache = null);
        IReadOnlyList<LeafErrorEvidence> Indicators(IReadOnlyList<(ContinuumCell Cell, MechanicsQuadraturePlan Plan)> active, NodeTable nodeId, double[] solution, double[,] d, ElementStrains strains, double young, double poisson);
    }

    /// <summary>
    /// The stress of quadratic cells, whose own field already varies through a cell. Each cell's stress is read directly.
    /// At a node the cells around it differ slightly; the mean of them, carried by the shape functions, is a continuous
    /// field. How far a cell's own stress is from it measures the error there.
    /// </summary>
    private sealed class AveragedStress : IRecoveredStress
    {
        private const double MinimumSampleFraction = .2;
        private const int SurfaceSubdivisions = 4;
        private readonly LeafMesh mesh;
        private readonly Dictionary<CellIndex, (BoundingBox3D Bounds, double[] Local, double Fraction)> cells;
        private readonly Dictionary<CellIndex, double[][]> nodal = [];
        private readonly Dictionary<CellIndex, double> leafPeaks = [];
        private readonly ElementStrains strains;

        public AveragedStress(IReadOnlyList<(ContinuumCell Cell, MechanicsQuadraturePlan Plan)> active, NodeTable nodeId, double[] solution, ElementStrains strains)
        {
            mesh = nodeId.Mesh;
            this.strains = strains;
            cells = active.ToDictionary(item => item.Cell.Index, item => (item.Cell.Bounds,
                Local(nodeId.CellKeys(item.Cell.Index).Select(key => nodeId[key]).ToArray(), solution), item.Plan.IntegratedVolume / CellVolume(item.Cell.Bounds)));
            var keys = nodeId.Keys.ToArray();
            var means = new double[keys.Length][];
            Parallel.For(0, keys.Length, n =>
            {
                var position = NodePosition(mesh.NodeLattice, keys[n]);
                var around = mesh.CellsAround(keys[n]).Select(mesh.LeafOver).OfType<CellIndex>().Distinct().Where(cells.ContainsKey).ToArray();
                // A sliver says little about the stress beside it.
                var filled = around.Where(cell => cells[cell].Fraction >= MinimumSampleFraction).ToArray();
                var mean = new double[6];
                double total = 0;
                foreach (var cell in filled.Length > 0 ? filled : around)
                {
                    var stress = Raw(cell, position);
                    var weight = cells[cell].Fraction;
                    total += weight;
                    for (int q = 0; q < 6; q++) mean[q] += weight * stress[q];
                }
                for (int q = 0; q < 6; q++) mean[q] /= total;
                means[n] = mean;
            });
            var byKey = new Dictionary<(int, int, int), double[]>(keys.Length);
            for (int n = 0; n < keys.Length; n++) byKey[keys[n]] = means[n];
            foreach (var cell in cells.Keys) nodal[cell] = mesh.Keys(cell).Select(key => byKey[key]).ToArray();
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
                return Tensor(Mean(cell.Index, point));
            }
            return null;
        }

        public RecoveredStressPeak? Peak(IContinuumRegion region, IReadOnlyList<(ContinuumCell Cell, MechanicsQuadraturePlan Plan)> active, RefinementCache? cache = null)
        {
            var found = new (RecoveredStressPeak? Best, double Leaf)[active.Count];
            Parallel.For(0, active.Count, n =>
            {
                var cell = active[n].Cell;
                RecoveredStressPeak? best = null;
                void Offer(Point3D position, double[] stress)
                {
                    var tensor = Tensor(stress);
                    var value = tensor.VonMises();
                    if (best is null || value > best.VonMisesPascal) best = new(position, tensor, value);
                }
                int node = 0;
                foreach (var key in mesh.Keys(cell.Index))
                {
                    var position = NodePosition(mesh.NodeLattice, key);
                    if (cell.Classification == CellClassification.Inside || region.Classify(position) != ContinuumPointClassification.Outside) Offer(position, nodal[cell.Index][node]);
                    node++;
                }
                if (cell.Classification != CellClassification.Inside)
                {
                    foreach (var point in active[n].Plan.MaterialPoints) Offer(point.Position, Mean(cell.Index, point.Position));
                    var surface = cache is null ? PatchRecovery.SurfacePoints(region, cell.Bounds, SurfaceSubdivisions)
                        : cache.SurfacePoints.GetOrAdd(mesh.KeyOf(cell.Index), _ => PatchRecovery.SurfacePoints(region, cell.Bounds, SurfaceSubdivisions));
                    foreach (var (xi, eta, zeta) in surface) { var position = ToPhysical(cell.Bounds, xi, eta, zeta); Offer(position, Mean(cell.Index, position)); }
                }
                found[n] = (best, best?.VonMisesPascal ?? 0);
            });
            RecoveredStressPeak? peak = null;
            for (int n = 0; n < found.Length; n++)
            {
                leafPeaks[active[n].Cell.Index] = found[n].Leaf;
                if (found[n].Best is { } best && (peak is null || best.VonMisesPascal > peak.VonMisesPascal)) peak = best;
            }
            return peak;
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
                result[n] = new(cell.Index, cell.Bounds, mesh.LevelOf(cell.Index), Math.Sqrt(error), Math.Sqrt(energy), leafPeaks.GetValueOrDefault(cell.Index));
            });
            return result;
        }
    }
}
