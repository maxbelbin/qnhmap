using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using System.Xml.Linq;
using AreaQNH;
using vatsys;
using Map = vatsys.DisplayMaps.Map;

internal static partial class Checks
{
    private static int count;
    private static void Check(bool value, string name)
    {
        if (!value) throw new Exception(name);
        count++;
    }

    private static string Regional(string valid, string issue, string text)
    {
        return "<div class='areaqnh min-height'><span class='aq-date valid'>"+valid+
            "</span><span class='aq-date issued'>"+issue+"</span><dl><dt>Area 45:</dt><dd>"+text+"</dd></dl></div>";
    }

    private static XElement NationalPeriod(DateTime start, params string[] lines)
    {
        return new XElement("forecast-period",new XAttribute("start-time-utc",start),
            new XAttribute("end-time-utc",start.AddHours(3)),
            new XElement("text",new XAttribute("type","area_qnh"),lines.Select(line => new XElement("p",line))));
    }

    private static Point? NoFix(string s) { return null; }
    private static readonly Point[] Ring = { new Point(140,-20),new Point(150,-20),
        new Point(150,-10),new Point(140,-10) };

    private static void CheckCacheRecovery(DateTime now, Forecast original)
    {
        var good = new XElement("area",new XAttribute("n",original.Area),new XAttribute("from",original.Start),
            new XAttribute("to",original.End),new XAttribute("issue",original.Issued),original.Text);
        var incomplete = new XElement(good);
        incomplete.Attribute("issue").Remove();
        var badDate = new XElement(good);
        badDate.SetAttributeValue("from","unknown");
        var blank = new XElement(good);
        blank.Value = " ";
        var offset = new XElement(good);
        offset.SetAttributeValue("n",44);
        offset.SetAttributeValue("from","2026-11-01T08:00:00.0000000+10:00");
        var cached = ForecastArchive.ReadRows(new XElement("forecasts",incomplete,good,badDate,blank,offset),now);
        Check(cached.Count == 2 && cached[0].Area == 45 && cached[0].Text == original.Text,
            "Damaged or empty cache rows leave other areas usable offline");
        Check(cached[1].Start == original.Start && cached[1].Start.Kind == DateTimeKind.Utc,
            "Fractional and offset timestamps in an existing cache read back as UTC");
    }

    private static void CheckRefreshWindow()
    {
        var rows = new Forecast[0];
        var scene = new Scene();
        int clicks = 0;
        using (var window = new DetailsWindow(() => scene,() => rows,() => "Checked",() => false,() => "Loading map",() => {
            clicks++;
            var start = DateTime.UtcNow.AddSeconds(3);
            rows = new[] { new Forecast { Area=43,Start=start,Issued=start.AddMinutes(-20),End=start.AddHours(3),Text="1014" } };
        }))
        {
            window.Show();
            System.Windows.Forms.Application.DoEvents();
            var panel = window.Controls.OfType<System.Windows.Forms.TableLayoutPanel>().Single();
            var button = panel.Controls.OfType<GenericButton>().Single();
            var grid = panel.Controls.OfType<System.Windows.Forms.DataGridView>().Single();
            var bulletin = panel.Controls.OfType<TextField>().Single(c => c.AccessibleName=="Selected area bulletin");
            button.PerformClick();
            Check(clicks==1 && grid.Rows.Count==1 && (string)grid.Rows[0].Cells[1].Value=="UPCOMING",
                "Refresh button displays a received future row without a profile map");
            grid.CurrentCell = grid.Rows[0].Cells[0];
            Check(bulletin.Text.Contains("Upcoming from") && bulletin.Text.Contains("1014"),
                "The upcoming row exposes its dated bulletin");
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while ((string)grid.Rows[0].Cells[1].Value=="UPCOMING" && wait.Elapsed.TotalSeconds<8)
            {
                System.Windows.Forms.Application.DoEvents();
                System.Threading.Thread.Sleep(25);
            }
            Check(clicks==1 && (string)grid.Rows[0].Cells[1].Value=="1014" && bulletin.Text.Contains("Issued"),
                "The displayed bulletin becomes current without another click or a map redraw");
        }
    }

    private static void CheckRefreshAfterSplash()
    {
        var folder = Path.Combine(Path.GetTempPath(), "AreaQNH-check-" + Guid.NewGuid().ToString("N"));
        var cache = Path.Combine(folder, "bulletins.xml");
        var handover = DateTime.MinValue;
        int reads = 0;
        Func<string,Action<string>,string> download = (url, progress) => {
            if (url != ForecastFeed.HistoryUrl) throw new IOException("No bulletin from this test source.");
            var now = DateTime.UtcNow;
            int sequence = Interlocked.Increment(ref reads);
            if (sequence == 1) handover = now.AddSeconds(6);
            var start = sequence == 1 ? now.AddMinutes(-30) : handover;
            var end = sequence == 1 ? handover : handover.AddHours(3);
            return new XElement("forecasts", new XElement("area", new XAttribute("n",45),
                new XAttribute("from",start), new XAttribute("to",end), new XAttribute("issue",now),
                (1010 + sequence).ToString(System.Globalization.CultureInfo.InvariantCulture))).ToString();
        };

        try
        {
            AreaQnhPlugin plugin = null;
            using (var splash = new Form())
            {
                splash.Shown += (sender, args) => {
                    plugin = new AreaQnhPlugin(download,cache);
                    splash.BeginInvoke(new MethodInvoker(splash.Close));
                };
                // Ending the last message loop reproduces the gap before vatSys opens the radar window.
                Application.Run(splash);
            }
            plugin.ShowDetails();
            using (var window = Application.OpenForms.OfType<DetailsWindow>().Single())
            {
                var panel = window.Controls.OfType<TableLayoutPanel>().Single();
                var grid = panel.Controls.OfType<DataGridView>().Single();
                var refresh = panel.Controls.OfType<GenericButton>().Single();
                ExpectPressure(grid,refresh,"1011","The startup forecast appears after the splash closes");
                ExpectPressure(grid,refresh,"1012","The automatic check replaces the expired startup forecast");
                refresh.PerformClick();
                ExpectPressure(grid,refresh,"1013","Refresh now fetches a new forecast in the same session");
                window.Close();
            }
            CheckRouteMenu();
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder,true);
        }
    }

    private static void ExpectPressure(DataGridView grid, GenericButton refresh, string pressure, string message)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(15))
        {
            Application.DoEvents();
            if (refresh.Enabled && grid.Rows.Count == 1 && (string)grid.Rows[0].Cells[1].Value == pressure)
            {
                Check(true,message);
                return;
            }
            Thread.Sleep(25);
        }
        Check(false,message);
    }

    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--windows-ui")
        {
            CheckRefreshAfterSplash();
            CheckRefreshWindow();
            CheckFeatureWindows();
            Console.WriteLine(count+" Windows UI checks passed.");
            return;
        }
        if (args.Length == 1 && args[0] == "--wait")
        {
            System.Threading.Thread.Sleep(12000);
            return;
        }
        var utc = new DateTime(2026,10,31,23,0,0,DateTimeKind.Utc);
        string validity = "2200 UTC 31 October 2026 &ndash; 0100 UTC 1 November 2026";
        var f = Bulletin.Parse(Regional(validity,"2130 UTC 31 October 2026","N OF 15S 1011,<br />REST 1015")).Single();
        Check(f.Current(utc) && f.End.Day == 1 && f.End.Month == 11,"Midnight and month rollover");
        var amend = Bulletin.Parse(Regional(validity,"2245 UTC 31 October 2026","N OF 16S 1010, REST 1016")).Single();
        var upcoming = Bulletin.Parse(Regional("0100 UTC - 0400 UTC 1 November 2026","2310 UTC 31 October 2026","1018")).Single();
        const string chart = "{\"validFrom\":null,\"states\":{\"qld\":{\"validText\":\"2200 UTC 31 October 2026 – 0100 UTC 1 November 2026\",\"issuedText\":\"2130 UTC 31 October 2026\"}},\"areas\":{\"45\":{\"state\":\"qld\",\"forecast\":\"N OF 15S 1011,\\nREST 1015\"}}}";
        var chartRows = ForecastFeed.FromChart(chart);
        Check(chartRows.Single().Current(utc) && chartRows[0].Text==f.Text,"Regional chart validity and multiline forecast");
        int calls=0;
        var fallback = ForecastFeed.Fetch(() => utc,new[]{45},url => {
            calls++;
            if (url!=ForecastFeed.ProfileUrl) throw new System.Net.WebException("HTTP 403");
            return chart;
        });
        Check(calls==4 && Bulletin.Active(fallback.Rows,utc)[45].Text==f.Text && fallback.Status[0].Contains("403"),
            "Blocked Bureau request recovers through the profile service");
        calls=0;
        var primary = ForecastFeed.Fetch(() => utc,new[]{45},url => {
            calls++; return Regional(validity,"2130 UTC 31 October 2026","1015");
        });
        Check(calls==1 && primary.Rows.Single().Text=="1015","Complete current Bulletin needs one request");
        var missing = Regional(validity,"2130 UTC 31 October 2026","&nbsp;<br />") +
            Regional(validity,"2130 UTC 31 October 2026","1017").Replace("Area 45:","Area 44:") +
            Regional(validity,"2130 UTC 31 October 2026","1018").Replace("Area 45:","Area 98765432100:");
        var gaps = ForecastFeed.Fetch(() => utc,new[]{44,45},url => url == Bulletin.Url ? missing : chart);
        var filled = Bulletin.Active(gaps.Rows,utc);
        Check(filled.Count == 2 && filled[44].Text == "1017" && filled[45].Text == f.Text,
            "A blank Bureau row uses the profile feed and an invalid area ID leaves its neighbours intact");
        var twoPeriods = ForecastFeed.Fetch(() => utc,new[]{45},url => url==Bulletin.Url ?
            Regional("0100 UTC - 0400 UTC 1 November 2026","2310 UTC 31 October 2026","1018") : chart);
        Check(twoPeriods.Rows.Count==2 && Bulletin.Active(twoPeriods.Rows,utc)[45].Text==f.Text &&
            Bulletin.Active(twoPeriods.Rows,f.End)[45].Text=="1018","Early-issued primary can use still-current fallback");
        var xml = new XElement("product",new XElement("amoc",new XElement("identifier","IDY40000"),
            new XElement("issue-time-utc",amend.Issued)),new XElement("forecast",
            new XElement("area",new XAttribute("description","AREA 45"),new XAttribute("type","aviation-area"),
                NationalPeriod(f.Start,"N OF 16S 1010,","REST 1016")))).ToString();
        var requested = new List<string>();
        var bureauOnly = ForecastFeed.Fetch(() => utc,new[]{45},url => {
            requested.Add(url);
            return url == Bulletin.Url ? Regional("0100 UTC - 0400 UTC 1 November 2026","2310 UTC 31 October 2026","1018") : xml;
        });
        var bureauRows = bureauOnly.Rows.ToArray();
        Check(requested.SequenceEqual(new[]{Bulletin.Url,ForecastFeed.HistoryUrl,ForecastFeed.NationalUrl}) &&
            Bulletin.CurrentOrUpcoming(bureauRows,utc)[45].Text == amend.Text &&
            Bulletin.Active(bureauRows,f.End.AddTicks(-1))[45].Text == amend.Text &&
            Bulletin.Active(bureauRows,f.End)[45].Text == "1018","Recover a current split from Bureau XML and switch at 01:00Z");
        Check(Bulletin.NextTransition(bureauRows,f.End.AddMilliseconds(-3),f.End.AddSeconds(2)) == f.End,
            "Redraw on the boundary even if the next map tick would be later");
        bool invalidXml = false;
        try { ForecastFeed.FromNationalProduct(xml.Replace("IDY40000","IDY00000")); }
        catch (FormatException) { invalidXml = true; }
        Check(invalidXml,"An unrelated Bureau product cannot supply QNH");
        var archive = new XElement("forecasts",new[]{f,amend,upcoming}.Select(row => new XElement("area",
            new XAttribute("n",row.Area),new XAttribute("from",row.Start),new XAttribute("to",row.End),
            new XAttribute("issue",row.Issued),row.Text))).ToString();
        requested.Clear();
        var fromArchive = ForecastFeed.Fetch(() => utc,new[]{45},url => {
            requested.Add(url);
            return url == Bulletin.Url ? Regional("0100 UTC - 0400 UTC 1 November 2026","2310 UTC 31 October 2026","1018") : archive;
        });
        var restored = fromArchive.Rows.ToArray();
        Check(requested.SequenceEqual(new[]{Bulletin.Url,ForecastFeed.HistoryUrl}) &&
            Bulletin.CurrentOrUpcoming(restored,utc)[45].Text == amend.Text &&
            Bulletin.Active(restored,f.End.AddTicks(-1))[45].Text == amend.Text &&
            Bulletin.Active(restored,f.End)[45].Text == "1018",
            "A fresh install retrieves the active amendment from Air Oceanic and promotes the queued issue at its start");
        var bothExpired = ForecastFeed.Fetch(() => f.End,new[]{45},url=>url==Bulletin.Url ?
            Regional(validity,"2130 UTC 31 October 2026","1015") : chart);
        Check(Bulletin.Active(bothExpired.Rows,f.End).Count==0,"An expired fallback never becomes current");
        var coldStart = new DateTime(2026,12,1,0,57,0,DateTimeKind.Utc);
        const string decemberWindow = "0100 UTC - 0400 UTC 1 December 2026";
        const string decemberIssue = "0041 UTC 1 December 2026";
        var december = Bulletin.Parse(Regional(decemberWindow,decemberIssue,"1012")).Single();
        var downloaded = new[] { december };
        Check(Bulletin.Active(downloaded,coldStart).Count==0 && Bulletin.CurrentOrUpcoming(downloaded,coldStart)[45]==december,
            "An early bulletin remains readable in details before the scope may use it");
        Check(Bulletin.CurrentOrUpcoming(downloaded,december.Start)[45].Current(december.Start) &&
            Bulletin.Active(downloaded,december.Start)[45]==december,"The stored bulletin activates at 01:00 UTC");
        Check(Bulletin.CurrentOrUpcoming(downloaded,december.End).Count==0,"The details table removes expired bulletins");
        var noMap = ForecastFeed.Fetch(() => december.Start,new int[0],url => url==Bulletin.Url ?
            Regional(decemberWindow,decemberIssue,"1012") : chart);
        Check(noMap.Status.Count==4 && Bulletin.Active(noMap.Rows,december.Start)[45].Text=="1012",
            "A refresh before map initialisation can obtain current pressures");
        Check(Bulletin.CurrentOrUpcoming(new[] { f,upcoming },utc)[45]==f,
            "A current forecast takes priority over an upcoming bulletin in details");
        var bothFail = ForecastFeed.Fetch(() => utc,new[]{45},url=>"<html>no service</html>");
        Check(bothFail.Rows.Count==0 && bothFail.Status.Count==4,"All source errors available to controller");
        var merged = Bulletin.Merge(new[]{amend},new[]{f,upcoming},utc);
        Check(Bulletin.Active(merged,utc)[45].Text == amend.Text,"Older fetch cannot undo an amendment");
        Check(Bulletin.Active(merged,f.End)[45] == upcoming,"Future issue activates at inclusive start");
        Check(!Bulletin.Active(merged,upcoming.End).Any(),"Exclusive expiry");
        var pending = new Forecast { Area=f.Area, Start=f.Start, End=f.End, Issued=utc.AddMinutes(2), Text="1019" };
        var versions = Bulletin.Merge(new[]{f,amend},new[]{f,pending},utc);
        Check(versions.Count == 3 && Bulletin.Active(versions,utc)[45] == amend,
            "Pending same-period amendment keeps the latest usable pressure and deduplicates repeated downloads");
        Check(Bulletin.Active(versions,pending.Issued)[45] == pending,
            "Same-period amendment takes effect at its issue time");
        CheckCacheRecovery(utc,f);
        CheckRoute();
        CheckWatched();
        Check(Bulletin.Parse(Regional("2200 UTC - 0100 UTC 1 November 2026","2130 UTC 31 October 2026","1002"))[0].Start == f.Start,
            "Shared end date across midnight");
        Check(Bulletin.Parse(Regional("2200 UTC 31 October 2026 - 0100 UTC","2130 UTC 31 October 2026","1002"))[0].End == f.End,
            "Shared start date across midnight");
        var malformed = Regional("bogus","invalid","1025");
        Check(Bulletin.Parse(malformed + Regional(validity,"2130 UTC 31 October 2026","1012")).Count == 1,
            "Malformed regional dates isolated");
        bool rejected = false;
        try { Bulletin.Parse("<html>service temporarily unavailable</html>"); } catch (FormatException) { rejected = true; }
        Check(rejected,"Unavailable page rejected");

        var north = new Zone(45,new Point(144,-12),Ring);
        var south = new Zone(45,new Point(144,-18),Ring);
        var split = Overlay.Make(north,f.Text,NoFix);
        Check(split.Caption == "1011" && split.Labels.Single().Value=="1015" && split.Labels[0].At.Y < -15,"Northern and REST value");
        Check(Overlay.Make(south,f.Text,NoFix).Caption=="1015","Southern anchor");
        Check(split.Lines.All(s=>Math.Abs(s.A.Y+15)<1e-7 && Geometry.Contains(Ring,s.Mid)),"Clipped parallel");
        var multi = Overlay.Make(north,"BETWEEN 13S AND 17S 1008, S OF 17S 1005, REST 1011",NoFix);
        Check(multi.Caption=="1011" && multi.Paths.Count==2 && multi.Labels.Count==2,"Three partitions");
        Check(multi.Labels.Single(x=>x.Value=="1008").At.Y > -17 && multi.Labels.Single(x=>x.Value=="1008").At.Y < -13,"BETWEEN placement");
        var bent = new Dictionary<string,Point> {{"AAA",new Point(141,-17)},{"BBB",new Point(146,-16)},{"CCC",new Point(149,-18)}};
        var b = Overlay.Make(north,"N OF CCC/BBB/AAA 998, REST 1001",s=>bent[s]);
        Check(b.Caption=="998" && b.Paths.Single().Length==3,"Reversed bent fix path, three-digit QNH");
        var decimalPoint = Locations.Path("1530S14415E/160000S1450000E",north,NoFix)[0];
        Check(decimalPoint.X==144.25 && decimalPoint.Y==-15.5,"Compact coordinate formats");
        var unknown = Overlay.Make(north,"E OF YBAD/ABC 1011, REST 1014",NoFix);
        Check(unknown.Lines.Count==0 && unknown.Caption.StartsWith("SPLIT ") && unknown.Note.Contains("YBAD"),"Unresolved location");
        Check(Overlay.Make(north,"1016 UNTIL 2300, THEN 1010",NoFix).Caption=="SEE TOOLS","Unsupported time qualifier");
        var concave = new[] {new Point(0,0),new Point(4,0),new Point(4,4),new Point(3,4),
            new Point(3,1),new Point(1,1),new Point(1,4),new Point(0,4)};
        var strokes = Cut.OnScope(new[]{new Point(1.5,2),new Point(2.5,2)},concave,Geometry.Edges(concave).ToArray()).ToArray();
        Check(strokes.Length==2 && strokes.All(s=>Geometry.Contains(concave,s.Mid)),"Concave rendered polygon produces disjoint strokes");

        // The host constructor initialises the whole vatSys MMI. Supply its public map
        // collections directly for a standalone test of the plugin update path.
        var hostMap = (Map)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(Map));
        hostMap.Name = "QNH_AREA";
        hostMap.Labels = new List<Map.Label>();
        hostMap.Lines = new List<Map.Line>();
        hostMap.Labels.Add(new Map.Label { Name="Area 45",Location=new Coordinate(-12d,144d) });
        var outline = new Map.Line { Name="QNH_AREA_45" };
        outline.Points.AddRange(Ring.Select(p=>new Coordinate(p.Y,p.X))); hostMap.Lines.Add(outline);
        Func<Scene,Forecast,Scene> change = (old,row) => AreaQnhPlugin.BuildScene(hostMap,old,
            row==null ? new Dictionary<int,Forecast>() : new Dictionary<int,Forecast>{{45,row}}, row == null ? utc : row.EffectiveFrom,(key,near)=>null);
        var futureOnly = new Dictionary<int,Forecast>{{45,upcoming}};
        var waiting = AreaQnhPlugin.BuildScene(hostMap,new Scene(),futureOnly,f.End.AddMinutes(-4),(key,near)=>null);
        var started = AreaQnhPlugin.BuildScene(hostMap,waiting,futureOnly,f.End,(key,near)=>null);
        Check(waiting.Areas[0].Forecast == null && waiting.Areas[0].Drawing.Caption == "NEXT 0100Z" &&
            waiting.Areas[0].Drawing.Paths.Count == 0 && started.Areas[0].Drawing.Caption == "1018",
            "Future-only startup shows the UTC start on the scope and switches to the pressure at validity");
        Check(AreaQnhPlugin.NextCheck(new[]{upcoming},f.End.AddMinutes(-20),new[]{45}) == f.End.AddMinutes(-15),
            "Missing current coverage retries while an upcoming issue is queued");
        var v1 = change(new Scene(),f);
        var v2 = change(v1,amend);
        Check(v1.Areas[0].Drawing.Lines.All(s=>s.Mid.Y == -15) && v2.Areas[0].Drawing.Lines.All(s=>s.Mid.Y == -16) &&
            v2.Areas[0].Drawing.Caption == "1010","Amendment replaces old line and labels");
        Check(ReferenceEquals(change(v2,amend),v2),"Identical update leaves scene intact");
        var shifted = new Forecast { Area=45,Start=amend.Start,End=amend.End,Issued=amend.Issued.AddMinutes(1),
            Text="N OF 17S 1010, REST 1016" };
        var moved = change(v2,shifted).Areas[0].Drawing;
        Check(moved.Caption=="1010" && moved.Paths.Count==1 && moved.Lines.All(s=>s.Mid.Y == -17),
            "Boundary moves even when both pressures remain the same");
        var adjusted = new Forecast { Area=45,Start=f.Start,End=f.End,Issued=amend.Issued.AddMinutes(2),
            Text="N OF 16S 1009, REST 1015" };
        var labelsOnly = change(v2,adjusted).Areas[0].Drawing;
        Check(labelsOnly.Caption=="1009" && labelsOnly.Labels.Single().Value=="1015" &&
            labelsOnly.Lines.All(s=>s.Mid.Y == -16),"Pressure change on an unchanged boundary");
        var v3 = change(v2,upcoming);
        Check(v3.Areas[0].Drawing.Paths.Count==0 && v3.Areas[0].Drawing.Labels.Count==0 && v3.Areas[0].Drawing.Caption=="1018",
            "Single QNH clears all old split geometry");
        var empty = change(v2,null);
        Check(empty.Areas[0].Drawing.Caption=="NO DATA" && empty.Areas[0].Drawing.Paths.Count==0,"Expiry clears the scene");
        Check(hostMap.Lines.Count==1 && hostMap.Labels.Count==1,"Stock map preserved");
        Check(AreaQnhPlugin.PollInterval == TimeSpan.FromMinutes(30),"30-minute network interval");
        Check(AreaQnhPlugin.NextCheck(new[]{f},f.End.AddMinutes(-4)) == f.End,
            "A check just before expiry fetches the next bulletin at the handover");
        Check(AreaQnhPlugin.NextCheck(new[]{f,upcoming},f.End.AddMinutes(-4)) == f.End.AddMinutes(26),
            "Known successor is activated without an extra download");
        bool applied = false;
        var partial = ForecastFeed.Fetch(() => utc,new[]{45,46},url => {
            if (url == Bulletin.Url) return Regional(validity,"2130 UTC 31 October 2026","1015");
            Check(applied,"Valid Bureau pressures publish before a missing region waits for fallback");
            throw new TimeoutException("Profile deadline");
        },rows => applied = Bulletin.Active(rows,utc)[45].Text == "1015");
        Check(applied && partial.Rows.Count == 1 && partial.Status.Last().Contains("deadline"),
            "Timeout in second source leaves an available pressure visible");
        var clip = new SharpDX.RectangleF(0,0,1000,1000);
        Func<Point,SharpDX.Vector2> screen = pos => new SharpDX.Vector2((float)(pos.X-139)*65,(float)(-pos.Y-9)*65);
        var drawn = new List<string>();
        string error = Scope.Draw(v1,utc,clip,12,7,screen,line => { throw new Exception("stroke failed"); },
            (label,x,y) => drawn.Add(label));
        Check(error.Contains("Area 45") && drawn.Contains("1011") && drawn.Contains("1015"),
            "Failed split stroke still renders both pressures");
        int strokesDrawn = 0;
        Scope.Draw(v1,utc,new SharpDX.RectangleF(800,0,100,100),12,7,screen,line => strokesDrawn++,
            (label,x,y) => {});
        Check(strokesDrawn == 0,"An off-screen zone sends no boundary strokes to the renderer");
        Scope.Draw(v1,utc,new SharpDX.RectangleF(200,380,40,20),12,7,screen,line => strokesDrawn++,
            (label,x,y) => {});
        Check(strokesDrawn > 0,"A split crossing the viewport draws even with every zone vertex outside it");
        drawn.Clear();
        Scope.Draw(v1,f.End,clip,12,7,screen,line => { throw new Exception("Expired split rendered"); },
            (label,x,y) => drawn.Add(label));
        Check(drawn.SequenceEqual(new[]{"NO DATA"}),"Expired pressures and boundaries disappear even during a fetch");
        Check(DetailsWindow.Summary(v1.Areas[0]) == "1011 / 1015","Details window lists both pressures");
        var onBoundary = Overlay.Make(new Zone(45,new Point(145,-15),Ring),f.Text,NoFix);
        Check(onBoundary.Caption == "1011/1015" && onBoundary.Labels.Count == 2,
            "Both pressures appear under an area number lying on the split");
        drawn.Clear();
        var neighbour = new ZoneView { Zone = new Zone(46,new Point(144,-12.22),Ring), Forecast = f,
            Drawing = new AreaDrawing { Caption = "1009" } };
        Scope.Draw(new Scene { Areas = new[]{v1.Areas[0],neighbour} },utc,clip,12,7,screen,line => {},
            (label,x,y) => drawn.Add(label));
        Check(drawn.Contains("1011") && drawn.Contains("1009"),"Each visible area number gets its pressure row");
        Check(typeof(DetailsWindow).IsSubclassOf(typeof(BaseForm)),"Native vatSys details form");
        var boundaryNow = f.End.AddSeconds(-1);
        int rolloverCalls = 0;
        var handover = ForecastFeed.Fetch(() => boundaryNow,new[]{45},url => {
            rolloverCalls++;
            boundaryNow = f.End.AddSeconds(1);
            return url == Bulletin.Url ? Regional(validity,"2130 UTC 31 October 2026","1015") :
                chart.Replace("2200 UTC 31 October 2026 – 0100 UTC 1 November 2026","0100 UTC - 0400 UTC 1 November 2026");
        });
        Check(rolloverCalls == 4 && Bulletin.Active(handover.Rows,boundaryNow).ContainsKey(45),
            "Crossing expiry during a request checks the fallback using the completion time");
        string assembly = System.Reflection.Assembly.GetExecutingAssembly().Location;
        bool windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
        string launcher = windows ? assembly : System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
        string arguments = windows ? "--wait" : "\"" + assembly + "\" --wait";
        var child = new System.Diagnostics.ProcessStartInfo(launcher,arguments) { UseShellExecute = false, CreateNoWindow = true };
        bool timedOut = false;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try { SystemForecastClient.Run(child,350); }
        catch (TimeoutException) { timedOut = true; }
        Check(timedOut && watch.Elapsed < TimeSpan.FromSeconds(4),"Stalled downloader is terminated by its wall-clock deadline");
        Console.WriteLine(count+" checks passed.");
    }
}
