using System.Globalization;
using System.Text;

namespace Aetheris.Kernel.Firmament.Cnc;

// Strict executable grammar for the supported LinuxCNC subset. This reader has
// no access to a job, paths, emitter, event tags or expected coordinates.
internal sealed class LinuxCncReader
{
    internal sealed record Block(int Line, string Code, int Slot, WorkPose From, WorkPose To,
        double? Feed = null, MillPoint? Center = null, double Sweep = 0, int Rpm = 0, string? Coolant = null);

    private readonly string[] lines;
    private int index;
    private string[] words = [];
    private int slot;
    private WorkPose pose;
    internal WorkPose Origin { get; private set; }
    internal List<Block> Blocks { get; } = [];


    internal LinuxCncReader(byte[] bytes,string? instruction = null)
    {
        if (bytes.Any(b => b != 10 && b != 13 && (b < 32 || b > 126)))
            throw new InvalidDataException("Expected ASCII LinuxCNC blocks.");
        if (bytes.AsSpan().Count((byte)10) > 1_000_010)
            throw new InvalidDataException("Program exceeds the supported block count.");
        lines = Encoding.ASCII.GetString(bytes).Replace("\r\n","\n").Split('\n');
        var header = Take();
        Require(header == "(AETHERIS SOFTWARE REVIEW ONLY)", "Missing review header.");
        if (instruction != null) Require(Take()==instruction,"Incorrect setup order or missing flip instruction.");
        var frame = Take();
        Require(frame.StartsWith("(G54 PART ORIGIN ",StringComparison.Ordinal) && frame.EndsWith(')'), "Expected G54 origin.");
        words = frame[1..^1].Split(' ');
        Require(words.Length == 6, "Invalid G54 origin.");
        Origin = new(new(Value(3,'X'),Value(4,'Y')),Value(5,'Z'));
        Require(Take() == "G21 G17 G90 G90.1 G94 G97 S0 G40 G49 G80 G54 G61.1",
            "Require metric XY, absolute endpoints and centers, feed per minute, RPM, G54 and exact stop.");
        Require(Take() == "M5 M9", "Stop spindle and coolant before selecting tools.");

        bool cutting = false, pending = false;
        while (true)
        {
            var line = Take();
            if (line == "M2")
            {
                Require(!cutting && !pending && slot != 0, "Incomplete pass or missing tool.");
                Require(index == lines.Length || index == lines.Length-1 && lines[index] == "", "Unexpected data after M2.");
                return;
            }
            if (line.StartsWith('T'))
            {
                Require(!cutting && !pending && words.Length == 2 && words[1] == "M6", "Expected T and M6 between passes.");
                var changeLine = index;
                slot = Integer(0,'T');
                Take();
                Require(words.Length == 2 && words[0] == "G43" && Integer(1,'H') == slot, "H offset must match the selected tool.");
                Take();
                Require(words.Length == 2 && words[0] == "G0", "Establish compensated clearance Z first.");
                var z = Value(1,'Z');
                Take();
                Require(words.Length == 3 && words[0] == "G0", "Return to the work XY at clearance.");
                var point = new WorkPose(new(Value(1,'X'),Value(2,'Y')),z);
                if (Blocks.Count == 0)
                {
                    pose = point;
                    Blocks.Add(new(3,"Setup",0,pose,pose));
                }
                Blocks.Add(new(changeLine,"ToolChange",slot,pose,point));
                pose = point;
                pending = true;
            }
            else if (line.StartsWith('S'))
            {
                Require(!cutting && slot > 0 && words.Length == 3 && words[1] == "M3" && words[2] is "M8" or "M9",
                    "Expected RPM, clockwise spindle and explicit coolant at pass start.");
                Blocks.Add(new(index,"Begin",slot,pose,pose,Rpm:Integer(0,'S'),Coolant:words[2]=="M8" ? "Flood" : "Off"));
                cutting = true;
                pending = false;
            }
            else if (line == "M5 M9")
            {
                Require(cutting,"Unexpected pass end.");
                Blocks.Add(new(index,"End",slot,pose,pose));
                cutting = false;
            }
            else
            {
                Require(cutting, "Motion outside a pass.");
                string code = words[0];
                int count = code switch { "G0" => 4, "G1" => 5, "G2" or "G3" => 6, _ => -1 };
                Require(words.Length == count,"Unsupported command or missing/extra axis, center or feed.");
                var end = new MillPoint(Value(1,'X'),Value(2,'Y'));
                double? feed = code == "G0" ? null : Value(count-1,'F');
                Require(feed is null or > 0,"Require positive feed.");
                if (code is "G2" or "G3")
                {
                    var center = new MillPoint(Value(3,'I'),Value(4,'J'));
                    double radius = pose.XY.Distance(center);
                    Require(radius > 0 && Math.Abs(radius-end.Distance(center)) <= 1e-8 && end != pose.XY,
                        "Invalid XY arc radius or coincident endpoints.");
                    double Angle(MillPoint p) => Math.Atan2(p.Y-center.Y,p.X-center.X);
                    double sweep = Angle(end)-Angle(pose.XY);
                    if (code=="G2" && sweep >= 0) sweep -= Math.Tau;
                    if (code=="G3" && sweep <= 0) sweep += Math.Tau;
                    Blocks.Add(new(index,code,slot,pose,new(end,pose.Z),feed,center,sweep));
                }
                else Blocks.Add(new(index,code,slot,pose,new(end,Value(3,'Z')),feed));
                pose = Blocks[^1].To;
            }
            Require(Blocks.Count <= 250_000,"Program exceeds replay capacity.");
        }
    }

    private string Take()
    {
        Require(index < lines.Length,"Unexpected end of program.");
        var line = lines[index++];
        Require(line.Length is > 0 and <= 250 && !line.Contains('\r'),"Invalid or empty block.");
        words = line.Split(' ');
        return line;
    }

    private double Value(int position,char letter)
    {
        string token = words[position];
        if (!token.StartsWith(letter) || !double.TryParse(token.AsSpan(1),
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var number)
            || !double.IsFinite(number)) throw new InvalidDataException($"Line {index} · Expected numeric {letter}.");
        return number;
    }

    private int Integer(int position,char letter)
    {
        var n = Value(position,letter);
        Require(n > 0 && n <= int.MaxValue && n == Math.Truncate(n),$"Expected positive integer {letter}.");
        return (int)n;
    }

    private void Require(bool ok,string message)
    {
        if (!ok) throw new InvalidDataException($"Line {index} · {message}");
    }
}
