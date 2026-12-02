using System;
using System.Collections.Generic;
using System.Linq;
using vatsys;
using HostSegment = vatsys.FDP2.FDR.ExtractedRoute.Segment;

namespace AreaQNH
{
    internal sealed class RouteFix
    {
        internal string Name;
        internal Coordinate Location;
        internal DateTime Eto;
        internal double GroundSpeed;
    }

    internal sealed class AircraftRoute
    {
        internal string Callsign, Status;
        internal Coordinate Position;
        internal double GroundSpeed;
        internal readonly List<RouteFix> Fixes = new List<RouteFix>();

        private static bool HasLocation(Coordinate p)
        {
            return p != null && !p.Equals(Coordinate.Empty) && Math.Abs(p.Latitude) <= 90 && Math.Abs(p.Longitude) <= 180;
        }

        internal static AircraftRoute FromTrack(Track selected)
        {
            var route = new AircraftRoute();
            if (selected == null) { route.Status = "Select an aircraft on the radar display."; return route; }
            // An ADS-C track carries its flight plan as source data in this vatSys build.
            var flight = selected.GetFDR(true) ?? selected.SourceData as FDP2.FDR;
            if (flight == null) { route.Status = "The selected track has no associated flight plan."; return route; }
            route.Callsign = flight.Callsign;
            var radar = selected.GetRadarTrack() ?? flight.CoupledTrack;
            var prediction = flight.PredictedPosition;
            route.Position = HasLocation(radar?.LatLong) ? radar.LatLong : prediction?.Location;
            if (!HasLocation(route.Position))
            {
                route.Position = null;
                route.Status = "Waiting for an aircraft position.";
                return route;
            }
            route.GroundSpeed = radar?.GroundSpeed > 0 ? radar.GroundSpeed : prediction?.Groundspeed ?? 0;
            var parsed = flight.ParsedRoute;
            if (parsed != null) route.ReadRemaining(parsed.ToArray(),parsed.OverflownIndex);
            if (route.Fixes.Count == 0 && route.Status == null) route.Status = "No remaining flight-plan waypoints.";
            return route;
        }

        internal void ReadRemaining(HostSegment[] segments, int overflownIndex)
        {
            foreach (var segment in segments.Skip(Math.Max(0,overflownIndex+1)))
            {
                if (segment != null && segment.Type != HostSegment.SegmentTypes.WAYPOINT) continue;
                var fix = segment?.Intersection;
                if (segment == null || segment.ParseFailed || !HasLocation(fix?.LatLong))
                {
                    Status = "Route ends at the last resolved position. The next waypoint could not be located.";
                    break;
                }
                Fixes.Add(new RouteFix { Name = fix.Name, Location = fix.LatLong, Eto = segment.ETO, GroundSpeed = segment.GroundSpeed });
            }
        }
    }
}
