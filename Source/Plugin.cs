using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;
using vatsys;
using vatsys.Plugin;
using Map = vatsys.DisplayMaps.Map;

[assembly: AssemblyTitle("Area QNH for vatSys")]
[assembly: AssemblyVersion("0.1.3.0")]
[assembly: AssemblyFileVersion("0.1.3.0")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("AreaQNH.Checks")]

namespace AreaQNH
{
    internal sealed class ZoneView
    {
        internal Zone Zone;
        internal Forecast Forecast;
        internal AreaDrawing Drawing;
    }

    internal sealed class Scene
    {
        internal Map Map;
        internal ZoneView[] Areas = new ZoneView[0];
    }

    [Export(typeof(IPlugin))]
    public sealed class AreaQnhPlugin : IPlugin
    {
        internal static volatile Scene Current = new Scene();
        private readonly object wake = new object();
        private volatile bool stopping;
        private volatile bool checking;
        private List<Forecast> forecasts = new List<Forecast>();
        internal static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(30);
        private DateTime nextFetch;
        private bool refreshRequested;
        private bool cacheRead;
        private volatile string sourceStatus = "Waiting for the Bureau forecast.";
        private string renderStatus = "";
        private volatile string mapStatus = "Waiting for the Australia profile.";
        private DetailsWindow details;
        private static readonly string CachePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "vatSys", "AreaQNH", "bulletins.xml");

        public string Name { get { return "Area QNH"; } }

        public AreaQnhPlugin()
        {
            AddDetailsMenu(CustomToolStripMenuItemWindowType.Main);
            AddDetailsMenu(CustomToolStripMenuItemWindowType.ASD);
            try { Scope.Install(); }
            catch (Exception e)
            {
                renderStatus = "Scope integration unavailable: " + e.GetBaseException().Message;
                Errors.Add(new Exception(renderStatus, e), Name);
            }
            Application.ApplicationExit += (s,e) => {
                lock (wake) { stopping = true; Monitor.Pulse(wake); }
            };
            new Thread(Run) { IsBackground = true, Name = "Area QNH forecasts" }.Start();
        }

        private void AddDetailsMenu(CustomToolStripMenuItemWindowType window)
        {
            var item = new ToolStripMenuItem("Area QNH details");
            item.Click += (s,e) => ShowDetails();
            MMI.AddCustomMenuItem(new CustomToolStripMenuItem(window, CustomToolStripMenuItemCategory.Tools,item));
        }

        public void OnFDRUpdate(FDP2.FDR updated) { }
        public void OnRadarTrackUpdate(RDP.RadarTrack updated) { }

        private void RequestRefresh()
        {
            lock (wake)
            {
                if (checking || stopping) return;
                refreshRequested = true;
                Monitor.Pulse(wake);
            }
        }

        // Network I/O, publishing and expiry share one dedicated worker. Completion
        // never waits for another thread-pool task or another host timer callback.
        private void Run()
        {
            while (!stopping)
            {
                bool manual;
                lock (wake) { manual = refreshRequested; refreshRequested = false; }
                try { Update(manual); }
                catch (Exception e) { mapStatus = "Map update failed: " + e.GetBaseException().Message; }
                lock (wake) { if (!stopping && !refreshRequested) Monitor.Wait(wake,2000); }
            }
        }

        private void Update(bool manual)
        {
            if (!DisplayMaps.Loaded) return;
            var map = DisplayMaps.Maps.FirstOrDefault(m => string.Equals(m.Name,"QNH_AREA",
                StringComparison.OrdinalIgnoreCase));
            if (map == null) { mapStatus = "The loaded profile has no QNH_AREA map."; return; }
            var now = DateTime.UtcNow;
            if (!cacheRead)
            {
                cacheRead = true;
                try { forecasts = ReadCache(now); }
                catch (Exception e) { sourceStatus = "Cache unavailable: " + e.Message; }
            }
            Publish(map,now);
            if (!manual && now < nextFetch) return;

            int[] expected = Current.Areas.Select(a => a.Zone.Number).ToArray();
            checking = true;
            try
            {
                var result = ForecastFeed.Fetch(() => DateTime.UtcNow,expected,
                    url => SystemForecastClient.Download(url,stage => {
                        sourceStatus = "Contacting " + stage + " at " + Utc(DateTime.UtcNow) + ".";
                    }),
                    partial => {
                        var received = DateTime.UtcNow;
                        forecasts = Bulletin.Merge(forecasts,partial,received);
                        Publish(map,received);
                    });
                var finished = DateTime.UtcNow;
                forecasts = Bulletin.Merge(forecasts,result.Rows,finished);
                Publish(map,finished);
                sourceStatus = "Checked " + Utc(finished) + ". " + string.Join("  ",result.Status);
                var upcoming = forecasts.Where(f => f.Start > finished).OrderBy(f => f.Start).FirstOrDefault();
                if (upcoming != null && !forecasts.Any(f => f.Current(finished)))
                    sourceStatus = "Next bulletin starts " + Utc(upcoming.Start) + ". " + sourceStatus;
                if (result.Rows.Count > 0)
                {
                    try { forecasts = SaveCache(forecasts,finished); }
                    catch (Exception e) { sourceStatus += " Cache: " + e.Message; }
                }
            }
            catch (Exception e) { sourceStatus = "Forecast check failed: " + e.GetBaseException().Message; }
            finally
            {
                nextFetch = NextCheck(forecasts,DateTime.UtcNow);
                checking = false;
            }
        }

        internal static DateTime NextCheck(IEnumerable<Forecast> rows, DateTime now)
        {
            var next = now.Add(PollInterval);
            var active = Bulletin.Active(rows,now);
            foreach (var end in active.Values.Select(f => f.End).Distinct())
            {
                if (end >= next) continue;
                var following = Bulletin.Active(rows,end);
                if (active.Keys.Any(area => !following.ContainsKey(area))) next = end;
            }
            return next;
        }

        private void Publish(Map map, DateTime now)
        {
            if (stopping) return;
            var previous = Current;
            var scene = BuildScene(map,previous,Bulletin.Active(forecasts,now),Resolve);
            mapStatus = scene.Areas.Length + " mapped areas";
            if (ReferenceEquals(scene,previous)) return;
            Current = scene;
            MMI.InvokeOnGUI(() => MMI.RequestRedraw(true,false,false));
        }

        // Build the complete replacement before publishing it to any scope. No segment
        // from an older issue survives a moved split, a merged area or expiry.
        internal static Scene BuildScene(Map map, Scene previous, Dictionary<int,Forecast> active,
            Func<string,Coordinate,Point?> resolve)
        {
            bool newMap = !ReferenceEquals(map,previous.Map);
            var zones = newMap ? ReadZones(map) : previous.Areas.Select(a => a.Zone).ToArray();
            bool changed = newMap;
            var next = new List<ZoneView>();
            for (int i = 0; i < zones.Length; i++)
            {
                var z = zones[i];
                Forecast f;
                active.TryGetValue(z.Number, out f);
                var old = newMap ? null : previous.Areas[i];
                if (old != null && (ReferenceEquals(f,old.Forecast) || SameForecast(f,old.Forecast)))
                {
                    next.Add(old);
                    continue;
                }
                changed = true;
                var origin = new Coordinate(z.Anchor.Y,z.Anchor.X);
                AreaDrawing drawing;
                try
                {
                    drawing = f == null ? new AreaDrawing { Caption = "NO DATA" } :
                        Overlay.Make(z, f.Text, name => resolve(name,origin));
                }
                catch (Exception e)
                {
                    drawing = new AreaDrawing { Caption = "SEE TOOLS", Note = e.GetBaseException().Message };
                }
                next.Add(new ZoneView { Zone = z, Forecast = f, Drawing = drawing });
            }
            return changed ? new Scene { Map = map, Areas = next.ToArray() } : previous;
        }

        private static bool SameForecast(Forecast a, Forecast b)
        {
            return a != null && b != null && a.Start == b.Start && a.End == b.End &&
                a.Issued == b.Issued && a.Text == b.Text;
        }

        private static Zone[] ReadZones(Map map)
        {
            var result = new List<Zone>();
            foreach (var anchor in map.Labels)
            {
                var id = Regex.Match(anchor.Name, @"^Area\s+(\d+)$", RegexOptions.IgnoreCase);
                if (!id.Success || anchor.Location == null) continue;
                var line = map.Lines.FirstOrDefault(l => string.Equals(l.Name, "QNH_AREA_"+id.Groups[1].Value,
                    StringComparison.OrdinalIgnoreCase));
                if (line == null || line.Points.Count < 3) continue;
                result.Add(new Zone(int.Parse(id.Groups[1].Value), ToPoint(anchor.Location),line.Points.Select(ToPoint)));
            }
            return result.ToArray();
        }

        private static Point ToPoint(Coordinate c) { return new Point(c.Longitude,c.Latitude); }
        private static Point? Resolve(string name, Coordinate near)
        {
            var airport = name.Length == 4 ? Airspace2.GetAirport(name) : null;
            var coord = airport != null ? airport.LatLong : Airspace2.GetIntersection(name,near)?.LatLong;
            return coord == null ? (Point?)null : ToPoint(coord);
        }

        internal static string Utc(DateTime t)
        {
            return t.ToString("dd MMM HH:mm'Z'",CultureInfo.InvariantCulture);
        }

        private static List<Forecast> ReadCache(DateTime now)
        {
            if (!File.Exists(CachePath)) return new List<Forecast>();
            using (var reader = XmlReader.Create(CachePath, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
                MaxCharactersInDocument = 1024*1024, XmlResolver = null }))
            {
                return ReadCacheRows(XDocument.Load(reader).Root,now);
            }
        }

        internal static List<Forecast> ReadCacheRows(XElement root, DateTime now)
        {
            var rows = new List<Forecast>();
            foreach (var element in root.Elements("area"))
            {
                int number;
                DateTime start,end,issued;
                string text = element.Value.Trim();
                if (text.Length == 0 || !Bulletin.TryAreaNumber((string)element.Attribute("n"),out number)) continue;
                if (!CacheTime(element,"from",out start) || !CacheTime(element,"to",out end) ||
                    !CacheTime(element,"issue",out issued) || end <= now || !Bulletin.ValidWindow(start,end,issued)) continue;
                rows.Add(new Forecast { Area=number, Start=start, End=end, Issued=issued, Text=text });
            }
            return rows;
        }

        private static bool CacheTime(XElement element, string attribute, out DateTime utc)
        {
            return DateTime.TryParseExact((string)element.Attribute(attribute),"yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
                CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,out utc);
        }

        private static List<Forecast> SaveCache(List<Forecast> rows, DateTime now)
        {
            using (var mutex = new Mutex(false,@"Local\vatSys_AreaQNH_forecast_cache"))
            {
                bool held;
                try { held = mutex.WaitOne(1500); }
                catch (AbandonedMutexException) { held = true; }
                if (!held) return rows;
                try
                {
                    List<Forecast> saved;
                    try { saved = ReadCache(now); }
                    catch (Exception) { saved = new List<Forecast>(); }
                    var merged = Bulletin.Merge(saved,rows,now);
                    WriteCache(merged);
                    return merged;
                }
                finally { mutex.ReleaseMutex(); }
            }
        }

        private static void WriteCache(List<Forecast> rows)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath));
            var temp = CachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                new XElement("forecasts",rows.Select(f => new XElement("area", new XAttribute("n",f.Area),
                    new XAttribute("from",f.Start),new XAttribute("to",f.End),new XAttribute("issue",f.Issued),f.Text))).Save(temp);
                if (File.Exists(CachePath)) File.Replace(temp,CachePath,null);
                else File.Move(temp,CachePath);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        private void ShowDetails()
        {
            if (details != null && !details.IsDisposed) { details.Activate(); return; }
            details = new DetailsWindow(() => Current, () => sourceStatus, () => checking,
                () => string.Join("  ",new[] { mapStatus,renderStatus,Scope.LastError }
                    .Where(x => !string.IsNullOrEmpty(x))),RequestRefresh);
            details.FormClosed += (s,e) => details = null;
            details.Show();
        }
    }
}
