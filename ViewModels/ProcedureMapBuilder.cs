using System.Collections.Generic;
using System.Linq;
using Mapsui;
using Mapsui.Layers;
using Mapsui.Nts;
using Mapsui.Projections;
using Mapsui.Styles;
using NetTopologySuite.Geometries;
using SIDSTARRenderer.Models;
using SIDSTARRenderer.Services;

namespace SIDSTARRenderer.ViewModels
{
    /// <summary>
    /// Turns a procedure's leg geometry into Mapsui features:
    ///   - each leg's path (solid for published tracks, dashed for estimated
    ///     segments like climb-to-altitude, intercepts and vectors)
    ///   - arcs and holding racetracks as drawn curves
    ///   - a dot per fix (filled = fly-by, ringed = fly-over) with its
    ///     altitude/speed constraint
    ///   - a label at the end of legs that don't end at a fix ("↑1800", "VECTORS")
    ///   - a runway marker where a SID departs
    /// </summary>
    public static class ProcedureMapBuilder
    {
        public static void Draw(WritableLayer layer, Navigator navigator, RouteGeometry route, ProcedureType type)
        {
            layer.Clear();

            if (route == null || route.Legs.All(l => l.Points.Count == 0))
            {
                layer.DataHasChanged();
                return;
            }

            var lineColor = type == ProcedureType.SID ? Color.Orange : Color.SteelBlue;
            var allPoints = new List<MPoint>();

            // Leg paths first, so markers draw on top of them.
            foreach (var leg in route.Legs.Where(l => l.Points.Count > 1))
            {
                var coords = leg.Points.Select(Project).ToList();
                allPoints.AddRange(coords);

                var line = new GeometryFeature(new LineString(coords.Select(p => new Coordinate(p.X, p.Y)).ToArray()));
                line.Styles.Add(new VectorStyle
                {
                    Line = new Pen(lineColor, leg.IsHold ? 2 : 3)
                    {
                        PenStyle = leg.IsEstimated ? PenStyle.LongDash : PenStyle.Solid
                    }
                });
                layer.Add(line);
            }

            if (route.StartPoint != null)
            {
                var start = Project(route.StartPoint.Value);
                allPoints.Add(start);
                var runway = new PointFeature(start);
                runway.Styles.Add(new SymbolStyle
                {
                    SymbolType = SymbolType.Rectangle,
                    Fill = new Brush(Color.Black),
                    Outline = new Pen(Color.White, 1),
                    SymbolScale = 0.45
                });
                runway.Styles.Add(Label(route.StartLabel, Color.Black));
                layer.Add(runway);
            }

            foreach (var marker in BuildMarkers(route))
            {
                var point = Project(marker.Point);
                allPoints.Add(point);

                var feature = new PointFeature(point);
                if (marker.Leg != null)
                {
                    // Fly-over fixes get a ring (the aircraft must cross the
                    // fix before turning); fly-by fixes a plain dot.
                    feature.Styles.Add(marker.Leg.IsFlyOver
                        ? new SymbolStyle
                        {
                            SymbolType = SymbolType.Ellipse,
                            Fill = new Brush(Color.White),
                            Outline = new Pen(lineColor, 3),
                            SymbolScale = 0.6
                        }
                        : new SymbolStyle
                        {
                            SymbolType = SymbolType.Ellipse,
                            Fill = new Brush(lineColor),
                            Outline = new Pen(Color.Black, 1),
                            SymbolScale = 0.5
                        });
                }
                else
                {
                    // End of a leg that doesn't terminate at a fix.
                    feature.Styles.Add(new SymbolStyle
                    {
                        SymbolType = SymbolType.Triangle,
                        Fill = new Brush(Color.White),
                        Outline = new Pen(lineColor, 2),
                        SymbolScale = 0.35
                    });
                }

                feature.Styles.Add(Label(marker.Text, marker.Leg != null ? Color.Black : Color.DimGray));
                layer.Add(feature);
            }

            layer.DataHasChanged();

            if (allPoints.Count == 0) return;
            var extent = new MRect(allPoints.Min(p => p.X), allPoints.Min(p => p.Y),
                                   allPoints.Max(p => p.X), allPoints.Max(p => p.Y)).Grow(5000); // 5km padding
            navigator.ZoomToBox(extent, MBoxFit.Fit, 500, Mapsui.Animations.Easing.SinInOut);
        }

        private record Marker(GeoPoint Point, ProcedureLeg Leg, string Text);

        /// <summary>
        /// One marker per fix, plus one at the end of each fix-less leg.
        /// Where two segments meet, the same fix appears twice in a row (the
        /// transition's last leg and the common route's IF) — draw it once,
        /// and keep whichever copy carries the constraints.
        /// </summary>
        private static List<Marker> BuildMarkers(RouteGeometry route)
        {
            var markers = new List<Marker>();

            foreach (var g in route.Legs)
            {
                var leg = g.Leg;
                var fix = leg.ResolvedWaypoint;

                if (fix != null)
                {
                    var last = markers.Count > 0 ? markers[^1] : null;
                    if (last?.Leg != null && last.Leg.WaypointIdentifier == leg.WaypointIdentifier)
                    {
                        if (!HasConstraints(last.Leg) && HasConstraints(leg))
                            markers[^1] = new Marker(fix.Point, leg, BuildLabel(leg, g.Annotation));
                        continue;
                    }
                    markers.Add(new Marker(fix.Point, leg, BuildLabel(leg, g.IsHold ? g.Annotation : null)));
                }
                else if (g.End != null && g.Annotation != null)
                {
                    markers.Add(new Marker(g.End.Value, null, BuildLabel(leg, g.Annotation, includeIdent: false)));
                }
            }

            return markers;
        }

        private static bool HasConstraints(ProcedureLeg leg) =>
            leg.AltitudeConstraint1 != null || leg.AltitudeConstraint2 != null || leg.SpeedConstraint != null;

        private static LabelStyle Label(string text, Color color) => new()
        {
            Text = text,
            Font = new Font { Size = 11 },
            ForeColor = color,
            Halo = new Pen(Color.White, 2),
            Offset = new Offset(0, -14)
        };

        private static MPoint Project(GeoPoint p)
        {
            var (x, y) = SphericalMercator.FromLonLat(p.Lon, p.Lat);
            return new MPoint(x, y);
        }

        private static string BuildLabel(ProcedureLeg leg, string annotation, bool includeIdent = true)
        {
            var parts = new List<string>();
            if (includeIdent) parts.Add(leg.WaypointIdentifier);
            if (annotation != null) parts.Add(annotation);

            // Climb legs already show "↑alt" in the annotation.
            var altitudeShown = annotation != null && annotation.StartsWith("↑");
            if (!altitudeShown && (leg.AltitudeConstraint1 != null || leg.AltitudeConstraint2 != null))
            {
                var descriptor = leg.AltitudeDescriptor switch
                {
                    "+" => "≥",
                    "-" => "≤",
                    _ => ""
                };

                if (leg.AltitudeDescriptor == "B" && leg.AltitudeConstraint1 != null && leg.AltitudeConstraint2 != null)
                    parts.Add($"{leg.AltitudeConstraint2}-{leg.AltitudeConstraint1}ft");
                else
                    parts.Add($"{descriptor}{leg.AltitudeConstraint1 ?? leg.AltitudeConstraint2}ft");
            }

            if (leg.SpeedConstraint != null)
                parts.Add($"{leg.SpeedConstraint}kt");

            return string.Join("\n", parts);
        }
    }
}
