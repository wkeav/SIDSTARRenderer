namespace SIDSTARRenderer.Models
{
    /// <summary>
    /// A single leg within a procedure.
    ///
    /// ARINC 424 defines many leg types ("path terminators"). Some end at a fix
    /// (TF, CF, DF, IF, RF, AF), some end at an altitude (VA, CA, FA), at an
    /// intercept (VI, CI), at a DME distance (VD, CD, FD), at a radial (VR, CR),
    /// at ATC vectors (VM, FM), or are holds (HA, HF, HM). Legs that don't end
    /// at a fix have an empty WaypointIdentifier.
    /// </summary>
    public class ProcedureLeg
    {
        public int SequenceNumber { get; set; }        // Order within the transition
        public string WaypointIdentifier { get; set; } = ""; // The fix this leg terminates at (may be empty)
        public string LegType { get; set; }            // TF, CF, DF, IF, RF, VA, VM, HM, etc.

        public string Transition { get; set; } = "";

        // ARINC 424 route type (col 20). Meaning depends on procedure type;
        // see CifpService.RoleOf for the full SID/STAR tables.
        public char RouteType { get; set; }

        // Where the terminating fix is defined (cols 35-38): region + section
        // + subsection, e.g. "K4" + "EA" (enroute waypoint), "PC" (terminal
        // waypoint), "D " (VOR), "DB" (NDB), "PG" (runway), "PA" (airport).
        public string FixRegion { get; set; } = "";
        public string FixSection { get; set; } = "";

        // Waypoint description code (cols 40-43). Col 41 'Y' or 'B' = fly-over.
        public string WaypointDescription { get; set; } = "";
        public bool IsFlyOver => WaypointDescription.Length > 1 &&
                                 (WaypointDescription[1] == 'Y' || WaypointDescription[1] == 'B');

        public char TurnDirection { get; set; } = ' ';  // 'L', 'R', or blank (col 44)

        // Recommended navaid (cols 51-56, section cols 79-80): the VOR/DME a
        // CF/VD/VR/AF leg's course, DME distance or radial is referenced to.
        public string RecommendedNavaid { get; set; } = "";
        public string RecommendedNavaidRegion { get; set; } = "";
        public string RecommendedNavaidSection { get; set; } = "";

        public double? ArcRadiusNm { get; set; }  // RF legs (cols 57-62)
        public double? Theta { get; set; }        // magnetic bearing from navaid (cols 63-66)
        public double? RhoNm { get; set; }        // distance from navaid (cols 67-70)
        public double? Course { get; set; }       // magnetic course/heading (cols 71-74)
        public bool CourseIsTrue { get; set; }    // course field ends with 'T'
        public double? DistanceNm { get; set; }   // route/hold leg distance (cols 75-78)
        public double? HoldTimeMinutes { get; set; } // "T010" in cols 75-78 = 1.0 min

        // Center fix (cols 107-116): the arc center of an RF leg.
        public string CenterFix { get; set; } = "";
        public string CenterFixRegion { get; set; } = "";
        public string CenterFixSection { get; set; } = "";

        public int? AltitudeConstraint1 { get; set; } // feet MSL
        public int? AltitudeConstraint2 { get; set; }
        public string AltitudeDescriptor { get; set; } // "+", "-", "B", " " (at, above, below, between)
        public int? SpeedConstraint { get; set; }      // knots
        public string SpeedDescriptor { get; set; }    // "@", "-", "+" (at, max, min)

        public Waypoint ResolvedWaypoint { get; set; }
        public Waypoint ResolvedNavaid { get; set; }
        public Waypoint ResolvedCenterFix { get; set; }

        public bool HasFix => !string.IsNullOrEmpty(WaypointIdentifier);
    }
}
