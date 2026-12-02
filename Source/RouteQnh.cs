using System;
using System.Collections.Generic;
using System.Linq;
using vatsys;

namespace AreaQNH
{
    internal sealed class RouteCrossing
    {
        internal string ToFix, Qnh;
        internal double Distance;
        internal DateTime? Eta;
        internal int? Area;
        internal Forecast Bulletin;
    }

    // One lookup per map/bulletin snapshot. Reuse the scope's decoded subdivisions.
    internal sealed class RouteQnh
    {
        private readonly ZoneView[] areas;
        private readonly ILookup<int,Forecast> bulletins;
        private readonly Dictionary<Forecast,AreaDrawing> drawings = new Dictionary<Forecast,AreaDrawing>();
        private readonly Func<string,Coordinate,Point?> resolve;

        internal RouteQnh(Scene scene, Forecast[] rows, Func<string,Coordinate,Point?> resolve)
        {
            areas = scene.Areas;
            bulletins = rows.OrderBy(f => f.Issued).ToLookup(f => f.Area);
            this.resolve = resolve;
        }

        private AreaDrawing Drawing(ZoneView area, Forecast forecast)
        {
            if (AreaQnhPlugin.SameForecast(area.Forecast,forecast)) return area.Drawing;
            if (!drawings.TryGetValue(forecast,out var drawing))
            {
                drawing = AreaQnhPlugin.DrawForecast(area.Zone,forecast,resolve);
                drawings.Add(forecast,drawing);
            }
            return drawing;
        }

        private static bool Near(Zone z, Point a, Point b)
        {
            return Math.Min(a.X,b.X) <= z.East && Math.Max(a.X,b.X) >= z.West &&
                Math.Min(a.Y,b.Y) <= z.North && Math.Max(a.Y,b.Y) >= z.South;
        }

        private static bool OnBoundary(Zone z, Point p, IEnumerable<Segment> edges)
        {
            return z.Clearance(p,edges) <= 1e-14;
        }

        private static void AddCrossings(List<double> stops, Segment route, IEnumerable<Segment> edges)
        {
            var direction = route.B - route.A;
            foreach (var edge in edges)
            {
                if (Geometry.Intersects(route,edge,out double t))
                {
                    if (t > 0 && t < 1) stops.Add(t);
                }
                else if (Math.Abs(direction.Cross(edge.A-route.A)) < Geometry.Epsilon &&
                    Math.Abs(direction.Cross(edge.B-route.A)) < Geometry.Epsilon)
                {
                    // Travel along a boundary can begin or end part-way through this chord.
                    double length = direction.Dot(direction);
                    if (length == 0) continue;
                    foreach (var end in new[] {edge.A,edge.B})
                    {
                        double fraction = (end-route.A).Dot(direction)/length;
                        if (fraction > 0 && fraction < 1) stops.Add(fraction);
                    }
                }
            }
        }

        private static DateTime? TimeAt(DateTime? start, DateTime? end, double fraction)
        {
            if (fraction == 0) return start;
            if (fraction == 1) return end;
            if (!start.HasValue || !end.HasValue) return null;
            return start.Value.AddTicks((long)Math.Round((end.Value-start.Value).Ticks*fraction));
        }

        private static DateTime? Estimate(RouteFix fix, DateTime? start, DateTime now, double miles, double speed)
        {
            var eto = fix.Eto.Kind == DateTimeKind.Local ? fix.Eto.ToUniversalTime() : DateTime.SpecifyKind(fix.Eto,DateTimeKind.Utc);
            if (fix.Eto != DateTime.MaxValue && eto > (start ?? now)) return eto;
            if (miles == 0) return start;
            if (fix.GroundSpeed > 0 && !double.IsInfinity(fix.GroundSpeed)) speed = fix.GroundSpeed;
            if (!start.HasValue || !(speed > 0) || double.IsInfinity(speed)) return null;
            double hours = miles/speed;
            return hours < (DateTime.MaxValue-start.Value).TotalHours ? start.Value.AddHours(hours) : (DateTime?)null;
        }

        private static void Record(List<RouteCrossing> rows, string fix, double distance, DateTime? eta, int? area, string qnh, Forecast bulletin)
        {
            var last = rows.LastOrDefault();
            if (last != null && last.Area == area && last.Qnh == qnh) return;
            rows.Add(new RouteCrossing { ToFix=fix, Distance=distance, Eta=eta, Area=area, Qnh=qnh, Bulletin=bulletin });
        }

        private static ZoneView Locate(IEnumerable<ZoneView> candidates, Point p, out string status)
        {
            ZoneView found = null;
            foreach (var area in candidates)
            {
                var zone = area.Zone;
                if (!Near(zone,p,p)) continue;
                if (OnBoundary(zone,p,zone.Edges)) { status = "Area boundary"; return null; }
                if (!Geometry.Contains(zone.Ring,p)) continue;
                if (found != null) { status = "Overlapping areas"; return null; }
                found = area;
            }
            status = found == null ? "Outside mapped areas" : null;
            return found;
        }

        private string Pressure(ZoneView area, Point p, DateTime? at, out Forecast forecast)
        {
            forecast = null;
            if (!at.HasValue) return "ETA unknown";
            forecast = bulletins[area.Zone.Number].LastOrDefault(f => f.Current(at.Value));
            if (forecast == null) return "No valid forecast";
            var drawing = Drawing(area,forecast);
            if (drawing.PressureAt == null) return "See bulletin";
            if (OnBoundary(area.Zone,p,drawing.Lines)) return "Split boundary";
            try { return drawing.PressureAt(p); }
            catch (FormatException) { return "See bulletin"; }
        }

        private void AtPoint(List<RouteCrossing> rows, string fix, Point p, double miles, DateTime? eta)
        {
            var area = Locate(areas,p,out var status);
            Forecast forecast = null;
            var qnh = status ?? Pressure(area,p,eta,out forecast);
            Record(rows,fix,miles,eta,area?.Zone.Number,qnh,forecast);
        }

        private void TraceChord(List<RouteCrossing> rows, string fix, Segment chord, double miles, double length,
            DateTime? start, DateTime? end)
        {
            if (length <= 0) return;
            var delta = chord.B-chord.A;
            var candidates = areas.Where(a => Near(a.Zone,chord.A,chord.B)).ToArray();
            var stops = new List<double> { 0,1 };
            var borders = new List<double>();
            foreach (var area in candidates)
            {
                AddCrossings(borders,chord,area.Zone.Edges);
                if (!start.HasValue || !end.HasValue) continue;
                foreach (var f in bulletins[area.Zone.Number])
                {
                    if (f.End <= start || f.EffectiveFrom > end) continue;
                    // Validity and amendments can change pressure before the next geographic crossing.
                    foreach (var t in new[] {f.EffectiveFrom,f.End})
                        if (t > start && t < end) stops.Add((double)(t-start.Value).Ticks/(end.Value-start.Value).Ticks);
                    AddCrossings(borders,chord,Drawing(area,f).Lines);
                }
            }
            // Adjacent profile polygons can spell a shared vertex in DMS and rounded
            // decimal degrees. Coalesce sub-metre spatial crossings, keeping UTC transitions exact.
            const double sameBorderNm = 0.0001;
            borders.Sort();
            double lastBorder = 0;
            foreach (double border in borders)
            {
                if ((border-lastBorder)*length <= sameBorderNm || (1-border)*length <= sameBorderNm) continue;
                stops.Add(border);
                lastBorder = border;
            }
            stops.Sort();
            double previous = 0;
            foreach (double next in stops)
            {
                if (next-previous < Geometry.Epsilon) continue;
                double mid = (previous+next)/2;
                var p = chord.A+delta*mid;
                var area = Locate(candidates,p,out var status);
                var midTime = TimeAt(start,end,mid);
                Forecast forecast = null;
                var qnh = status ?? Pressure(area,p,midTime,out forecast);
                Record(rows,fix,miles+length*previous,midTime.HasValue ? TimeAt(start,end,previous) : null,area?.Zone.Number,qnh,forecast);
                previous = next;
            }
        }

        internal List<RouteCrossing> Trace(AircraftRoute flight, DateTime now)
        {
            var rows = new List<RouteCrossing>();
            var from = flight.Position;
            if (from == null || areas.Length == 0) return rows;
            double miles = 0;
            DateTime? start = now;
            AtPoint(rows,"Present position",AreaQnhPlugin.ToPoint(from),miles,start);
            foreach (var fix in flight.Fixes)
            {
                double length = Conversions.CalculateDistance(from,fix.Location);
                if (double.IsNaN(length) || length < 0) break;
                var end = Estimate(fix,start,now,length,flight.GroundSpeed);
                // Follow vatSys great-circle legs. Only the short chord between successive points is planar.
                int steps = Math.Max(1,(int)Math.Ceiling(length/20));
                var p = AreaQnhPlugin.ToPoint(from);
                for (int i = 0; i < steps && length > Geometry.Epsilon; i++)
                {
                    double a = (double)i/steps, b = (double)(i+1)/steps;
                    var q = AreaQnhPlugin.ToPoint(Conversions.CalculateLLFromFractionOfRoute(from,fix.Location,b));
                    var ta = TimeAt(start,end,a);
                    var tb = TimeAt(start,end,b);
                    if (Math.Abs(q.X-p.X) > 180)
                    {
                        // Split at the antimeridian so a Pacific leg never cuts across Australia on the map plane.
                        double edge = p.X > 0 ? 180 : -180;
                        double width = q.X+2*edge-p.X;
                        double part = Math.Abs(width) < Geometry.Epsilon ? 0 : (edge-p.X)/width;
                        var seam = new Point(edge,p.Y+(q.Y-p.Y)*part);
                        var time = TimeAt(ta,tb,part);
                        TraceChord(rows,fix.Name,new Segment(p,seam),miles+length*a,length/steps*part,ta,time);
                        TraceChord(rows,fix.Name,new Segment(new Point(-edge,seam.Y),q),miles+length*(a+part/steps),length/steps*(1-part),time,tb);
                    }
                    else TraceChord(rows,fix.Name,new Segment(p,q),miles+length*a,length/steps,ta,tb);
                    p = q;
                }
                miles += length;
                from = fix.Location;
                start = end;
            }
            if (flight.Fixes.Count != 0)
                AtPoint(rows,flight.Fixes.Last().Name,AreaQnhPlugin.ToPoint(from),miles,start);
            return rows;
        }
    }
}
