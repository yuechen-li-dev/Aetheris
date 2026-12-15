using System.Security.Cryptography;

namespace Aetheris.Kernel.Firmament.Cnc;

public sealed record ControllerReplay(string Dialect, string Frame, string Sha256, int Events,
    int ClockwiseArcs, int CounterclockwiseArcs, StockVerification Stock)
{
    /// <summary>Keep a rejected program as a refutation in the review, never as a successful receipt.</summary>
    public static CncJob Review(CncJob job, byte[] bytes, out StockSurface? surface)
    {
        try { return Check(job, bytes, out surface); }
        catch (InvalidDataException e)
        {
            surface = null;
            return job with { Controller = null, ReplayFailure = e.Message };
        }
    }

    /// <summary>Read back controller bytes and re-sweep stock from decoded motion.
    /// Only feature/process attribution comes from the plan. Units are mm and radians.</summary>
    public static CncJob Check(CncJob job, byte[] bytes) => Check(job,bytes,out _);

    public static CncJob Check(CncJob job, byte[] bytes, out StockSurface? surface)
    {
        if (!job.PlanReady || job.Setups is not [{ Axis: "+Z" } setup])
            throw new InvalidDataException("Require one verified +Z process plan for LinuxCNC.");
        var parsed = new LinuxCncReader(bytes);
        var program = setup.Program!;
        var expected = program.Events;
        var events = new MotionEvent[expected.Length];
        var origin = setup.Origin;
        if (!Same(parsed.Origin,new(new(origin[0],origin[1]),origin[2])))
            throw new InvalidDataException("G54 origin differs from the selected work frame.");
        if (parsed.Blocks.Count != events.Length)
            throw new InvalidDataException($"Expected {events.Length} events, decoded {parsed.Blocks.Count}. Check for omitted or additional operations.");
        var tools = setup.Tools.ToDictionary(t => t.Slot);
        for (int i = 0; i < events.Length; i++)
        {
            var b = parsed.Blocks[i];
            var e = expected[i];
            void Check(bool ok,string field)
            {
                if (!ok) throw new InvalidDataException($"Line {b.Line} · Event {i+1} {e.Operation} / {e.Stage} · {field} differs from the plan.");
            }
            var tool = tools.GetValueOrDefault(b.Slot);
            Check(b.Code == "Setup" ? e.Tool == null : tool != null && tool.Name == e.Tool, "Tool slot");
            string mode = b.Code switch { "G0" => "Rapid", "G1" or "G2" or "G3" => "Feed", _ => "State" };
            Check(mode == e.Mode && (mode != "State" || b.Code == e.Kind), "Motion or pass boundary");
            Check(Same(b.From,e.From) && Same(b.To,e.To),"Work position");
            Check(b.Center is { } c ? e.Center is { } ec && c.Distance(ec) <= 1e-9 : e.Center == null,"Arc center");
            Check(Math.Abs(b.Sweep-e.Sweep) <= 1e-9,"Arc direction or sweep");
            Check(b.Feed == e.FeedMmPerMin,"Feed");
            int? slot = b.Code == "ToolChange" ? b.Slot : null;
            Check(slot == e.Slot,"Tool selection");
            CuttingData? data = b.Code == "Begin" ? tool!.CuttingData! with { Rpm = b.Rpm, Coolant = b.Coolant! } : null;
            Check(data == e.Cutting,"Spindle or coolant");
            events[i] = new(e.Kind,mode,e.Operation,e.Feature,tool?.Name,e.Stage,b.From,b.To,b.Center,b.Sweep)
                { Slot = slot, Cutting = data, FeedMmPerMin = b.Feed };
        }

        var original = job.Verification!;
        var decoded = job with { Setups = [setup with { Program = program with { Events = events } }],
            Verification = null, Controller = null };
        var stock = StockVerification.Verify(decoded,original.Pitch,out var samples);
        if (!stock.Verified)
            throw new InvalidDataException("Decoded stock verification failed. " + stock.Findings.FirstOrDefault()?.Message);
        if (stock.Columns != original.Columns || stock.Events != original.Events ||
            !Equal(stock.Removed,original.Removed) || !Equal(stock.RemovalLower,original.RemovalLower) ||
            !Equal(stock.RemovalUpper,original.RemovalUpper) || stock.Passes.Length != original.Passes.Length ||
            stock.Passes.Where((p,i) => !Equal(p.Removed,original.Passes[i].Removed)).Any())
            throw new InvalidDataException("Decoded stock or individual pass removal differs from the verified job.");
        surface = samples;
        return job with { ReplayFailure = null, Controller = new("LinuxCNC","G54",Convert.ToHexStringLower(SHA256.HashData(bytes)),
            events.Length,parsed.Blocks.Count(b => b.Code=="G2"),parsed.Blocks.Count(b => b.Code=="G3"),stock) };

        static bool Same(WorkPose a,WorkPose b) => a.XY.Distance(b.XY) <= 1e-9 && Math.Abs(a.Z-b.Z) <= 1e-9;
        static bool Equal(double a,double b) => Math.Abs(a-b) <= 1e-6;
    }
}
