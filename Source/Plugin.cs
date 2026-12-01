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
[assembly: AssemblyVersion("0.1.5.0")]
[assembly: AssemblyFileVersion("0.1.5.0")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("AreaQNH.Checks")]

namespace AreaQNH
{
    internal sealed class ZoneView
    {
        internal Zone Zone;
        internal Forecast Forecast;
        internal DateTime? UpcomingFrom;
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
        private volatile Forecast[] forecasts = new Forecast[0];
        internal static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(30);
        private DateTime nextFetch;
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
            new Thread(RunMap) { IsBackground = true, Name = "Area QNH map" }.Start();
        }

        private void AddDetailsMenu(CustomToolStripMenuItemWindowType window)
        {
            var item = new ToolStripMenuItem("Area QNH details");
            item.Click += (s,e) => ShowDetails();
            MMI.AddCustomMenuItem(new CustomToolStripMenuItem(window, CustomToolStripMenuItemCategory.Tools,item));
        }

        public void OnFDRUpdate(FDP2.FDR updated) { }
        public void OnRadarTrackUpdate(RDP.RadarTrack updated) { }

        private void StartCheck(bool manual)
        {
            lock (wake)
            {
                if (stopping || checking || (!manual && DateTime.UtcNow < nextFetch)) return;
                checking = true;
                sourceStatus = "Checking forecasts at " + CheckUtc(DateTime.UtcNow) + ".";
                try { new Thread(Fetch) { IsBackground = true, Name = "Area QNH forecasts" }.Start(); }
                catch (Exception e)
                {
                    checking = false;
                    nextFetch = DateTime.UtcNow.AddMinutes(1);
                    sourceStatus = "Could not start the forecast check: " + e.GetBaseException().Message;
                }
            }
        }

        // Map changes and validity transitions continue while the download worker is busy.
        private void RunMap()
        {
            while (!stopping)
            {
                var now = DateTime.UtcNow;
                try
                {
                    var map = DisplayMaps.Loaded ? DisplayMaps.Maps.FirstOrDefault(m =>
                        string.Equals(m.Name,"QNH_AREA",StringComparison.OrdinalIgnoreCase)) : null;
                    if (map != null) Publish(map,now);
                    else mapStatus = "Waiting for the profile's QNH_AREA map";
                }
                catch (Exception e) { mapStatus = "Map update failed: " + e.GetBaseException().Message; }
                StartCheck(false);
                lock (wake)
                {
                    var redrawAt = Bulletin.NextTransition(forecasts,now,now.AddSeconds(2));
                    var delay = redrawAt - DateTime.UtcNow;
                    if (!stopping && delay > TimeSpan.Zero)
                        Monitor.Wait(wake,(int)Math.Min(2000,Math.Ceiling(delay.TotalMilliseconds)));
                }
            }
        }

        private void SetForecasts(IEnumerable<Forecast> rows)
        {
            forecasts = rows.ToArray();
            lock (wake) { Monitor.Pulse(wake); }
        }

        private void Fetch()
        {
            try
            {
                var now = DateTime.UtcNow;
                try { SetForecasts(Bulletin.Merge(ReadCache(now),forecasts,now)); }
                catch (Exception e) { sourceStatus = "Cache unavailable: " + e.Message; }
                int[] expected = Current.Areas.Select(a => a.Zone.Number).ToArray();
                string cacheStatus = "";
                var result = ForecastFeed.Fetch(() => DateTime.UtcNow,expected,
                    url => SystemForecastClient.Download(url,stage => {
                        sourceStatus = "Contacting " + stage + " at " + CheckUtc(DateTime.UtcNow) + ".";
                    }),rows => {
                        var received = DateTime.UtcNow;
                        var merged = Bulletin.Merge(forecasts,rows,received);
                        SetForecasts(merged);
                        // A restart during a slower fallback must retain both published periods.
                        try { SetForecasts(SaveCache(merged,received)); cacheStatus = ""; }
                        catch (Exception e) { cacheStatus = " Cache: " + e.Message; }
                    });
                sourceStatus = "Checked " + CheckUtc(DateTime.UtcNow) + ". " + string.Join("  ",result.Status) + cacheStatus;
            }
            catch (Exception e) { sourceStatus = "Forecast check failed: " + e.GetBaseException().Message; }
            finally
            {
                lock (wake)
                {
                    nextFetch = NextCheck(forecasts,DateTime.UtcNow,Current.Areas.Select(a => a.Zone.Number));
                    checking = false;
                    Monitor.Pulse(wake);
                }
            }
        }

        internal static DateTime NextCheck(IEnumerable<Forecast> rows, DateTime now, IEnumerable<int> expected = null)
        {
            var next = now.Add(PollInterval);
            var active = Bulletin.Active(rows,now);
            if (active.Count == 0 || (expected ?? rows.Select(f => f.Area)).Any(n => !active.ContainsKey(n)))
                next = now.AddMinutes(5);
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
            var scene = BuildScene(map,previous,Bulletin.CurrentOrUpcoming(forecasts,now),now,Resolve);
            mapStatus = scene.Areas.Length + " mapped areas";
            if (ReferenceEquals(scene,previous)) return;
            Current = scene;
            MMI.InvokeOnGUI(() => MMI.RequestRedraw(true,false,false));
        }

        // Build the complete replacement before publishing it to any scope. No segment
        // from an older issue survives a moved split, a merged area or expiry.
        internal static Scene BuildScene(Map map, Scene previous, Dictionary<int,Forecast> selected, DateTime now,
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
                selected.TryGetValue(z.Number,out f);
                DateTime? upcoming = null;
                if (f != null && !f.Current(now))
                {
                    if (f.EffectiveFrom > now) upcoming = f.EffectiveFrom;
                    f = null;
                }
                var old = newMap ? null : previous.Areas[i];
                if (old != null && upcoming == old.UpcomingFrom && (ReferenceEquals(f,old.Forecast) || SameForecast(f,old.Forecast)))
                {
                    next.Add(old);
                    continue;
                }
                changed = true;
                var origin = new Coordinate(z.Anchor.Y,z.Anchor.X);
                AreaDrawing drawing;
                try
                {
                    if (f != null) drawing = Overlay.Make(z,f.Text,name => resolve(name,origin));
                    else drawing = new AreaDrawing { Caption = upcoming.HasValue ?
                        "NEXT " + upcoming.Value.ToString("HHmm'Z'",CultureInfo.InvariantCulture) : "NO DATA" };
                }
                catch (Exception e)
                {
                    drawing = new AreaDrawing { Caption = "SEE TOOLS", Note = e.GetBaseException().Message };
                }
                next.Add(new ZoneView { Zone = z, Forecast = f, UpcomingFrom = upcoming, Drawing = drawing });
            }
            return changed ? new Scene { Map = map, Areas = next.ToArray() } : previous;
        }

        internal static bool SameForecast(Forecast a, Forecast b)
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

        private static string CheckUtc(DateTime t)
        {
            return t.ToString("dd MMM HH:mm:ss'Z'",CultureInfo.InvariantCulture);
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
            details = new DetailsWindow(() => Current, () => forecasts, () => sourceStatus, () => checking,
                () => string.Join("  ",new[] { mapStatus,renderStatus,Scope.LastError }
                    .Where(x => !string.IsNullOrEmpty(x))),() => StartCheck(true));
            details.FormClosed += (s,e) => details = null;
            details.Show();
        }
    }
}
