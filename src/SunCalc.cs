using System;

namespace LocationDimmer
{
    /// <summary>Solar position based on the NOAA solar calculator equations.</summary>
    public static class SunCalc
    {
        public const double SunriseElevation = -0.833; // upper limb on horizon (refraction + semi-diameter)

        static double Rad(double d) { return d * Math.PI / 180.0; }
        static double Deg(double r) { return r * 180.0 / Math.PI; }

        /// <summary>Geometric sun elevation above the horizon in degrees.</summary>
        public static double Elevation(DateTime utc, double lat, double lon)
        {
            if (utc.Kind == DateTimeKind.Local) utc = utc.ToUniversalTime();
            double jd = utc.ToOADate() + 2415018.5;
            double jc = (jd - 2451545.0) / 36525.0;

            double l0 = (280.46646 + jc * (36000.76983 + jc * 0.0003032)) % 360.0;
            if (l0 < 0) l0 += 360.0;
            double m = 357.52911 + jc * (35999.05029 - 0.0001537 * jc);
            double e = 0.016708634 - jc * (0.000042037 + 0.0000001267 * jc);
            double c = Math.Sin(Rad(m)) * (1.914602 - jc * (0.004817 + 0.000014 * jc))
                     + Math.Sin(Rad(2 * m)) * (0.019993 - 0.000101 * jc)
                     + Math.Sin(Rad(3 * m)) * 0.000289;
            double trueLong = l0 + c;
            double omega = 125.04 - 1934.136 * jc;
            double appLong = trueLong - 0.00569 - 0.00478 * Math.Sin(Rad(omega));
            double meanObliq = 23.0 + (26.0 + (21.448 - jc * (46.815 + jc * (0.00059 - jc * 0.001813))) / 60.0) / 60.0;
            double obliq = meanObliq + 0.00256 * Math.Cos(Rad(omega));
            double decl = Deg(Math.Asin(Math.Sin(Rad(obliq)) * Math.Sin(Rad(appLong))));

            double y = Math.Tan(Rad(obliq / 2.0)); y *= y;
            double eqTime = 4.0 * Deg(y * Math.Sin(2 * Rad(l0)) - 2 * e * Math.Sin(Rad(m))
                + 4 * e * y * Math.Sin(Rad(m)) * Math.Cos(2 * Rad(l0))
                - 0.5 * y * y * Math.Sin(4 * Rad(l0)) - 1.25 * e * e * Math.Sin(2 * Rad(m)));

            double minutes = utc.TimeOfDay.TotalMinutes;
            double tst = (minutes + eqTime + 4.0 * lon) % 1440.0;
            if (tst < 0) tst += 1440.0;
            double ha = tst / 4.0 < 0 ? tst / 4.0 + 180.0 : tst / 4.0 - 180.0;

            double cosZen = Math.Sin(Rad(lat)) * Math.Sin(Rad(decl)) + Math.Cos(Rad(lat)) * Math.Cos(Rad(decl)) * Math.Cos(Rad(ha));
            cosZen = Math.Max(-1.0, Math.Min(1.0, cosZen));
            // Geometric elevation. Sunrise/sunset (-0.833) and twilight limits (-6/-12/-18) are defined on this.
            return 90.0 - Deg(Math.Acos(cosZen));
        }

        /// <summary>
        /// Finds the first local time on the given local date where the sun crosses <paramref name="elevation"/>
        /// going up (rising=true) or down. Returns null if it never happens that day (polar day/night).
        /// </summary>
        public static DateTime? FindCrossing(DateTime localDate, double lat, double lon, double elevation, bool rising)
        {
            DateTime start = localDate.Date;
            DateTime end = start.AddDays(1);
            const int stepMin = 5;
            DateTime prevT = start;
            double prev = Elevation(prevT.ToUniversalTime(), lat, lon) - elevation;
            for (DateTime t = start.AddMinutes(stepMin); t <= end; t = t.AddMinutes(stepMin))
            {
                double cur = Elevation(t.ToUniversalTime(), lat, lon) - elevation;
                bool hit = rising ? (prev < 0 && cur >= 0) : (prev >= 0 && cur < 0);
                if (hit)
                {
                    // bisection to ~10 seconds
                    DateTime a = prevT, b = t;
                    for (int i = 0; i < 10; i++)
                    {
                        DateTime mid = a.AddTicks((b - a).Ticks / 2);
                        double v = Elevation(mid.ToUniversalTime(), lat, lon) - elevation;
                        bool midAbove = v >= 0;
                        if (rising == midAbove) b = mid; else a = mid;
                    }
                    return b;
                }
                prev = cur; prevT = t;
            }
            return null;
        }

        /// <summary>Maximum sun elevation on the given local date (solar noon height), sampled.</summary>
        public static double MaxElevation(DateTime localDate, double lat, double lon)
        {
            double max = -90;
            DateTime start = localDate.Date;
            for (int i = 0; i <= 288; i++)
            {
                double v = Elevation(start.AddMinutes(i * 5).ToUniversalTime(), lat, lon);
                if (v > max) max = v;
            }
            return max;
        }
    }
}
