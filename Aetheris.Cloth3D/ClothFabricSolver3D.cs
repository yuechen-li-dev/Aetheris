using System.Numerics;

namespace Aetheris.Cloth3D;

public sealed record ClothFabricStep3D
{
    public float Seconds { get; init; } = 1f / 60;
    public int Substeps { get; init; } = 24;
    public Vector3 Gravity { get; init; } = new(0, 0, -9.81f);
    /// <summary>Share of velocity removed per second, as an exponential rate.</summary>
    public float Damping { get; init; } = 4;
    public IClothBodySurface3D? Body { get; init; }
    /// <summary>Metres kept between skin and cloth.</summary>
    public float Clearance { get; init; } = .003f;
    /// <summary>Farthest any point of the skin moved since the previous step, in metres. Zero for a still body.</summary>
    public float BodyTravel { get; init; }
    public bool SelfContact { get; init; } = true;
    /// <summary>Pairs of vertices still being drawn together, before their seam is closed for good.</summary>
    public IReadOnlyList<(int A, int B)> Seams { get; init; } = [];
    public float SeamCompliance { get; init; }
}

/// <summary>A tape sewn along an edge: it keeps its own length whatever the cloth beside it does.</summary>
public readonly record struct ClothStay3D(int A, int B, float RestLength, float Stiffness);

/// <summary>Small-step constraint solver for woven cloth over a body. Each frame takes many substeps with
/// one pass each; warp, weft and shear are solved per triangle, and layers cannot cross one another.</summary>
public sealed class ClothFabricSolver3D
{
    private const float MaximumSpeed = 6;
    private readonly ClothFabricMesh3D mesh;
    private readonly ClothFabric3D fabric;
    private readonly ClothStay3D[] stays;
    private readonly int[] tapeVertices;
    private readonly float[] tapePush;
    private readonly float[] inverseMass;
    private readonly Vector3[] x;
    private readonly Vector3[] previous;
    private readonly Vector3[] velocity;
    private readonly ClothSelfContact3D self;
    private readonly BodyPoint[] skin;
    private readonly Vector3[] pushes;

    private struct BodyPoint
    {
        public Vector3 At;
        public Vector3 Point;
        public Vector3 Normal;
        public Vector3 Motion;
        public float Distance;
        public bool Known;
    }

    public ClothFabricSolver3D(ClothFabricMesh3D mesh, ClothFabric3D fabric, IReadOnlyList<Vector3> positions,
        IEnumerable<int>? pins = null, IReadOnlyList<ClothStay3D>? stays = null,
        IReadOnlyList<int>? sewn = null)
    {
        fabric.Validate();
        if (positions.Count != mesh.VertexCount || positions.Any(p => !float.IsFinite(p.X + p.Y + p.Z)))
        {
            throw new ArgumentException("Cloth needs one finite position per vertex.");
        }
        this.mesh = mesh;
        this.fabric = fabric;
        this.stays = stays?.ToArray() ?? [];
        tapeVertices = this.stays.SelectMany(stay => new[] { stay.A, stay.B }).Distinct().Order().ToArray();
        tapePush = new float[tapeVertices.Length];
        x = positions.ToArray();
        previous = new Vector3[x.Length];
        velocity = new Vector3[x.Length];
        var mass = new float[x.Length];
        for (int t = 0; t < mesh.areas.Length; t++)
        {
            for (int corner = 0; corner < 3; corner++)
            {
                mass[mesh.triangles[3 * t + corner]] += fabric.ArealDensity * mesh.areas[t] / 3;
            }
        }
        inverseMass = mass.Select(m => m > 0 ? 1 / m : 0).ToArray();
        foreach (int pin in pins ?? [])
        {
            inverseMass[pin] = 0;
        }
        self = new(x.Length, mesh.triangles, mesh.edges, fabric.Thickness, mesh.meanEdge, sewn);
        skin = new BodyPoint[x.Length + mesh.edges.Length];
        pushes = new Vector3[skin.Length];
    }

    public IReadOnlyList<Vector3> Positions => x;
    public IReadOnlyList<Vector3> Velocities => velocity;
    public int BodyQueries { get; private set; }

    public void Rest() => Array.Clear(velocity);

    /// <summary>Vertices of cloth that already passes through itself, which contact must not hold in place.</summary>
    public void Release(IEnumerable<int> tangled) => self.Release(tangled);

    public void Restore(IReadOnlyList<Vector3> positions, IReadOnlyList<Vector3> velocities)
    {
        for (int i = 0; i < x.Length; i++)
        {
            x[i] = positions[i];
            velocity[i] = velocities[i];
        }
        Forget();
    }

    /// <summary>Drop what is remembered about the skin, after the body was replaced.</summary>
    public void Forget() => Array.Clear(skin);

    public void Step(ClothFabricStep3D step)
    {
        if (step.Substeps is < 1 or > 200 || !(step.Seconds > 0) || step.Seconds > .1f)
        {
            throw new ArgumentException("Cloth frames take 1 to 200 substeps over at most 0.1 s.");
        }
        float h = step.Seconds / step.Substeps;
        float inverse = 1 / (h * h);
        float keep = MathF.Exp(-step.Damping * h);
        Vector3 fall = step.Gravity * h;
        int sinceDetection = 4;
        for (int substep = 0; substep < step.Substeps; substep++)
        {
            if (step.SelfContact && sinceDetection >= 3)
            {
                self.Detect(x);
                sinceDetection = 0;
            }
            sinceDetection++;
            for (int i = 0; i < x.Length; i++)
            {
                previous[i] = x[i];
                if (inverseMass[i] == 0)
                {
                    velocity[i] = default;
                    continue;
                }
                Vector3 v = velocity[i] * keep + fall;
                float speed = v.Length();
                if (speed > MaximumSpeed)
                {
                    v *= MaximumSpeed / speed;
                }
                x[i] += v * h;
            }
            Membrane(inverse);
            Bending(inverse);
            foreach (var (a, b) in step.Seams)
            {
                float denominator = inverseMass[a] + inverseMass[b] + step.SeamCompliance * inverse;
                if (denominator > 0)
                {
                    Vector3 pull = (x[b] - x[a]) / denominator;
                    x[a] += pull * inverseMass[a];
                    x[b] -= pull * inverseMass[b];
                }
            }
            if (step.SelfContact)
            {
                self.Resolve(x, previous, inverseMass, fabric.Friction);
            }
            if (step.Body is not null)
            {
                Skin(step.Body, step.Clearance, substep == 0 ? step.BodyTravel : 0);
            }
            if (stays.Length > 0)
            {
                Tapes(inverse, step.Clearance, step.Body is not null);
            }
            if (step.SelfContact && self.Truncate(x) > x.Length / 50)
            {
                sinceDetection = 4;
            }
            for (int i = 0; i < x.Length; i++)
            {
                velocity[i] = (x[i] - previous[i]) / h;
            }
        }
    }

    private void Membrane(float inverse)
    {
        int[] index = mesh.triangles;
        for (int t = 0; t < mesh.areas.Length; t++)
        {
            int ia = index[3 * t], ib = index[3 * t + 1], ic = index[3 * t + 2];
            float wa = inverseMass[ia], wb = inverseMass[ib], wc = inverseMass[ic];
            if (wa + wb + wc == 0)
            {
                continue;
            }
            Vector3 g = mesh.warp[t], q = mesh.weft[t];
            Vector3 a = x[ia], b = x[ib], c = x[ic];
            float perArea = inverse / mesh.areas[t];
            Thread(g, fabric.WarpStiffness);
            Thread(q, fabric.WeftStiffness);
            Vector3 fu = a * g.X + b * g.Y + c * g.Z;
            Vector3 fv = a * q.X + b * q.Y + c * q.Z;
            Vector3 da = fv * g.X + fu * q.X;
            Vector3 db = fv * g.Y + fu * q.Y;
            Vector3 dc = fv * g.Z + fu * q.Z;
            float shear = -Vector3.Dot(fu, fv) / (wa * da.LengthSquared() + wb * db.LengthSquared()
                + wc * dc.LengthSquared() + perArea / fabric.ShearStiffness);
            x[ia] = a + da * (shear * wa);
            x[ib] = b + db * (shear * wb);
            x[ic] = c + dc * (shear * wc);

            void Thread(Vector3 gradient, float stiffness)
            {
                Vector3 along = a * gradient.X + b * gradient.Y + c * gradient.Z;
                float length = along.Length();
                if (length < 1e-9f)
                {
                    return;
                }
                float strain = length - 1;
                if (strain < 0)
                {
                    stiffness *= fabric.CompressionShare;
                }
                float scale = -strain / (length * (wa * gradient.X * gradient.X + wb * gradient.Y * gradient.Y
                    + wc * gradient.Z * gradient.Z + perArea / stiffness));
                a += along * (scale * wa * gradient.X);
                b += along * (scale * wb * gradient.Y);
                c += along * (scale * wc * gradient.Z);
            }
        }
    }

    private void Bending(float inverse)
    {
        foreach (var hinge in mesh.hinges)
        {
            Vector4 k = hinge.Weights;
            Vector3 bend = x[hinge.A] * k.X + x[hinge.B] * k.Y + x[hinge.C] * k.Z + x[hinge.D] * k.W;
            float wa = inverseMass[hinge.A], wb = inverseMass[hinge.B], wc = inverseMass[hinge.C], wd = inverseMass[hinge.D];
            Vector3 pull = bend / -(wa * k.X * k.X + wb * k.Y * k.Y + wc * k.Z * k.Z + wd * k.W * k.W
                + inverse * hinge.Area / (3 * fabric.BendStiffness));
            x[hinge.A] += pull * (wa * k.X);
            x[hinge.B] += pull * (wb * k.Y);
            x[hinge.C] += pull * (wc * k.Z);
            x[hinge.D] += pull * (wd * k.W);
        }
    }

    /// <summary>A closed tape under tension only holds if the whole loop feels the pull, which one local pass
    /// cannot do. Tapes are short, so they are solved to rest against the skin in every substep.</summary>
    private void Tapes(float inverse, float clearance, bool onSkin)
    {
        Array.Clear(tapePush);
        for (int sweep = 0; sweep < 60; sweep++)
        {
            float worst = 0;
            for (int s = 0; s < stays.Length; s++)
            {
                var stay = stays[(sweep & 1) == 0 ? s : stays.Length - 1 - s];
                Vector3 along = x[stay.B] - x[stay.A];
                float length = along.Length();
                float denominator = inverseMass[stay.A] + inverseMass[stay.B] + stay.RestLength / stay.Stiffness * inverse;
                if (length > stay.RestLength && denominator > 0)
                {
                    worst = MathF.Max(worst, length / stay.RestLength - 1);
                    along *= (length - stay.RestLength) / (length * denominator);
                    x[stay.A] += along * inverseMass[stay.A];
                    x[stay.B] -= along * inverseMass[stay.B];
                }
            }
            for (int i = 0; onSkin && i < tapeVertices.Length; i++)
            {
                int vertex = tapeVertices[i];
                ref var known = ref skin[vertex];
                float push = clearance - Vector3.Dot(x[vertex] - known.Point, known.Normal);
                if (known.Known && push > 0 && known.Distance < 4 * clearance && inverseMass[vertex] > 0)
                {
                    x[vertex] += known.Normal * push;
                    tapePush[i] += push;
                }
            }
            if (worst < .002f)
            {
                break;
            }
        }
        for (int i = 0; onSkin && i < tapeVertices.Length; i++)
        {
            int vertex = tapeVertices[i];
            Vector3 normal = skin[vertex].Normal;
            Vector3 motion = x[vertex] - previous[vertex];
            Vector3 slide = motion - normal * Vector3.Dot(motion, normal);
            float slip = slide.Length();
            if (tapePush[i] > 0 && slip > 1e-12f)
            {
                x[vertex] -= slide * MathF.Min(1, fabric.Friction * tapePush[i] / slip);
            }
        }
    }

    /// <summary>Contact at every vertex and every edge midpoint. The nearest skin is looked up again only
    /// after the cloth moved far enough for the last answer to be wrong.</summary>
    private void Skin(IClothBodySurface3D body, float clearance, float bodyTravel)
    {
        int count = x.Length;
        int queries = 0;
        Pass(0, count);
        for (int i = 0; i < count; i++)
        {
            x[i] += pushes[i];
        }
        Pass(count, skin.Length);
        for (int e = count; e < skin.Length; e++)
        {
            Vector3 push = pushes[e];
            if (push == default)
            {
                continue;
            }
            var (a, b) = mesh.edges[e - count];
            if (inverseMass[a] > 0)
            {
                x[a] += push;
            }
            if (inverseMass[b] > 0)
            {
                x[b] += push;
            }
        }
        BodyQueries += queries;

        void Pass(int from, int to)
        {
            Parallel.For(0, 16, chunk =>
            {
                int asked = 0;
                for (int i = from + (int)((long)chunk * (to - from) / 16); i < from + (int)((long)(chunk + 1) * (to - from) / 16); i++)
                {
                    pushes[i] = default;
                    Vector3 at, before;
                    if (i < count)
                    {
                        if (inverseMass[i] == 0)
                        {
                            continue;
                        }
                        at = x[i];
                        before = previous[i];
                    }
                    else
                    {
                        var (a, b) = mesh.edges[i - count];
                        at = (x[a] + x[b]) * .5f;
                        before = (previous[a] + previous[b]) * .5f;
                    }
                    ref var known = ref skin[i];
                    known.Distance -= bodyTravel;
                    float travel = known.Known ? Vector3.Distance(at, known.At) : float.PositiveInfinity;
                    if (known.Distance - travel > clearance)
                    {
                        continue;
                    }
                    if (bodyTravel > 0 || travel > .0008f)
                    {
                        var sample = body.Query(at);
                        asked++;
                        known = new() { At = at, Point = sample.Point, Normal = sample.Normal, Distance = sample.SignedDistance, Motion = sample.Motion, Known = true };
                    }
                    float distance = Vector3.Dot(at - known.Point, known.Normal);
                    if (distance >= clearance)
                    {
                        continue;
                    }
                    float push = clearance - distance;
                    Vector3 correction = known.Normal * push;
                    Vector3 motion = at + correction - before;
                    if (bodyTravel > 0)
                    {
                        motion -= known.Motion; // Friction works against the skin, which has just moved itself.
                    }
                    Vector3 slide = motion - known.Normal * Vector3.Dot(motion, known.Normal);
                    float slip = slide.Length();
                    float held = slip < 1e-12f ? 0 : MathF.Min(1, fabric.Friction * push / slip);
                    pushes[i] = correction - slide * held;
                }
                Interlocked.Add(ref queries, asked);
            });
        }
    }
}
