using System.Globalization;
using System.Text;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI;

// This post consumes the verified work-coordinate stream only. No path generation,
// tool selection, controller cutter compensation or inferred process defaults.
internal static class LinuxCncPost
{
    internal static byte[] Emit(CncJob job)
    {
        if (!job.CanAttemptPost || job.Setups is not [{ Axis: "+Z" } setup])
            throw new InvalidDataException("Require one verified +Z process plan before posting.");
        return Write(setup,null);
    }

    internal static Dictionary<string,byte[]> Programs(CncJob job)
    {
        if (job.Setups.Length==1) return new() { ["program.ngc"]=Emit(job) };
        if (!job.CanAttemptPost || job.Setups is not [{ Transfer: not null, Flipped:false } a,{ Flipped:true } b])
            throw new InvalidDataException("Register and verify both vise setups before posting separate programs.");
        return new() { ["op10.ngc"]=Write(a,ControllerReplay.Front), ["op20.ngc"]=Write(b,ControllerReplay.Back) };
    }

    internal static byte[] Emit(MountedJawPlan mounted) => Write(mounted.Setup,null);

    internal static (byte[] Front,byte[] Back) Programs(ContourTurn plan)=>
        (Write(plan.Front,ControllerReplay.Front),Write(plan.Back,ControllerReplay.Back));

    private static byte[] Write(MillingSetup setup, string? instruction)
    {
        var output = new StringBuilder();
        void Block(string text) => output.Append(text).Append('\n');
        static string N(double n) => double.IsFinite(n) ? n.ToString("0.############", CultureInfo.InvariantCulture)
            : throw new InvalidDataException("Non-finite controller coordinate.");
        static string XY(WorkPose p) => $"X{N(p.XY.X)} Y{N(p.XY.Y)}";

        Block("(AETHERIS SOFTWARE REVIEW ONLY)");
        if (instruction != null) Block(instruction);
        Block($"(G54 PART ORIGIN X{N(setup.PartOrigin[0])} Y{N(setup.PartOrigin[1])} Z{N(setup.PartOrigin[2])})");
        Block("G21 G17 G90 G90.1 G94 G97 S0 G40 G49 G80 G54 G61.1");
        Block("M5 M9");
        foreach (var m in setup.Program!.Events)
        {
            switch (m.Kind)
            {
                case "Setup": break; // First compensated return establishes the start pose.
                case "ToolChange":
                    Block($"T{m.Slot} M6");
                    Block($"G43 H{m.Slot}");
                    Block($"G0 Z{N(m.To.Z)}");
                    Block($"G0 {XY(m.To)}");
                    break;
                case "Begin":
                    var data = m.Cutting!;
                    Block($"S{data.Rpm} M3 {(data.Coolant == "Flood" ? "M8" : "M9")}");
                    break;
                case "End":
                    Block("M5 M9");
                    break;
                default:
                    var end = $"{XY(m.To)} Z{N(m.To.Z)}";
                    if (m.Mode == "Rapid") Block($"G0 {end}");
                    else if (m.Mode == "Feed" && m.FeedMmPerMin is double feed && feed > 0)
                    {
                        string rate = feed.ToString("R",CultureInfo.InvariantCulture);
                        if (rate.Contains('E')) rate = N(feed);
                        if (m.Center is { } c)
                        {
                            if (!(Math.Abs(m.Sweep) > 0 && Math.Abs(m.Sweep) < Math.Tau))
                                throw new InvalidDataException("Only nonzero partial XY arcs are supported.");
                            Block($"{(m.Sweep > 0 ? "G3" : "G2")} {XY(m.To)} I{N(c.X)} J{N(c.Y)} F{rate}");
                        }
                        else Block($"G1 {end} F{rate}");
                    }
                    else throw new InvalidDataException($"Unsupported event at {m.Operation} / {m.Stage}.");
                    break;
            }
        }
        Block("M2");
        return Encoding.ASCII.GetBytes(output.ToString());
    }
}
