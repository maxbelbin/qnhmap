using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;

namespace AreaQNH
{
    internal sealed class FeedResult
    {
        internal readonly List<Forecast> Rows = new List<Forecast>();
        internal readonly List<string> Status = new List<string>();
    }

    internal static class ForecastFeed
    {
        // JSON used by the AreaQNH chart linked by the Australia profile's MET.xml.
        internal const string ProfileUrl = "https://areaqnh.actuallyleviticus.xyz/api/qnh";

        [DataContract] private sealed class Chart
        {
            [DataMember(Name="states")] public Dictionary<string,State> States { get; set; }
            [DataMember(Name="areas")] public Dictionary<string,Area> Areas { get; set; }
        }
        [DataContract] private sealed class State
        {
            [DataMember(Name="validText")] public string ValidText { get; set; }
            [DataMember(Name="issuedText")] public string IssuedText { get; set; }
        }
        [DataContract] private sealed class Area
        {
            [DataMember(Name="state")] public string State { get; set; }
            [DataMember(Name="forecast")] public string Forecast { get; set; }
        }

        internal static List<Forecast> FromChart(string json)
        {
            var serializer = new DataContractJsonSerializer(typeof(Chart),
                new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
            Chart chart;
            using (var input = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                chart = (Chart)serializer.ReadObject(input);
            var rows = new List<Forecast>();
            if (chart?.Areas == null || chart.States == null)
                throw new FormatException("Missing areas or regional validity in the chart feed.");
            foreach (var pair in chart.Areas)
            {
                int n;
                State state;
                var area = pair.Value;
                DateTime start,end,issued;
                if (!Bulletin.TryAreaNumber(pair.Key,out n) || area == null || string.IsNullOrWhiteSpace(area.Forecast) ||
                    area.State == null || !chart.States.TryGetValue(area.State,out state) || state == null ||
                    !Bulletin.TryWindow(state.ValidText,state.IssuedText,out start,out end,out issued)) continue;
                rows.Add(new Forecast { Area=n, Start=start, End=end, Issued=issued,
                    Text=Regex.Replace(area.Forecast.Trim(),@"\s+"," ").ToUpperInvariant() });
            }
            if (rows.Count == 0) throw new FormatException("No regional forecasts with UTC validity in the chart feed.");
            return rows;
        }

        internal static FeedResult Fetch(Func<DateTime> utcNow, int[] expected, Func<string,string> download,
            Action<List<Forecast>> publishPartial = null)
        {
            var result = new FeedResult();
            Read(result,"Bureau",Bulletin.Url,Bulletin.Parse,download);
            var current = Bulletin.Active(result.Rows,utcNow());
            if (expected.Length == 0 || current.Count == 0 || expected.Any(n => !current.ContainsKey(n)))
            {
                if (current.Count > 0 && publishPartial != null) publishPartial(result.Rows);
                var other = new FeedResult();
                Read(other,"Australia profile chart",ProfileUrl,FromChart,download);
                // Keep the originating Bureau row last to break ties on identical issue time.
                result.Rows.InsertRange(0,other.Rows);
                result.Status.AddRange(other.Status);
            }
            return result;
        }

        private static void Read(FeedResult result, string name, string url, Func<string,List<Forecast>> decode,
            Func<string,string> download)
        {
            try
            {
                var rows = decode(download(url));
                result.Rows.AddRange(rows);
                var first = rows.OrderBy(r => r.Start).First();
                var last = rows.Max(r=>r.End);
                result.Status.Add(string.Format(CultureInfo.InvariantCulture,
                    "{0} supplied forecasts for {1} areas. Valid {2:dd MMM HH:mm}Z to {3:dd MMM HH:mm}Z.",
                    name,rows.Select(r => r.Area).Distinct().Count(),first.Start,last));
            }
            catch (Exception e) { result.Status.Add(name + ": " + e.GetBaseException().Message); }
        }

    }
}
