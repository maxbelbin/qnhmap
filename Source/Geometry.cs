using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace AreaQNH
{
    // Coordinates are longitude (X), latitude (Y). Split construction is local to a single zone.
    internal struct Point
    {
        internal readonly double X, Y;
        internal Point(double x, double y) { X = x; Y = y; }
        public static Point operator +(Point a, Point b) { return new Point(a.X + b.X, a.Y + b.Y); }
        public static Point operator -(Point a, Point b) { return new Point(a.X - b.X, a.Y - b.Y); }
        public static Point operator *(Point p, double k) { return new Point(p.X * k, p.Y * k); }
        internal double Cross(Point b) { return X * b.Y - Y * b.X; }
        internal double Dot(Point b) { return X * b.X + Y * b.Y; }
    }

    internal struct Segment
    {
        internal readonly Point A, B;
        internal Segment(Point a, Point b) { A = a; B = b; }
        internal Point Mid { get { return (A + B) * 0.5; } }
    }

    internal sealed class Zone
    {
        internal readonly int Number;
        internal readonly Point Anchor;
        internal readonly Point[] Ring;
        internal readonly Segment[] Edges;
        internal readonly double West, East, South, North, LongitudeScale;

        internal Zone(int n, Point anchor, IEnumerable<Point> ring)
        {
            Number = n; Anchor = anchor; Ring = ring.ToArray();
            West = Ring.Min(p => p.X); East = Ring.Max(p => p.X);
            South = Ring.Min(p => p.Y); North = Ring.Max(p => p.Y);
            LongitudeScale = Math.Cos((North + South) * Math.PI / 360);
            Edges = Geometry.Edges(Ring).ToArray();
        }

        internal double Clearance(Point p, IEnumerable<Segment> segments)
        {
            double best = double.MaxValue;
            foreach (var s in segments)
            {
                Point a = s.A - p, b = s.B - s.A;
                a = new Point(a.X * LongitudeScale, a.Y);
                b = new Point(b.X * LongitudeScale, b.Y);
                double length = b.Dot(b);
                double t = length == 0 ? 0 : Math.Max(0, Math.Min(1, -a.Dot(b) / length));
                Point d = a + b * t;
                best = Math.Min(best, d.Dot(d));
            }
            return best;
        }
    }

    internal static class Geometry
    {
        internal const double Epsilon = 1e-9;

        internal static IEnumerable<Segment> Edges(Point[] ring)
        {
            for (int i = 0; i < ring.Length; i++)
            {
                var a = ring[i]; var b = ring[(i + 1) % ring.Length];
                if ((a - b).Dot(a - b) > Epsilon * Epsilon) yield return new Segment(a, b);
            }
        }

        internal static bool Contains(Point[] ring, Point p)
        {
            bool inside = false;
            for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
            {
                Point a = ring[i], b = ring[j];
                if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) *
                    (p.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
            }
            return inside;
        }

        internal static bool Intersects(Segment a, Segment b, out double t)
        {
            Point r = a.B - a.A, s = b.B - b.A;
            double det = r.Cross(s);
            t = 0;
            if (Math.Abs(det) < Epsilon) return false;
            Point d = b.A - a.A;
            t = d.Cross(s) / det;
            double u = d.Cross(r) / det;
            return t >= -Epsilon && t <= 1 + Epsilon && u >= -Epsilon && u <= 1 + Epsilon;
        }

        // Splitting at every crossing also handles concave zone outlines.
        internal static List<Segment> Clip(Segment s, Point[] ring, Segment[] edges)
        {
            var ts = new List<double> { 0, 1 };
            foreach (var e in edges)
            {
                double t;
                if (Intersects(s, e, out t)) ts.Add(Math.Max(0, Math.Min(1, t)));
            }
            ts.Sort();
            var pieces = new List<Segment>();
            for (int i = 1; i < ts.Count; i++)
            {
                if (ts[i] - ts[i - 1] < Epsilon) continue;
                var piece = new Segment(s.A + (s.B - s.A) * ts[i - 1], s.A + (s.B - s.A) * ts[i]);
                if (Contains(ring, piece.Mid)) pieces.Add(piece);
            }
            return pieces;
        }
    }

    internal sealed class Cut
    {
        private readonly Point[] leftRing;
        internal readonly Point[] Fixes;
        internal readonly List<Segment> Inside = new List<Segment>();
        private readonly Point chord;

        private static Point Extend(Point end, Point next, double left, double right, double bottom, double top)
        {
            Point d = end - next;
            double tx = Math.Abs(d.X) < Geometry.Epsilon ? double.PositiveInfinity :
                ((d.X > 0 ? right : left) - end.X) / d.X;
            double ty = Math.Abs(d.Y) < Geometry.Epsilon ? double.PositiveInfinity :
                ((d.Y > 0 ? top : bottom) - end.Y) / d.Y;
            return end + d * Math.Min(tx, ty);
        }

        // Native vatSys zone edges are straight in the current scope projection.
        // Project the published fixes first, then trim each stroke to that same outline.
        internal static IEnumerable<Segment> OnScope(Point[] fixes, Point[] ring, Segment[] edges)
        {
            var all = ring.Concat(fixes).ToArray();
            double l = all.Min(p => p.X)-2, r = all.Max(p => p.X)+2;
            double b = all.Min(p => p.Y)-2, t = all.Max(p => p.Y)+2;
            int end = fixes.Length-1;
            var path = new List<Point> { Extend(fixes[0], fixes[1], l, r, b, t) };
            path.AddRange(fixes);
            path.Add(Extend(fixes[end], fixes[end-1], l, r, b, t));
            for (int i = 1; i < path.Count; i++)
                foreach (var s in Geometry.Clip(new Segment(path[i-1],path[i]),ring,edges))
                    yield return s;
        }

        internal Cut(Point[] points, Zone z)
        {
            Fixes = points;
            for (int i = 1; i < points.Length; i++)
                if ((points[i] - points[i-1]).Dot(points[i] - points[i-1]) < 1e-12)
                    throw new FormatException("Consecutive boundary fixes coincide.");
            double left = Math.Min(z.West, points.Min(p => p.X)) - 2;
            double right = Math.Max(z.East, points.Max(p => p.X)) + 2;
            double bottom = Math.Min(z.South, points.Min(p => p.Y)) - 2;
            double top = Math.Max(z.North, points.Max(p => p.Y)) + 2;
            int last = points.Length - 1;
            var start = Extend(points[0], points[1], left, right, bottom, top);
            var end = Extend(points[last], points[last-1], left, right, bottom, top);
            var path = new List<Point> { start }; path.AddRange(points); path.Add(end);
            chord = points[last] - points[0];
            for (int i = 1; i < path.Count; i++)
            {
                var s = new Segment(path[i-1], path[i]);
                for (int j = 1; j < i-1; j++)
                {
                    double t;
                    if (Geometry.Intersects(s, new Segment(path[j-1], path[j]), out t))
                        throw new FormatException("Boundary crosses itself.");
                }
                Inside.AddRange(Geometry.Clip(s, z.Ring, z.Edges));
            }
            if (Inside.Count == 0) throw new FormatException("Boundary misses the area.");
            // Close counter-clockwise along an enclosing rectangle. Its interior is the
            // left side of the oriented polyline, including at bends and outside its end fixes.
            double w = right - left, h = top - bottom, loop = 2 * (w + h);
            Func<Point,double> distance = p => {
                if (Math.Abs(p.Y-bottom) < 1e-7) return p.X-left;
                if (Math.Abs(p.X-right) < 1e-7) return w+p.Y-bottom;
                if (Math.Abs(p.Y-top) < 1e-7) return w+h+right-p.X;
                return 2*w+h+top-p.Y;
            };
            var corners = new[] { new Point(left,bottom), new Point(right,bottom),
                new Point(right,top), new Point(left,top) };
            double from = distance(end);
            Func<Point,double> ahead = p => (distance(p) - from + loop) % loop;
            path.AddRange(corners.Where(c => ahead(c) > 1e-8 && ahead(c) < ahead(start)-1e-8).OrderBy(ahead));
            leftRing = path.ToArray();
        }

        internal bool OnLeft(Point p) { return Geometry.Contains(leftRing, p); }

        internal bool LeftFor(string compass, Zone z)
        {
            var d = new Point(compass.Contains("E") ? 1 : compass.Contains("W") ? -1 : 0,
                compass.Contains("N") ? 1 : compass.Contains("S") ? -1 : 0);
            double sign = new Point(chord.X * z.LongitudeScale, chord.Y).Cross(d);
            if (Math.Abs(sign) < 1e-7) throw new FormatException("Ambiguous compass side.");
            return sign > 0;
        }
    }

    internal static class Locations
    {
        private static readonly Regex Pair = new Regex(@"^(\d{2}(?:\d{2})?(?:\d{2})?(?:\.\d+)?)([NS])(\d{3}(?:\d{2})?(?:\d{2})?(?:\.\d+)?)([EW])$");

        private static double Degrees(string s, int whole, char hemisphere)
        {
            int digits = s.Split('.')[0].Length;
            double value;
            if (digits == whole) value = double.Parse(s, CultureInfo.InvariantCulture);
            else
            {
                value = int.Parse(s.Substring(0, whole));
                string rest = s.Substring(whole);
                double minutes = double.Parse(digits == whole+2 ? rest : rest.Substring(0,2), CultureInfo.InvariantCulture);
                double seconds = digits == whole+4 ? double.Parse(rest.Substring(2), CultureInfo.InvariantCulture) : 0;
                if (minutes >= 60 || seconds >= 60) throw new FormatException("Invalid minutes or seconds.");
                value += minutes / 60 + seconds / 3600;
            }
            if (value > (whole == 2 ? 90 : 180)) throw new FormatException("Coordinate out of range.");
            return hemisphere == 'S' || hemisphere == 'W' ? -value : value;
        }

        internal static Point[] Path(string spec, Zone z, Func<string,Point?> resolve)
        {
            if (Regex.IsMatch(spec, @"^\d{2}(?:\d{2})?(?:\.\d+)?[NS]$"))
            {
                double y = Degrees(spec.Substring(0,spec.Length-1), 2, spec.Last());
                return new[] { new Point(z.West,y), new Point(z.East,y) };
            }
            if (Regex.IsMatch(spec, @"^\d{3}(?:\d{2})?(?:\.\d+)?[EW]$"))
            {
                double x = Degrees(spec.Substring(0,spec.Length-1), 3, spec.Last());
                return new[] { new Point(x,z.South), new Point(x,z.North) };
            }
            var result = new List<Point>();
            foreach (var item in spec.Split('/'))
            {
                var m = Pair.Match(item);
                Point? p;
                if (m.Success) p = new Point(Degrees(m.Groups[3].Value,3,m.Groups[4].Value[0]),
                    Degrees(m.Groups[1].Value,2,m.Groups[2].Value[0]));
                else p = resolve(item);
                if (!p.HasValue) throw new FormatException("Unknown location " + item + ".");
                // Reject distant same-name fixes from worldwide navigation data.
                var span = Math.Max(z.East-z.West, z.North-z.South) + 2;
                if (p.Value.X < z.West-span || p.Value.X > z.East+span ||
                    p.Value.Y < z.South-span || p.Value.Y > z.North+span)
                    throw new FormatException("Location outside the area vicinity: " + item + ".");
                result.Add(p.Value);
            }
            if (result.Count < 2) throw new FormatException("A boundary needs two locations.");
            return result.ToArray();
        }
    }
}
