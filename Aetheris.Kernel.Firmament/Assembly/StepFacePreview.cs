using System.Runtime.InteropServices;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Interchange;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>Single-use display job. The importing worker owns the body, its edges
/// and all publication. Peers get read-only geometry and return raw patches.</summary>
public sealed class StepFacePreview(string id, BrepBody body)
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(15);
    private const int Snapshot = 0x31504653, Patches = 0x31504650;
    private readonly Guid key = Guid.NewGuid();
    public string Token => key.ToString("N");
    private FaceId[][] groups = [];
    private DisplayTessellationResult?[] results = [];

    // Stripe by stable face order. Each peer needs both sides of shared edges:
    // the cylinder trim classifier consults the neighbouring face.
    private static FaceId[][] Partition(BrepBody source, int count)
    {
        var faces = source.Topology.Faces.Select(f => f.Id).OrderBy(f => f.Value).ToArray();
        if (count is < 2 or > 4 || count > faces.Length) throw new InvalidDataException("Invalid STEP face partition.");
        return Enumerable.Range(0, count).Select(i => faces.Where((_, n) => n % count == i).ToArray()).ToArray();
    }

    public byte[] Start(int count)
    {
        if (groups.Length != 0) throw new InvalidOperationException("STEP face job already started.");
        groups = Partition(body, count);
        results = new DisplayTessellationResult?[count];
        var columns = BrepColumnCodec.EncodeGeometry(body);
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write(Snapshot);
        w.Write(key.ToByteArray());
        w.Write(count);
        foreach (var name in columns.Names)
        {
            w.Write(name);
            w.Write((byte)columns.TypeOf(name));
            if (columns.TryGetInts(name, out var ints)) WriteArray(w, ints);
            else if (columns.TryGetDoubles(name, out var doubles)) WriteArray(w, doubles);
            else
            {
                var strings = columns.Strings(name);
                w.Write(strings.Length);
                foreach (var text in strings) w.Write(text);
            }
        }
        return stream.ToArray();
    }

    private static DisplayTessellationResult Compute(BrepBody source, FaceId[] faces) =>
        BrepDisplayTessellator.ComputeFaceBatch(source, AssemblyDisplayMeshExporter.BoundedOptions, faces, Budget);

    public void ComputeLocal() => results[0] = Compute(body, groups[0]);

    public static byte[] RunPeer(byte[] snapshot, int index)
    {
        using var r = new BinaryReader(new MemoryStream(snapshot, false));
        Require(r.ReadInt32() == Snapshot);
        var token = r.ReadBytes(16);
        int count = r.ReadInt32();
        Require(index > 0 && index < count && count <= 4);
        var columns = new BrepColumns();
        while (r.BaseStream.Position < r.BaseStream.Length)
        {
            var name = r.ReadString();
            switch ((ColumnType)r.ReadByte())
            {
                case ColumnType.Int: columns.Set(name, ReadArray<int>(r)); break;
                case ColumnType.Double: columns.Set(name, ReadArray<double>(r)); break;
                case ColumnType.String:
                    var strings = new string[Length(r, 1)];
                    for (int i = 0; i < strings.Length; i++) strings[i] = r.ReadString();
                    columns.Set(name, strings);
                    break;
                default: throw new InvalidDataException("Unknown STEP face column.");
            }
        }
        var copy = BrepColumnCodec.Decode(columns);
        var faces = Partition(copy, count)[index];
        var mesh = Compute(copy, faces);
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write(Patches);
        w.Write(token);
        w.Write(index);
        var patches = mesh.FacePatches.ToDictionary(p => p.FaceId);
        var diagnostics = mesh.FaceDiagnostics!.ToLookup(d => d.FaceId);
        foreach (var face in faces)
        {
            w.Write(face.Value);
            w.Write(patches.TryGetValue(face, out var patch));
            if (patch is not null)
            {
                WriteArray(w, patch.Positions.ToArray());
                WriteArray(w, patch.Normals.ToArray());
                WriteArray(w, patch.TriangleIndices.ToArray());
            }
            foreach (var d in diagnostics[face])
            {
                w.Write(true);
                w.Write(d.SurfaceKind ?? "");
                w.Write(d.Phase);
                w.Write(d.Code);
                w.Write(d.Message);
            }
            w.Write(false);
        }
        return stream.ToArray();
    }

    public void Accept(int index, byte[] response)
    {
        using var r = new BinaryReader(new MemoryStream(response, false));
        Require(index > 0 && index < groups.Length && results[index] is null);
        Require(r.ReadInt32() == Patches && r.ReadBytes(16).SequenceEqual(key.ToByteArray()) && r.ReadInt32() == index);
        var patches = new List<DisplayFaceMeshPatch>();
        var diagnostics = new List<DisplayFaceMaterializationDiagnostic>();
        foreach (var face in groups[index])
        {
            Require(r.ReadInt32() == face.Value);
            if (r.ReadBoolean())
            {
                var positions = ReadArray<Point3D>(r);
                var normals = ReadArray<Vector3D>(r);
                var indices = ReadArray<int>(r);
                Require(positions.Length == normals.Length && indices.Length % 3 == 0 &&
                    indices.All(i => (uint)i < positions.Length));
                patches.Add(new(face, positions, normals, indices));
            }
            while (r.ReadBoolean())
            {
                var kind = r.ReadString();
                diagnostics.Add(new(face, kind.Length == 0 ? null : kind, r.ReadString(), r.ReadString(), r.ReadString()));
            }
            Require(patches.LastOrDefault()?.FaceId == face || diagnostics.LastOrDefault()?.FaceId == face);
        }
        Require(r.BaseStream.Position == response.Length);
        results[index] = new(patches, [], diagnostics);
    }

    public AssemblyDisplayMeshDefinition Finish()
    {
        Require(results.Length > 0 && results.All(r => r is not null));
        var patches = results.SelectMany(r => r!.FacePatches).OrderBy(p => p.FaceId.Value).ToArray();
        var diagnostics = results.SelectMany(r => r!.FaceDiagnostics!).OrderBy(d => d.FaceId?.Value).ToArray();
        var mesh = BrepDisplayTessellator.FinishPartial(body, AssemblyDisplayMeshExporter.BoundedOptions, patches, diagnostics);
        return AssemblyDisplayMeshExporter.PackPartialStepPreview(id, body, mesh);
    }

    public AssemblyDisplayMeshDefinition Serial() => AssemblyDisplayMeshExporter.PreparePartialStepPreview(id, body, Budget);

    // In-process WASM worker protocol, never an interchange file. Both ends
    // run the same build. Copy numeric columns directly without JSON rounding.
    private static void WriteArray<T>(BinaryWriter writer, T[] values) where T : unmanaged
    {
        writer.Write(values.Length);
        writer.Write(MemoryMarshal.AsBytes(values.AsSpan()));
    }

    private static T[] ReadArray<T>(BinaryReader r) where T : unmanaged
    {
        var values = new T[Length(r, System.Runtime.CompilerServices.Unsafe.SizeOf<T>())];
        r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(values.AsSpan()));
        return values;
    }

    private static int Length(BinaryReader r, int width)
    {
        var count = r.ReadInt32();
        Require(count >= 0 && count <= (r.BaseStream.Length - r.BaseStream.Position) / width);
        return count;
    }

    private static void Require(bool valid)
    {
        if (!valid) throw new InvalidDataException("Invalid, stale or incomplete STEP face batch.");
    }
}
