using Aetheris.Interop;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;

namespace Aetheris.Connectors;

/// <summary>Attach only to a running desktop session. Never launch, register or reconfigure SOLIDWORKS.</summary>
internal static partial class SolidWorks
{
    const string ProgId = "SldWorks.Application";

    internal static object Discover()
    {
        var paths = new List<string>();
        var ids = new List<string>();
        int[] processes = [];
        if (OperatingSystem.IsWindows())
        {
            processes = Process.GetProcessesByName("SLDWORKS").Select(p => p.Id).ToArray();
            foreach (var name in Registry.ClassesRoot.GetSubKeyNames().Where(s =>
                s.Equals(ProgId, StringComparison.OrdinalIgnoreCase) || s.StartsWith(ProgId + ".", StringComparison.OrdinalIgnoreCase)))
            {
                using var key = Registry.ClassesRoot.OpenSubKey(name + @"\CLSID");
                if (key?.GetValue(null) is not string clsid || !Guid.TryParse(clsid, out _)) continue;
                ids.Add(name);
                using var server = Registry.ClassesRoot.OpenSubKey($@"CLSID\{clsid}\LocalServer32");
                if (server?.GetValue(null) is not string command) continue;
                int end = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (end >= 0) paths.Add(command[..(end + 4)].TrimStart('"'));
            }
            var root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            paths.Add(Path.Combine(root, @"SOLIDWORKS Corp\SOLIDWORKS\SLDWORKS.exe"));
            var connected = Path.Combine(root, "Dassault Systemes");
            if (Directory.Exists(connected))
                foreach (var dir in Directory.EnumerateDirectories(connected, "SOLIDWORKS*"))
                    paths.AddRange(Directory.EnumerateFiles(dir, "SLDWORKS.exe", new EnumerationOptions
                        { RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = true }));
        }
        var exe = paths.Where(File.Exists).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return new
        {
            ExchangeProfile.SolidWorks.Id, ExchangeProfile.SolidWorks.Mode, reads = ExchangeProfile.SolidWorks.Formats, writes = "STEP",
            comRegistered = ids.Count > 0, progIds = ids, installations = exe, processes,
            detection = !OperatingSystem.IsWindows() ? "Windows required" :
                processes.Length > 0 ? "running; automation checked at translation" :
                exe.Length > 0 ? (ids.Count > 0 ? "installed; start SOLIDWORKS" : "desktop found without COM registration; finish setup and launch") :
                ids.Count > 0 ? "registration found without desktop executable; check installation" :
                "No desktop installation detected. The 3DEXPERIENCE launcher alone cannot translate files."
        };
    }

    [DllImport("ole32.dll", PreserveSig = false)]
    static extern void GetRunningObjectTable(int reserved, out IRunningObjectTable table);

    [DllImport("ole32.dll", PreserveSig = false)]
    static extern void CreateBindCtx(int reserved, out IBindCtx context);

    [DllImport("oleaut32.dll", PreserveSig = false)]
    static extern void GetActiveObject(ref Guid clsid, IntPtr reserved, [MarshalAs(UnmanagedType.IUnknown)] out object app);

    [SupportedOSPlatform("windows")]
    static Session Attach()
    {
        var sessions = Process.GetProcessesByName("SLDWORKS");
        if (sessions.Length != 1)
            throw new InvalidOperationException($"Found {sessions.Length} SOLIDWORKS processes. Start one licensed session and retry this job.");
        var pid = sessions[0].Id;
        var exe = sessions[0].MainModule?.FileName ?? throw new InvalidOperationException("Cannot locate SOLIDWORKS installation.");
        var folder = Path.GetDirectoryName(exe)!;
        var interop = Path.Combine(folder, "api", "redist", "SolidWorks.Interop.sldworks.dll");
        if (!File.Exists(interop)) interop = Path.Combine(folder, "SolidWorks.Interop.sldworks.dll");
        if (!File.Exists(interop)) throw new FileNotFoundException("Missing the SOLIDWORKS API interop assembly. Check the desktop installation.");
        var api = Assembly.LoadFrom(interop);
        GetRunningObjectTable(0, out var table);
        CreateBindCtx(0, out var context);
        table.EnumRunning(out var entries);
        var moniker = new IMoniker[1];
        while (entries.Next(1, moniker, IntPtr.Zero) == 0)
        {
            string name;
            try { moniker[0].GetDisplayName(context, null!, out name); }
            catch (COMException) { continue; }
            if (!name.TrimStart('!').Equals($"SolidWorks_PID_{pid}", StringComparison.OrdinalIgnoreCase)) continue;
            if (table.GetObject(moniker[0], out var instance) == 0) return new Session(api, instance, pid);
        }
        if (Type.GetTypeFromProgID(ProgId) is { } type)
        {
            var id = type.GUID;
            try
            {
                GetActiveObject(ref id, IntPtr.Zero, out var active);
                return new Session(api, active, pid);
            }
            catch (COMException) { }
        }
        throw new InvalidOperationException("SOLIDWORKS is running but automation is unavailable. Finish sign-in, dismiss startup dialogs and use the same Windows account and elevation.");
    }

    internal static void Translate(string dir)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("SOLIDWORKS requires Windows.");
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new InvalidOperationException("Run SOLIDWORKS translation on the connector's STA main thread.");
        var path = Path.Combine(dir, "request.json");
        using var locked = File.OpenRead(path);
        if (CadExchange.IsAssemblyJob(dir)) { TranslateAssembly(dir); return; }
        var request = Request.Read(path);
        if (request.Profile != ExchangeProfile.SolidWorks || request.Direction == "document") throw new InvalidDataException("Expected a staged SOLIDWORKS translation job.");
        var receipt = Path.Combine(dir, "solidworks.json");
        if (File.Exists(receipt)) throw new IOException("Job already translated. Run qualify or prepare a new job.");
        var app = Attach();
        string version = (string)app.Call("RevisionNumber");
        var items = new Translation[request.Items.Length];
        if (request.Sample)
        {
            var seed = Path.Combine(dir, "seed.step");
            if (ExchangeFiles.Digest(seed) != request.SeedSha256) throw new InvalidDataException("The seed STEP changed.");
            WithPart(app, seed, doc =>
            {
                doc.Measure();
                for (int i = 0; i < items.Length; ++i)
                {
                    var warnings = doc.Save(Path.Combine(dir, $"{i}.{request.Items[i].Format}"));
                    if (warnings != 0) throw new InvalidDataException($"Parasolid sample export warning {warnings}. Review the source and prepare another job.");
                }
            });
        }
        for (int i = 0; i < items.Length; ++i)
        {
            var asset = request.Items[i];
            var source = Path.Combine(dir, request.Input(i));
            var target = Path.Combine(dir, $"{i}.step");
            string? sha = null;
            try
            {
                sha = ExchangeFiles.Digest(source);
                if (!request.Sample && sha != asset.Sha256) throw new InvalidDataException("The staged input changed. Prepare a new job.");
                string? nativeHash = null;
                var input = source;
                if (request.Direction == "out")
                {
                    input = Path.Combine(dir, "0." + request.Profile.NativeExtension);
                    if (File.Exists(target) || File.Exists(input)) throw new IOException("Outputs already exist. Stage a fresh job.");
                    WithPart(app, source, doc =>
                    {
                        doc.Measure();
                        var warnings = doc.Save(input);
                        if (warnings != 0) throw new InvalidDataException($"Native save warning {warnings}. Inspect the import.");
                    });
                    nativeHash = ExchangeFiles.Digest(input);
                }
                WithPart(app, input, doc =>
                {
                    var measured = doc.Measure();
                    int warnings = doc.Save(target);
                    if (ExchangeFiles.Digest(source) != sha || nativeHash != null && ExchangeFiles.Digest(input) != nativeHash)
                        throw new InvalidDataException("A file changed during translation.");
                    items[i] = new Translation(i, sha, ExchangeFiles.Digest(target), 1000, measured, null, warnings, nativeHash);
                });
            }
            catch (Exception ex)
            {
                items[i] = new Translation(i, sha, null, 1000, null, ex.Message);
            }
        }
        using var stream = new FileStream(receipt, FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(stream, new Receipt(request.ReceiptSchema, ExchangeFiles.Digest(path), version, items), ExchangeFiles.Json);
    }

    // R2027x Connected can return TYPE_E_ELEMENTNOTFOUND for IDispatch.GetTypeInfo.
    // Resolve the vendor's typed COM interfaces from the running installation instead.
    sealed class Session(Assembly api, object host, int pid)
    {
        public object Invoke(string contract, object target, string name, params object?[] args)
        {
            var type = api.GetType("SolidWorks.Interop.sldworks." + contract, throwOnError: true)!;
            var method = type.GetMethod(name) ?? throw new MissingMethodException(contract, name);
            try { return method.Invoke(target, args)!; }
            catch (TargetInvocationException e) { throw new InvalidOperationException($"SOLIDWORKS {name}: {e.InnerException?.Message}", e.InnerException); }
        }

        public object Call(string name, params object?[] args) => Invoke("ISldWorks", host, name, args);

        public object[] Documents()
        {
            if ((int)Call("GetProcessID") != pid) throw new InvalidOperationException("SOLIDWORKS process changed.");
            var docs = Call("GetDocuments") as object[] ?? [];
            if ((int)Call("GetDocumentCount") != docs.Length)
                throw new InvalidOperationException("Could not identify all open documents. Use an empty SOLIDWORKS session.");
            return docs;
        }

        public string Title(object model) => (string)Invoke("IModelDoc2", model, "GetTitle");
    }

    static void WithPart(Session app, string source, Action<Part> action)
    {
        var part = new Part(app, source);
        try
        {
            part.CheckLoad();
            action(part);
        }
        catch (Exception original)
        {
            try { part.Dispose(); }
            catch (Exception cleanup)
            {
                throw new AggregateException("SOLIDWORKS translation failed and cleanup could not complete.", original, cleanup);
            }
            throw;
        }
        part.Dispose();
    }

    sealed class Part : IDisposable
    {
        readonly Session app;
        readonly object model;
        readonly object[] previous;
        readonly int loadError;

        internal Part(Session app, string source)
        {
            this.app = app;
            previous = app.Documents();
            if (previous.Any(d => Path.GetFileNameWithoutExtension(app.Title(d)).Equals(
                    Path.GetFileNameWithoutExtension(source), StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("A document with the same name is open. Save and close it before translation.");
            var native = Path.GetExtension(source).Equals(".sldprt", StringComparison.OrdinalIgnoreCase);
            // Open our saved part silently and read-only. Imports use the existing vendor translator.
            object?[] args = native ? [source, 1, 3, "", 0, 0] : [source, "r", null, 0];
            model = app.Call(native ? "OpenDoc6" : "LoadFile4", args);
            loadError = (int)args[native ? 4 : 3]!;
            if (model == null) throw new InvalidDataException($"SOLIDWORKS could not open {Path.GetFileName(source)} (error {loadError}). Check the part and the installed translator.");
        }

        public void CheckLoad()
        {
            if (loadError != 0) throw new InvalidDataException($"SOLIDWORKS import returned error {loadError}.");
            RequireActive();
        }

        void RequireActive()
        {
            var docs = app.Documents();
            if (docs.Length != previous.Length + 1 || previous.Any(d => ReferenceEquals(d, model))
                || !previous.All(d => docs.Any(open => ReferenceEquals(open, d)))
                || !docs.Any(d => ReferenceEquals(d, model)) || !ReferenceEquals(model, app.Call("get_ActiveDoc")))
                throw new InvalidOperationException("Unable to confirm ownership of the active import. Leave SOLIDWORKS idle during conversion.");
        }

        internal Measurement Measure()
        {
            RequireActive();
            return MeasureBody(app, model);
        }

        internal void AddJointFrames(AssemblyRequest job, int definition)
        {
            RequireActive();
            CreateJointFrames(app, model, job, definition);
        }

        internal static Measurement MeasureBody(Session app, object model)
        {
            // swSolidBody = 0, swSheetBody = 1. Include hidden bodies.
            if (app.Invoke("IPartDoc", model, "GetBodies2", 0, false) is not Array { Length: 1 } solids
                || app.Invoke("IPartDoc", model, "GetBodies2", 1, false) is Array { Length: > 0 })
                throw new InvalidDataException("Expected one closed solid with no additional sheets. Split the part and retry.");
            var body = solids.GetValue(0)!;
            if (app.Invoke("IBody2", body, "GetMassProperties", 1.0) is not double[] { Length: >= 5 } p)
                throw new InvalidDataException("SOLIDWORKS returned no mass properties. Repair the solid and retry.");
            // The body API uses SI. GetExtremePoint avoids the approximate GetBodyBox.
            double[] bounds = new double[6];
            for (int i = 0; i < 6; i++)
            {
                double sign = i < 3 ? -1 : 1;
                int axis = i % 3;
                object[] args = [axis == 0 ? sign : 0.0, axis == 1 ? sign : 0.0, axis == 2 ? sign : 0.0, 0.0, 0.0, 0.0];
                if (!(bool)app.Invoke("IBody2", body, "GetExtremePoint", args))
                    throw new InvalidDataException("SOLIDWORKS could not determine exact body bounds.");
                bounds[i] = 1000 * (double)args[3 + axis];
            }
            var result = new Measurement(p[3] * 1e9, p[4] * 1e6, [p[0] * 1000, p[1] * 1000, p[2] * 1000],
                bounds, (int)app.Invoke("IBody2", body, "GetFaceCount"));
            if (result.Volume <= 0 || result.Area <= 0 || !result.Centroid.Concat(bounds)
                .Append(result.Volume).Append(result.Area).All(double.IsFinite))
                throw new InvalidDataException($"Invalid SOLIDWORKS mass properties (volume {result.Volume} mm³, area {result.Area} mm²). Check orientation and closure.");
            return result;
        }

        internal int Save(string path)
        {
            RequireActive();
            return SaveCopy(app, model, path);
        }

        internal static int SaveCopy(Session app, object model, string path)
        {
            if (File.Exists(path)) throw new IOException("Translation output exists. Prepare a new job.");
            app.Invoke("IModelDoc2", model, "ClearSelection2", true);
            var extension = app.Invoke("IModelDoc2", model, "get_Extension");
            // swSaveAsCurrentVersion, swSaveAsOptions_Silent | swSaveAsOptions_Copy
            object?[] args = [path, 0, 3, null, null, 0, 0];
            bool saved = (bool)app.Invoke("IModelDocExtension", extension, "SaveAs3", args);
            if (!saved || (int)args[5]! != 0 || !File.Exists(path) || new FileInfo(path).Length == 0)
                throw new IOException($"SOLIDWORKS failed to export {Path.GetExtension(path)} (error {args[5]}, warning {args[6]}).");
            return (int)args[6]!;
        }

        public void Dispose()
        {
            RequireActive();
            string title = app.Title(model);
            if (string.IsNullOrWhiteSpace(title) || previous.Any(d => app.Title(d).Equals(title, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("No unique title for the imported document.");
            app.Call("CloseDoc", title);
        }
    }
}
