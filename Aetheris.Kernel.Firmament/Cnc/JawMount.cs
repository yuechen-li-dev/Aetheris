namespace Aetheris.Kernel.Firmament.Cnc;

public sealed record JawMount(string Name,string Vise,double PreloadNewtons,double CalibrationNewtons,double Compression,
    double SpacerHeight,double SpacerLength,double BoltPitch,double BoltFromBack,double ScrewLength,double StopSocket)
{
    // Linear interpolation from the unloaded gauge to the shop calibration.
    public double TakeUp => Compression*PreloadNewtons/CalibrationNewtons;
}

internal sealed partial class CncBinding
{
    readonly Dictionary<string,JawMount> mounts=new(StringComparer.Ordinal);

    internal JawMount ReadMount(string name)=>mounts.TryGetValue(name,out var m)?m:
        throw new InvalidDataException($"Unknown jaw mount '{name}'. Select a JawMount instance in the shop.");

    private void BindJawMounts()
    {
        var required=new Dictionary<string,string>
        {
            ["vise"]="SoftJawVise",["preloadNewtons"]="Float",["calibrationNewtons"]="Float",["compression"]="Length",
            ["spacerHeight"]="Length",["spacerLength"]="Length",["boltPitch"]="Length",
            ["boltFromBack"]="Length",["screwLength"]="Length",["stopSocket"]="Length"
        };
        foreach(var contract in binding.Concepts.Contracts.Where(c=>c.Name=="JawMount" || required.Keys.All(c.Members.ContainsKey)))
        foreach(var e in Of(contract.Name))
        {
            var vise=e.Link("vise",entries);
            if(!binding.Concepts.CheckMembers(e.Kind,required,e.Name,e.Span,exact:true) ||
                !binding.Concepts.CheckMembers(vise.Kind,ViseMembers,vise.Name,vise.Span,exact:true))
                throw Diagnostic(binding.Concepts.Diagnostics.Last());
            double L(string key)=>Length(e,key);
            var load=Measure(e,"preloadNewtons","");
            if(!(load>0 && double.IsFinite(load)))throw e.Error("preloadNewtons","Declare a positive calibrated clamp setting.");
            double reference=Measure(e,"calibrationNewtons","");
            if(!(reference>=load && double.IsFinite(reference)))
                throw e.Error("calibrationNewtons","Stay within the calibrated load range of the spacer.");
            mounts.Add(e.Name,new(e.Name,vise.Name,load,reference,L("compression"),L("spacerHeight"),L("spacerLength"),
                L("boltPitch"),L("boltFromBack"),L("screwLength"),L("stopSocket")));
            e.Finish();
        }
    }
}
