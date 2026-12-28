using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI;

internal static class MountedPackage
{
    internal static void Add(Dictionary<string,string> files,ContourJawPair pair,string library,
        string mount,string stepHash,bool post,string? replay)
    {
        var plan=MountedJawPlan.Create(pair,library,mount);
        const string dir="mounted/";
        foreach(var item in plan.Fixture.Items)
        {
            files.Add(dir+item.Name+".firmament",item.Source);
            files.Add(dir+item.Name+".step",plan.Steps[item.Name]);
        }
        var setup=plan.Setup;
        var events=setup.Program!.Events;
        var process=new { timing=new { feedMinutes=events.Where(e=>e.Mode=="Feed").Sum(e=>e.Length/e.FeedMmPerMin!.Value) } };
        string Json(object data)=>JsonSerializer.Serialize(data,CliRunner.JsonOptions);
        static string Hash(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
        files.Add(dir+"shop.firmament",library);
        files.Add(dir+"SETUP.md",Sheet(plan.Fixture,pair,events.Length,process.timing.feedMinutes));
        var inputs=files.Where(f=>f.Key.StartsWith(dir,StringComparison.Ordinal)).ToDictionary(
            f=>f.Key[dir.Length..],f=>Hash(Encoding.UTF8.GetBytes(f.Value)));
        var job=Json(new {stepTextSha256=stepHash,inputs,plan.Fixture,plan.Stock,
            setups=new[]{new {setup.Name,setup.Tools,setup.Origin,setup.Machine,setup.Program,process}},
            scope="Software review only. G54 at top center between jaw backs. Install loaded spacer without part or locator. Remove spacer before fitting stop rail and part."});
        files.Add(dir+"job.json",job);
        if(!post && replay==null)return;
        byte[] bytes=replay!=null?File.ReadAllBytes(replay):LinuxCncPost.Emit(plan);
        var stock=plan.Replay(bytes);
        if(post)files.Add(dir+"program.ngc",Encoding.ASCII.GetString(bytes));
        files.Add(dir+"replay.json",Json(new {jobSha256=Hash(Encoding.UTF8.GetBytes(job)),
            controller=new {sha256=Hash(bytes),events=events.Length,stock}}));
    }
    private static string Sheet(MountedFixture f,ContourJawPair pair,int count,double minutes)
    {
        var m=f.Mount;
        var rail=pair.Stop is { } pin
            ? FormattableString.Invariant($"""
              The stop rail is required. Insert the two Ø2 register pins with the rail into the bed.
              Two M3 × 16 screws enter through the underside of the bed. Check underside access.
              The Ø{pin.Diameter:0.###} stop pin seats {m.StopSocket:0.###} mm into the rail.
              Its axis in G54 is X{pin.Center.X-f.WorkOrigin.X:0.###} Y{pin.Center.Y-f.WorkOrigin.Y:0.###}.
              """)
            : "The two contact profiles provide nominal planar restraint without a stop.";
        return FormattableString.Invariant($"""
            # Mounted jaw pair · {m.Name}

            Software review only. Dimensions are in millimetres.
            The named shop supplies a clamp setting and spacer calibration. Confirm both on the actual fixture.
            This review assumes compatible vise slides, predrilled blanks and prepared receivers.
            Screws and tapped sockets are major-diameter envelopes. No drilling or tapping program is included.

            ## Load and close

            Use the fixed carrier at +Y and moving carrier at −Y. Seat the blanks against the rear fences.
            The four recessed M4 × {m.ScrewLength:0.###} screws have {f.ScrewEngagement:0.###} nominal engagement.
            Check seating, thread specifications, clamping loads and mounting hardware independently.
            Keep the part and any stop rail off the bed during cutting.

            * Moving side release travel from the cutting position is {f.ReleaseTravel:0.######}.
            * Free spacer width is {f.FreeGap:0.######}. Loaded width is {f.LoadedGap:0.######}.
            * The declared {m.PreloadNewtons:0.###} N setting assumes {m.TakeUp:0.######} compression.
              The plan interpolates from zero load to {m.Compression:0.######} at {m.CalibrationNewtons:0.###} N.
            * The loaded distance between backing faces is {pair.Opening:0.######}. Check the actual gap before cutting.

            ## Review the common program

            G54 is midway between the loaded jaw backs at the blank top, centered along X.
            The fixed shoulder comes first. The cutter retracts before crossing to the moving side.
            Review {count} events, {minutes:0.###} minutes of programmed feed excluding overhead,
            and a fixture clearance requirement of {f.Clearance:0.###}.
            Machine startup, homing and approach from outside the program require separate checks.

            ## Change over

            Release the moving side and remove the spacer. {rail}
            Inspect seating and stop clearance with the actual workpiece. This program cuts only the jaws.

            In job.json, apply each item's rotation about Z before translation.
            Use both + blank + cut for loaded stock, both + finished + cut after milling,
            and both + finished + locate after changeover. The free and loaded spacers
            are alternative states of one component. Regenerate the package after any change.
            """)+"\n";
    }
}
