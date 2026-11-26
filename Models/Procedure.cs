using System.Collections.Generic;

namespace SIDSTARRenderer.Models
{
    public enum ProcedureType
    {
        SID,    // Standard Instrument Departure
        STAR,   // Standard Terminal Arrival Route
        Approach
    }

    /// <summary>
    /// A complete SID or STAR procedure , a named sequence of legs
    /// that gets a plane from the runway to the enroute structure (SID)
    /// or from enroute down to the approach (STAR).
    /// </summary>
    public class Procedure
    {
        public string AirportIcao { get; set; }      // e.g. "KOKC"
        public string Name { get; set; }             // e.g. "MIDGE2", "KETCH3"
        public ProcedureType Type { get; set; }
        public string RunwayTransition { get; set; } // Specific runway, or "ALL"
        public List<ProcedureLeg> Legs { get; set; } = new List<ProcedureLeg>();

        public override string ToString() => $"{AirportIcao} {Name} ({Type})";
    }
}
