using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using SIDSTARRenderer.Models;

namespace SIDSTARRenderer.Parsers
{
    /// <summary>
    /// Parses the FAA CIFP file (ARINC 424 format).
    ///
    /// ARINC 424 is a fixed-width format where every line is exactly 132 characters.
    /// Col 5 is the section code, and the subsection code is col 6 (most
    /// sections) or col 13 (airport "P" section).
    ///
    /// Record types we read:
    ///   D  / DB  — VHF navaid (VOR/DME) / NDB
    ///   EA       — Enroute waypoint
    ///   PA       — Airport reference point (+ magnetic variation, elevation)
    ///   PC       — Terminal waypoint
    ///   PG       — Runway threshold
    ///   PN       — Terminal NDB
    ///   PD/PE/PF — SID / STAR / Approach leg
    ///
    /// ARINC 424 spec column positions are 1-indexed in the docs,
    /// but we use 0-indexed substrings in code.
    /// </summary>
    public class Arinc424Parser
    {
        // Parsed results
        public Dictionary<string, List<Procedure>> ProceduresByAirport { get; private set; } = new();
        public Dictionary<string, Airport> Airports { get; private set; } = new();

        // Fix tables. Identifiers are NOT globally unique (a VOR, an NDB and
        // a waypoint can share an ident, and terminal waypoints are only
        // unique within their airport), so each table is keyed the way the
        // leg record references it: ident+region, or airport+ident.
        private readonly Dictionary<string, Waypoint> _enrouteWaypoints = new();  // ident|region
        private readonly Dictionary<string, Waypoint> _terminalWaypoints = new(); // airport|ident
        private readonly Dictionary<string, Waypoint> _vhfNavaids= = new();        // ident|region
        private readonly Dictionary<string, Waypoint> _ndbs = new();              // ident|region
        private readonly Dictionary<string, Waypoint> _terminalNdbs = new();      // airport|ident
        private readonly Dictionary<string, List<Waypoint>> _byIdent = new();     // fallback

        public int FixCount => _enrouteWaypoints.Count + _terminalWaypoints.Count + _vhfNavaids.Count +
                               _ndbs.Count + _terminalNdbs.Count +
                               Airports.Values.Sum(a => a.Runways.Count);

        private readonly string _filePath;

        public Arinc424Parser(string filePath)
        {
            _filePath = filePath;
        }

        public void Parse()
        {
            if (!File.Exists(_filePath))
                throw new FileNotFoundException($"CIFP file not found: {_filePath}");

            var lines = File.ReadAllLines(_filePath);
            Console.WriteLine($"[Parser] Loaded {lines.Length} records.");

            var rawProcedureRecords = new List<string>();

            foreach (var line in lines)
            {
                if (line.Length < 60 || line[0] != 'S') continue; // skip header records

                var sectionCode = GetSectionCode(line);
                var subsectionCode = GetSubsectionCode(line, sectionCode);

                // Only primary records (continuation number 0 or 1) carry the
                // fields we read; later continuations reuse the columns for
                // other data.
                switch (sectionCode)
                {
                    case "P" when subsectionCode is "D" or "E" or "F":
                        if (IsPrimary(line[38])) rawProcedureRecords.Add(line);
                        break;

                    case "P" when subsectionCode == "C":
                        if (IsPrimary(line[21])) ParseTerminalWaypoint(line);
                        break;

                    case "P" when subsectionCode == "A":
                        if (IsPrimary(line[21])) ParseAirport(line);
                        break;

                    case "P" when subsectionCode == "G":
                        if (IsPrimary(line[21])) ParseRunway(line);
                        break;

                    case "P" when subsectionCode == "N":
                        if (IsPrimary(line[21])) ParseNdb(line, terminal: true);
                        break;

                    case "E" when subsectionCode == "A":
                        if (IsPrimary(line[21])) ParseEnrouteWaypoint(line);
                        break;

                    case "D" when subsectionCode == " ":
                        if (IsPrimary(line[21])) ParseVhfNavaid(line);
                        break;

                    case "D" when subsectionCode == "B":
                        if (IsPrimary(line[21])) ParseNdb(line, terminal: false);
                        break;
                }
            }

            // Now build procedure objects from the raw records
            BuildProcedures(rawProcedureRecords);

            // Resolve fixes, navaids and arc centers in procedures
            ResolveProcedureWaypoints();

            Console.WriteLine($"[Parser] Parsed {FixCount} fixes (waypoints, navaids, runways).");
            Console.WriteLine($"[Parser] Parsed procedures for {ProceduresByAirport.Count} airports.");
        }

        private static bool IsPrimary(char continuation) => continuation is '0' or '1' or ' ';

        // Section/Subsection helpers

        /// <summary>
        /// Col 5 (0-indexed: 4) in ARINC 424 is the Section Code.
        /// This tells you the broad category: P=Airport, E=Enroute, D=Navaid.
        /// </summary>
        private string GetSectionCode(string line)
        {
            if (line.Length < 5) return "";
            return line[4].ToString();
        }

        /// <summary>
        /// Subsection code position depends on the section code.
        ///
        /// For "P" (Airport) records, col 6 (0-indexed 5) is always blank. The
        /// real subsection sits at col 13 (0-indexed 12), after the 4-char
        /// airport ICAO ident (cols 7-10) and 2-char ICAO region code (cols
        /// 11-12). D = SID, E = STAR, F = Approach, C = terminal waypoint,
        /// G = runway, A = airport, N = terminal NDB.
        ///
        /// For every other section (e.g. "E" Enroute, "D" Navaid), col 6
        /// (0-indexed 5) IS the subsection code. For VHF navaids it is blank.
        /// </summary>
        private string GetSubsectionCode(string line, string sectionCode)
        {
            if (sectionCode == "P")
                return line.Length < 13 ? "" : line[12].ToString();

            return line.Length < 6 ? "" : line[5].ToString();
        }

        // Fix parsing

        private void ParseEnrouteWaypoint(string line)
        {
            var wp = ParseFixAt(line, identStart: 13, identLen: 5, regionStart: 19, latStart: 32, type: "WP");
            if (wp == null) return;
            _enrouteWaypoints[Key(wp.Identifier, wp.Region)] = wp;
            Index(wp);
        }

        private void ParseTerminalWaypoint(string line)
        {
            var wp = ParseFixAt(line, identStart: 13, identLen: 5, regionStart: 19, latStart: 32, type: "WP");
            if (wp == null) return;
            _terminalWaypoints[Key(Field(line, 6, 4), wp.Identifier)] = wp;
            Index(wp);
        }

        /// <summary>
        /// VHF navaid (VOR, VOR/DME, VORTAC, or DME-only). VOR lat/lon at cols
        /// 33-51; DME-only stations leave that blank and use cols 56-74.
        /// Station declination (cols 75-79) is what the navaid's radials are
        /// referenced to.
        /// </summary>
        private void ParseVhfNavaid(string line)
        {
            var wp = ParseFixAt(line, identStart: 13, identLen: 4, regionStart: 19, latStart: 32, type: "VOR")
                     ?? ParseFixAt(line, identStart: 13, identLen: 4, regionStart: 19, latStart: 55, type: "VOR");
            if (wp == null) return;
            wp.MagneticVariation = ParseMagVar(Field(line, 74, 5));
            _vhfNavaids[Key(wp.Identifier, wp.Region)] = wp;
            Index(wp);
        }

        private void ParseNdb(string line, bool terminal)
        {
            var wp = ParseFixAt(line, identStart: 13, identLen: 4, regionStart: 19, latStart: 32, type: "NDB");
            if (wp == null) return;
            wp.MagneticVariation = ParseMagVar(Field(line, 74, 5));
            if (terminal)
                _terminalNdbs[Key(Field(line, 6, 4), wp.Identifier)] = wp;
            else
                _ndbs[Key(wp.Identifier, wp.Region)] = wp;
            Index(wp);
        }

        /// <summary>
        /// Airport reference point: lat/lon cols 33-51, magnetic variation
        /// cols 52-56 (e.g. "E0040" = 4.0° east), elevation cols 57-61.
        /// </summary>
        private void ParseAirport(string line)
        {
            var icao = Field(line, 6, 4);
            var lat = ParseLatitude(Field(line, 32, 9));
            var lon = ParseLongitude(Field(line, 41, 10));
            if (icao == "" || lat == null || lon == null) return;

            var airport = GetOrCreateAirport(icao);
            airport.ReferencePoint = new Waypoint
            {
                Identifier = icao,
                Region = Field(line, 10, 2),
                Latitude = lat.Value,
                Longitude = lon.Value,
                WaypointType = "APT"
            };
            airport.MagneticVariation = ParseMagVar(Field(line, 51, 5)) ?? 0;
            airport.ReferencePoint.MagneticVariation = airport.MagneticVariation;
            if (int.TryParse(Field(line, 56, 5), out var elev))
                airport.ElevationFt = elev;
        }

        /// <summary>
        /// Runway threshold: ident cols 14-18, length cols 23-27, magnetic
        /// bearing cols 28-31 (tenths), threshold lat/lon cols 33-51.
        /// </summary>
        private void ParseRunway(string line)
        {
            var icao = Field(line, 6, 4);
            var wp = ParseFixAt(line, identStart: 13, identLen: 5, regionStart: 10, latStart: 32, type: "RWY");
            if (wp == null) return;

            var runway = new Runway
            {
                Identifier = wp.Identifier,
                Threshold = wp,
                MagneticBearing = ParseTenths(Field(line, 27, 4)),
                LengthFt = int.TryParse(Field(line, 22, 5), out var len) ? len : null
            };
            GetOrCreateAirport(icao).Runways[runway.Identifier] = runway;
        }

        private Airport GetOrCreateAirport(string icao)
        {
            if (!Airports.TryGetValue(icao, out var airport))
                Airports[icao] = airport = new Airport { Icao = icao };
            return airport;
        }

        private Waypoint ParseFixAt(string line, int identStart, int identLen, int regionStart, int latStart, string type)
        {
            var ident = Field(line, identStart, identLen);
            var lat = ParseLatitude(Field(line, latStart, 9));
            var lon = ParseLongitude(Field(line, latStart + 9, 10));
            if (ident == "" || lat == null || lon == null) return null;

            return new Waypoint
            {
                Identifier = ident,
                Region = Field(line, regionStart, 2),
                WaypointType = type,
                Latitude = lat.Value,
                Longitude = lon.Value
            };
        }

        private void Index(Waypoint wp)
        {
            if (!_byIdent.TryGetValue(wp.Identifier, out var list))
                _byIdent[wp.Identifier] = list = new List<Waypoint>();
            list.Add(wp);
        }

        private static string Key(string a, string b) => $"{a}|{b}";

        // Procedure parsing

        /// <summary>
        /// Groups raw procedure lines by airport+procedure name, then builds
        /// Procedure objects with their ordered legs.
        /// </summary>
        private void BuildProcedures(List<string> records)
        {
            // Group lines by airport ICAO + procedure name
            var groups = new Dictionary<string, (string Airport, string Name, ProcedureType Type, List<string> Lines)>();

            foreach (var line in records)
            {
                if (line.Length < 30) continue;

                var airport = line.Substring(6, 4).Trim(); // full 4-char ICAO ident, e.g. "KOKC"
                var procName = line.Substring(13, 6).Trim();

                // Subsection code (col 13, 0-indexed 12) reliably tells us SID vs
                // STAR vs Approach. The "route type" at col 20 (0-indexed 19)
                // encodes which part of the procedure a leg belongs to, and
                // its meaning differs between SIDs and STARs.
                var procType = GetProcedureType(line[12]);
                if (procType == null) continue;

                // Include the type in the key: an approach and a SID can share a name.
                var key = $"{airport}_{procType}_{procName}";
                if (!groups.ContainsKey(key))
                    groups[key] = (airport, procName, procType.Value, new List<string>());

                groups[key].Lines.Add(line);
            }

            // Build Procedure objects
            foreach (var (_, group) in groups)
            {
                var procedure = new Procedure
                {
                    AirportIcao = group.Airport,
                    Name = group.Name,
                    Type = group.Type
                };

                // Parse legs, then sort by (RouteType, Transition, SequenceNumber)
                // so each transition's legs stay contiguous and in order
                var legs = group.Lines
                    .Select(ParseProcedureLeg)
                    .Where(l => l != null)
                    .OrderBy(l => l.RouteType)
                    .ThenBy(l => l.Transition)
                    .ThenBy(l => l.SequenceNumber)
                    .ToList();

                procedure.Legs.AddRange(legs);

                if (!ProceduresByAirport.ContainsKey(group.Airport))
                    ProceduresByAirport[group.Airport] = new List<Procedure>();

                ProceduresByAirport[group.Airport].Add(procedure);
            }
        }

        private ProcedureLeg ParseProcedureLeg(string line)
        {
            if (line.Length < 120) return null;

            try
            {
                var leg = new ProcedureLeg
                {
                    // Transition identifier (cols 21-25): the runway or enroute
                    // fix this leg belongs to, or "ALL"/blank for the shared
                    // common route every transition feeds into/out of.
                    Transition = Field(line, 20, 6),
                    RouteType = line[19],
                    WaypointIdentifier = Field(line, 29, 5),
                    FixRegion = Field(line, 34, 2),
                    FixSection = line.Substring(36, 2),
                    WaypointDescription = line.Substring(39, 4),
                    TurnDirection = line[43],
                    LegType = Field(line, 47, 2),
                    RecommendedNavaid = Field(line, 50, 4),
                    RecommendedNavaidRegion = Field(line, 54, 2),
                    ArcRadiusNm = ParseThousandths(Field(line, 56, 6)),
                    Theta = ParseTenths(Field(line, 62, 4)),
                    RhoNm = ParseTenths(Field(line, 66, 4)),
                    RecommendedNavaidSection = line.Substring(78, 2),
                    CenterFix = Field(line, 106, 5),
                    CenterFixRegion = Field(line, 112, 2),
                    CenterFixSection = line.Substring(114, 2),
                    SpeedDescriptor = Field(line, 117, 1)
                };

                if (string.IsNullOrEmpty(leg.LegType)) return null;

                if (int.TryParse(line.Substring(26, 3).Trim(), out int seq))
                    leg.SequenceNumber = seq;

                // Magnetic course (cols 71-74, tenths of a degree), or a true
                // course when the last character is 'T' (e.g. "123T").
                var course = Field(line, 70, 4);
                if (course.EndsWith("T"))
                {
                    leg.CourseIsTrue = true;
                    if (double.TryParse(course.TrimEnd('T'), NumberStyles.Float, CultureInfo.InvariantCulture, out var c))
                        leg.Course = c;
                }
                else
                {
                    leg.Course = ParseTenths(course);
                }

                // Route/holding distance (cols 75-78, tenths of NM), or a hold
                // leg time when prefixed with 'T' ("T010" = 1.0 minute).
                var distance = Field(line, 74, 4);
                if (distance.StartsWith("T"))
                    leg.HoldTimeMinutes = ParseTenths(distance.Substring(1));
                else
                    leg.DistanceNm = ParseTenths(distance);

                // Altitude Descriptor (col 83, 0-indexed 82), Altitude1 (cols
                // 85-89, 0-indexed 84-88), Altitude2 (cols 90-94, 0-indexed
                // 89-93). Values are literal feet, not hundreds of feet — no
                // multiplier. Confirmed against real leg records: a '+' with
                // only Altitude1 set reads e.g. "01800" (1,800ft, a plausible
                // initial-climb altitude), and a 'B' (between) with both set
                // reads e.g. "17000"/"12000" (a plausible STAR crossing window).
                // The field at cols 95-99 (0-indexed 94-98) is a separate
                // "Transition Altitude" boilerplate field, not this leg's own
                // constraint
                leg.AltitudeDescriptor = line[82].ToString().Trim();
                if (int.TryParse(line.Substring(84, 5).Trim(), out int alt1))
                    leg.AltitudeConstraint1 = alt1;
                if (int.TryParse(line.Substring(89, 5).Trim(), out int alt2))
                    leg.AltitudeConstraint2 = alt2;

                // Speed constraint (cols 100-102, 0-indexed 99-101).
                if (int.TryParse(line.Substring(99, 3).Trim(), out int speed) && speed > 0)
                    leg.SpeedConstraint = speed;

                return leg;
            }
            catch
            {
                return null;
            }
        }

        private void ResolveProcedureWaypoints()
        {
            foreach (var (icao, procedures) in ProceduresByAirport)
            {
                Airports.TryGetValue(icao, out var airport);

                foreach (var procedure in procedures)
                {
                    foreach (var leg in procedure.Legs)
                    {
                        leg.ResolvedWaypoint = ResolveFix(leg.WaypointIdentifier, leg.FixRegion, leg.FixSection, airport);
                        leg.ResolvedNavaid = ResolveFix(leg.RecommendedNavaid, leg.RecommendedNavaidRegion, leg.RecommendedNavaidSection, airport);
                        leg.ResolvedCenterFix = ResolveFix(leg.CenterFix, leg.CenterFixRegion, leg.CenterFixSection, airport);
                    }
                }
            }
        }

        /// <summary>
        /// Looks a fix up in the table its section code points to (e.g. "D "
        /// → VHF navaids, "PG" → this airport's runways). Falls back to the
        /// same-named fix nearest the airport if the referenced record is
        /// missing.
        /// </summary>
        public Waypoint ResolveFix(string ident, string region, string section, Airport airport)
        {
            if (string.IsNullOrEmpty(ident)) return null;
            var icao = airport?.Icao ?? "";

            Waypoint found = section switch
            {
                "EA" => Lookup(_enrouteWaypoints, Key(ident, region)),
                "PC" => Lookup(_terminalWaypoints, Key(icao, ident)) ?? Lookup(_enrouteWaypoints, Key(ident, region)),
                "PG" => airport != null && airport.Runways.TryGetValue(ident, out var rwy) ? rwy.Threshold : null,
                "PN" => Lookup(_terminalNdbs, Key(icao, ident)),
                "PA" => Airports.TryGetValue(ident, out var apt) ? apt.ReferencePoint : null,
                "D " => Lookup(_vhfNavaids, Key(ident, region)),
                "DB" => Lookup(_ndbs, Key(ident, region)) ?? Lookup(_terminalNdbs, Key(icao, ident)),
                _ => null
            };
            if (found != null) return found;

            if (!_byIdent.TryGetValue(ident, out var candidates)) return null;
            var sameRegion = candidates.Where(c => c.Region == region).ToList();
            var pool = sameRegion.Count > 0 ? sameRegion : candidates;
            if (airport?.ReferencePoint == null) return pool[0];

            var origin = airport.ReferencePoint.Point;
            return pool.OrderBy(c => Services.GeoMath.DistanceNm(origin, c.Point)).First();
        }

        private static Waypoint Lookup(Dictionary<string, Waypoint> table, string key) =>
            table.TryGetValue(key, out var wp) ? wp : null;

        // Field parsing

        private static string Field(string line, int start, int length)
        {
            if (start >= line.Length) return "";
            return line.Substring(start, Math.Min(length, line.Length - start)).Trim();
        }

        private static double? ParseTenths(string raw) =>
            int.TryParse(raw, out var v) ? v / 10.0 : null;

        private static double? ParseThousandths(string raw) =>
            int.TryParse(raw, out var v) && v > 0 ? v / 1000.0 : null;

        /// <summary>"E0040" → +4.0, "W0133" → -13.3 (degrees, east positive).</summary>
        private static double? ParseMagVar(string raw)
        {
            if (raw.Length < 5 || (raw[0] != 'E' && raw[0] != 'W')) return null;
            if (!int.TryParse(raw.Substring(1, 4), out var tenths)) return null;
            return raw[0] == 'W' ? -tenths / 10.0 : tenths / 10.0;
        }

        // Coordinate parsing

        /// <summary>
        /// ARINC 424 latitude format: HDDMMSSss
        /// H = N/S hemisphere, DD = degrees, MM = minutes, SSss = seconds
        /// with two implied decimal places.
        /// </summary>
        private static double? ParseLatitude(string raw)
        {
            raw = raw.Trim();
            if (raw.Length < 9 || (raw[0] != 'N' && raw[0] != 'S')) return null;

            if (!int.TryParse(raw.Substring(1, 2), out var deg) ||
                !int.TryParse(raw.Substring(3, 2), out var min) ||
                !int.TryParse(raw.Substring(5, 4), out var sec100)) return null;

            double result = deg + (min / 60.0) + (sec100 / 100.0 / 3600.0);
            return raw[0] == 'S' ? -result : result;
        }

        /// <summary>
        /// ARINC 424 longitude format: HDDDMMSSss
        /// H = E/W hemisphere, DDD = degrees (3 digits for longitude)
        /// </summary>
        private static double? ParseLongitude(string raw)
        {
            raw = raw.Trim();
            if (raw.Length < 10 || (raw[0] != 'E' && raw[0] != 'W')) return null;

            if (!int.TryParse(raw.Substring(1, 3), out var deg) ||
                !int.TryParse(raw.Substring(4, 2), out var min) ||
                !int.TryParse(raw.Substring(6, 4), out var sec100)) return null;

            double result = deg + (min / 60.0) + (sec100 / 100.0 / 3600.0);
            return raw[0] == 'W' ? -result : result;
        }

        /// <summary>Maps the Airport-section subsection code to a procedure category.</summary>
        private ProcedureType? GetProcedureType(char subsectionCode)
        {
            return subsectionCode switch
            {
                'D' => ProcedureType.SID,
                'E' => ProcedureType.STAR,
                'F' => ProcedureType.Approach,
                _ => null
            };
        }
    }
}
