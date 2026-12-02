using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace AreaQNH
{
    internal sealed class WatchChange
    {
        internal readonly string Before, Message;
        internal readonly DateTime Until;
        internal WatchChange(string before, string message, DateTime until)
        {
            Before = before; Message = message; Until = until;
        }

        private static string Normalise(string text)
        {
            return Regex.Replace(Regex.Replace(text.Trim().TrimEnd('=').Trim().ToUpperInvariant(), @"\s+", " "),
                @"\s*([/,])\s*", "$1");
        }

        private static string PathKey(string path)
        {
            var reverse = string.Join("/",path.Split('/').Reverse());
            return string.CompareOrdinal(path,reverse) <= 0 ? path : reverse;
        }

        private static readonly Dictionary<string,string> Opposite = new Dictionary<string,string> {
            {"N","S"},{"NE","SW"},{"E","W"},{"SE","NW"},{"S","N"},{"SW","NE"},{"W","E"},{"NW","SE"} };

        private static Dictionary<string,string> Clauses(string text)
        {
            var result = new Dictionary<string,string>();
            foreach (var part in text.Split(','))
            {
                var match = Regex.Match(part, @"^(?:(REST|(?:N|NE|E|SE|S|SW|W|NW) OF [A-Z0-9./]+|BETWEEN [A-Z0-9./]+ AND [A-Z0-9./]+) )?(" + Overlay.Pressure + ")$");
                if (!match.Success) return null;
                string region = match.Groups[1].Value;
                if (region.Contains(" OF "))
                {
                    int split = region.IndexOf(" OF ",StringComparison.Ordinal) + 4;
                    region = region.Substring(0,split) + PathKey(region.Substring(split));
                }
                else if (region.StartsWith("BETWEEN ",StringComparison.Ordinal))
                    region = "BETWEEN " + string.Join(" AND ",region.Substring(8).Split(new[]{" AND "},StringSplitOptions.None)
                        .Select(PathKey).OrderBy(x => x,StringComparer.Ordinal));
                if (result.ContainsKey(region)) return null;
                result.Add(region,match.Groups[2].Value);
            }
            // A two-way split can name either side and describe the other as REST.
            if (result.Count == 2 && result.TryGetValue("REST",out var rest))
            {
                var side = result.Keys.Single(k => k != "REST");
                int of = side.IndexOf(" OF ",StringComparison.Ordinal);
                if (of > 0)
                {
                    string opposite = Opposite[side.Substring(0,of)];
                    result.Remove("REST");
                    result.Add(opposite + side.Substring(of),rest);
                }
            }
            return result;
        }

        internal static string Describe(string before, string after)
        {
            before = Normalise(before); after = Normalise(after);
            if (before == after) return null;
            var old = Clauses(before);
            var next = Clauses(after);
            if (old == null || next == null) return "Bulletin wording changed";
            if (old.ContainsKey("") && !next.ContainsKey("")) return "Split added";
            if (!old.ContainsKey("") && next.ContainsKey("")) return "Split removed";
            if (old.Count != next.Count || old.Keys.Any(key => !next.ContainsKey(key))) return "Split boundary changed";
            var changed = old.Keys.Where(key => old[key] != next[key]).ToArray();
            if (changed.Length == 0) return null;
            if (changed.Length == 1) return old[changed[0]] + " → " + next[changed[0]] + " hPa";
            return "Split pressures changed";
        }
    }

    // Published snapshots are read by the radar renderer and details window without taking the worker lock.
    internal sealed class WatchSnapshot
    {
        internal readonly HashSet<int> Areas;
        internal readonly Dictionary<int,WatchChange> Changes;
        internal WatchSnapshot(HashSet<int> areas, Dictionary<int,WatchChange> changes)
        {
            Areas = areas; Changes = changes;
        }
        internal WatchChange Recent(int area, DateTime now)
        {
            WatchChange change;
            return Changes.TryGetValue(area,out change) && now < change.Until ? change : null;
        }
    }

    internal sealed class WatchedAreas
    {
        internal static readonly TimeSpan HighlightTime = TimeSpan.FromMinutes(2);
        private readonly string path;
        private readonly object gate = new object();
        private readonly Dictionary<int,string> lastText = new Dictionary<int,string>();
        internal volatile WatchSnapshot Snapshot;

        internal WatchedAreas(string path)
        {
            this.path = path;
            var pins = new HashSet<int>();
            try { pins = Read(); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            Snapshot = new WatchSnapshot(pins,new Dictionary<int,WatchChange>());
        }

        private HashSet<int> Read()
        {
            var result = new HashSet<int>();
            if (path == null || !File.Exists(path)) return result;
            foreach (var line in File.ReadAllLines(path))
                if (Bulletin.TryAreaNumber(line.Trim(),out int area)) result.Add(area);
            return result;
        }

        private HashSet<int> SavePin(int number, bool pin)
        {
            if (path == null)
            {
                var pins = new HashSet<int>(Snapshot.Areas);
                if (pin) pins.Add(number); else pins.Remove(number);
                return pins;
            }
            using (var mutex = new Mutex(false,@"Local\vatSys_AreaQNH_watched_areas"))
            {
                bool held;
                try { held = mutex.WaitOne(750); } catch (AbandonedMutexException) { held = true; }
                if (!held) throw new IOException("Watch settings are busy. Try again.");
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    var pins = Read();
                    if (pin) pins.Add(number); else pins.Remove(number);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllLines(temp,pins.OrderBy(n => n).Select(n => n.ToString(CultureInfo.InvariantCulture)));
                    if (File.Exists(path)) File.Replace(temp,path,null); else File.Move(temp,path);
                    return pins;
                }
                finally
                {
                    try { if (File.Exists(temp)) File.Delete(temp); } finally { mutex.ReleaseMutex(); }
                }
            }
        }

        internal void Set(int number, bool pin, Forecast current, DateTime now)
        {
            lock (gate)
            {
                var pins = SavePin(number,pin);
                foreach (var old in lastText.Keys.Where(n => !pins.Contains(n)).ToArray()) lastText.Remove(old);
                if (pin && current != null && current.Area == number && current.Current(now)) lastText[number] = current.Text;
                var keep = Snapshot.Changes.Where(p => pins.Contains(p.Key)).ToDictionary(p => p.Key,p => p.Value);
                Snapshot = new WatchSnapshot(pins,keep);
            }
        }

        internal bool Observe(Forecast[] rows, DateTime now)
        {
            lock (gate)
            {
                var previous = Snapshot;
                if (previous.Areas.Count == 0) return false;
                Dictionary<int,WatchChange> changes = null;
                foreach (var item in previous.Changes.Where(p => p.Value.Until <= now))
                {
                    if (changes == null) changes = new Dictionary<int,WatchChange>(previous.Changes);
                    changes.Remove(item.Key);
                }
                foreach (var pair in Bulletin.Active(rows.Where(f => previous.Areas.Contains(f.Area)),now))
                {
                    var text = pair.Value.Text;
                    if (lastText.TryGetValue(pair.Key,out string old) && old == text) continue;
                    lastText[pair.Key] = text;
                    if (old == null) continue;
                    var message = WatchChange.Describe(old,text);
                    if (message == null) continue;
                    if (changes == null) changes = new Dictionary<int,WatchChange>(previous.Changes);
                    changes[pair.Key] = new WatchChange(old,message,now.Add(HighlightTime));
                }
                if (changes == null) return false;
                Snapshot = new WatchSnapshot(previous.Areas,changes);
                return true;
            }
        }
    }
}
