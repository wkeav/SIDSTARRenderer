using System;
using System.Linq;
using SIDSTARRenderer.Services;
using SIDSTARRenderer.Models;

namespace SIDSTARRenderer.Tests
{
    /// <summary>
    /// Simple smoke test — run this before building the UI to confirm
    /// the parser is working against the real CIFP file.
    /// 
    /// You can call RunAll() from a temporary console app entry point,
    /// or just paste the body into a top-level Program.cs to test quickly.
    /// </summary>
    public static class ParserSmokeTest
    {
        public static void RunAll(string cifpFilePath)
        {
            Console.WriteLine("=== CIFP Parser Smoke Test ===\n");

            var service = new CifpService();

            Console.WriteLine("Loading CIFP file...");
            service.Load(cifpFilePath);
            Console.WriteLine($"✓ Loaded {service.TotalWaypointCount} waypoints across {service.TotalAirportCount} airports.\n");

            // Test 1 — Does KOKC exist?
            TestAirportExists(service, "KOKC");

            // Test 2 — Does KOKC have SIDs?
            TestHasProcedures(service, "KOKC");

            // Test 3 — Can we get plottable legs?
            TestPlottableLegs(service, "KOKC");

            // Test 4 — Do runway transitions produce clean, non-tangled paths?
            TestTransitionPaths(service, "KOKC");

            // Test 5 — Do altitude/speed crossing restrictions parse correctly?
            TestAltitudeSpeedConstraints(service, "KOKC");

            // Test 6 — Are coordinates decoded correctly (seconds have 2 implied decimals)?
            TestCoordinateDecoding(service);

            // Test 7 — Do navaid/runway/terminal fixes resolve across the whole database?
            TestFixResolution(service);

            // Test 8 — Do SIDs start at the runway and keep fix-less legs (VA/VM)?
            TestRunwayStartAndFixlessLegs(service);

            // Test 9 — Are STAR route types / "ALL" common routes ordered correctly?
            TestStarOrderingAndCommonRoutes(service);

            // Test 10 — Are RF arcs, DME arcs and holds drawn as curves?
            TestCurvedLegs(service);

            // Test 11 — Does geometry build for every SID/STAR without errors?
            TestAllGeometry(service);

            Console.WriteLine("\n=== All tests passed ===");
        }

        private static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        private static void TestCoordinateDecoding(CifpService service)
        {
            // Raw KOKC PA record: N35233506 W097360276 = 35°23'35.06"N 97°36'02.76"W
            var arp = service.GetAirport("KOKC")?.ReferencePoint;
            bool ok = arp != null && Math.Abs(arp.Latitude - 35.393072) < 1e-5 && Math.Abs(arp.Longitude + 97.600767) < 1e-5;
            Console.WriteLine($"[Test 6] KOKC ARP = ({arp?.Latitude:F6}, {arp?.Longitude:F6}), expected (35.393072, -97.600767): {(ok ? "✓" : "✗")}");
            var apt = service.GetAirport("KOKC");
            Console.WriteLine($"         KOKC magvar {apt?.MagneticVariation:+0.0;-0.0}°, elevation {apt?.ElevationFt}ft, {apt?.Runways.Count} runways");
            Check(ok, "Airport reference point decoded incorrectly.");
            Check(apt.MagneticVariation == 4.0 && apt.ElevationFt == 1296 && apt.Runways.ContainsKey("RW13"),
                  "KOKC magvar/elevation/runways not parsed.");
        }

        private static void TestFixResolution(CifpService service)
        {
            int total = 0, resolved = 0, navaids = 0;
            var bySection = new System.Collections.Generic.Dictionary<string, (int Total, int Resolved)>();

            foreach (var icao in service.GetAirports())
            {
                foreach (var proc in service.GetSIDs(icao).Concat(service.GetSTARs(icao)))
                {
                    foreach (var leg in proc.Legs.Where(l => l.HasFix))
                    {
                        total++;
                        var ok = leg.ResolvedWaypoint != null;
                        if (ok) resolved++;
                        if (ok && leg.ResolvedWaypoint.WaypointType is "VOR" or "NDB") navaids++;
                        bySection.TryGetValue(leg.FixSection, out var s);
                        bySection[leg.FixSection] = (s.Total + 1, s.Resolved + (ok ? 1 : 0));
                    }
                }
            }

            var pct = 100.0 * resolved / total;
            Console.WriteLine($"[Test 7] SID/STAR fixes resolved: {resolved}/{total} ({pct:F2}%), of which {navaids} are VOR/NDB {(pct > 99.5 ? "✓" : "✗")}");
            foreach (var (section, s) in bySection.OrderBy(kv => kv.Key))
                Console.WriteLine($"           section '{section}': {s.Resolved}/{s.Total}");
            Check(pct > 99.5, "Too many procedure fixes are unresolved.");
        }

        private static void TestRunwayStartAndFixlessLegs(CifpService service)
        {
            var funnl3 = service.GetSIDs("KOKC").FirstOrDefault(s => s.Name == "FUNNL3");
            if (funnl3 == null) { Console.WriteLine("[Test 8] FUNNL3 not found, skipping."); return; }

            var route = service.GetRouteGeometry(funnl3, "RW13", "PHARA");
            var rw31 = service.GetAirport("KOKC").Runways["RW31"].Threshold.Point;
            var startOk = route.StartPoint != null && GeoMath.DistanceNm(route.StartPoint.Value, rw31) < 0.01;

            var va = route.Legs.First();
            var vaOk = va.Leg.LegType == "VA" && va.Points.Count == 2 && va.IsEstimated && va.Annotation == "↑1800";
            var heading = vaOk ? GeoMath.BearingDeg(va.Points[0], va.Points[1]) : 0;
            var vm = route.Legs[1];
            var vmOk = vm.Leg.LegType == "VM" && vm.Points.Count == 2 && vm.Annotation == "VECTORS";

            Console.WriteLine($"[Test 8] FUNNL3 RW13 starts at departure end (RW31 threshold): {(startOk ? "✓" : "✗")}");
            Console.WriteLine($"         VA leg drawn, true heading {heading:F1}° (131.1° mag + 4.0° var), " +
                              $"{GeoMath.DistanceNm(va.Points[0], va.Points[^1]):F1} NM, '{va.Annotation}': {(vaOk ? "✓" : "✗")}");
            Console.WriteLine($"         VM leg drawn as vectors stub: {(vmOk ? "✓" : "✗")}, following DF dashed: {(route.Legs[2].IsEstimated ? "✓" : "✗")}");
            Check(startOk && vaOk && vmOk && Math.Abs(heading - 135.1) < 0.5 && route.Legs[2].IsEstimated,
                  "SID start / fix-less legs not drawn correctly.");
        }

        private static void TestStarOrderingAndCommonRoutes(CifpService service)
        {
            var star = service.GetSTARs("KOKC").FirstOrDefault(s => s.Name == "CAMET3") ?? service.GetSTARs("KOKC").First();
            var enroute = service.GetEnrouteTransitions(star);
            var runways = service.GetRunwayTransitions(star);
            var path = service.GetTransitionPath(star, runways.FirstOrDefault(), enroute.FirstOrDefault());

            var firstIsEnroute = enroute.Count == 0 || path.First().Transition == enroute[0];
            var hasCommon = path.Any(l => CifpService.RoleOf(star.Type, l.RouteType) == SegmentRole.CommonRoute);
            var lastIsRunway = runways.Count == 0 || path.Last().Transition == runways[0];

            Console.WriteLine($"[Test 9] {star.Name} enroute: {string.Join(", ", enroute)} | runway: {string.Join(", ", runways)}");
            Console.WriteLine($"         path starts with enroute transition: {(firstIsEnroute ? "✓" : "✗")}, " +
                              $"includes common route: {(hasCommon ? "✓" : "✗")}, ends with runway transition: {(lastIsRunway ? "✓" : "✗")}");
            Console.WriteLine($"         {string.Join(" ", path.Select(l => l.HasFix ? l.WaypointIdentifier : $"({l.LegType})"))}");

            // Every KOKC procedure with a common route must include it in its path.
            var missing = service.GetSIDs("KOKC").Concat(service.GetSTARs("KOKC"))
                .Where(p => p.Legs.Any(l => CifpService.RoleOf(p.Type, l.RouteType) == SegmentRole.CommonRoute))
                .Where(p => !service.GetTransitionPath(p, service.GetRunwayTransitions(p).FirstOrDefault(),
                                                          service.GetEnrouteTransitions(p).FirstOrDefault())
                        .Any(l => CifpService.RoleOf(p.Type, l.RouteType) == SegmentRole.CommonRoute))
                .Select(p => p.Name).ToList();
            Console.WriteLine($"         KOKC procedures missing their common route: {(missing.Count == 0 ? "none ✓" : string.Join(", ", missing) + " ✗")}");

            Check(firstIsEnroute && hasCommon && lastIsRunway && missing.Count == 0, "STAR path ordering / common route broken.");
        }

        private static void TestCurvedLegs(CifpService service)
        {
            // RF: KATL ZELAN4 RW27R has a radius-to-fix leg around center CFZJF (3.46 NM)
            var rfOk = CheckCurve(service, "KATL", "ZELAN4", "RF", (route, g) =>
            {
                var center = g.Leg.ResolvedCenterFix?.Point;
                if (center == null || g.Points.Count < 4) return false;
                return g.Points.All(p => Math.Abs(GeoMath.DistanceNm(center.Value, p) - 3.46) < 0.15);
            });

            // AF: KHLN STAKK5 has a DME arc 15 NM around HLN
            var afOk = CheckCurve(service, "KHLN", "STAKK5", "AF", (route, g) =>
            {
                var center = g.Leg.ResolvedNavaid?.Point;
                if (center == null || g.Points.Count < 4) return false;
                return g.Points.All(p => Math.Abs(GeoMath.DistanceNm(center.Value, p) - 15.0) < 0.3);
            });

            // HM: KEVW FBR1 holds at FBR — closed racetrack that starts and ends at the fix
            var hmOk = CheckCurve(service, "KEVW", "FBR1", "HM", (route, g) =>
            {
                var fix = g.Leg.ResolvedWaypoint?.Point;
                return fix != null && g.IsHold && g.Points.Count > 20 &&
                       GeoMath.DistanceNm(g.Points[^1], fix.Value) < 0.01;
            });

            Check(rfOk && afOk && hmOk, "Curved legs (RF/AF/hold) not drawn correctly.");
        }

        private static void TestAllGeometry(CifpService service)
        {
            int procedures = 0, legs = 0, unplaced = 0;
            var unplacedByType = new System.Collections.Generic.Dictionary<string, int>();

            foreach (var icao in service.GetAirports())
            foreach (var proc in service.GetSIDs(icao).Concat(service.GetSTARs(icao)))
            foreach (var rwy in service.GetRunwayTransitions(proc).DefaultIfEmpty(null))
            {
                var route = service.GetRouteGeometry(proc, rwy, service.GetEnrouteTransitions(proc).FirstOrDefault());
                procedures++;
                foreach (var g in route.Legs)
                {
                    legs++;
                    if (g.Points.Count > 0) continue;
                    unplaced++;
                    unplacedByType[g.Leg.LegType] = unplacedByType.GetValueOrDefault(g.Leg.LegType) + 1;
                }
            }

            var pct = 100.0 * unplaced / Math.Max(1, legs);
            Console.WriteLine($"[Test 11] Built {procedures} routes, {legs} legs; unplaced legs: {unplaced} ({pct:F2}%) {(pct < 0.5 ? "✓" : "✗")}");
            if (unplaced > 0)
                Console.WriteLine($"          by type: {string.Join(", ", unplacedByType.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key}={kv.Value}"))}");
            Check(pct < 0.5, "Too many legs could not be placed on the map.");
        }

        private static bool CheckCurve(CifpService service, string icao, string procName, string legType,
                                       Func<RouteGeometry, LegGeometry, bool> check)
        {
            var proc = service.GetSIDs(icao).Concat(service.GetSTARs(icao)).FirstOrDefault(p => p.Name == procName);
            if (proc == null)
            {
                Console.WriteLine($"[Test 10] {icao} {procName} not found in this cycle, skipping {legType}.");
                return true;
            }

            foreach (var rwy in service.GetRunwayTransitions(proc).DefaultIfEmpty(null))
            foreach (var enr in service.GetEnrouteTransitions(proc).DefaultIfEmpty(null))
            {
                var route = service.GetRouteGeometry(proc, rwy, enr);
                var g = route.Legs.FirstOrDefault(l => l.Leg.LegType == legType);
                if (g == null) continue;

                var ok = check(route, g);
                Console.WriteLine($"[Test 10] {icao} {procName} ({rwy ?? "-"}/{enr ?? "-"}) {legType} leg " +
                                  $"{g.Leg.WaypointIdentifier}: {g.Points.Count} points {(ok ? "✓" : "✗")}");
                return ok;
            }

            Console.WriteLine($"[Test 10] {icao} {procName}: no {legType} leg found ✗");
            return false;
        }

        private static void TestAirportExists(CifpService service, string icao)
        {
            var airports = service.GetAirports();
            bool found = airports.Contains(icao);
            Console.WriteLine($"[Test 1] {icao} in database: {(found ? "✓ PASS" : "✗ FAIL")}");
            if (!found) throw new InvalidOperationException($"Airport {icao} was not found.");
        }

        private static void TestHasProcedures(CifpService service, string icao)
        {
            var sids = service.GetSIDs(icao);
            var stars = service.GetSTARs(icao);
            Console.WriteLine($"[Test 2] {icao} SIDs: {sids.Count} found {(sids.Count > 0 ? "✓" : "✗")}");
            Console.WriteLine($"         {icao} STARs: {stars.Count} found {(stars.Count > 0 ? "✓" : "✗")}");

            if (sids.Count == 0 || stars.Count == 0)
                throw new InvalidOperationException($"Expected both SIDs and STARs for {icao}.");

            if (sids.Count > 0)
            {
                Console.WriteLine("         SIDs:");
                foreach (var sid in sids.Take(5))
                    Console.WriteLine($"           - {sid.Name} ({sid.Legs.Count} legs)");
            }
        }

        private static void TestPlottableLegs(CifpService service, string icao)
        {
            var sids = service.GetSIDs(icao);
            if (!sids.Any())
                throw new InvalidOperationException($"Cannot test plottable legs because {icao} has no SIDs.");

            var firstSid = sids.First();
            var plottable = service.GetPlottableLegs(firstSid);
            Console.WriteLine($"[Test 3] '{firstSid.Name}' plottable legs: {plottable.Count}/{firstSid.Legs.Count} {(plottable.Count > 0 ? "✓" : "✗")}");

            if (plottable.Count == 0)
                throw new InvalidOperationException($"SID {firstSid.Name} has no plottable legs.");

            foreach (var leg in plottable)
                Console.WriteLine($"           {leg.SequenceNumber:D3} {leg.WaypointIdentifier,-6} [{leg.LegType}] " +
                                  $"({leg.ResolvedWaypoint.Latitude:F4}, {leg.ResolvedWaypoint.Longitude:F4})");
        }

        private static void TestTransitionPaths(CifpService service, string icao)
        {
            var sids = service.GetSIDs(icao);
            var funnl3 = sids.FirstOrDefault(s => s.Name == "FUNNL3");
            if (funnl3 == null)
            {
                Console.WriteLine("[Test 4] FUNNL3 not found in this cycle, skipping transition check.");
                return;
            }

            var runwayTransitions = service.GetRunwayTransitions(funnl3);
            var enrouteTransitions = service.GetEnrouteTransitions(funnl3);
            Console.WriteLine($"[Test 4] FUNNL3 runway transitions: {string.Join(", ", runwayTransitions)} " +
                               $"{(runwayTransitions.Count > 0 ? "✓" : "✗")}");
            Console.WriteLine($"         FUNNL3 enroute transitions: {string.Join(", ", enrouteTransitions)} " +
                               $"{(enrouteTransitions.Count > 0 ? "✓" : "✗")}");
            if (runwayTransitions.Count == 0 || enrouteTransitions.Count == 0)
                throw new InvalidOperationException("Expected FUNNL3 to have both runway and enroute transitions.");

            var path = service.GetTransitionPath(funnl3, runwayTransitions[0], enrouteTransitions[0]);

            // The transition/common seam legitimately repeats one waypoint
            // (the transition's last fix == the common route's first fix) —
            // that's expected, not tangling. Collapsing adjacent duplicates
            // and checking what's left is the real "not tangled" signal.
            var collapsed = path
                .Select((l, i) => (l, i))
                .Where((t, _) => t.i == 0 || t.l.WaypointIdentifier != path[t.i - 1].WaypointIdentifier)
                .Select(t => t.l.WaypointIdentifier)
                .ToList();
            var isTangled = collapsed.Count != collapsed.Distinct().Count();

            Console.WriteLine($"         Path via {runwayTransitions[0]} -> common -> {enrouteTransitions[0]}: " +
                               $"{path.Count} legs, not tangled: {(!isTangled ? "✓" : "✗")}");
            foreach (var leg in path)
            {
                var alt = leg.AltitudeConstraint1 != null || leg.AltitudeConstraint2 != null
                    ? $"{leg.AltitudeDescriptor}{leg.AltitudeConstraint1}/{leg.AltitudeConstraint2}"
                    : "";
                var speed = leg.SpeedConstraint != null ? $"{leg.SpeedConstraint}kt" : "";
                Console.WriteLine($"           [{leg.Transition,-6}] {leg.SequenceNumber:D3} {leg.WaypointIdentifier,-6} " +
                                  $"[{leg.LegType}] alt={alt,-10} speed={speed}");
            }

            if (isTangled)
                throw new InvalidOperationException("Transition path still has merged/tangled legs.");
        }

        private static void TestAltitudeSpeedConstraints(CifpService service, string icao)
        {
            var stars = service.GetSTARs(icao);
            var camet3 = stars.FirstOrDefault(s => s.Name == "CAMET3");
            if (camet3 == null)
            {
                Console.WriteLine("[Test 5] CAMET3 not found in this cycle, skipping constraint check.");
                return;
            }

            var scuffLeg = camet3.Legs.FirstOrDefault(l => l.WaypointIdentifier == "SCUFF");
            Console.WriteLine($"[Test 5] CAMET3 SCUFF leg: descriptor='{scuffLeg?.AltitudeDescriptor}' " +
                               $"alt1={scuffLeg?.AltitudeConstraint1} alt2={scuffLeg?.AltitudeConstraint2} " +
                               $"speed={scuffLeg?.SpeedConstraint}");

            // Ground truth from the raw record: "B 1700012000     280" —
            // between 12,000ft and 17,000ft, at 280kt.
            bool ok = scuffLeg != null
                && scuffLeg.AltitudeDescriptor == "B"
                && scuffLeg.AltitudeConstraint1 == 17000
                && scuffLeg.AltitudeConstraint2 == 12000
                && scuffLeg.SpeedConstraint == 280;

            Console.WriteLine($"         Matches expected 'between 12000-17000ft at 280kt': {(ok ? "✓" : "✗")}");
            if (!ok)
                throw new InvalidOperationException("Altitude/speed constraint fields are misaligned.");
        }
    }
}
