using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace AreaQNH
{
    internal static class ForecastArchive
    {
        internal static List<Forecast> Read(TextReader input, DateTime now)
        {
            using (var reader = XmlReader.Create(input,new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 1024*1024, XmlResolver = null }))
            {
                var root = XElement.Load(reader);
                if (root.Name != "forecasts") throw new InvalidDataException("Expected an Area QNH archive.");
                return ReadRows(root,now);
            }
        }

        internal static List<Forecast> ReadRows(XElement root, DateTime now)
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
    }
}
