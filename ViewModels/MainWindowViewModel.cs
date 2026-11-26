using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mapsui;
using Mapsui.Layers;
using Mapsui.Tiling;
using SIDSTARRenderer.Models;
using SIDSTARRenderer.Services;

namespace SIDSTARRenderer.ViewModels
{
    /// <summary>
    /// Backs the main window: load a CIFP file, search airports, list their
    /// SIDs/STARs, pick a runway transition, and draw the resulting path
    /// (waypoints + altitude/speed labels) on a Mapsui map.
    /// </summary>
    public partial class MainWindowViewModel : ObservableObject
    {
        private readonly CifpService _cifpService = new();
        private readonly WritableLayer _procedureLayer = new() { Name = "Procedure" };
        private string[] _allAirports = Array.Empty<string>();

        [ObservableProperty]
        private string _cifpFilePath = "Data/CIFP_260903/FAACIFP18";

        [ObservableProperty]
        private string _statusMessage = "Not loaded. Enter a CIFP path and click Load.";

        [ObservableProperty]
        private bool _isLoading;

        [ObservableProperty]
        private bool _isLoaded;

        [ObservableProperty]
        private string _airportSearchText = "";

        [ObservableProperty]
        private string _selectedAirport;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(LegsHeader))]
        private Procedure _selectedProcedure;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(LegsHeader))]
        private string _selectedRunwayTransition;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(LegsHeader))]
        private string _selectedEnrouteTransition;

        public string LegsHeader
        {
            get
            {
                if (SelectedProcedure == null) return "Legs — (select a procedure)";

                // Flight order: SIDs go runway → enroute, STARs enroute → runway.
                var order = SelectedProcedure.Type == ProcedureType.STAR
                    ? new[] { SelectedEnrouteTransition, "common", SelectedRunwayTransition }
                    : new[] { SelectedRunwayTransition, "common", SelectedEnrouteTransition };
                var via = string.Join(" → ", order.Where(s => !string.IsNullOrEmpty(s)));
                return $"Legs — {SelectedProcedure.Name} ({via})";
            }
        }

        public Map Map { get; } = new();

        public ObservableCollection<string> FilteredAirports { get; } = new();
        public ObservableCollection<Procedure> Sids { get; } = new();
        public ObservableCollection<Procedure> Stars { get; } = new();
        public ObservableCollection<string> RunwayTransitions { get; } = new();
        public ObservableCollection<string> EnrouteTransitions { get; } = new();
        public ObservableCollection<LegRowViewModel> Legs { get; } = new();

        public MainWindowViewModel()
        {
            Map.Layers.Add(OpenStreetMap.CreateTileLayer("SIDSTARRenderer/1.0 (educational project)"));
            Map.Layers.Add(_procedureLayer);
        }

        [RelayCommand]
        private async Task LoadAsync()
        {
            IsLoading = true;
            StatusMessage = $"Loading {CifpFilePath} ...";

            try
            {
                await Task.Run(() => _cifpService.Load(CifpFilePath));

                _allAirports = _cifpService.GetAirports().ToArray();
                RefreshFilteredAirports();

                IsLoaded = true;
                StatusMessage = $"Loaded {_cifpService.TotalWaypointCount} waypoints across " +
                                 $"{_cifpService.TotalAirportCount} airports.";
            }
            catch (Exception ex)
            {
                IsLoaded = false;
                StatusMessage = $"Failed to load: {ex.Message}";
            }
            finally
            {
                IsLoading = false;
            }
        }

        partial void OnAirportSearchTextChanged(string value) => RefreshFilteredAirports();

        partial void OnSelectedAirportChanged(string value)
        {
            Sids.Clear();
            Stars.Clear();
            SelectedProcedure = null;

            if (value == null || !IsLoaded) return;

            foreach (var sid in _cifpService.GetSIDs(value))
                Sids.Add(sid);

            foreach (var star in _cifpService.GetSTARs(value))
                Stars.Add(star);
        }

        partial void OnSelectedProcedureChanged(Procedure value)
        {
            RunwayTransitions.Clear();
            EnrouteTransitions.Clear();
            SelectedRunwayTransition = null;
            SelectedEnrouteTransition = null;

            if (value == null)
            {
                RedrawMap();
                return;
            }

            foreach (var transition in _cifpService.GetRunwayTransitions(value))
                RunwayTransitions.Add(transition);

            foreach (var transition in _cifpService.GetEnrouteTransitions(value))
                EnrouteTransitions.Add(transition);

            // Auto-select the first of each (if any) so the map shows a
            // complete flyable path immediately, rather than just the bare
            // common route.
            SelectedRunwayTransition = RunwayTransitions.FirstOrDefault();
            SelectedEnrouteTransition = EnrouteTransitions.FirstOrDefault();
        }

        partial void OnSelectedRunwayTransitionChanged(string value) => RedrawMap();
        partial void OnSelectedEnrouteTransitionChanged(string value) => RedrawMap();

        private void RedrawMap()
        {
            Legs.Clear();

            if (SelectedProcedure == null)
            {
                ProcedureMapBuilder.Draw(_procedureLayer, Map.Navigator, null, ProcedureType.SID);
                return;
            }

            var route = _cifpService.GetRouteGeometry(SelectedProcedure, SelectedRunwayTransition, SelectedEnrouteTransition);

            foreach (var leg in route.Legs)
                Legs.Add(new LegRowViewModel(leg.Leg));

            ProcedureMapBuilder.Draw(_procedureLayer, Map.Navigator, route, SelectedProcedure.Type);
        }

        private void RefreshFilteredAirports()
        {
            FilteredAirports.Clear();

            var query = string.IsNullOrWhiteSpace(AirportSearchText)
                ? _allAirports
                : _allAirports.Where(a => a.Contains(AirportSearchText, StringComparison.OrdinalIgnoreCase));

            foreach (var airport in query.Take(200))
                FilteredAirports.Add(airport);
        }
    }
}
