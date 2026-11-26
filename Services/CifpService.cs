using System;
using System.Collections.Generic;
using System.Linq;
using SIDSTARRenderer.Models;
using SIDSTARRenderer.Parsers;

namespace SIDSTARRenderer.Services
{
    /// <summary>Which part of a SID/STAR a leg belongs to.</summary>
    public enum SegmentRole
    {
        RunwayTransition,
        CommonRoute,
        EnrouteTransition,
        Other // engine-out SIDs, profile descents we don't draw, approaches
    }

    /// <summary>
    /// Clean API layer between the raw parser and the ViewModel.
    /// The ViewModel shouldn't need to know anything about ARINC 424 —
    /// it just asks this service for airports and procedures.
    /// </summary>
    public class CifpService
    {
        private Arinc424Parser _parser;
        private bool _isLoaded = false;

        public void Load(string cifpFilePath)
        {
            _parser = new Arinc424Parser(cifpFilePath);
            _parser.Parse();
            _isLoaded = true;
            Console.WriteLine("[CifpService] Data loaded successfully.");
        }

        /// <summary>
        /// Returns all airport ICAO codes that have procedures in the database.
        /// </summary>
        public List<string> GetAirports()
        {
            EnsureLoaded();
            return _parser.ProceduresByAirport.Keys.OrderBy(x => x).ToList();
        }

        public Airport GetAirport(string icao)
        {
            EnsureLoaded();
            return _parser.Airports.TryGetValue(icao ?? "", out var airport) ? airport : null;
        }

        /// <summary>
        /// Returns all SIDs for a given airport.
        /// </summary>
        public List<Procedure> GetSIDs(string icao)
        {
            EnsureLoaded();
            return GetProceduresOfType(icao, ProcedureType.SID);
        }

        /// <summary>
        /// Returns all STARs for a given airport.
        /// </summary>
        public List<Procedure> GetSTARs(string icao)
        {
            EnsureLoaded();
            return GetProceduresOfType(icao, ProcedureType.STAR);
        }

        /// <summary>
        /// Returns a specific procedure by airport and name.
        /// </summary>
        public Procedure GetProcedure(string icao, string procedureName)
        {
            EnsureLoaded();
            if (!_parser.ProceduresByAirport.TryGetValue(icao, out var procedures))
                return null;

            return procedures.FirstOrDefault(p =>
                p.Name.Equals(procedureName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Returns only legs that have resolved waypoints (i.e. have coordinates).
        /// </summary>
        public List<ProcedureLeg> GetPlottableLegs(Procedure procedure)
        {
            return procedure.Legs
                .Where(l => l.ResolvedWaypoint != null)
                .OrderBy(l => l.SequenceNumber)
                .ToList();
        }

        /// <summary>
        /// ARINC 424 route types (col 20). The same digit means different
        /// things for SIDs and STARs — e.g. '4' is an RNAV SID *runway*
        /// transition but an RNAV STAR *enroute* transition.
        ///
        ///   SID:  1/4/F/T runway transition, 2/5/M common route, 3/6/S/V enroute transition, 0 engine-out
        ///   STAR: 1/4/7/F enroute transition, 2/5/8/M common route, 3/6/9/S runway transition
        /// </summary>
        public static SegmentRole RoleOf(ProcedureType type, char routeType) => type switch
        {
            ProcedureType.SID => routeType switch
            {
                '1' or '4' or 'F' or 'T' => SegmentRole.RunwayTransition,
                '2' or '5' or 'M' => SegmentRole.CommonRoute,
                '3' or '6' or 'S' or 'V' => SegmentRole.EnrouteTransition,
                _ => SegmentRole.Other
            },
            ProcedureType.STAR => routeType switch
            {
                '1' or '4' or '7' or 'F' => SegmentRole.EnrouteTransition,
                '2' or '5' or '8' or 'M' => SegmentRole.CommonRoute,
                '3' or '6' or '9' or 'S' => SegmentRole.RunwayTransition,
                _ => SegmentRole.Other
            },
            _ => SegmentRole.Other
        };

        private static IEnumerable<ProcedureLeg> LegsWithRole(Procedure procedure, SegmentRole role) =>
            procedure.Legs.Where(l => RoleOf(procedure.Type, l.RouteType) == role);

        /// <summary>
        /// Runway transitions (e.g. "RW13"). For a SID: flown BEFORE the
        /// common route, right after takeoff. For a STAR: flown AFTER it,
        /// toward the landing runway.
        ///
        /// Some conventional procedures have no separate runway transitions
        /// and instead publish one runway-specific "common route" per runway
        /// (route type 2 with transition "RW33"); those count too.
        /// </summary>
        public List<string> GetRunwayTransitions(Procedure procedure)
        {
            var names = LegsWithRole(procedure, SegmentRole.RunwayTransition).Select(l => l.Transition);

            var commonNames = CommonRouteGroups(procedure).Select(g => g.Key).ToList();
            if (commonNames.Count > 1)
                names = names.Concat(commonNames.Where(n => !IsAllTransition(n)));

            return names.Where(n => !string.IsNullOrEmpty(n)).Distinct().OrderBy(t => t).ToList();
        }

        /// <summary>
        /// Enroute transitions (e.g. "PHARA"). For a SID: flown AFTER the
        /// common route, toward the enroute structure. For a STAR: flown
        /// BEFORE it, from the enroute structure. Not every procedure has one.
        /// </summary>
        public List<string> GetEnrouteTransitions(Procedure procedure) =>
            LegsWithRole(procedure, SegmentRole.EnrouteTransition)
                .Select(l => l.Transition)
                .Where(n => !string.IsNullOrEmpty(n))
                .Distinct()
                .OrderBy(t => t)
                .ToList();

        private static List<IGrouping<string, ProcedureLeg>> CommonRouteGroups(Procedure procedure) =>
            LegsWithRole(procedure, SegmentRole.CommonRoute).GroupBy(l => l.Transition).ToList();

        // The common route's transition ident is "ALL" in most CIFP records, blank in some.
        private static bool IsAllTransition(string name) => string.IsNullOrEmpty(name) || name == "ALL";

        /// <summary>
        /// The full, flyable path in the order it is flown, including legs
        /// that don't end at a fix (heading-to-altitude, vectors, ...):
        ///   SID:  runway transition → common route → enroute transition
        ///   STAR: enroute transition → common route → runway transition
        /// Either transition may be null/"" to omit that part.
        /// </summary>
        public List<ProcedureLeg> GetTransitionPath(Procedure procedure, string runwayTransition, string enrouteTransition)
        {
            List<ProcedureLeg> Segment(SegmentRole role, string transition) =>
                string.IsNullOrEmpty(transition)
                    ? new List<ProcedureLeg>()
                    : LegsWithRole(procedure, role)
                        .Where(l => l.Transition == transition)
                        .OrderBy(l => l.SequenceNumber)
                        .ToList();

            // Pick the common route: the single shared one, or — when each
            // runway has its own — the one for the chosen runway.
            var groups = CommonRouteGroups(procedure);
            var common = groups.Count == 1
                ? groups[0]
                : groups.FirstOrDefault(g => g.Key == runwayTransition)
                  ?? groups.FirstOrDefault(g => IsAllTransition(g.Key))
                  ?? groups.FirstOrDefault();
            var commonLegs = common?.OrderBy(l => l.SequenceNumber).ToList() ?? new List<ProcedureLeg>();

            var runwayLegs = Segment(SegmentRole.RunwayTransition, runwayTransition);
            var enrouteLegs = Segment(SegmentRole.EnrouteTransition, enrouteTransition);

            if (procedure.Type == ProcedureType.STAR)
                return enrouteLegs.Concat(commonLegs).Concat(runwayLegs).ToList();

            if (procedure.Type == ProcedureType.SID)
                return runwayLegs.Concat(commonLegs).Concat(enrouteLegs).ToList();

            return procedure.Legs.ToList();
        }

        /// <summary>
        /// Map geometry for a path: arcs, holds, heading legs, and the
        /// runway a SID departs from.
        /// </summary>
        public RouteGeometry GetRouteGeometry(Procedure procedure, string runwayTransition, string enrouteTransition)
        {
            EnsureLoaded();
            var path = GetTransitionPath(procedure, runwayTransition, enrouteTransition);
            return LegGeometryBuilder.Build(path, GetAirport(procedure.AirportIcao), procedure.Type, runwayTransition);
        }

        public int TotalWaypointCount => _isLoaded ? _parser.FixCount : 0;
        public int TotalAirportCount => _isLoaded ? _parser.ProceduresByAirport.Count : 0;

        private List<Procedure> GetProceduresOfType(string icao, ProcedureType type)
        {
            if (!_parser.ProceduresByAirport.TryGetValue(icao, out var procedures))
                return new List<Procedure>();

            return procedures
                .Where(p => p.Type == type)
                .DistinctBy(p => p.Name)
                .OrderBy(p => p.Name)
                .ToList();
        }

        private void EnsureLoaded()
        {
            if (!_isLoaded)
                throw new InvalidOperationException("Call Load() before querying the service.");
        }
    }
}
