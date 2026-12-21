using Model;
using System;
using System.Collections.Generic;
using Track;
using Track.Search;
using UnityEngine;

namespace RunningOrders.Services
{
    // The standing cars of others on a planned route and where the train would lie at its end, looked for as the game's
    // route search does (Searcher.CheckForCars: a look every 5 m or so, each car counted once).
    internal static class CarsInTheWay
    {
        private const float LookEveryMeters = 5f;
        private const float LookRadius = 1f;

        // own: the train's own cars; coupleToCarId: the car it is to couple to. Neither is in the way. When the track can't
        // be followed the cars found so far count.
        internal static int Count(IGraphView graph, IReadOnlyList<RouteSearch.Step> route, IReadOnlyList<JunctionTurn> turns, Location bodyStart, float bodyLength,
            HashSet<Car> own, string coupleToCarId)
        {
            var found = new HashSet<string>();
            var look = new HashSet<Car>();
            try
            {
                for (int i = 1; route != null && i < route.Count; i++)
                {
                    // Turning back: the train goes back over track it has just covered.
                    if (route[i].Direction == route[i - 1].Direction)
                    {
                        LookAlong(route[i - 1].Location, route[i].Location);
                    }
                }
                var spans = new List<WalkSegment>();
                TrackPlacement.Walk(graph, bodyStart, bodyLength, turns, spans, null);
                foreach (WalkSegment span in spans)
                {
                    LookAlong(span.EntryLocation, span.ExitLocation);
                }
            }
            catch (Exception e)
            {
                ModLocator.Loader.LogDebug($"Looking for cars in the way stopped early ({e.GetType().Name}: {e.Message}); {found.Count} found");
            }
            return found.Count;

            void LookAlong(Location from, Location to)
            {
                if (Location.TryMatchSegment(from, to.segment, out Location matched))
                {
                    from = matched;
                }
                float length = graph.GetDistanceBetweenClose(from, to);
                if (length < 2f * LookRadius)
                {
                    LookAt(graph.LocationByMoving(from, length / 2f, checkSwitchAgainstMovement: false, stopAtEndOfTrack: true), length / 2f);
                    return;
                }
                float run = length - 2f * LookRadius;
                int steps = Mathf.Max(1, Mathf.CeilToInt(run / LookEveryMeters));
                for (int i = 0; i <= steps; i++)
                {
                    LookAt(graph.LocationByMoving(from, LookRadius + run * i / steps, checkSwitchAgainstMovement: false, stopAtEndOfTrack: true), LookRadius);
                }
            }

            void LookAt(Location at, float radius)
            {
                TrainController.Shared.FindCarsOverlappingBodyAt(at, radius, look);
                foreach (Car car in look)
                {
                    // A car rolling by will be gone by the time the train gets there.
                    if (!own.Contains(car) && car.id != coupleToCarId && car.VelocityMphAbs < 0.1f)
                    {
                        found.Add(car.id);
                    }
                }
            }
        }
    }
}
