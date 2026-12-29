// Built separately against CADability or ShapeIt's assembly by run.py.
// One process per case so a bad intersection cannot poison the next result.
using System.Globalization;
using System.Text.Json;
using CADability;
using CADability.GeoObject;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var root = System.IO.Path.GetFullPath(args[0]);
var spec = JsonDocument.Parse(File.ReadAllText(args[1])).RootElement;
var cuts = spec.GetProperty("cuts").EnumerateArray().Select(x => x.GetString()!).ToArray();
var points = spec.GetProperty("points").EnumerateArray().Select(p =>
    new GeoPoint(p[0].GetDouble(), p[1].GetDouble(), p[2].GetDouble())).ToArray();

static Solid Box(double x, double y, double z, double width, double height)
    => Make3D.MakeBox(new GeoPoint(x, y, z), width * GeoVector.XAxis, width * GeoVector.YAxis, height * GeoVector.ZAxis);

Solid Tool(string cut) => cut switch
{
    "A" => Box(2, 2, 2, 2, 2),
    "B" => Box(6, 6, 6, 2, 2),
    "Pocket" => Box(6, 6, 9, 2, 2),
    "Through" => Box(6, 6, -1, 2, 12),
    "Tangent" => Make3D.MakeCylinder(new GeoPoint(spec.GetProperty("x").GetDouble(), 5, -1), GeoVector.XAxis, 12 * GeoVector.ZAxis),
    _ => throw new ArgumentException(cut)
};

void Write(Solid solid, string path)
{
    var project = Project.CreateSimpleProject();
    project.GetActiveModel().Add(solid);
    new ExportStep().WriteToFile(path, project);
}

Solid Run()
{
    if (cuts.Length == 0)
    {
        var a = Make3D.MakeCylinder(new GeoPoint(0, 0, -10), 5 * GeoVector.XAxis, 20 * GeoVector.ZAxis);
        var b = Make3D.MakeCylinder(new GeoPoint(-10, 0, 0), spec.GetProperty("radius").GetDouble() * GeoVector.YAxis, 20 * GeoVector.XAxis);
        return Solid.Intersect(a, b).Single();
    }
    var part = Box(0, 0, 0, 10, 10);
    foreach (var cut in cuts)
        part = Solid.Subtract(part, Tool(cut)).Single();
    return part;
}

try
{
    var result = Run();
    var shells = result.Shells;
    var components = shells.SelectMany(s => s.GetConnectedFaceSets()).ToArray();
    var volumes = components.Select(faces => Shell.SignedVolume(faces, 1e-4)).ToArray();
    // Contains tests the material side of an oriented shell. Void shells face inward.
    var material = string.Concat(points.Select(p => shells.All(s => s.Contains(p)) ? "1" : "0"));
    File.WriteAllText(root + ".json", JsonSerializer.Serialize(new {
        volume = result.Volume(1e-4), volumes, shells = components.Length, shellObjects = shells.Length,
        faces = shells.Sum(s => s.Faces.Length),
        closed = shells.All(s => s.OpenEdgesExceptPoles.Length == 0), material
    }));
    Write(result, root + ".step");
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    return 1;
}
return 0;
