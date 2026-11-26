using System.Collections.Generic;

namespace SIDSTARRenderer.Models
{
    /// <summary>
    /// An airport (ARINC 424 "PA" record) plus its runways ("PG" records).
    /// Procedures need it for the magnetic variation (to convert magnetic
    /// headings into true bearings), the field elevation (to estimate where
    /// a "climb to altitude" leg ends), and the runway thresholds (where a
    /// SID actually begins).
    /// </summary>
    public class Airport
    {
        public string Icao { get; set; }
        public Waypoint ReferencePoint { get; set; }
        public double MagneticVariation { get; set; } // degrees, east positive
        public int ElevationFt { get; set; }
        public Dictionary<string, Runway> Runways { get; } = new();
    }

    public class Runway
    {
        public string Identifier { get; set; }       // e.g. "RW17L"
        public Waypoint Threshold { get; set; }
        public double? MagneticBearing { get; set; }  // degrees
        public int? LengthFt { get; set; }
    }
}
