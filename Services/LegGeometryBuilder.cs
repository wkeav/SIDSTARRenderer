using System;
using System.Collections.Generic;
using System.Linq;
using SIDSTARRenderer.Models;

namespace SIDSTARRenderer.Services
{
    /// <summary>What one leg looks like on the map.</summary>
    public class LegGeometry
    {
        public ProcedureLeg Leg { get; init; }

        // The drawn path of this leg (lat/lon), starting where the previous
        // leg ended. Empty if the leg can't be placed.
        public List<GeoPoint> Points { get; } = new();

        // True when the drawn path is an approximation rather than a published
        // track: climb-to-altitude stubs, vectors, intercepts, and the leg
        // flown after vectors. Drawn dashed.
        public bool IsEstimated { get; set; }

        // Where the leg terminates when it doesn't end at a fix ("↑1800",
        // "VECTORS"), drawn at the end of the path.
        public string Annotation { get; set; }

        // A hold drawn as a closed racetrack (Points holds the loop).
        public bool IsHold { get; set; }

        public GeoPoint? End => Points.Count > 0 ? Points[^1] : null;
    }

    public class RouteGeometry
    {
        public List<LegGeometry> Legs { get; } = new();

        // Departure end of the runway a SID starts from (null for STARs or
        // when no runway transition is selected).
        public GeoPoint? StartPoint { get; set; }
        public string StartLabel { get; set; }
    }

    /// <summary>
    /// Turns a list of ARINC 424 legs into drawable geometry, following each
    /// path terminator's actual meaning instead of joining fixes with straight
    /// lines:
    ///   IF/TF/CF/DF      — straight to the fix
    ///   RF / AF          — constant-radius arc / DME arc to the fix
    ///   VA/CA/FA         — heading/course until an altitude (length estimated from climb)
    ///   VI/CI            — heading/course until intercepting the next leg
    ///   VD/CD/FD         — heading/course until a DME distance
    ///   VR/CR            — heading/course until a VOR radial
    ///   FC               — course from a fix for a distance
    ///   VM/FM            — heading/course until ATC vectors (short stub)
    ///   HA/HF/HM         — holding pattern racetrack at the fix
    /// </summary>
    public static class LegGeometryBuilder
    {
        // Assumed climb gradient to place the end of a "climb to altitude"
        // leg. The real point depends on the aircraft; this sits between the
        // 200 ft/NM TERPS minimum and typical airliner performance.
        private const double ClimbGradientFtPerNm = 250;
        private const double VectorStubNm = 4;
        private const double MaxRayNm = 40;
        private const double DefaultHoldSpeedKt = 230;

        public static RouteGeometry Build(List<ProcedureLeg> legs, Airport airport, ProcedureType type, string runwayTransition)
        {
            var route = new RouteGeometry();
            double magVar = airport?.MagneticVariation ?? 0;
            double altitude = airport?.ElevationFt ?? 0;

            GeoPoint? pos = null;
            if (type == ProcedureType.SID)
            {
                pos = DepartureEnd(airport, runwayTransition);
                if (pos != null)
                {
                    route.StartPoint = pos;
                    route.StartLabel = runwayTransition;
                }
                else if (legs.Count > 0 && !legs[0].HasFix && airport?.ReferencePoint != null)
                {
                    // No runway to start from ("ALL" transition) — begin at the
                    // airport so the first heading leg still has an origin.
                    pos = airport.ReferencePoint.Point;
                }
            }

            bool afterVectors = false;

            for (int i = 0; i < legs.Count; i++)
            {
                var leg = legs[i];
                var next = i + 1 < legs.Count ? legs[i + 1] : null;
                var g = new LegGeometry { Leg = leg };
                var fix = leg.ResolvedWaypoint?.Point;
                var course = TrueCourse(leg, magVar);

                switch (leg.LegType)
                {
                    case "IF":
                        if (fix != null) g.Points.Add(fix.Value);
                        break;

                    case "TF":
                    case "CF":
                    case "DF":
                        AddLineTo(g, pos, fix);
                        break;

                    case "RF":
                        AddArcTo(g, pos, fix, leg.ResolvedCenterFix?.Point, leg.TurnDirection);
                        break;

                    case "AF":
                        AddArcTo(g, pos, fix, leg.ResolvedNavaid?.Point, leg.TurnDirection);
                        break;

                    case "VA":
                    case "CA":
                    case "FA":
                    {
                        var start = leg.LegType == "FA" ? fix ?? pos : pos;
                        var target = leg.AltitudeConstraint1 ?? leg.AltitudeConstraint2;
                        if (start != null && course != null)
                        {
                            var climbFt = Math.Max(0, (target ?? altitude) - altitude);
                            var length = Math.Clamp(climbFt / ClimbGradientFtPerNm, 1.0, 15.0);
                            AddRay(g, start.Value, course.Value, length);
                        }
                        g.IsEstimated = true;
                        g.Annotation = target != null ? $"↑{target}" : leg.LegType;
                        break;
                    }

                    case "VI":
                    case "CI":
                        if (pos != null && course != null)
                            AddRay(g, pos.Value, course.Value, InterceptDistance(pos.Value, course.Value, next, magVar));
                        g.IsEstimated = true;
                        g.Annotation = "INTCPT";
                        break;

                    case "VD":
                    case "CD":
                    case "FD":
                    {
                        var start = leg.LegType == "FD" ? fix ?? pos : pos;
                        var navaid = leg.ResolvedNavaid?.Point;
                        if (start != null && course != null)
                        {
                            var length = navaid != null && leg.DistanceNm != null
                                ? RayCircle(start.Value, course.Value, navaid.Value, leg.DistanceNm.Value) ?? VectorStubNm
                                : VectorStubNm;
                            AddRay(g, start.Value, course.Value, length);
                        }
                        g.Annotation = leg.DistanceNm != null ? $"{leg.RecommendedNavaid} {leg.DistanceNm:0.#}DME" : leg.LegType;
                        break;
                    }

                    case "VR":
                    case "CR":
                    {
                        var navaid = leg.ResolvedNavaid;
                        if (pos != null && course != null)
                        {
                            double? length = null;
                            if (navaid != null && leg.Theta != null)
                            {
                                var radial = GeoMath.Normalize(leg.Theta.Value + (navaid.MagneticVariation ?? magVar));
                                length = RayRay(pos.Value, course.Value, navaid.Point, radial, requireForwardOnSecond: true);
                            }
                            AddRay(g, pos.Value, course.Value, length ?? VectorStubNm);
                        }
                        g.Annotation = leg.Theta != null ? $"{leg.RecommendedNavaid} R{leg.Theta:000}" : leg.LegType;
                        break;
                    }

                    case "FC":
                    {
                        var start = fix ?? pos;
                        if (start != null && course != null)
                            AddRay(g, start.Value, course.Value, leg.DistanceNm ?? VectorStubNm);
                        break;
                    }

                    case "VM":
                    case "FM":
                    {
                        var start = leg.LegType == "FM" ? fix ?? pos : pos;
                        if (start != null && course != null)
                            AddRay(g, start.Value, course.Value, VectorStubNm);
                        g.IsEstimated = true;
                        g.Annotation = "VECTORS";
                        break;
                    }

                    case "HA":
                    case "HF":
                    case "HM":
                        if (fix != null)
                        {
                            // Get to the holding fix first (if coming from elsewhere), then the loop.
                            if (pos != null && GeoMath.DistanceNm(pos.Value, fix.Value) > 0.05)
                                g.Points.Add(pos.Value);
                            AddHold(g, leg, fix.Value, course ?? 0);
                            g.IsHold = true;
                            g.Annotation = "HOLD";
                        }
                        break;

                    default:
                        // PI (procedure turn) and anything unusual: just go to the fix.
                        AddLineTo(g, pos, fix);
                        break;
                }

                // The leg after a vectors leg isn't a published track — the
                // controller decides how the aircraft gets there.
                if (afterVectors && g.Points.Count > 1) g.IsEstimated = true;
                afterVectors = leg.LegType is "VM" or "FM";

                if (g.End != null) pos = g.End;
                if (leg.IsHoldLeg() && fix != null) pos = fix; // holds exit at the fix
                if (leg.AltitudeConstraint1 != null) altitude = leg.AltitudeConstraint1.Value;

                route.Legs.Add(g);
            }

            return route;
        }

        private static bool IsHoldLeg(this ProcedureLeg leg) => leg.LegType is "HA" or "HF" or "HM";

        private static double? TrueCourse(ProcedureLeg leg, double airportMagVar)
        {
            if (leg.Course == null) return null;
            if (leg.CourseIsTrue) return leg.Course;
            var variation = leg.ResolvedNavaid?.MagneticVariation ?? airportMagVar;
            return GeoMath.Normalize(leg.Course.Value + variation);
        }

        /// <summary>
        /// A SID starts at the departure end of the runway — i.e. the far
        /// threshold. "RW17B" means both 17L and 17R, so use their midpoint.
        /// </summary>
        public static GeoPoint? DepartureEnd(Airport airport, string runwayTransition)
        {
            if (airport == null || string.IsNullOrEmpty(runwayTransition) || !runwayTransition.StartsWith("RW"))
                return null;

            var runways = MatchRunways(airport, runwayTransition);
            var ends = runways.Select(r => DepartureEnd(airport, r)).Where(p => p != null).Select(p => p.Value).ToList();
            if (ends.Count == 0) return null;

            return new GeoPoint(ends.Average(p => p.Lat), ends.Average(p => p.Lon));
        }

        public static List<Runway> MatchRunways(Airport airport, string ident)
        {
            if (airport.Runways.TryGetValue(ident, out var exact)) return new List<Runway> { exact };

            // "RW17B" (both parallels) or "RW17" without a suffix → every RW17x
            var number = ident.EndsWith("B") ? ident[..^1] : ident;
            return airport.Runways.Values
                .Where(r => r.Identifier.Length == number.Length + 1 && r.Identifier.StartsWith(number))
                .ToList();
        }

        private static GeoPoint? DepartureEnd(Airport airport, Runway runway)
        {
            var opposite = OppositeRunwayIdent(runway.Identifier);
            if (opposite != null && airport.Runways.TryGetValue(opposite, out var far))
                return far.Threshold.Point;

            if (runway.MagneticBearing != null && runway.LengthFt != null)
            {
                var trueBearing = GeoMath.Normalize(runway.MagneticBearing.Value + airport.MagneticVariation);
                return GeoMath.Destination(runway.Threshold.Point, trueBearing, runway.LengthFt.Value / 6076.12);
            }

            return runway.Threshold.Point;
        }

        /// <summary>"RW13" → "RW31", "RW17L" → "RW35R", "RW09C" → "RW27C".</summary>
        private static string OppositeRunwayIdent(string ident)
        {
            if (ident.Length < 4 || !int.TryParse(ident.Substring(2, 2), out var number)) return null;
            var opposite = (number + 18 - 1) % 36 + 1;
            var suffix = ident.Length > 4 ? ident[4] switch { 'L' => "R", 'R' => "L", 'C' => "C", _ => "" } : "";
            return $"RW{opposite:00}{suffix}";
        }

        // Geometry primitives

        private static void AddLineTo(LegGeometry g, GeoPoint? from, GeoPoint? to)
        {
            if (to == null) return;
            if (from != null) g.Points.Add(from.Value);
            g.Points.Add(to.Value);
        }

        private static void AddRay(LegGeometry g, GeoPoint start, double bearing, double lengthNm)
        {
            g.Points.Add(start);
            g.Points.Add(GeoMath.Destination(start, bearing, lengthNm));
        }

        /// <summary>
        /// Arc around a center from the current position to the fix, turning
        /// the published direction. Radius is interpolated between the start
        /// and end radii so small data rounding doesn't leave a kink.
        /// </summary>
        private static void AddArcTo(LegGeometry g, GeoPoint? from, GeoPoint? to, GeoPoint? center, char turn)
        {
            if (to == null) return;
            if (from == null || center == null)
            {
                AddLineTo(g, from, to);
                return;
            }

            var r0 = GeoMath.DistanceNm(center.Value, from.Value);
            var r1 = GeoMath.DistanceNm(center.Value, to.Value);
            var b0 = GeoMath.BearingDeg(center.Value, from.Value);
            var b1 = GeoMath.BearingDeg(center.Value, to.Value);

            var clockwise = GeoMath.Normalize(b1 - b0);
            var sweep = turn switch
            {
                'R' => clockwise,
                'L' => clockwise - 360,
                _ => clockwise <= 180 ? clockwise : clockwise - 360
            };

            int steps = Math.Max(2, (int)Math.Ceiling(Math.Abs(sweep) / 3));
            for (int k = 0; k <= steps; k++)
            {
                var f = (double)k / steps;
                g.Points.Add(GeoMath.Destination(center.Value, b0 + sweep * f, r0 + (r1 - r0) * f));
            }
        }

        /// <summary>
        /// Racetrack holding pattern: the inbound leg ends at the fix on the
        /// published inbound course, turns are standard-rate (3°/s), and the
        /// outbound side is offset toward the turn direction.
        /// </summary>
        private static void AddHold(LegGeometry g, ProcedureLeg leg, GeoPoint fix, double inbound)
        {
            var speed = (double)(leg.SpeedConstraint ?? (int)DefaultHoldSpeedKt);
            var radius = speed / 188.5; // NM, standard-rate turn: V / (3600 · 3° in rad)
            var length = leg.DistanceNm ?? (leg.HoldTimeMinutes ?? 1.0) * speed / 60.0;
            var s = leg.TurnDirection == 'L' ? -1 : 1;

            var c1 = GeoMath.Destination(fix, inbound + 90 * s, radius);
            var c2 = GeoMath.Destination(c1, inbound + 180, length);

            g.Points.Add(fix);
            AddSweep(g, c1, radius, inbound - 90 * s, 180 * s);
            AddSweep(g, c2, radius, inbound + 90 * s, 180 * s);
            g.Points.Add(fix);
        }

        private static void AddSweep(LegGeometry g, GeoPoint center, double radius, double startBearing, double sweep)
        {
            const int steps = 24;
            for (int k = 0; k <= steps; k++)
                g.Points.Add(GeoMath.Destination(center, startBearing + sweep * k / steps, radius));
        }

        /// <summary>
        /// How far to fly a heading before intercepting the next leg. Uses the
        /// next leg's inbound course line through its fix when it has one;
        /// otherwise stops abeam the next fix.
        /// </summary>
        private static double InterceptDistance(GeoPoint pos, double heading, ProcedureLeg next, double magVar)
        {
            var nextFix = next?.ResolvedWaypoint?.Point;
            if (nextFix == null) return VectorStubNm;

            var nextCourse = TrueCourse(next, magVar);
            if (nextCourse != null)
            {
                // Line through the fix along its inbound course; the
                // intercept must happen before reaching the fix.
                var t = RayRay(pos, heading, nextFix.Value, GeoMath.Normalize(nextCourse.Value + 180), requireForwardOnSecond: true);
                if (t != null) return t.Value;
            }

            var (fx, fy) = GeoMath.ToLocal(pos, nextFix.Value);
            var (dx, dy) = GeoMath.Unit(heading);
            var along = fx * dx + fy * dy;
            return along > 0.5 ? Math.Min(along, MaxRayNm) : VectorStubNm;
        }

        /// <summary>
        /// Distance along a ray from p (bearing h1) to where it crosses the
        /// line through q with bearing h2. Null if parallel, behind p, too
        /// far, or (optionally) behind q.
        /// </summary>
        private static double? RayRay(GeoPoint p, double h1, GeoPoint q, double h2, bool requireForwardOnSecond)
        {
            var (qx, qy) = GeoMath.ToLocal(p, q);
            var (ax, ay) = GeoMath.Unit(h1);
            var (bx, by) = GeoMath.Unit(h2);

            var denom = ax * by - ay * bx;
            if (Math.Abs(denom) < 1e-6) return null;

            var t = (qx * by - qy * bx) / denom;
            var s = (qx * ay - qy * ax) / denom;
            if (t <= 0.1 || t > MaxRayNm) return null;
            if (requireForwardOnSecond && s < 0) return null;
            return t;
        }

        /// <summary>Distance along a ray from p to where it reaches the given DME distance from c.</summary>
        private static double? RayCircle(GeoPoint p, double heading, GeoPoint c, double radiusNm)
        {
            var (cx, cy) = GeoMath.ToLocal(p, c);
            var (dx, dy) = GeoMath.Unit(heading);

            // |t·d − c|² = r²  →  t² − 2(d·c)t + |c|² − r² = 0
            var b = dx * cx + dy * cy;
            var disc = b * b - (cx * cx + cy * cy - radiusNm * radiusNm);
            if (disc < 0) return null;

            var sq = Math.Sqrt(disc);
            var t = new[] { b - sq, b + sq }.Where(v => v > 0.1).DefaultIfEmpty(double.NaN).Min();
            return double.IsNaN(t) || t > MaxRayNm ? null : t;
        }
    }
}
