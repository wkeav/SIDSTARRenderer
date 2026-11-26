namespace SIDSTARRenderer.Models
{
    /// <summary>
    /// Represents a navigation fix from the ARINC 424 data: a waypoint, a
    /// VOR/DME, an NDB, a runway threshold, or an airport reference point.
    /// These are the "dots" that make up a procedure path.
    /// </summary>
    public class Waypoint
    {
        public string Identifier { get; set; }   // e.g. "COYOT", "REDDR", "OKC", "RW13"
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public string Region { get; set; }        // ICAO region code e.g. "K2"

        // "WP" (enroute/terminal waypoint), "VOR", "NDB", "RWY", "APT"
        public string WaypointType { get; set; }

        // Magnetic variation / station declination in degrees, east positive.
        // Set for navaids (station declination) and airports; used to turn
        // the magnetic courses and radials in leg records into true bearings.
        public double? MagneticVariation { get; set; }

        public GeoPoint Point => new(Latitude, Longitude);

        public override string ToString() => $"{Identifier} ({Latitude:F4}, {Longitude:F4})";
    }

    public readonly record struct GeoPoint(double Lat, double Lon);
}
