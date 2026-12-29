using System.IO.Compression;
using System.Numerics;
using System.Buffers.Binary;
using Aetheris.Cloth3D;
using Aetheris.Humanoid;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Garment;

/// <summary>The body a garment is drawn on, in metres.</summary>
public sealed record GarmentSheetBody(IReadOnlyList<Vector3> Positions, IReadOnlyList<int> Triangles);

/// <summary>One picture that answers the questions a fitter asks: how it looks from every side, where it is
/// tight, where it stands off the body, where skin shows through and how much room there is at each height.
/// Drawn in software, so the same garment always gives the same pixels on any machine.</summary>
public static class GarmentSheet
{
    private const int Tile = 420;
    private const int TileHeight = 560;
    private const int Caption = 24;
    private static readonly (float R, float G, float B) Paper = (.93f, .925f, .905f);
    private static readonly (float, float, float)[] PanelColours =
    [
        (.55f, .67f, .83f), (.62f, .73f, .87f), (.50f, .62f, .78f), (.67f, .77f, .88f), (.58f, .66f, .76f), (.53f, .70f, .84f),
    ];

    public static GarmentSheetBody Body(HumanoidGameplayBody body, IReadOnlyList<Point3D> positions)
    {
        return new(positions.Select(p => new Vector3((float)p.X, (float)p.Y, (float)p.Z) * .001f).ToArray(),
            body.Surface.Faces.SelectMany(face => new[] { face.A, face.B, face.C }).ToArray());
    }

    /// <summary>The same garment at every stage of being put on, front above back. When a fit fails, this shows when.</summary>
    public static byte[] FilmStrip(GarmentFit fit, GarmentSheetBody body)
    {
        var stages = fit.Stages;
        var canvas = new Canvas(Math.Max(1, stages.Count) * Tile, 2 * TileHeight);
        float crown = body.Positions.Max(p => p.Z);
        for (int i = 0; i < stages.Count; i++)
        {
            var skin = stages[i].BodyPositions.Count == body.Positions.Count
                ? stages[i].BodyPositions.Select(p => new Vector3((float)p.X, (float)p.Y, (float)p.Z) * .001f).ToArray() : body.Positions;
            for (int row = 0; row < 2; row++)
            {
                var tile = new Canvas.View(canvas, i * Tile, row * TileHeight, Tile, TileHeight, new(0, 0, crown * .5f),
                    Vector3.Normalize(new(row == 0 ? .35f : -.35f, row == 0 ? 1 : -1, .15f)), crown * 1.12f);
                tile.Mesh(skin, body.Triangles, _ => (.56f, .565f, .58f), 1, Id.Body);
                tile.Mesh(stages[i].Positions, stages[i].Triangles, t => PanelColours[fit.PanelOfTriangle[t] % PanelColours.Length], 1, Id.Cloth);
                tile.Finish(true);
            }
            canvas.Text(i * Tile + 8, 6, 2, stages[i].Name.ToUpperInvariant(), (.1f, .1f, .1f));
        }
        return canvas.Encode();
    }

    public static byte[] Png(GarmentFit fit, GarmentSheetBody body, IClothBodySurface3D surface)
    {
        var canvas = new Canvas(4 * Tile, 2 * (TileHeight + Caption) + 40 + 400);
        var x = fit.Positions;
        var mesh = fit.Mesh;
        int count = mesh.Triangles.Count / 3;
        Vector3 low = new(float.PositiveInfinity), high = new(float.NegativeInfinity);
        foreach (var p in x)
        {
            low = Vector3.Min(low, p);
            high = Vector3.Max(high, p);
        }
        Vector3 centre = (low + high) / 2;
        float height = MathF.Max((high.Z - low.Z) * 1.16f, (high.X - low.X) * 1.12f * TileHeight / Tile);
        // Keep the head in the picture when the garment comes near it: proportions read wrong without it.
        float crown = body.Positions.Max(p => p.Z) + .03f;
        if (crown - high.Z < .35f)
        {
            height = MathF.Max(height, crown - low.Z + .08f);
            centre.Z = crown - height / 2;
        }
        var room = new float[x.Count];
        Parallel.For(0, x.Count, i => room[i] = surface.Query(x[i]).SignedDistance);
        var panel = Enumerable.Range(0, count).Select(t => PanelColours[fit.PanelOfTriangle[t] % PanelColours.Length]).ToArray();
        var tight = Enumerable.Range(0, count).Select(t => Tight(GarmentFitInspection.Strain(mesh, x, t).Stretch)).ToArray();
        var ease = Enumerable.Range(0, count).Select(t => Ease((room[mesh.Triangles[3 * t]] + room[mesh.Triangles[3 * t + 1]]
            + room[mesh.Triangles[3 * t + 2]]) / 3)).ToArray();
        (string Name, Vector3 From)[] views =
            [("FRONT", new(0, 1, .12f)), ("LEFT SIDE", new(-1, .1f, .12f)), ("BACK", new(0, -1, .12f)), ("THREE QUARTER", new(.75f, .8f, .25f))];
        var r = fit.Report;
        canvas.Text(8, 10, 2, fit.Garment.Source.Name.ToUpperInvariant() + "  " + fit.Fabric.Name.ToUpperInvariant()
            + $"  STRETCH P99 {r.ThreadStretch99 * 100:0.0}% MAX {r.ThreadStretchMaximum * 100:0}%  SHEAR MAX {r.ShearDegreesMaximum:0} DEG"
            + $"  SKIN THROUGH {r.SkinThroughMm:0.0} MM  CROSSINGS {r.SelfCrossings}  {(r.Still ? "STILL" : "MOVING")}", (.1f, .1f, .1f));
        Row(0, 0, 4, panel, "");
        Views(1, 0, tight, "TIGHT ", 0, "0-3% GREY  6% YELLOW  12%+ RED");
        Views(1, 2, ease, "ROOM ", 0, "3 MM PURPLE  20 GREEN  60 YELLOW");
        Sections();
        return canvas.Encode();

        void Row(int row, int from, int number, (float, float, float)[] colours, string prefix)
        {
            for (int v = 0; v < number; v++)
            {
                Draw(row, from + v, views[v], colours, prefix, true);
            }
        }

        void Views(int row, int column, (float, float, float)[] colours, string prefix, int _, string legend)
        {
            Draw(row, column, views[0], colours, prefix, false);
            Draw(row, column + 1, views[2], colours, prefix, false);
            canvas.Text(column * Tile + 8, Top(row) + TileHeight + 4, 1, legend, (.25f, .25f, .25f));
        }

        void Draw(int row, int column, (string Name, Vector3 From) view, (float, float, float)[] colours, string prefix, bool lit)
        {
            var tile = new Canvas.View(canvas, column * Tile, Top(row), Tile, TileHeight, centre, Vector3.Normalize(view.From), height);
            tile.Mesh(body.Positions, body.Triangles, _ => (.56f, .565f, .58f), lit ? 1 : .8f, Id.Body);
            tile.Mesh(x, mesh.Triangles, t => colours[t], lit ? 1 : .35f, Id.Cloth);
            tile.Finish(lit);
            canvas.Text(column * Tile + 8, Top(row) + 6, 2, prefix + view.Name, (.1f, .1f, .1f));
        }

        // Horizontal cuts through body and cloth: the number is the average gap in millimetres.
        void Sections()
        {
            for (int column = 0; column < 4; column++)
            {
                float z = high.Z + (low.Z - high.Z) * (.2f + .2f * column);
                int left = column * Tile, top = Top(2);
                float scale = Tile / 620f;
                Vector2 middle = new(left + Tile / 2, top + 215);
                Cut(body.Positions, body.Triangles, z, (.45f, .45f, .47f), 1);
                Cut(x, mesh.Triangles, z, (.15f, .35f, .75f), 1);
                double total = 0;
                int near = 0;
                for (int i = 0; i < x.Count; i++)
                {
                    if (MathF.Abs(x[i].Z - z) < .012f)
                    {
                        total += room[i];
                        near++;
                    }
                }
                canvas.Text(left + 8, top + 6, 2, $"CUT Z {z * 1000:0}", (.1f, .1f, .1f));
                canvas.Text(left + 8, top + 26, 2, near == 0 ? "NO CLOTH" : $"ROOM {total / near * 1000:0} MM", (.15f, .35f, .75f));
                canvas.Text((int)middle.X - 16, top + 384, 1, "FRONT", (.4f, .4f, .4f));

                void Cut(IReadOnlyList<Vector3> points, IReadOnlyList<int> triangles, float at, (float, float, float) colour, int width)
                {
                    for (int t = 0; t < triangles.Count; t += 3)
                    {
                        Span<Vector2> ends = stackalloc Vector2[2];
                        int found = 0;
                        for (int e = 0; e < 3 && found < 2; e++)
                        {
                            Vector3 a = points[triangles[t + e]], b = points[triangles[t + (e + 1) % 3]];
                            if ((a.Z > at) != (b.Z > at))
                            {
                                Vector3 p = a + (b - a) * ((at - a.Z) / (b.Z - a.Z));
                                // Seen from above with the front of the body at the bottom of the tile.
                                ends[found++] = middle + new Vector2(-(p.X - centre.X), p.Y - centre.Y) * 1000 * scale;
                            }
                        }
                        if (found == 2)
                        {
                            canvas.Line(ends[0], ends[1], colour, left, top, left + Tile, top + 400);
                        }
                    }
                }
            }
        }

        static int Top(int row) => 40 + row * (TileHeight + Caption);
    }

    private enum Id : byte { None, Body, Cloth }

    private static (float, float, float) Tight(float strain)
    {
        return Ramp(strain, [(0, (.80f, .81f, .83f)), (.03f, (.80f, .81f, .83f)), (.06f, (.97f, .84f, .25f)), (.12f, (.86f, .16f, .12f))]);
    }

    private static (float, float, float) Ease(float metres)
    {
        return Ramp(metres, [(.003f, (.42f, .20f, .58f)), (.02f, (.25f, .62f, .50f)), (.06f, (.97f, .90f, .45f)), (.12f, (.99f, .97f, .85f))]);
    }

    private static (float, float, float) Ramp(float value, (float At, (float R, float G, float B) Colour)[] stops)
    {
        for (int i = 1; i < stops.Length; i++)
        {
            if (value < stops[i].At)
            {
                float t = Math.Clamp((value - stops[i - 1].At) / (stops[i].At - stops[i - 1].At), 0, 1);
                var (a, b) = (stops[i - 1].Colour, stops[i].Colour);
                return (a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t);
            }
        }
        return stops[^1].Colour;
    }

    private sealed class Canvas(int width, int height)
    {
        private readonly byte[] pixels = Blank(width, height);

        private static byte[] Blank(int width, int height)
        {
            var bytes = new byte[width * height * 3];
            for (int i = 0; i < bytes.Length; i += 3)
            {
                (bytes[i], bytes[i + 1], bytes[i + 2]) = (Byte(Paper.R), Byte(Paper.G), Byte(Paper.B));
            }
            return bytes;
        }

        private static byte Byte(float value) => (byte)Math.Clamp(value * 255 + .5f, 0, 255);

        private void Set(int px, int py, (float R, float G, float B) colour)
        {
            if (px >= 0 && py >= 0 && px < width && py < height)
            {
                int i = (py * width + px) * 3;
                (pixels[i], pixels[i + 1], pixels[i + 2]) = (Byte(colour.R), Byte(colour.G), Byte(colour.B));
            }
        }

        public void Line(Vector2 a, Vector2 b, (float, float, float) colour, int left, int top, int right, int bottom)
        {
            int steps = (int)MathF.Ceiling(MathF.Max(MathF.Abs(b.X - a.X), MathF.Abs(b.Y - a.Y))) + 1;
            for (int i = 0; i <= steps; i++)
            {
                Vector2 p = Vector2.Lerp(a, b, (float)i / steps);
                if (p.X >= left && p.X < right - 1 && p.Y >= top && p.Y < bottom - 1)
                {
                    Set((int)p.X, (int)p.Y, colour);
                    Set((int)p.X + 1, (int)p.Y, colour);
                }
            }
        }

        public void Text(int left, int top, int scale, string text, (float, float, float) colour)
        {
            foreach (char letter in text)
            {
                int index = Letters.IndexOf(letter);
                for (int column = 0; index >= 0 && column < 5; column++)
                {
                    int bits = Convert.ToInt32(Glyphs.Substring(index * 10 + column * 2, 2), 16);
                    for (int row = 0; row < 7; row++)
                    {
                        if ((bits >> row & 1) == 0)
                        {
                            continue;
                        }
                        for (int i = 0; i < scale * scale; i++)
                        {
                            Set(left + column * scale + i % scale, top + row * scale + i / scale, colour);
                        }
                    }
                }
                left += 6 * scale;
            }
        }

        public byte[] Encode()
        {
            using var output = new MemoryStream();
            output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
            byte[] header = new byte[13];
            BinaryPrimitives.WriteInt32BigEndian(header, width);
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
            header[8] = 8;
            header[9] = 2;
            Chunk("IHDR", header);
            using var packed = new MemoryStream();
            using (var stream = new ZLibStream(packed, CompressionLevel.Optimal, true))
            {
                for (int row = 0; row < height; row++)
                {
                    stream.WriteByte(0);
                    stream.Write(pixels, row * width * 3, width * 3);
                }
            }
            Chunk("IDAT", packed.ToArray());
            Chunk("IEND", []);
            return output.ToArray();

            void Chunk(string name, byte[] data)
            {
                byte[] body = [.. System.Text.Encoding.ASCII.GetBytes(name), .. data];
                byte[] number = new byte[4];
                BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
                output.Write(number);
                output.Write(body);
                uint crc = 0xFFFFFFFF;
                foreach (byte value in body)
                {
                    crc ^= value;
                    for (int bit = 0; bit < 8; bit++)
                    {
                        crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
                    }
                }
                BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
                output.Write(number);
            }
        }

        /// <summary>Orthographic tile drawn at twice its size, then averaged down.</summary>
        internal sealed class View
        {
            private const int Over = 2;
            private readonly Canvas canvas;
            private readonly int left, top, w, h;
            private readonly float[] depth;
            private readonly Vector3[] normal;
            private readonly (float R, float G, float B)[] colour;
            private readonly Id[] id;
            private readonly Vector3 centre, toward, right, up;
            private readonly float scale;

            public View(Canvas canvas, int left, int top, int width, int height, Vector3 centre, Vector3 toward, float worldHeight)
            {
                this.canvas = canvas;
                (this.left, this.top, w, h) = (left, top, width * Over, height * Over);
                this.centre = centre;
                this.toward = toward;
                right = Vector3.Normalize(Vector3.Cross(Vector3.UnitZ, toward));
                up = Vector3.Cross(toward, right);
                scale = h / worldHeight;
                depth = new float[w * h];
                Array.Fill(depth, float.NegativeInfinity);
                normal = new Vector3[w * h];
                colour = new (float, float, float)[w * h];
                id = new Id[w * h];
            }

            public void Mesh(IReadOnlyList<Vector3> points, IReadOnlyList<int> triangles, Func<int, (float, float, float)> paint, float shade, Id kind)
            {
                var smooth = new Vector3[points.Count];
                for (int t = 0; t < triangles.Count; t += 3)
                {
                    int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                    Vector3 face = Vector3.Cross(points[b] - points[a], points[c] - points[a]);
                    smooth[a] += face;
                    smooth[b] += face;
                    smooth[c] += face;
                }
                var screen = points.Select(p => new Vector3(w / 2f + Vector3.Dot(p - centre, right) * scale,
                    h / 2f - Vector3.Dot(p - centre, up) * scale, Vector3.Dot(p - centre, toward))).ToArray();
                for (int t = 0; t < triangles.Count; t += 3)
                {
                    int ia = triangles[t], ib = triangles[t + 1], ic = triangles[t + 2];
                    Vector3 a = screen[ia], b = screen[ib], c = screen[ic];
                    float area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
                    if (MathF.Abs(area) < 1e-6f)
                    {
                        continue;
                    }
                    var painted = paint(t / 3);
                    int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X)))), x1 = Math.Min(w - 1, (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))));
                    int y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y)))), y1 = Math.Min(h - 1, (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))));
                    for (int py = y0; py <= y1; py++)
                    {
                        for (int px = x0; px <= x1; px++)
                        {
                            float v = ((px + .5f - a.X) * (c.Y - a.Y) - (py + .5f - a.Y) * (c.X - a.X)) / area;
                            float u = ((b.X - a.X) * (py + .5f - a.Y) - (b.Y - a.Y) * (px + .5f - a.X)) / area;
                            if (u < 0 || v < 0 || u + v > 1)
                            {
                                continue;
                            }
                            float z = a.Z + (b.Z - a.Z) * v + (c.Z - a.Z) * u;
                            int i = py * w + px;
                            if (z <= depth[i])
                            {
                                continue;
                            }
                            depth[i] = z;
                            Vector3 n = smooth[ia] * (1 - u - v) + smooth[ib] * v + smooth[ic] * u;
                            n = Vector3.Normalize(n);
                            normal[i] = Vector3.Dot(n, toward) < 0 ? -n : n;
                            colour[i] = painted;
                            id[i] = kind;
                        }
                    }
                }
                Shade = shade;
            }

            private float Shade { get; set; }

            public void Finish(bool lit)
            {
                Vector3 light = Vector3.Normalize(toward * .55f + up * .75f - right * .75f);
                var image = new (float R, float G, float B)[w * h];
                Parallel.For(0, h, py =>
                {
                    for (int px = 0; px < w; px++)
                    {
                        int i = py * w + px;
                        if (id[i] == Id.None)
                        {
                            image[i] = Paper;
                            continue;
                        }
                        // Darkening by nearby cloth or skin in front: the cue that makes folds readable.
                        float hidden = 0;
                        for (int s = 0; s < 12; s++)
                        {
                            float angle = s * 2.399963f, radius = scale * .004f * (1 + s);
                            int qx = px + (int)(radius * MathF.Cos(angle)), qy = py + (int)(radius * MathF.Sin(angle));
                            if (qx >= 0 && qy >= 0 && qx < w && qy < h)
                            {
                                float rise = depth[qy * w + qx] - depth[i];
                                hidden += rise > .001f ? Math.Clamp(rise / (radius / scale), 0, 1) * (rise < .12f ? 1 : .3f) : 0;
                            }
                        }
                        float ambient = 1 - .75f * hidden / 12;
                        float direct = MathF.Max(0, Vector3.Dot(normal[i], light));
                        float facing = MathF.Max(0, Vector3.Dot(normal[i], toward));
                        float brightness = lit ? ambient * (.30f + .22f * facing + .62f * direct) : ambient * (.62f + .30f * facing + .12f * direct);
                        // A dark line where cloth ends against skin or background.
                        bool rim = false;
                        for (int s = 0; s < 4; s++)
                        {
                            int qx = px + (s == 0 ? 1 : s == 1 ? -1 : 0), qy = py + (s == 2 ? 1 : s == 3 ? -1 : 0);
                            rim |= id[i] == Id.Cloth && qx >= 0 && qy >= 0 && qx < w && qy < h && id[qy * w + qx] != Id.Cloth;
                        }
                        if (rim)
                        {
                            brightness *= .45f;
                        }
                        var c = colour[i];
                        image[i] = (c.R * brightness * 1.15f, c.G * brightness * 1.15f, c.B * brightness * 1.15f);
                    }
                });
                for (int py = 0; py < h / Over; py++)
                {
                    for (int px = 0; px < w / Over; px++)
                    {
                        float r = 0, g = 0, b = 0;
                        for (int s = 0; s < Over * Over; s++)
                        {
                            var c = image[(py * Over + s / Over) * w + px * Over + s % Over];
                            r += MathF.Min(1, c.R);
                            g += MathF.Min(1, c.G);
                            b += MathF.Min(1, c.B);
                        }
                        canvas.Set(left + px, top + py, (r / 4, g / 4, b / 4));
                    }
                }
            }
        }
    }

    private const string Letters = " 0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ.%-/:()+";
    // Five columns per letter, seven rows, lowest bit on top.
    private const string Glyphs = "0000000000" + "3E5149453E" + "00427F4000" + "4261514946" + "2141454B31" + "1814127F10" + "2745454539"
        + "3C4A494930" + "0171090503" + "3649494936" + "064949291E" + "7E1111117E" + "7F49494936" + "3E41414122" + "7F4141221C" + "7F49494941"
        + "7F09090901" + "3E4149497A" + "7F0808087F" + "00417F4100" + "2040413F01" + "7F08142241" + "7F40404040" + "7F020C027F" + "7F0408107F"
        + "3E4141413E" + "7F09090906" + "3E4151215E" + "7F09192946" + "4649494931" + "01017F0101" + "3F4040403F" + "1F2040201F" + "3F4038403F"
        + "6314081463" + "0708700807" + "6151494543" + "0060600000" + "2313086462" + "0808080808" + "2010080402" + "0036360000" + "001C224100"
        + "0041221C00" + "08083E0808";
}
