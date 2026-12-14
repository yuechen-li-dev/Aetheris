using System.Globalization;
using System.Text.Json;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.Firmament.FrictionLab.CamLab;

public static class RemovalLab
{
    public static int Run(string[] args)
    {
        if (args.Length != 7)
        {
            Console.Error.WriteLine("cam-removal <part.firmament> <width> <depth> <bottom> <top> <output-directory>");
            return 2;
        }
        try
        {
            double Mm(int i) => double.Parse(args[i], NumberStyles.Float, CultureInfo.InvariantCulture);
            var report = Inspect(args[1], new(Mm(2), Mm(3), Mm(4), Mm(5)));
            var json = JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
            var folder = Directory.CreateDirectory(args[6]).FullName;
            File.WriteAllText(Path.Combine(folder, "removal.json"), json);
            File.WriteAllText(Path.Combine(folder, "removal.html"), RemovalView.Render(json));
            Console.WriteLine(FormattableString.Invariant($"{report.Bands.Length} bands, {report.RemovalVolume:F6} mm³ removed by stack, {report.ResidualVolume:F6} mm³ residual vs STEP, {report.ShadowVolume:F6} mm³ shadowed. {folder}"));
            return 0;
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException or IOException)
        {
            Console.Error.WriteLine($"cam-removal: {ex.Message}");
            return 1;
        }
    }

    public static RemovalReport Inspect(string file, Blank blank) =>
        ComposeRemoval.Inspect(File.ReadAllText(file), Path.GetDirectoryName(Path.GetFullPath(file))!, blank);
}
