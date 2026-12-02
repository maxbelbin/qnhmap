using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using vatsys.Plugin;
using System.Windows.Forms;
using AreaQNH;
using vatsys;
using HostSegment = vatsys.FDP2.FDR.ExtractedRoute.Segment;

internal static partial class Checks
{
    private static Forecast Issue(int area, DateTime start, DateTime end, string text)
    {
        return new Forecast { Area=area, Start=start, End=end, Issued=start.AddMinutes(-20), Text=text };
    }

    private static ZoneView Rectangle(int number, double west, double east)
    {
        return new ZoneView { Zone = new Zone(number,new Point((west+east)/2,0),new[] {
            new Point(west,-3),new Point(east,-3),new Point(east,3),new Point(west,3) }) };
    }

    private static AircraftRoute Flight(double from, double to, DateTime eto)
    {
        var route = new AircraftRoute { Callsign="OCI123", Position=new Coordinate(0d,from) };
        route.Fixes.Add(new RouteFix { Name="NEXT", Location=new Coordinate(0d,to), Eto=eto });
        return route;
    }

    private static void CheckRoute()
    {
        var now = new DateTime(2026,12,2,23,40,0,DateTimeKind.Utc);
        var split = Issue(41,now,now.AddHours(3),"W OF 132E 1012, REST 1015");
        var adjacent = Issue(42,now,now.AddHours(3),"1015");
        var map = new Scene { Areas=new[] {Rectangle(41,130,134),Rectangle(42,134,139)} };
        var leg = Flight(131,138,now.AddHours(1));
        Func<Forecast[],RouteQnh> lookup = forecasts => new RouteQnh(map,forecasts,(key,near) => null);
        var chart = lookup(new[] {split,adjacent});
        var rows = chart.Trace(leg,now);
        Check(rows.Select(r => r.Qnh).SequenceEqual(new[] {"1012","1015","1015"}) &&
            rows.Select(r => r.Area).SequenceEqual(new int?[] {41,41,42}),"One leg crosses a split and an area with identical pressure");
        Check(rows[0].Distance == 0 && rows[0].Eta == now && rows[0].ToFix == "Present position" &&
            Math.Abs(rows[1].Distance-60) < .04 && Math.Abs(rows[2].Distance-180) < .04 &&
            Math.Abs((rows[2].Eta.Value-now).TotalMinutes-60*3d/7) < .01 && rows[2].Eta.Value.Day==3 &&
            rows[2].ToFix=="NEXT" && rows[2].Bulletin==adjacent,"Distances and estimates along a leg spanning UTC midnight");

        leg.Fixes.Add(new RouteFix { Name="RETURN", Location=leg.Position, Eto=now.AddHours(2) });
        rows = chart.Trace(leg,now);
        Check(rows.Count==5 && rows.Last().Qnh=="1012" && rows.Last().ToFix=="RETURN" &&
            Math.Abs(rows.Last().Distance-780)<.1,"Returning through a split retains cumulative track miles");

        var first = Issue(41,now,now.AddMinutes(12),"1013");
        var queued = Issue(41,now.AddMinutes(15),now.AddMinutes(24),"W OF 132E 1006, REST 1017");
        var amended = Issue(41,queued.Start,queued.End,"1019");
        amended.Issued=now.AddMinutes(18);
        var change = lookup(new[] {first,queued,amended}).Trace(Flight(131,133,now.AddMinutes(30)),now);
        Check(change.Select(r=>r.Qnh).SequenceEqual(new[]{"1013","No valid forecast","1017","1019","No valid forecast"}) &&
            change[2].Bulletin==queued && change[3].Bulletin==amended && change.Last().Bulletin==null,
            "Queued split, gap, amendment and exclusive expiry are evaluated at crossing time");
        Check(change[1].Eta==first.End && change[2].Eta==queued.Start && change[3].Eta==amended.Issued &&
            Math.Abs(change[1].Distance-48)<.04,"Validity changes get their own UTC times and distances");

        var shortFlight = Flight(131,132,first.End);
        var atEnd = lookup(new[] {first}).Trace(shortFlight,now);
        Check(atEnd.Last().Qnh=="No valid forecast" && atEnd.Last().Eta==first.End,"An issue expiring exactly at destination is displayed as expired");
        var untimed = Flight(131,138,DateTime.MaxValue);
        var unknown = chart.Trace(untimed,now);
        Check(unknown[0].Qnh=="1012" && unknown.Skip(1).All(r=>r.Qnh=="ETA unknown" && !r.Eta.HasValue && r.Bulletin==null) &&
            unknown.Last().Area==42,"With no prediction or groundspeed only present position takes a pressure");
        untimed.GroundSpeed=420;
        var estimated = chart.Trace(untimed,now);
        Check(estimated.Count==3 && Math.Abs((estimated[2].Eta.Value-now).TotalMinutes-180d/7)<.02,
            "Radar groundspeed gives a crossing estimate when the host ETO is its missing-value sentinel");
        untimed.Fixes[0].GroundSpeed=300;
        Check(Math.Abs((chart.Trace(untimed,now)[2].Eta.Value-now).TotalMinutes-36)<.01,"Leg groundspeed overrides the aircraft fallback");

        var boundary = new AircraftRoute { Position=new Coordinate(-1d,134d) };
        boundary.Fixes.Add(new RouteFix { Name="NORTH",Location=new Coordinate(1d,134d),Eto=now.AddMinutes(10) });
        Check(chart.Trace(boundary,now).Single().Qnh=="Area boundary","A leg on a shared edge never picks an arbitrary area");
        boundary.Position=new Coordinate(-1d,132d); boundary.Fixes[0].Location=new Coordinate(1d,132d);
        Check(chart.Trace(boundary,now).Single().Qnh=="Split boundary","A leg following the split reports the boundary");
        Check(chart.Trace(Flight(179,-179,now.AddHours(1)),now).Single().Qnh=="Outside mapped areas",
            "Antimeridian travel cannot cross Australian zones by longitude wraparound");
        var unresolved=Issue(41,now,now.AddHours(1),"N OF BAD/UNKNOWN 1010, REST 1015");
        var ambiguous=lookup(new[]{unresolved}).Trace(shortFlight,now).Single();
        Check(ambiguous.Qnh=="See bulletin" && ambiguous.Bulletin==unresolved,"Unresolved subdivisions retain their own bulletin");

        var roundedEdges = new Scene { Areas=new[]{Rectangle(41,130,134),Rectangle(42,134.00000004,139)} };
        var rounded = new RouteQnh(roundedEdges,new[]{split,adjacent},(key,near)=>null);
        Check(rounded.Trace(Flight(131,138,now.AddHours(1)),now).Select(r=>r.Area).SequenceEqual(new int?[]{41,41,42}),
            "Different coordinate precision on a shared profile edge produces one area crossing");

        var thin=Rectangle(43,134.02,134.03);
        var thinMap=new Scene { Areas=new[]{thin} };
        var narrow=new RouteQnh(thinMap,new[]{Issue(43,now,now.AddHours(3),"998")},(key,near)=>null);
        Check(narrow.Trace(Flight(133,136,now.AddHours(1)),now).Select(r=>r.Qnh)
            .SequenceEqual(new[]{"Outside mapped areas","998","Outside mapped areas"}),"Sub-mile zones between waypoints remain visible");

        var concave=new ZoneView { Zone=new Zone(44,new Point(130.5,1),new[] {
            new Point(130,-2),new Point(135,-2),new Point(135,2),new Point(134,2),
            new Point(134,-1),new Point(131,-1),new Point(131,2),new Point(130,2) }) };
        var doubleEntry=new RouteQnh(new Scene { Areas=new[]{concave}},new[]{Issue(44,now,now.AddHours(3),"1001")},(key,near)=>null);
        Check(doubleEntry.Trace(Flight(129,136,now.AddHours(1)),now).Select(r=>r.Qnh)
            .SequenceEqual(new[]{"Outside mapped areas","1001","Outside mapped areas","1001","Outside mapped areas"}),
            "One leg can leave and re-enter a concave area");
        Check(chart.Trace(AircraftRoute.FromTrack(null),now).Count==0 &&
            AircraftRoute.FromTrack(null).Status.Contains("Select"),"Empty selection clears the route");

        Func<string,HostSegment> point = name => new HostSegment(null) { Type=HostSegment.SegmentTypes.WAYPOINT,
            Intersection=new Airspace2.Intersection(name,new Coordinate(-15d,145d)), ETONoEvent=now.AddHours(1) };
        var track=new AircraftRoute();
        track.ReadRemaining(new[] {point("PASSED"),new HostSegment(null){Type=HostSegment.SegmentTypes.TRIAL},
            point("NEXT"),new HostSegment(null){Type=HostSegment.SegmentTypes.WAYPOINT,ParseFailed=true},point("AFTER")},0);
        Check(track.Fixes.Single().Name=="NEXT" && track.Fixes.Single().Eto==now.AddHours(1) && track.Status.Contains("resolved"),
            "Use remaining host waypoints, omit trial points and stop at the first discontinuity");
    }

    private static void CheckWatched()
    {
        var now = new DateTime(2026,12,2,9,0,0,DateTimeKind.Utc);
        var original = Issue(45,now.AddMinutes(-2),now.AddMinutes(10),"1015");
        var next = Issue(45,original.End,original.End.AddHours(1),"1012");
        var watches = new WatchedAreas(null);
        watches.Set(45,true,null,now);
        var available = new[]{original,next};
        Check(!watches.Observe(available,now) && !watches.Observe(available,original.End.AddTicks(-1)),
            "Starting a watch and receiving a future publication are quiet");
        Check(watches.Observe(available,original.End) && watches.Snapshot.Recent(45,original.End).Message=="1015 → 1012 hPa",
            "The pinned area announces its pressure change at validity");
        var reissue=Issue(45,next.Start,next.End,"1012");
        reissue.Issued=next.Start.AddSeconds(1);
        Check(!watches.Observe(new[]{reissue},reissue.Issued) && watches.Snapshot.Changes[45].Until==original.End+WatchedAreas.HighlightTime &&
            watches.Snapshot.Recent(45,original.End+WatchedAreas.HighlightTime)==null,"A reissue cannot renew a watch alert");
        Check(watches.Observe(new[]{reissue},original.End.AddMinutes(2)) && watches.Snapshot.Changes.Count==0,
            "The renderer is notified when the two-minute highlight expires");
        Check(WatchChange.Describe(" N OF AAA/BBB   1013, REST 1010", "REST 1010, N OF BBB / AAA 1013=")==null &&
            WatchChange.Describe("S OF 17S 1015, REST 1017","N OF 17S 1017, REST 1015")==null &&
            WatchChange.Describe("BETWEEN 12S AND 13S 1013, REST 1010","REST 1010, BETWEEN 13S AND 12S 1013")==null,
            "Equivalent paths, opposing compass clauses, BETWEEN, spacing and clause order stay quiet");
        Check(WatchChange.Describe("N OF 15S 1011, REST 1010","N OF 16S 1011, REST 1010")=="Split boundary changed" &&
            WatchChange.Describe("N OF 16S 1011, REST 1010","N OF 16S 1012, REST 1010")=="1011 → 1012 hPa" &&
            WatchChange.Describe("1010","N OF 15S 1011, REST 1010")=="Split added" &&
            WatchChange.Describe("N OF 15S 1011, REST 1010","1010")=="Split removed","Split changes distinguish geography from pressure");
        watches.Set(45,false,reissue,reissue.Issued);
        Check(!watches.Observe(available,now) && watches.Snapshot.Changes.Count==0,"Unpinning clears pending and future alerts");

        watches.Set(45,true,original,now);
        watches.Observe(new[]{next},next.Start);
        var sample = new Scene { Watches=watches, Areas=new[]{new ZoneView { Zone=Rectangle(45,130,136).Zone,
            Forecast=next,Drawing=Overlay.Make(Rectangle(45,130,136).Zone,next.Text,NoFix) }}};
        var labels=new List<string>();
        Action<DateTime> draw = when => Scope.Draw(sample,when,new SharpDX.RectangleF(0,0,500,500),12,7,
            p=>new SharpDX.Vector2(200,200),s=>{},(v,x,y)=>labels.Add(v));
        draw(next.Start);
        Check(labels.SequenceEqual(new[]{"1012","1015 → 1012 hPa"}),"An active watch change appears below the normal scope pressure");
        labels.Clear(); draw(next.Start.AddMinutes(2));
        Check(labels.SequenceEqual(new[]{"1012"}),"An expired scope change disappears without hiding pressure");

        var folder=Path.Combine(Path.GetTempPath(),"AreaQNH-watches-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path=Path.Combine(folder,"watched-areas.txt");
            File.WriteAllLines(path,new[]{"bad","43","","43"});
            var first=new WatchedAreas(path);
            var second=new WatchedAreas(path);
            first.Set(45,true,null,now);
            second.Set(46,true,null,now);
            second.Set(43,false,null,now);
            var restored=new WatchedAreas(path);
            Check(restored.Snapshot.Areas.SetEquals(new[]{45,46}) && !restored.Observe(available,now) &&
                restored.Snapshot.Changes.Count==0 && !Directory.GetFiles(folder,"*.tmp").Any(),
                "Saved pins survive restarts and concurrent instances, while bad lines and old alerts do not");
        }
        finally { Directory.Delete(folder,true); }
    }

    private static void CheckRouteMenu()
    {
        var items=(List<CustomToolStripMenuItem>)typeof(MMI).GetField("PluginMenuItems",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
        var menus=items.Where(m=>m.Category==CustomToolStripMenuItemCategory.Tools && m.Item.Text=="QNH along route").ToArray();
        Check(menus.Length==2 && menus.Any(m=>m.Window==CustomToolStripMenuItemWindowType.Main) &&
            menus.Any(m=>m.Window==CustomToolStripMenuItemWindowType.ASD),"The main and ASD Tools menus register QNH along route");
        var saved=AreaQnhPlugin.Current;
        var selection=MMI.SelectedTrack;
        try
        {
            // Supply flight data directly, without starting the host's network connection.
            var flight=(FDP2.FDR)FormatterServices.GetUninitializedObject(typeof(FDP2.FDR));
            flight.Callsign="OCI701";
            flight.PredictedPosition=new FDP2.FDR.PositionPrediction { Location=new Coordinate(0d,131d), Groundspeed=300 };
            flight.ParsedRoute=new FDP2.FDR.ExtractedRoute(flight) { SuspendEvents=true };
            flight.ParsedRoute.Add(new HostSegment(flight.ParsedRoute) { Type=HostSegment.SegmentTypes.WAYPOINT,
                Intersection=new Airspace2.Intersection("NEXT",new Coordinate(0d,137d)), ETONoEvent=DateTime.UtcNow.AddMinutes(40) });
            var track=(Track)FormatterServices.GetUninitializedObject(typeof(Track));
            track.UpdateTrack(flight,Track.TrackTypes.TRACK_TYPE_ADSC);
            Check(AircraftRoute.FromTrack(track).Fixes.Single().Name=="NEXT","An ADS-C selection reads its flight plan and predicted position");
            var radar=(RDP.RadarTrack)FormatterServices.GetUninitializedObject(typeof(RDP.RadarTrack));
            radar.CoupledFDR=flight; radar.LatLong=new Coordinate(0d,132d); radar.GroundSpeed=375;
            track.UpdateTrack(radar,Track.TrackTypes.TRACK_TYPE_RADAR);
            MMI.SelectedTrack=track;
            Check(AircraftRoute.FromTrack(track).Position.Equals(radar.LatLong) && AircraftRoute.FromTrack(track).GroundSpeed==375,
                "A coupled radar target uses its measured position and groundspeed");
            AreaQnhPlugin.Current=new Scene { Areas=new[] {Rectangle(45,130,134)} };
            menus[0].Item.PerformClick();
            menus[1].Item.PerformClick();
            using (var route=Application.OpenForms.OfType<RouteWindow>().Single())
            {
                var panel=route.Controls.OfType<TableLayoutPanel>().Single();
                var grid=panel.Controls.OfType<DataGridView>().Single();
                Check(panel.Controls.OfType<TextLabel>().Single().Text.Contains("OCI701") && grid.Rows.Count==2 &&
                    (string)grid.Rows[0].Cells[4].Value=="1013","Both menu items open the same live route window for the selected track");
                route.Close();
            }
        }
        finally { MMI.SelectedTrack=selection; AreaQnhPlugin.Current=saved; }
    }

    private static void CheckFeatureWindows()
    {
        var now=DateTime.UtcNow;
        var rows=new[]{Issue(41,now.AddMinutes(-2),now.AddHours(1),"1014"),Issue(42,now.AddMinutes(-2),now.AddHours(1),"1016")};
        var scene=new Scene();
        var watches=new WatchedAreas(null);
        using (var window=new DetailsWindow(()=>scene,()=>rows,()=>"Checked",()=>false,()=>"Loaded",()=>{},watches))
        {
            window.Show(); Application.DoEvents();
            var panel=window.Controls.OfType<TableLayoutPanel>().Single();
            var grid=panel.Controls.OfType<DataGridView>().Single();
            var filter=panel.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<CheckBox>().Single();
            grid.CurrentCell=grid.Rows[1].Cells["Watch"];
            Check(panel.Controls.OfType<TextField>().Single(c=>c.AccessibleName=="Selected area bulletin").Text.Contains("Area 42"),
                "Changing the current cell immediately displays the newly selected area");
            typeof(DataGridView).GetMethod("OnCellContentClick",BindingFlags.Instance|BindingFlags.NonPublic)
                .Invoke(grid,new object[]{new DataGridViewCellEventArgs(grid.Columns["Watch"].Index,1)});
            Check((int)grid.Rows[0].Cells[0].Value==42 && (int)grid.CurrentRow.Cells[0].Value==42 &&
                (bool)grid.Rows[0].Cells["Watch"].Value,"The Watch cell pins and reorders the selected area without losing selection");
            filter.Checked=true;
            Check(grid.Rows.Count==1 && (int)grid.Rows[0].Cells[0].Value==42,"Watched only filters the visible rows");
            rows=new[] {rows[0],Issue(42,now.AddMinutes(-1),now.AddHours(1),"1013")};
            watches.Observe(rows,DateTime.UtcNow);
            filter.Checked=false; filter.Checked=true;
            Check(grid.Rows[0].Cells[5].Value as string=="1016 → 1013 hPa" &&
                panel.Controls.OfType<TextField>().Single(c=>c.AccessibleName=="Selected area bulletin").Text.Contains("Previously: 1016"),
                "Watch text and previous wording reach the controller");
            typeof(Control).GetMethod("OnKeyDown",BindingFlags.Instance|BindingFlags.NonPublic)
                .Invoke(grid,new object[]{new KeyEventArgs(Keys.Space)});
            Check(grid.Rows.Count==0 && !watches.Snapshot.Areas.Any(),"Space unpins an area in the filtered view");
        }

        scene=new Scene { Areas=new[]{Rectangle(41,130,134),Rectangle(42,134,139)} };
        var flight=Flight(131,137,now.AddMinutes(30));
        using (var window=new RouteWindow(()=>scene,()=>rows,()=>flight,(key,near)=>null))
        {
            window.Show(); Application.DoEvents();
            var panel=window.Controls.OfType<TableLayoutPanel>().Single();
            var grid=panel.Controls.OfType<DataGridView>().Single();
            var label=panel.Controls.OfType<TextLabel>().Single();
            Check(grid.Rows.Count==2 && label.Text.Contains("OCI123") && (string)grid.Rows[1].Cells[4].Value=="1013",
                "Route form displays selected aircraft and a mid-leg area crossing");
            grid.CurrentCell=grid.Rows[1].Cells[0];
            Check(panel.Controls.OfType<TextField>().Single().Text.Contains("Area 42"),"The crossing opens its own bulletin");
            flight=AircraftRoute.FromTrack(null);
            window.UpdateView();
            Check(grid.Rows.Count==0 && label.Text.Contains("Select") && panel.Controls.OfType<TextField>().Single().Text=="",
                "Changing selection clears the previous aircraft, estimates and bulletin");
            flight=Flight(136,137,now.AddMinutes(10)); flight.Callsign="OCI456";
            window.UpdateView();
            Check(grid.Rows.Count==1 && label.Text.Contains("OCI456") && (int.Parse((string)grid.Rows[0].Cells[3].Value)==42),
                "The same open window follows a second aircraft");
        }
    }
}
