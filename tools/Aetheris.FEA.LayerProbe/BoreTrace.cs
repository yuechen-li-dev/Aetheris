using Aetheris.Continuum.Regions.Analytic;
using Aetheris.FEA.Firmament;
using Aetheris.FEA.Mechanics;
using Aetheris.Kernel.Core.Math;

internal static class BoreTrace
{
    // Feed the same production ring with independent and native displacement traces.
    internal static void Run(string[] args)
    {
        var folder=args[Array.IndexOf(args,"--bore-trace")+1];
        var part=File.ReadAllText("fixtures/InvestorPitch/loaded-plate-native.firmament");
        bool checkQuadrature=args.Contains("--check-quadrature");
        if(args.Contains("--background") || checkQuadrature)
        {
            foreach(int diameter in checkQuadrature ? new[]{8} : new[]{12,8,16})
            {
                var input=part.Replace("Diameter: 12mm",$"Diameter: {diameter}mm")
                    .Replace("[24, 8, 4]","[72, 26, 8]");
                var a=FirmamentAnalysisCompiler.Compile(input).Analysis!;
                var r=LinearElasticSolver.Solve(a,new(CutCellQuadraturePerAxis:checkQuadrature ? 12 : 6,RelativeResidualTolerance:1e-9,RetryEmptyCutCells:true));
                if(!r.IsSuccess || a.Lattice.CountX!=72) throw new InvalidDataException(string.Join(", ",r.Diagnostics));
                if(checkQuadrature)
                {
                    foreach(var m in LinearElasticSolver.RecoverBore(a,r))
                        Console.WriteLine(m);
                    return;
                }
                File.WriteAllText(Path.Combine(folder,$"nodes-{diameter}.json"),
                    System.Text.Json.JsonSerializer.Serialize(new { r.Displacements },
                        System.Text.Json.JsonSerializerOptions.Web));
            }
            return;
        }
        Console.WriteLine("diameter,trace,nr,nt,nz,top_MPa,right_MPa");
        foreach(var line in File.ReadLines(Path.Combine(folder,"traces.csv")))
        {
            var fields=line.Split(',');
            int diameter=int.Parse(fields[0]),nr=int.Parse(fields[2]),nt=int.Parse(fields[3]),nz=int.Parse(fields[4]);
            if (nr<1 || nt<8 || nt%4!=0 || nz<2 || nz%2!=0 || fields.Length!=6+6L*nt*(nz+1L))
                throw new InvalidDataException("Expected complete rings at both stations and the midplane.");
            var a=FirmamentAnalysisCompiler.Compile(part.Replace("Diameter: 12mm",$"Diameter: {diameter}mm")).Analysis!;
            var hole=(BlockWithCylindricalHoleRegion)a.Body.ContinuumRegion;
            var radius=double.Parse(fields[5])*.001;
            int next=6;
            Vector3D Sample(Point3D point)
            {
                double Read()=>double.Parse(fields[next++])*.001;
                var location=new Point3D(Read(),Read(),Read());
                if(!((point-location).Length<=1e-10)) throw new InvalidDataException("Unexpected transfer point");
                return new(Read(),Read(),Read());
            }
            var v=LinearElasticSolver.SolveAnnulus(hole,a.Materials[0],radius,nr,nt,nz,Sample);
            if(next!=fields.Length) throw new InvalidDataException("Unexpected trace length");
            Console.WriteLine($"{diameter},{fields[1]},{nr},{nt},{nz},{v[0]/1e6:R},{v[1]/1e6:R}");
        }
    }
}
