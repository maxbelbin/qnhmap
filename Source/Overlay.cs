using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace AreaQNH
{
    internal sealed class ExtraLabel
    {
        internal Point At;
        internal string Value;
    }

    internal sealed class AreaDrawing
    {
        internal string Caption, Note;
        internal Func<Point,string> PressureAt;
        internal readonly List<Point[]> Paths = new List<Point[]>();
        internal readonly List<Segment> Lines = new List<Segment>();
        internal readonly List<ExtraLabel> Labels = new List<ExtraLabel>();
    }

    internal static class Overlay
    {
        internal const string Pressure = @"(?:[89]\d{2}|10\d{2}|1100)";
        private const string Path = @"[A-Z0-9./]+";
        private static readonly Regex Single = new Regex("^" + Pressure + "$");
        private static readonly Regex Side = new Regex(@"^(N|NE|E|SE|S|SW|W|NW) OF (" + Path + @")$");
        private static readonly Regex Between = new Regex(@"^BETWEEN (" + Path + ") AND (" + Path + ")$");

        internal static AreaDrawing Make(Zone zone, string raw, Func<string,Point?> resolve)
        {
            string text = Regex.Replace(raw.Trim().TrimEnd('='), @"\s*/\s*", "/").Trim();
            if (Single.IsMatch(text)) return new AreaDrawing { Caption = text, PressureAt = p => text };
            try { return Divide(zone, text, resolve); }
            catch (FormatException e)
            {
                // Do not promote a REST value to the whole zone, or show ambiguous numbers as local QNH.
                var parts = text.Split(',').Select(p => Regex.Match(p.Trim(),
                    @"^(?:(?:N|NE|E|SE|S|SW|W|NW) OF .+|BETWEEN .+ AND .+|REST) (" + Pressure + ")$")).ToArray();
                string caption = parts.Length > 1 && parts.All(p => p.Success)
                    ? "SPLIT " + string.Join("/",parts.Select(p => p.Groups[1].Value).Distinct()) + "*"
                    : "SEE TOOLS";
                return new AreaDrawing { Caption = caption, Note = e.Message };
            }
        }

        private static AreaDrawing Divide(Zone zone, string text, Func<string,Point?> resolve)
        {
            var cuts = new Dictionary<string,Cut>();
            Func<string,Cut> boundary = spec => {
                var reverse = string.Join("/", spec.Split('/').Reverse());
                var key = string.CompareOrdinal(spec, reverse) <= 0 ? spec : reverse;
                Cut cut;
                if (!cuts.TryGetValue(key, out cut))
                {
                    cut = new Cut(Locations.Path(spec, zone, resolve), zone);
                    cuts.Add(key, cut);
                }
                return cut;
            };
            var conditions = new List<Func<Point,bool>>();
            var values = new List<string>();
            int rest = -1;
            foreach (string part in text.Split(','))
            {
                var m = Regex.Match(part.Trim(), @"^(.+?)\s+(" + Pressure + ")$");
                if (!m.Success) throw new FormatException("Unrecognised forecast wording.");
                string region = m.Groups[1].Value;
                values.Add(m.Groups[2].Value);
                if (region == "REST")
                {
                    if (rest >= 0) throw new FormatException("Multiple REST clauses.");
                    rest = conditions.Count;
                    conditions.Add(null);
                    continue;
                }
                var side = Side.Match(region);
                var between = Between.Match(region);
                if (side.Success)
                {
                    var cut = boundary(side.Groups[2].Value);
                    bool left = cut.LeftFor(side.Groups[1].Value, zone);
                    conditions.Add(p => cut.OnLeft(p) == left);
                }
                else if (between.Success)
                {
                    var a = boundary(between.Groups[1].Value);
                    var b = boundary(between.Groups[2].Value);
                    if (a == b) throw new FormatException("Coincident BETWEEN boundaries.");
                    bool aSide = a.OnLeft(b.Inside[0].Mid), bSide = b.OnLeft(a.Inside[0].Mid);
                    conditions.Add(p => a.OnLeft(p) == aSide && b.OnLeft(p) == bSide);
                }
                else throw new FormatException("Unrecognised subdivision or time qualifier.");
            }
            if (values.Count < 2 || cuts.Count == 0) throw new FormatException("Incomplete subdivision.");
            var allCuts = cuts.Values.ToArray();
            for (int i = 0; i < allCuts.Length; i++)
            for (int j = 0; j < i; j++)
            foreach (var a in allCuts[i].Inside)
            foreach (var b in allCuts[j].Inside)
            {
                double t;
                if (Geometry.Intersects(a,b,out t)) throw new FormatException("Intersecting subdivision boundaries.");
            }

            Func<Point,int> classify = p => {
                int found = -1;
                for (int i = 0; i < conditions.Count; i++)
                    if (conditions[i] != null && conditions[i](p))
                    {
                        if (found >= 0) throw new FormatException("Overlapping subdivision descriptions.");
                        found = i;
                    }
                if (found >= 0) return found;
                if (rest < 0) throw new FormatException("Unassigned region.");
                return rest;
            };

            var drawing = new AreaDrawing();
            drawing.Paths.AddRange(allCuts.Select(c => c.Fixes));
            drawing.Lines.AddRange(allCuts.SelectMany(c => c.Inside));
            var obstacles = zone.Edges.Concat(drawing.Lines).ToArray();
            var scores = Enumerable.Repeat(-1d, values.Count).ToArray();
            var places = new Point[values.Count];
            Action<Point> consider = p => {
                if (!Geometry.Contains(zone.Ring, p)) return;
                int region = classify(p);
                double score = zone.Clearance(p, obstacles);
                if (score > scores[region]) { scores[region] = score; places[region] = p; }
            };
            // Place one value well inside each portion, away from boundary strokes.
            const int cells = 55;
            for (int x = 0; x < cells; x++)
            for (int y = 0; y < cells; y++)
                consider(new Point(zone.West + (x+.5)*(zone.East-zone.West)/cells,
                    zone.South + (y+.5)*(zone.North-zone.South)/cells));
            // Probe both sides of short clipped segments to catch narrow slivers.
            foreach (var s in drawing.Lines)
            {
                Point d = s.B-s.A;
                Point normal = new Point(-d.Y,d.X)*(1 / Math.Sqrt(d.Dot(d)));
                foreach (double offset in new[] { .0001, .002, .02 })
                {
                    consider(s.Mid + normal*offset);
                    consider(s.Mid - normal*offset);
                }
            }
            if (scores.Any(v => v < 0)) throw new FormatException("Could not locate every forecast portion.");
            drawing.PressureAt = p => values[classify(p)];
            int primary = -1;
            if (Geometry.Contains(zone.Ring,zone.Anchor) && zone.Clearance(zone.Anchor, drawing.Lines) > .000001)
                primary = classify(zone.Anchor);
            drawing.Caption = primary < 0 ? string.Join("/",values.Distinct()) : values[primary];
            for (int i = 0; i < values.Count; i++)
                if (i != primary) drawing.Labels.Add(new ExtraLabel { At = places[i], Value = values[i] });
            return drawing;
        }
    }
}
