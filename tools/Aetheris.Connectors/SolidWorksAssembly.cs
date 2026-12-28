using System.Text.Json;
using Aetheris.Interop;

namespace Aetheris.Connectors;

internal static partial class SolidWorks
{
    // SW MathTransform uses a row rotation, translation in metres, then scale.
    static double[] ToSw(double[] m) => [m[0],m[1],m[2],m[4],m[5],m[6],m[8],m[9],m[10],
        m[12]/1000,m[13]/1000,m[14]/1000,1,0,0,0];

    static double[] FromSw(double[] m)
    {
        if (m.Length != 16 || Math.Abs(m[12]-1) > 1e-9) throw new InvalidDataException("Scaled component.");
        return [m[0],m[1],m[2],0,m[3],m[4],m[5],0,m[6],m[7],m[8],0,
            m[9]*1000,m[10]*1000,m[11]*1000,1];
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static void TranslateAssembly(string dir)
    {
        var job = AssemblyRequest.Read(dir);
        if (job.Provider != "solidworks") throw new InvalidDataException("Expected a SOLIDWORKS assembly request.");
        var receipt = Path.Combine(dir, "solidworks.json");
        var defs = job.Definitions;
        var files = defs.Select(d => Path.Combine(dir,d.FileName)).ToArray();
        if (File.Exists(receipt) || files.Any(File.Exists)) throw new IOException("Choose a fresh assembly job.");
        var app = Attach();
        var previous = app.Documents();
        if (previous.Any(d => defs.Any(c => Path.GetFileNameWithoutExtension(app.Title(d)).Equals(c.Name,StringComparison.OrdinalIgnoreCase))))
            throw new InvalidOperationException("A component name is already open. Close the previous assembly first.");
        string template = (string)app.Call("GetUserPreferenceStringValue", 9); // swDefaultTemplateAssembly
        if (!File.Exists(template)) throw new IOException("Set a local default SOLIDWORKS assembly template before translating.");
        var hashes = new string[files.Length];
        for (int i = 0; i < defs.Length; ++i)
        {
            var d = defs[i];
            Console.Error.WriteLine($"Creating {d.FileName}");
            if (d.Sha256 != null)
                WithPart(app, Path.Combine(dir, d.Name + ".step"), doc =>
                {
                    doc.Measure();
                    if (job.Joints != null) doc.AddJointFrames(job, i);
                    if (doc.Save(files[i]) != 0) throw new IOException($"Save warning on {d.Name}.");
                });
            else
                WithAssembly(null, model =>
                {
                    var paths = d.Children.Select(c => files[c.Definition]).ToArray();
                    var transforms = d.Children.SelectMany(c => ToSw(c.Local)).ToArray();
                    if (app.Invoke("IAssemblyDoc", model, "AddComponents3", paths, transforms,
                        paths.Select(_ => "").ToArray()) is not Array added || added.Length != paths.Length)
                        throw new InvalidDataException($"Could not insert all components in {d.Name}.");
                    if (job.Joints != null) Constrain(app, model, d.Children, added.Cast<object>().ToArray(), job.Joints);
                    app.Invoke("IModelDoc2", model, "ViewZoomtofit2");
                    if (Part.SaveCopy(app, model, files[i]) != 0) throw new IOException($"Save warning on {d.Name}.");
                });
            hashes[i] = ExchangeFiles.Digest(files[i]);
        }

        var seen = new Dictionary<int,object>();
        var observed = new ObservedComponent[defs.Length];
        JointEvidence[]? evidence = null;
        WithAssembly(files[^1], root =>
        {
            Read(root, defs.Length - 1);
            if (job.Joints != null) evidence = Drive(app, root, defs[^1].Children, job.Joints);
        });
        if (seen.Count != defs.Length || !files.Select(ExchangeFiles.Digest).SequenceEqual(hashes))
            throw new InvalidDataException("Missing or changed native assembly references.");
        var report = new AssemblyReceipt(job.Schema, ExchangeFiles.Digest(Path.Combine(dir,"request.json")),
            (string)app.Call("RevisionNumber"), hashes[^1], observed, evidence);
        using var output = File.Open(receipt, FileMode.CreateNew);
        JsonSerializer.Serialize(output, report, ExchangeFiles.Json);

        void Read(object model, int id)
        {
            if (!seen.TryAdd(id,model))
            {
                if (!ReferenceEquals(model, seen[id])) throw new InvalidDataException("Component reference was duplicated.");
                return;
            }
            var d = defs[id];
            if (d.Sha256 != null)
            {
                observed[id] = new(d.Name, hashes[id], Part.MeasureBody(app,model), []);
                return;
            }
            var usage = new List<Usage>();
            foreach (var c in (object[])app.Invoke("IAssemblyDoc", model, "GetComponents", true))
            {
                var path = (string)app.Invoke("IComponent2", c, "GetPathName");
                int child = Array.FindIndex(files, file => file.Equals(path,StringComparison.OrdinalIgnoreCase));
                var part = app.Invoke("IComponent2", c, "GetModelDoc2");
                if (child < 0 || part == null || !files[child].Equals((string)app.Invoke("IModelDoc2",part,"GetPathName"),StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Unresolved or external reference {path}.");
                var transform = app.Invoke("IComponent2", c, "get_Transform2");
                var values = (double[])app.Invoke("IMathTransform", transform, "get_ArrayData");
                usage.Add(new((string)app.Invoke("IComponent2",c,"get_Name2"),child,FromSw(values)));
                Read(part,child);
            }
            observed[id] = new(d.Name,hashes[id],null,usage.ToArray());
        }

        void WithAssembly(string? path, Action<object> action)
        {
            if (!app.Documents().SequenceEqual(previous,ReferenceEqualityComparer.Instance))
                throw new InvalidOperationException("Open documents changed. Leave SOLIDWORKS idle during exchange.");
            object?[] args = [path, 2, 3, "", 0, 0];
            var model = path == null ? app.Call("NewDocument",template,0,0d,0d) : app.Call("OpenDoc6",args);
            if (model == null || previous.Contains(model,ReferenceEqualityComparer.Instance)
                || !ReferenceEquals(model,app.Call("get_ActiveDoc")))
                throw new IOException($"Could not activate a new assembly. Open error {args[4]}.");
            var title = app.Title(model);
            if (string.IsNullOrWhiteSpace(title) || previous.Any(doc => app.Title(doc).Equals(title,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Ambiguous assembly document title.");
            try
            {
                if ((int)args[4]! != 0) throw new IOException($"Assembly open error {args[4]}.");
                action(model);
            }
            finally
            {
                if (ReferenceEquals(model,app.Call("get_ActiveDoc")) && app.Title(model) == title)
                    app.Call("CloseDoc",title);
            }
        }
    }
}
