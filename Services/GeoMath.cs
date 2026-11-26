using System;
using SIDSTARRenderer.Models;

namespace SIDSTARRenderer.Services
{
    /// <summary>
    /// Spherical-earth navigation helpers (distances in nautical miles,
    /// bearings in true degrees). Accurate to well under 0.5% at procedure
    /// scales, which is plenty for drawing.
    /// </summary>
    public static class GeoMath
    {
        private const double EarthRadiusNm = 3440.065;

        public static double ToRad(double deg) => deg * Math.PI / 180.0;
        public static double ToDeg(double rad) => rad * 180.0 / Math.PI;
        public static double Normalize(double deg) => ((deg % 360) + 360) % 360;

        public static double DistanceNm(GeoPoint a, GeoPoint b)
        {
            var dLat = ToRad(b.Lat - a.Lat);
            var dLon = ToRad(b.Lon - a.Lon);
            var h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                    Math.Cos(ToRad(a.Lat)) * Math.Cos(ToRad(b.Lat)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
            return 2 * EarthRadiusNm * Math.Asin(Math.Min(1, Math.Sqrt(h)));
        }

        public static double BearingDeg(GeoPoint a, GeoPoint b)
        {
            var lat1 = ToRad(a.Lat);
            var lat2 = ToRad(b.Lat);
            var dLon = ToRad(b.Lon - a.Lon);
            var y = Math.Sin(dLon) * Math.Cos(lat2);
            var x = Math.Cos(lat1) * Math.Sin(lat2) - Math.Sin(lat1) * Math.Cos(lat2) * Math.Cos(dLon);
            return Normalize(ToDeg(Math.Atan2(y, x)));
        }

        public static GeoPoint Destination(GeoPoint start, double bearingDeg, double distanceNm)
        {
            var d = distanceNm / EarthRadiusNm;
            var brg = ToRad(bearingDeg);
            var lat1 = ToRad(start.Lat);
            var lon1 = ToRad(start.Lon);

            var lat2 = Math.Asin(Math.Sin(lat1) * Math.Cos(d) + Math.Cos(lat1) * Math.Sin(d) * Math.Cos(brg));
            var lon2 = lon1 + Math.Atan2(Math.Sin(brg) * Math.Sin(d) * Math.Cos(lat1),
                                         Math.Cos(d) - Math.Sin(lat1) * Math.Sin(lat2));
            return new GeoPoint(ToDeg(lat2), ToDeg(lon2));
        }

        // Local flat (east/north NM) frame around an origin, for line/circle
        // intersections. Fine over the tens of miles a procedure leg spans.

        public static (double X, double Y) ToLocal(GeoPoint origin, GeoPoint p)
        {
            var x = ToRad(p.Lon - origin.Lon) * Math.Cos(ToRad(origin.Lat)) * EarthRadiusNm;
            var y = ToRad(p.Lat - origin.Lat) * EarthRadiusNm;
            return (x, y);
        }

        public static GeoPoint FromLocal(GeoPoint origin, double x, double y)
        {
            var lat = origin.Lat + ToDeg(y / EarthRadiusNm);
            var lon = origin.Lon + ToDeg(x / (EarthRadiusNm * Math.Cos(ToRad(origin.Lat))));
            return new GeoPoint(lat, lon);
        }

        public static (double X, double Y) Unit(double bearingDeg) =>
            (Math.Sin(ToRad(bearingDeg)), Math.Cos(ToRad(bearingDeg)));
    }
}
