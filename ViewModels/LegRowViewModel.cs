using System.Collections.Generic;
using SIDSTARRenderer.Models;

namespace SIDSTARRenderer.ViewModels
{
    /// <summary>
    /// Display-friendly wrapper around a ProcedureLeg — formats the altitude
    /// constraint into a readable string like "at or above 6000ft" instead of
    /// exposing the raw descriptor/value pair to the view, and describes legs
    /// that don't end at a fix ("heading 131° to 1800ft").
    /// </summary>
    public class LegRowViewModel
    {
        private readonly ProcedureLeg _leg;

        public LegRowViewModel(ProcedureLeg leg)
        {
            _leg = leg;
        }

        public int SequenceNumber => _leg.SequenceNumber;

        public string WaypointIdentifier => _leg.HasFix
            ? _leg.WaypointIdentifier + (_leg.IsFlyOver ? " ⊙" : "")
            : "—";

        public string LegType => _leg.LegType;

        /// <summary>What the leg does, in words: "heading 131° until 1800ft", "right turn arc", ...</summary>
        public string Description
        {
            get
            {
                var course = _leg.Course != null ? $"{_leg.Course:000}°{(_leg.CourseIsTrue ? "T" : "")}" : "";
                var alt = _leg.AltitudeConstraint1 ?? _leg.AltitudeConstraint2;
                var turn = _leg.TurnDirection switch { 'L' => "left", 'R' => "right", _ => "" };
                var hold = _leg.HoldTimeMinutes != null ? $"{_leg.HoldTimeMinutes:0.#} min legs"
                         : _leg.DistanceNm != null ? $"{_leg.DistanceNm:0.#} NM legs" : "";

                return _leg.LegType switch
                {
                    "VA" => $"heading {course} until {alt}ft",
                    "CA" => $"course {course} until {alt}ft",
                    "FA" => $"from fix on {course} until {alt}ft",
                    "VM" => $"heading {course}, expect vectors",
                    "FM" => $"from fix on {course}, expect vectors",
                    "VI" => $"heading {course} to intercept",
                    "CI" => $"course {course} to intercept",
                    "VD" => $"heading {course} to {_leg.RecommendedNavaid} {_leg.DistanceNm:0.#} DME",
                    "CD" => $"course {course} to {_leg.RecommendedNavaid} {_leg.DistanceNm:0.#} DME",
                    "FD" => $"from fix on {course} to {_leg.RecommendedNavaid} {_leg.DistanceNm:0.#} DME",
                    "VR" => $"heading {course} to {_leg.RecommendedNavaid} R{_leg.Theta:000}",
                    "CR" => $"course {course} to {_leg.RecommendedNavaid} R{_leg.Theta:000}",
                    "FC" => $"from fix on {course} for {_leg.DistanceNm:0.#} NM",
                    "RF" => $"{turn} arc around {_leg.CenterFix}",
                    "AF" => $"{turn} DME arc, {_leg.RecommendedNavaid} {_leg.RhoNm:0.#} NM",
                    "HA" => $"hold {turn}, inbound {course}, {hold}, to altitude",
                    "HF" => $"hold {turn}, inbound {course}, {hold}, one circuit",
                    "HM" => $"hold {turn}, inbound {course}, {hold}",
                    "CF" => $"course {course} to fix",
                    "DF" => "direct to fix",
                    "IF" => "initial fix",
                    "TF" => "track to fix",
                    _ => ""
                };
            }
        }

        public string Coordinates => _leg.ResolvedWaypoint != null
            ? $"{_leg.ResolvedWaypoint.Latitude:F4}, {_leg.ResolvedWaypoint.Longitude:F4}"
            : _leg.HasFix ? "(unresolved)" : "";

        public string AltitudeConstraint => FormatAltitude();
        public string SpeedConstraint => _leg.SpeedConstraint != null ? $"{_leg.SpeedConstraint}kt" : "";

        private string FormatAltitude()
        {
            if (_leg.AltitudeConstraint1 == null && _leg.AltitudeConstraint2 == null)
                return "";

            if (_leg.AltitudeDescriptor == "B" && _leg.AltitudeConstraint1 != null && _leg.AltitudeConstraint2 != null)
                return $"between {_leg.AltitudeConstraint2}ft and {_leg.AltitudeConstraint1}ft";

            var descriptor = _leg.AltitudeDescriptor switch
            {
                "+" => "at or above",
                "-" => "at or below",
                _ => "at"
            };

            var value = _leg.AltitudeConstraint1 ?? _leg.AltitudeConstraint2;
            return $"{descriptor} {value}ft";
        }
    }
}
