using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;
using Item = Aetheris.Kernel.Core.Step242.Step242SemanticPmiInspectionItem;

namespace Aetheris.Kernel.Firmament.Drawing;

public static partial class FirmamentDrawingCompiler
{
    // A finished rectangular plate with one round boss, a coaxial through bore,
    // like rounded pockets and a counterbored pattern. Match supports and shared
    // edges on the reimported solid. Source identifiers and notes are not geometry.
    private sealed record MountFace(FaceId Id, Vector3D Normal, Point3D Origin, double Radius,
        double Low, double High, EdgeId[] Edges)
    {
        public bool Horizontal => Radius == 0 && NearMount(Math.Abs(Normal.Z), 1);
        public bool AlongX => Radius == 0 && NearMount(Math.Abs(Normal.X), 1);
        public bool AlongY => Radius == 0 && NearMount(Math.Abs(Normal.Y), 1);
        public bool Coaxial(MountFace other) => NearMount(Origin.X, other.Origin.X) && NearMount(Origin.Y, other.Origin.Y);
    }

    private const double MountEpsilon = 1e-7;
    private static bool NearMount(double a, double b) => Math.Abs(a - b) <= MountEpsilon;

    private sealed record MountPocket(double X, double Y, double Width, double Height, double Radius, double Depth,
        MountFace Floor, MountFace[] Walls, Item FromX, Item FromY);

    private sealed class MountDefinition
    {
        internal required double Width, Height, Thickness, Rise, Chamfer;
        internal required MountPocket[] Pockets;
        internal required BasicAxis[] Axes;
        internal required Dictionary<string, Item> Sizes;
        internal required Dictionary<string, Item> Controls;
        internal required Dictionary<string, List<Item>> Views;
        internal required int[] Faces;
        internal required string[] Notes;
        internal required string[] Missing;

        // Conservative bounding envelopes about the finished datum frame.
        // A cylindrical position tolerance is diametral. At MMC, also allow
        // the full hole-size departure. This is not a datum-shift analysis.
        internal void ScreenLimits(double angleTolerance)
        {
            if (Missing.Length != 0) return;
            static void Check(bool safe, string why)
            {
                if (!safe) throw new InvalidOperationException("drawing-tolerance-envelope-invalid: " + why +
                    " Increase clearance or tighten the relevant size and location limits.");
            }
            double Min(string key) => Sizes[key].Value!.Value - Sizes[key].ToleranceMinus!.Value;
            double Max(string key) => Sizes[key].Value!.Value + Sizes[key].TolerancePlus!.Value;
            static double Excursion(Item size) => Math.Max(size.ToleranceMinus!.Value, size.TolerancePlus!.Value);
            // Bound either chamfer leg when the angle departs from 45 degrees.
            var edge = Max("Break") * Math.Tan((45 + angleTolerance) * Math.PI / 180);
            Check(Min("Thickness") > Math.Max(edge, Math.Max(Max("Depth"), Max("Recess"))), "A floor or perimeter wall can vanish.");
            Check(Min("Seat") > Max("Shaft"), "The annular counterbore seat can vanish.");
            Check(2 * Max("Radius") < Math.Min(Min("PocketX"), Min("PocketY")), "Pocket corner radii can meet.");
            var dx = Excursion(Sizes["BossX"]); var dy = Excursion(Sizes["BossY"]);
            Check(Min("Boss") > Max("Bore") + Controls["Axis"].Value!.Value + 2 * Math.Sqrt(dx * dx + dy * dy),
                "The bore can break through the boss.");
            var extents = new List<(string Name, double X, double Y, double HalfX, double HalfY, double R)>();
            void Add(string name, double x, double y, double hx, double hy, double radius)
            {
                Check(x - hx - radius > edge && y - hy - radius > edge &&
                    x + hx + radius < Min("Width") - edge && y + hy + radius < Min("Height") - edge,
                    $"{name} can reach the upper edge break.");
                foreach (var other in extents)
                {
                    var gapX = Math.Max(0, Math.Abs(x - other.X) - hx - other.HalfX);
                    var gapY = Math.Max(0, Math.Abs(y - other.Y) - hy - other.HalfY);
                    Check(gapX * gapX + gapY * gapY > Math.Pow(radius + other.R, 2),
                        $"The clearance envelopes of {name} and {other.Name} overlap.");
                }
                extents.Add((name, x, y, hx, hy, radius));
            }
            Add("Hub", Sizes["BossX"].Value!.Value, Sizes["BossY"].Value!.Value, dx, dy, Max("Boss") / 2);
            foreach (var p in Pockets)
                Add(p.FromX.Name, p.X, p.Y, Max("PocketX") / 2 + Excursion(p.FromX),
                    Max("PocketY") / 2 + Excursion(p.FromY), 0);
            var position = Controls["Pattern"];
            var bonus = position.Modifiers.Count == 0 ? 0 : Max("Shaft") - Min("Shaft");
            foreach (var axis in Axes.Where(a => a.Control == "MOUNT"))
                Add(axis.Id, axis.X - axis.Frame.X0, axis.Y - axis.Frame.Y0, 0, 0,
                    (Max("Seat") + position.Value!.Value + bonus) / 2);
        }

        internal static MountDefinition Read(BrepBody body, IReadOnlyList<Item> pmi, IReadOnlyDictionary<int, FaceId> map)
        {
            static void Require(bool ok, string problem)
            {
                if (!ok) throw new InvalidOperationException("drawing-definition-incomplete: " + problem + " Use an authored drawing or reference views.");
            }
            static void Conflict(string message) => throw new InvalidOperationException("drawing-pmi-conflicting-requirements: " + message);
            Require(body.Topology.Bodies.Count() == 1 && body.Topology.Shells.Count() == 1 &&
                body.FaceOrientationReport is { } orientation && orientation.Shells.All(s =>
                    s.IsClosedManifold && s.Qualification == FaceOrientationQualification.DerivedQualified),
                "Expected one closed shell with qualified orientation.");
            var faces = new List<MountFace>();
            var sweeps = new Dictionary<EdgeId, double>();
            foreach (var face in body.Topology.Faces)
            {
                var edges = face.LoopIds.SelectMany(id => body.Topology.GetLoop(id).CoedgeIds)
                    .Select(id => body.Topology.GetCoedge(id).EdgeId).Distinct().ToArray();
                var points = new List<Point3D>();
                foreach (var edge in edges)
                {
                    var e = body.Topology.GetEdge(edge);
                    foreach (var v in new[] { e.StartVertexId, e.EndVertexId })
                    {
                        Require(body.TryGetVertexPoint(v, out var point), "An edge has no analytic endpoint.");
                        points.Add(point);
                    }
                    Require(body.TryGetEdgeCurveGeometry(edge, out var curve), "Unknown edge.");
                    if (curve?.Circle3 is { } circle && NearMount(Math.Abs(circle.Normal.Z), 1) &&
                        body.Bindings.TryGetEdgeBinding(edge, out var binding) && binding.TrimInterval is { } trim)
                        sweeps[edge] = Math.Abs(trim.End - trim.Start);
                    else Require(curve?.Line3 != null, "Expected straight edges and XY circles.");
                }
                Require(points.Count > 0, "An unbounded face cannot be scheduled.");
                MountFace Support(Vector3D n, Point3D origin, double radius) =>
                    new(face.Id, n, origin, radius, points.Min(p => p.Z), points.Max(p => p.Z), edges);
                body.TryGetFaceSurfaceGeometry(face.Id, out var surface);
                if (surface?.Plane is { } plane) faces.Add(Support(plane.Normal.ToVector(), plane.Origin, 0));
                else if (surface?.Cylinder is { } c && NearMount(Math.Abs(c.Axis.Z), 1))
                    faces.Add(Support(c.Axis.ToVector(), c.Origin, c.Radius));
                else Require(false, "This plan needs planes and vertical cylinders.");
            }

            MountFace One(IEnumerable<MountFace> query, string description)
            {
                var found = query.ToArray();
                Require(found.Length == 1, $"Expected one {description}.");
                return found[0];
            }
            var used = new HashSet<FaceId>();
            void Cover(IEnumerable<MountFace> set)
            {
                foreach (var f in set) Require(used.Add(f.Id), "A face belongs to two different features.");
            }
            MountFace[] Adjacent(MountFace plane) => faces.Where(f => f != plane && f.Edges.Intersect(plane.Edges).Any()).ToArray();
            var low = faces.Min(f => f.Low);
            var high = faces.Max(f => f.High);
            var bottom = One(faces.Where(f => f.Horizontal && NearMount(f.Low, low)), "bottom datum plane");
            var cap = One(faces.Where(f => f.Horizontal && NearMount(f.Low, high)), "boss top");
            var sides = Adjacent(bottom).Where(f => f.Radius == 0).ToArray();
            var xs = sides.Where(f => f.AlongX).OrderBy(f => f.Origin.X).ToArray();
            var ys = sides.Where(f => f.AlongY).OrderBy(f => f.Origin.Y).ToArray();
            Require(xs.Length == 2 && ys.Length == 2 && sides.Length == 4, "Expected four rectangular stock sides.");
            var x0 = xs[0].Origin.X; var y0 = ys[0].Origin.Y;
            var w = xs[1].Origin.X - x0; var h = ys[1].Origin.Y - y0;
            var breaks = faces.Where(f => f.Radius == 0 && !f.Horizontal && !f.AlongX && !f.AlongY).ToArray();
            Require(breaks.Length == 4 && breaks.All(f => NearMount(Math.Abs(f.Normal.Z), Math.Sqrt(.5)) &&
                f.Edges.Length == 4 && Adjacent(f).Count(sides.Contains) == 1), "Expected a full 45 degree upper edge break.");
            var top = One(faces.Where(f => f.Horizontal && Adjacent(f).Count(breaks.Contains) == 4), "chamfered stock top");
            var z = top.Low; var t = z - low; var rise = high - z; var chamfer = z - sides[0].High;
            Require(chamfer > 0 && t > chamfer && rise > 0 && sides.All(f => NearMount(z - f.High, chamfer) && f.Edges.Length == 4)
                && breaks.All(f => NearMount(z - f.Low, chamfer) && NearMount(z, f.High)), "Inconsistent stock or chamfer heights.");
            Cover([bottom, cap, top, .. sides, .. breaks]);

            var pending = pmi.Where(i => !IsGeneralNote(i)).ToList();
            var sizes = new Dictionary<string, Item>();
            var controls = new Dictionary<string, Item>();
            var views = new Dictionary<string, List<Item>>();
            var missing = new List<string>();
            Item Take(string kind, IEnumerable<MountFace> targets, int count, string view, string? dimension = null)
            {
                var set = targets.Select(f => f.Id).ToHashSet();
                var matches = pending.Where(i => i.Kind == kind && i.DimensionKind == dimension &&
                    i.GeometricFaceEntityIds.All(map.ContainsKey) && set.SetEquals(i.GeometricFaceEntityIds.Select(id => map[id]))).ToArray();
                Require(matches.Length == 1, $"Expected one {dimension ?? kind} requirement on faces {string.Join(", ", set.Select(id => id.Value))}.");
                var item = matches[0];
                if ((item.Quantity ?? 1) != count) Conflict($"Check the quantity on {item.Name}. The model has {count}.");
                Require(item.PresentationSupported && item.ValueUnit == "mm" && item.Depth == null &&
                    item.ToleranceParameters.Count == 0 && item.ValueQualifiers.Count == 0 &&
                    item.DatumReferenceFrames.All(f => f.Labels.Count == 1 && f.Modifiers.Count == 0 && f.PresentationSupported),
                    $"Unsupported qualifier on {item.Name}.");
                pending.Remove(item);
                if (!views.ContainsKey(view)) views[view] = [];
                views[view].Add(item);
                return item;
            }
            Item Size(string key, string kind, double value, IEnumerable<MountFace> targets, int quantity = 1, string view = "TOP")
            {
                var d = kind == "shaft" ? Take("Diameter", targets, quantity, view) : Take("Dimension", targets, quantity, view, kind);
                if (d.Value is not double mm || !NearMount(mm, value)) Conflict($"{d.Name} disagrees with the finished faces. Expected {Number(value)} mm.");
                Require(d.Modifiers.Count == 0 && d.DatumReferences.Count == 0 && d.ZoneForms.Count == 0,
                    $"Unsupported size modifiers on {d.Name}.");
                if (d.TolerancePlus.HasValue != d.ToleranceMinus.HasValue) Conflict($"Incomplete limits on {d.Name}.");
                if (d.TolerancePlus == null || d.ToleranceMinus == null) missing.Add($"Specify limits on {d.Name}.");
                if (d.TolerancePlus is < 0 || d.ToleranceMinus is < 0 || value <= d.ToleranceMinus)
                    Conflict($"Invalid size limits on {d.Name}.");
                sizes.Add(key, d);
                return d;
            }
            var a = Take("Datum", [bottom], 1, "FRONT").Name;
            var b = Take("Datum", [xs[0]], 1, "TOP").Name;
            var c0 = Take("Datum", [ys[0]], 1, "TOP").Name;
            Size("Width", "length", w, xs);
            Size("Height", "width", h, ys);
            Size("Thickness", "thickness", t, [bottom, top], view: "FRONT");
            Size("Rise", "height", rise, [top, cap], view: "FRONT");
            Size("Break", "chamfer", chamfer, breaks);

            var floors = faces.Where(f => f.Horizontal && !used.Contains(f.Id)).ToArray();
            var pockets = new List<MountPocket>();
            foreach (var floor in floors.Where(f => f.Edges.Length == 8))
            {
                var walls = Adjacent(floor);
                var rounds = walls.Where(f => f.Radius > 0).ToArray();
                var ends = walls.Where(f => f.AlongX).OrderBy(f => f.Origin.X).ToArray();
                var rails = walls.Where(f => f.AlongY).OrderBy(f => f.Origin.Y).ToArray();
                Require(rounds.Length == 4 && ends.Length == 2 && rails.Length == 2 &&
                    walls.All(f => NearMount(f.Low, floor.Low) && NearMount(f.High, z) && f.Edges.Intersect(top.Edges).Any()),
                    "Expected rounded rectangular flat pockets open from the stock top.");
                var width = ends[1].Origin.X - ends[0].Origin.X;
                var height = rails[1].Origin.Y - rails[0].Origin.Y;
                var x = ends[0].Origin.X + width / 2 - x0;
                var y = rails[0].Origin.Y + height / 2 - y0;
                var r = rounds[0].Radius;
                foreach (var u in new[] { -1, 1 })
                foreach (var v in new[] { -1, 1 })
                    One(rounds.Where(f => NearMount(f.Origin.X, x0 + x + u * (width / 2 - r)) &&
                        NearMount(f.Origin.Y, y0 + y + v * (height / 2 - r)) && NearMount(f.Radius, r) &&
                        NearMount(f.Edges.Sum(e => sweeps.GetValueOrDefault(e)), Math.PI)), "quarter-round pocket corner");
                Cover([floor, .. walls]);
                var key = "P" + (pockets.Count + 1);
                pockets.Add(new(x, y, width, height, r, z - floor.Low, floor, walls,
                    Size(key + "X", "location -X", x, [xs[0], .. ends]), Size(key + "Y", "location -Y", y, [ys[0], .. rails])));
            }
            var n = pockets.Count;
            Require(n > 0 && pockets.All(p => NearMount(p.Width, pockets[0].Width) && NearMount(p.Height, pockets[0].Height) &&
                NearMount(p.Radius, pockets[0].Radius) && NearMount(p.Depth, pockets[0].Depth)), "Group only like pockets.");
            var pocket = pockets[0];
            var wallsAll = pockets.SelectMany(p => p.Walls).ToArray();
            Size("PocketX", "length", pocket.Width, wallsAll.Where(f => f.AlongX), n);
            Size("PocketY", "width", pocket.Height, wallsAll.Where(f => f.AlongY), n);
            Size("Radius", "radius", pocket.Radius, wallsAll.Where(f => f.Radius > 0), 4 * n);
            Size("Depth", "depth", pocket.Depth, [top, .. pockets.Select(p => p.Floor)], n, "RIGHT");

            // Follow each annular seat to its shaft and entry. Never pair by diameter alone.
            var seats = floors.Where(f => f.Edges.Length == 2).ToArray();
            var shafts = new List<MountFace>();
            var mouths = new List<MountFace>();
            foreach (var seat in seats)
            {
                var adjacent = Adjacent(seat);
                var shaft = One(adjacent.Where(f => f.Radius > 0 && NearMount(f.Low, low) && NearMount(f.High, seat.Low) &&
                    f.Edges.Intersect(bottom.Edges).Any()), "through shaft below a seat");
                var mouth = One(adjacent.Where(f => f.Radius > shaft.Radius && NearMount(f.Low, seat.Low) && NearMount(f.High, z) &&
                    f.Edges.Intersect(top.Edges).Any()), "counterbore above a seat");
                Require(shaft.Coaxial(mouth), "Seat and shaft must be coaxial.");
                Cover([seat, shaft, mouth]);
                shafts.Add(shaft);
                mouths.Add(mouth);
            }
            var q = seats.Length;
            Require(q > 0 && shafts.All(f => NearMount(f.Radius, shafts[0].Radius)) &&
                mouths.All(f => NearMount(f.Radius, mouths[0].Radius) && NearMount(f.Low, mouths[0].Low)),
                "Expected one uniform counterbore pattern.");
            Size("Shaft", "shaft", 2 * shafts[0].Radius, shafts, q, "DRILL");
            Size("Seat", "counterbore diameter", 2 * mouths[0].Radius, mouths, q, "DRILL");
            Size("Recess", "counterbore depth", z - mouths[0].Low, mouths, q, "DRILL");
            var hub = Adjacent(cap).Where(f => f.Radius > 0 && f.Edges.Intersect(top.Edges).Any()).ToArray();
            Require(hub.Length > 0 && hub.All(f => f.Coaxial(hub[0]) && NearMount(f.Radius, hub[0].Radius) &&
                NearMount(f.Low, z) && NearMount(f.High, high)) &&
                NearMount(hub.Sum(f => f.Edges.Sum(e => sweeps.GetValueOrDefault(e))), 4 * Math.PI), "Expected one round boss.");
            Cover(hub);
            var boss = hub[0];
            Size("Boss", "diameter", boss.Radius * 2, hub, view: "DRILL");
            Size("BossX", "location -X", boss.Origin.X - x0, [xs[0], .. hub]);
            Size("BossY", "location -Y", boss.Origin.Y - y0, [ys[0], .. hub]);
            var bore = faces.Where(f => !used.Contains(f.Id)).OrderBy(f => f.Low).ToArray();
            Require(bore.Length > 0 && bore.All(f => f.Radius > 0 && f.Coaxial(boss) && NearMount(f.Radius, bore[0].Radius)
                && NearMount(f.Edges.Sum(e => sweeps.GetValueOrDefault(e)), 4 * Math.PI)) &&
                NearMount(bore[0].Low, low) && NearMount(bore[^1].High, high) &&
                bore.Zip(bore.Skip(1)).All(pair => NearMount(pair.First.High, pair.Second.Low)), "Expected one through bore in the boss and no extra faces.");
            Cover(bore);
            Size("Bore", "shaft", 2 * bore[0].Radius, bore, view: "DRILL");

            void Control(string key, string kind, IEnumerable<MountFace> on, int qty, string[] refs, string view)
            {
                var ctl = Take(kind, on, qty, view);
                var axial = kind is "Position" or "Perpendicularity";
                Require(ctl.Value is > 0 && ctl.DatumReferences.SequenceEqual(refs) &&
                    (axial ? ctl.ZoneForms is ["cylindrical or circular"] : ctl.ZoneForms.Count == 0)
                    && (ctl.Modifiers.Count == 0 || key == "Pattern" && ctl.Modifiers is ["MAXIMUM_MATERIAL_REQUIREMENT"]),
                    $"Check the datum frame, zone and modifiers on {ctl.Name}.");
                controls.Add(key, ctl);
            }
            Control("Base", "Flatness", [bottom], 1, [], "FRONT");
            Control("Crown", "Parallelism", [cap], 1, [a], "FRONT");
            Control("Square", "Perpendicularity", bore, 1, [a], "DRILL");
            Control("Axis", "Position", bore, 1, [a, b, c0], "DRILL");
            Control("Pattern", "Position", shafts, q, [a, b, c0], "DRILL");
            Require(pending.Count == 0, "Unplaced requirements " + string.Join(", ", pending.Select(i => i.Name)) + ".");
            var axes = PlanBasicLocations(body, pmi, map, new Dictionary<int, string>
                { [controls["Axis"].EntityId] = "BORE", [controls["Pattern"].EntityId] = "MOUNT" });
            Require(axes.Count == q + 1 && axes.Count(i => i.Control == "BORE") == 1 && axes.All(i =>
                NearMount(i.Frame.X0, x0) && NearMount(i.Frame.Y0, y0)), "Incomplete basic axis coordinates.");

            // Independent closure against the final trimmed solid, including the
            // integral of the rectangular perimeter inset over the chamfer depth.
            static double Disk(double r) => Math.PI * r * r;
            var nominal = w * h * t - chamfer * chamfer * (w + h - 4 * chamfer / 3)
                + rise * Disk(boss.Radius) - (t + rise) * Disk(bore[0].Radius)
                - n * pocket.Depth * (pocket.Width * pocket.Height - (4 - Math.PI) * pocket.Radius * pocket.Radius)
                - q * (Disk(shafts[0].Radius) * (mouths[0].Low - low) + Disk(mouths[0].Radius) * (z - mouths[0].Low));
            Require(BrepMassProperties.TryEvaluateExactVolume(body, out var mass) && nominal > 0 &&
                Math.Abs(nominal - mass.AbsoluteVolume) <= Math.Max(1e-6, nominal * 1e-9),
                "The dimensioned features do not account for the exact solid volume.");

            return new MountDefinition { Width = w, Height = h, Thickness = t, Chamfer = chamfer, Rise = rise,
                Pockets = pockets.OrderBy(p => p.X).ThenBy(p => p.Y).ToArray(), Axes = axes.ToArray(),
                Sizes = sizes, Controls = controls, Views = views, Faces = used.Select(id => id.Value).Order().ToArray(),
                Missing = missing.ToArray(), Notes = pmi.Where(IsGeneralNote)
                    .Where(i => !string.Equals(i.AuthoredName ?? i.Name, "Material", StringComparison.OrdinalIgnoreCase))
                    .Select(i => i.Text!.Trim()).ToArray() };
        }
    }
}
