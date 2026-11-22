using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace LocationDimmer
{
    public class GeoResult
    {
        public string Name;
        public double Latitude, Longitude;
        public override string ToString()
        {
            return Name + "   (" + Latitude.ToString("0.###", CultureInfo.InvariantCulture) + ", "
                + Longitude.ToString("0.###", CultureInfo.InvariantCulture) + ")";
        }
    }

    public static class WebServices
    {
        static WebServices()
        {
            try { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288 /* TLS 1.3 */; }
            catch { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; }
        }

        class TimeoutWebClient : WebClient
        {
            protected override WebRequest GetWebRequest(Uri address)
            {
                var r = base.GetWebRequest(address);
                r.Timeout = 12000;
                var h = r as HttpWebRequest;
                if (h != null) { h.UserAgent = "LocationDimmer/1.0"; h.ReadWriteTimeout = 12000; }
                return r;
            }
        }

        static Dictionary<string, object> GetJson(string url)
        {
            using (var wc = new TimeoutWebClient())
            {
                wc.Encoding = Encoding.UTF8;
                string text = wc.DownloadString(url);
                return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(text);
            }
        }

        static string F(double v) { return v.ToString("0.####", CultureInfo.InvariantCulture); }

        /// <summary>Current total cloud cover in percent (0..100) from Open-Meteo. Throws on failure.</summary>
        public static double GetCloudCover(double lat, double lon)
        {
            var json = GetJson("https://api.open-meteo.com/v1/forecast?latitude=" + F(lat) + "&longitude=" + F(lon) + "&current=cloud_cover");
            var current = (Dictionary<string, object>)json["current"];
            return Convert.ToDouble(current["cloud_cover"], CultureInfo.InvariantCulture);
        }

        public static List<GeoResult> SearchPlace(string query)
        {
            var list = new List<GeoResult>();
            var json = GetJson("https://geocoding-api.open-meteo.com/v1/search?count=8&format=json&language=en&name=" + Uri.EscapeDataString(query.Trim()));
            object resultsObj;
            if (!json.TryGetValue("results", out resultsObj) || resultsObj == null) return list;
            foreach (var o in (IEnumerable)resultsObj)
            {
                var r = (Dictionary<string, object>)o;
                var g = new GeoResult();
                g.Latitude = Convert.ToDouble(r["latitude"], CultureInfo.InvariantCulture);
                g.Longitude = Convert.ToDouble(r["longitude"], CultureInfo.InvariantCulture);
                var parts = new List<string>();
                foreach (var key in new[] { "name", "admin1", "country" })
                {
                    object v;
                    if (r.TryGetValue(key, out v) && v != null && v.ToString().Length > 0 && !parts.Contains(v.ToString())) parts.Add(v.ToString());
                }
                g.Name = string.Join(", ", parts.ToArray());
                list.Add(g);
            }
            return list;
        }

        /// <summary>Asks the Windows location service for the current position. Blocks up to ~20 s.</summary>
        public static GeoResult GetWindowsLocation(out string error)
        {
            error = null;
            try
            {
                using (var w = new System.Device.Location.GeoCoordinateWatcher(System.Device.Location.GeoPositionAccuracy.Default))
                {
                    w.TryStart(false, TimeSpan.FromSeconds(10));
                    var until = DateTime.UtcNow.AddSeconds(20);
                    while (DateTime.UtcNow < until)
                    {
                        if (w.Permission == System.Device.Location.GeoPositionPermission.Denied)
                        {
                            error = "Windows denied location access. Enable it under Settings > Privacy & security > Location "
                                  + "(also \"Let desktop apps access your location\").";
                            return null;
                        }
                        var loc = w.Position.Location;
                        if (!loc.IsUnknown)
                            return new GeoResult { Name = "Windows location", Latitude = loc.Latitude, Longitude = loc.Longitude };
                        Thread.Sleep(250);
                    }
                    error = "Windows location service returned no position (status: " + w.Status + "). "
                          + "Check that Location services are on, or search for your city instead.";
                    return null;
                }
            }
            catch (Exception ex)
            {
                error = "Windows location unavailable: " + ex.Message;
                return null;
            }
        }
    }
}
