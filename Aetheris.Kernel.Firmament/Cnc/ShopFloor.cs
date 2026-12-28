using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Modules;

namespace Aetheris.Kernel.Firmament.Cnc;

// The same catalog and structural concepts are bound for the proposal and the resulting job.
// A floor's additional ToolAssembly members are its available axial tools, never a global pool.
internal sealed record ShopFloor(string Name, MachineLimits Machine, string Vise,
    MillingPolicy Facing, MillingPolicy Bulk, MillingPolicy Finish, CncAssembly[] Tools,
    double Clearance, double Above, double Below, double Inset, double Gap, double Breakthrough,
    double TravelX, double TravelY, double TravelDown, double TravelUp)
{
    internal CncAssembly Mounted(string name) => Tools.Single(t=>t.Name==name);

    internal CncAssembly Select(string kind, double diameter)
    {
        var candidates = Tools.Where(t=>t.Cutter.Kind==kind &&
            (kind=="ChamferMill" ? t.Cutter.Diameter>=diameter-1e-7 : Math.Abs(t.Cutter.Diameter-diameter)<1e-7)).ToArray();
        if (candidates.Length!=1) throw new InvalidDataException(
            $"{Name}: expected one mounted {kind} Ø{diameter:0.###} mm, found {candidates.Length}. Update the shop inventory or choose another shop.");
        return candidates[0];
    }
}

internal sealed partial class CncBinding
{
    private readonly Dictionary<string,ShopFloor> floors = new(StringComparer.Ordinal);
    private static readonly Dictionary<string,string> FloorMembers = new()
    {
        ["machine"]="MachineLimits", ["vise"]="SoftJawVise", ["facing"]="MillPass",
        ["bulk"]="MillPass", ["finish"]="MillPass", ["clearance"]="Length",
        ["topAllowance"]="Length", ["backAllowance"]="Length", ["padInset"]="Length",
        ["exitClearance"]="Length", ["breakthrough"]="Length", ["travelX"]="Length",
        ["travelY"]="Length", ["travelDown"]="Length", ["travelUp"]="Length"
    };

    private void BindFloors()
    {
        var concepts=binding.Concepts;
        foreach(var contract in concepts.Contracts.Where(c=>c.Name=="ShopFloor" || FloorMembers.Keys.All(c.Members.ContainsKey)))
        foreach(var entry in Of(contract.Name))
        {
            var members=new Dictionary<string,string>(FloorMembers);
            var mounted=new List<CncAssembly>();
            foreach(var name in contract.Members.Keys.Except(FloorMembers.Keys))
            {
                members.Add(name,"ToolAssembly");
                mounted.Add(entry.Link(name,assemblies));
            }
            if(!concepts.CheckMembers(entry.Kind,members,entry.Name,entry.Span,exact:true))
                throw Diagnostic(concepts.Diagnostics.Last());
            var machine=entry.Link("machine",machines);
            var vise=entry.Link("vise",entries);
            if(!concepts.CheckMembers(vise.Kind,ViseMembers,vise.Name,vise.Span,exact:true))
                throw Diagnostic(concepts.Diagnostics.Last());
            MillingPolicy Pass(string key)
            {
                var pass=entry.Link(key,policies);
                mounted.Add(assemblies[pass.Tool]);
                return pass;
            }
            double L(string key)=>Length(entry,key);
            var facing=Pass("facing");
            var bulk=Pass("bulk");
            var finish=Pass("finish");
            var tools=mounted.DistinctBy(t=>t.Name).ToArray();
            floors.Add(entry.Name,new(entry.Name,machine,vise.Name,facing,bulk,finish,tools,
                L("clearance"),L("topAllowance"),L("backAllowance"),L("padInset"),L("exitClearance"),
                L("breakthrough"),L("travelX"),L("travelY"),L("travelDown"),L("travelUp")));
            entry.Finish();
        }
    }

    internal static CncBinding ReadShop(string library)
    {
        const string path="shop.firmament";
        var project=new FirmamentProjectSnapshot(path,new Dictionary<string,string>{{path,library}});
        var graph=FirmamentModuleGraph.Load(library,path,project);
        if(graph.Diagnostics.Count!=0) throw new InvalidDataException(graph.Diagnostics[0].Message);
        var view=graph.ProjectSource(graph.Root);
        var binding=new FirmamentDomainBinding(view.Text,path,"Job",new HashSet<string>());
        var reader=new CncBinding(graph,binding,view);
        try
        {
            reader.ReadLibrary();
            reader.CheckClaims(e=>!IsBuiltIn(e.Kind) && !reader.policies.ContainsKey(e.Name) && !reader.floors.ContainsKey(e.Name) && !reader.quotePolicies.ContainsKey(e.Name) && !reader.mounts.ContainsKey(e.Name));
            return reader;
        }
        catch(Rejection error) { throw new InvalidDataException(error.Message,error); }
    }

    internal int? ReviewSlots => machines.GetValueOrDefault("ReviewMill")?.MaxSlot;

    internal ShopFloor ReadFloor(string name)
    {
        if(!floors.TryGetValue(name,out var shop))
            throw new InvalidDataException($"Unknown shop '{name}'. Choose {string.Join(", ",floors.Keys)}.");
        // Only the selected floor owns this magazine. Manual jobs validate their
        // own mounting list at the setup, with the diagnostic on that declaration.
        if(shop.Tools.GroupBy(t=>t.Slot).FirstOrDefault(g=>g.Count()>1) is { } collision)
            throw new InvalidDataException($"{name}: {string.Join(", ",collision.Select(t=>t.Name))} share slot T{collision.Key}. Assign distinct slots.");
        foreach(var tool in shop.Tools)
            if(tool.Slot>shop.Machine.MaxSlot)
                throw new InvalidDataException($"{name}: {tool.Name} uses T{tool.Slot}, beyond {shop.Machine.Name}'s {shop.Machine.MaxSlot} slots. Remount it or change machines.");
        return shop;
    }
}
