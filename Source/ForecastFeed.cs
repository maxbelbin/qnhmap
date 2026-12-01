using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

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

        internal const string HistoryUrl = "https://www.airoceanic.org/weather/area-qnh.php";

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

        // National Area QNH product. Each aviation area carries its own UTC forecast periods.
        internal const string NationalUrl = "https://www.bom.gov.au/fwo/aviation/IDY40000.xml";

        internal static List<Forecast> FromNationalProduct(string xml)
        {
            XElement root;
            using (var input = new StringReader(xml))
            using (var reader = XmlReader.Create(input,new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1024*1024 }))
                root = XElement.Load(reader);
            var header = root.Element("amoc");
            DateTime issued;
            if ((string)header?.Element("identifier") != "IDY40000" ||
                !UtcStamp((string)header.Element("issue-time-utc"),out issued))
                throw new FormatException("Missing issue time or incorrect national Area QNH product.");

            var rows = new List<Forecast>();
            foreach (var area in root.Elements("forecast").Elements("area").Where(a => (string)a.Attribute("type") == "aviation-area"))
            {
                var label = Regex.Match((string)area.Attribute("description") ?? "",@"^AREA\s+(\d+)$",RegexOptions.IgnoreCase);
                int number;
                if (!Bulletin.TryAreaNumber(label.Groups[1].Value,out number)) continue;
                foreach (var period in area.Elements("forecast-period"))
                {
                    DateTime start,end;
                    if (!UtcStamp((string)period.Attribute("start-time-utc"),out start) ||
                        !UtcStamp((string)period.Attribute("end-time-utc"),out end) || !Bulletin.ValidWindow(start,end,issued)) continue;
                    var parts = period.Elements("text").Where(t => (string)t.Attribute("type") == "area_qnh")
                        .DescendantNodes().OfType<XText>().Select(t => t.Value);
                    var body = Regex.Replace(string.Join(" ",parts),@"\s+"," ").Trim();
                    if (body.Length > 0) rows.Add(new Forecast { Area=number, Start=start, End=end, Issued=issued,
                        Text=body.ToUpperInvariant() });
                }
            }
            if (rows.Count == 0) throw new FormatException("No dated area pressures in the national product.");
            return rows;
        }

        private static bool UtcStamp(string text, out DateTime time)
        {
            return DateTime.TryParseExact(text,"yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,out time);
        }

        internal static FeedResult Fetch(Func<DateTime> utcNow, int[] expected, Func<string,string> download,
            Action<List<Forecast>> publish = null)
        {
            var result = new FeedResult();
            Read(result,"Bureau",Bulletin.Url,Bulletin.Parse,download,publish);
            if (HasCoverage(result.Rows,expected,utcNow())) return result;

            Read(result,"Air Oceanic bulletin archive",HistoryUrl,body => {
                using (var input = new StringReader(body)) return ForecastArchive.Read(input,utcNow());
            },download,publish);
            if (HasCoverage(result.Rows,expected,utcNow())) return result;

            Read(result,"Bureau national XML",NationalUrl,FromNationalProduct,download,publish);
            if (HasCoverage(result.Rows,expected,utcNow())) return result;

            Read(result,"Australia profile chart",ProfileUrl,FromChart,download,publish);
            return result;
        }

        private static bool HasCoverage(List<Forecast> rows, int[] expected, DateTime now)
        {
            var active = Bulletin.Active(rows,now);
            return expected.Length > 0 && expected.All(active.ContainsKey);
        }

        private static void Read(FeedResult result, string name, string url, Func<string,List<Forecast>> decode,
            Func<string,string> download, Action<List<Forecast>> publish)
        {
            try
            {
                var rows = decode(download(url));
                if (rows.Count == 0) throw new FormatException("No unexpired area forecasts.");
                // Keep the preferred source last when two rows have identical timestamps.
                result.Rows.InsertRange(0,rows);
                var first = rows.OrderBy(r => r.Start).First();
                var last = rows.Max(r=>r.End);
                result.Status.Add(string.Format(CultureInfo.InvariantCulture,
                    "{0} supplied forecasts for {1} areas. Valid {2:dd MMM HH:mm}Z to {3:dd MMM HH:mm}Z.",
                    name,rows.Select(r => r.Area).Distinct().Count(),first.Start,last));
            }
            catch (Exception e)
            {
                result.Status.Add(name + ": " + e.GetBaseException().Message);
                return;
            }
            publish?.Invoke(result.Rows);
        }

    }
}
