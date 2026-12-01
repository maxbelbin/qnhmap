using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace AreaQNH
{
    internal sealed class Forecast
    {
        internal int Area;
        internal DateTime Start, End, Issued;
        internal string Text;

        internal DateTime EffectiveFrom { get { return Start > Issued ? Start : Issued; } }

        internal bool Current(DateTime utc)
        {
            return EffectiveFrom <= utc && utc < End;
        }
    }

    internal static class Bulletin
    {
        internal const string Url = "https://www.bom.gov.au/aviation/forecasts/area-qnh/";
        private const RegexOptions Html = RegexOptions.IgnoreCase | RegexOptions.Singleline;
        private const string Date = @"\d{1,2}\s+[A-Za-z]+\s+\d{4}";
        private static readonly Regex Regions = new Regex(
            @"<div\b[^>]*class\s*=\s*[""'][^""']*\bareaqnh\b[^""']*[""'][^>]*>", Html);
        private static readonly Regex Row = new Regex(
            @"<dt\b[^>]*>\s*Area\s+(\d+)\s*:\s*</dt>\s*<dd\b[^>]*>(.*?)</dd>", Html);
        private static readonly Regex Stamp = new Regex(
            @"(?<time>\d{4})\s*UTC(?:\s+(?<date>" + Date + "))?", RegexOptions.IgnoreCase);

        private static string Plain(string html)
        {
            return Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", " ")), @"\s+", " ").Trim();
        }

        private static string Field(string html, string name)
        {
            return Plain(Regex.Match(html, @"<span\b[^>]*class\s*=\s*[""'][^""']*\b" +
                name + @"\b[^""']*[""'][^>]*>(.*?)</span>", Html).Groups[1].Value);
        }

        private static DateTime ReadStamp(Match stamp, string date)
        {
            return DateTime.ParseExact(date + " " + stamp.Groups["time"].Value, "d MMMM yyyy HHmm",
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        }

        internal static bool TryWindow(string validity, string issuance, out DateTime start, out DateTime end, out DateTime issue)
        {
            start = end = issue = default(DateTime);
            var valid = Stamp.Matches(validity ?? "");
            var issued = Stamp.Match(issuance ?? "");
            if (valid.Count != 2 || !issued.Success || !issued.Groups["date"].Success) return false;
            string d1 = valid[0].Groups["date"].Value, d2 = valid[1].Groups["date"].Value;
            if (d1.Length + d2.Length == 0) return false;
            try
            {
                start = ReadStamp(valid[0], d1.Length == 0 ? d2 : d1);
                end = ReadStamp(valid[1], d2.Length == 0 ? d1 : d2);
                if (start >= end && d1.Length == 0) start = start.AddDays(-1);
                else if (start >= end && d2.Length == 0) end = end.AddDays(1);
                issue = ReadStamp(issued, issued.Groups["date"].Value);
            }
            catch (FormatException) { return false; }
            return ValidWindow(start,end,issue);
        }

        internal static bool ValidWindow(DateTime start, DateTime end, DateTime issue)
        {
            return end > start && end - start <= TimeSpan.FromHours(3) && issue < end;
        }

        internal static bool TryAreaNumber(string text, out int number)
        {
            return int.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out number) && number > 0;
        }

        internal static List<Forecast> Parse(string html)
        {
            var result = new List<Forecast>();
            foreach (var region in Regions.Split(html).Skip(1))
            {
                DateTime start, end, issue;
                if (!TryWindow(Field(region,"valid"),Field(region,"issued"),out start,out end,out issue)) continue;
                foreach (Match row in Row.Matches(region))
                {
                    string body = Plain(row.Groups[2].Value);
                    int area;
                    if (body.Length == 0 || !TryAreaNumber(row.Groups[1].Value,out area)) continue;
                    result.Add(new Forecast { Area = area, Start = start,
                        End = end, Issued = issue, Text = body.ToUpperInvariant() });
                }
            }
            if (result.Count == 0) throw new FormatException("No dated area forecasts found on the Bureau page.");
            return result;
        }

        // Retain issues until the end of their validity window. Active chooses the
        // latest issue whose validity and issue time have both started.
        internal static List<Forecast> Merge(IEnumerable<Forecast> old, IEnumerable<Forecast> fresh, DateTime now)
        {
            return old.Concat(fresh).Where(f => f.End > now)
                .GroupBy(f => new { f.Area, f.Start, f.End, f.Issued })
                .Select(g => g.Last()).ToList();
        }

        internal static Dictionary<int, Forecast> Active(IEnumerable<Forecast> forecasts, DateTime now)
        {
            return forecasts.Where(f => f.Current(now)).GroupBy(f => f.Area)
                .ToDictionary(g => g.Key, g => g.OrderBy(f => f.Issued).Last());
        }

        internal static DateTime NextTransition(IEnumerable<Forecast> rows, DateTime now, DateTime deadline)
        {
            foreach (var row in rows)
            {
                if (row.EffectiveFrom > now && row.EffectiveFrom < deadline) deadline = row.EffectiveFrom;
                if (row.End > now && row.End < deadline) deadline = row.End;
            }
            return deadline;
        }

        // A queued issue only represents an area when no current issue covers it.
        internal static Dictionary<int, Forecast> CurrentOrUpcoming(Forecast[] rows, DateTime now)
        {
            var selected = Active(rows,now);
            foreach (var f in rows.Where(f => f.EffectiveFrom > now && f.End > f.EffectiveFrom)
                .OrderBy(f => f.EffectiveFrom).ThenByDescending(f => f.Issued))
                if (!selected.ContainsKey(f.Area)) selected.Add(f.Area,f);
            return selected;
        }
    }
}
