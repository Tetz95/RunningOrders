using System.Collections.Generic;
using Track;

namespace RunningOrders.Services
{
    // Which of the ways a train can lie at its waypoint to send it to (BodyLegs). Nothing here touches the game, so the
    // unit tests run it on plain numbers.
    internal static class LegChoice
    {
        // How much shorter another way has to be before the picked one is given up. Backing onto a leg the train didn't come
        // in on usually costs more than this (it has to run past the switch first, its own length and back).
        internal const float KeepPickedMeters = 25f;

        // What each turn-back on the way counts for: a stop, a switch thrown and a start the other way. More than
        // KeepPickedMeters: with the mark about a train's length past the switch, running past it and backing onto the
        // picked leg is only a few meters longer than pulling straight in (user, 2026-12-31: a 30 m train, 187 m against
        // 179 m), and the picked leg is only how the switch happened to be lined when the waypoint was placed.
        internal const float TurnBackMeters = 50f;

        // The cheapest way: its route length plus TurnBackMeters for each turn-back and carCost for each car in the way. One that takes the picked legs (the
        // cheapest of those) unless another is clearly cheaper. A null distance is a way with no route. -1 when there is
        // none at all.
        internal static int Best(IReadOnlyList<float?> distances, IReadOnlyList<int> turnBacks, IReadOnlyList<int> carsInTheWay, int carCost, IReadOnlyList<bool> picked)
        {
            int any = Cheapest(distances, turnBacks, carsInTheWay, carCost, null, out float anyCost);
            int kept = Cheapest(distances, turnBacks, carsInTheWay, carCost, picked, out float keptCost);
            return kept >= 0 && keptCost <= anyCost + KeepPickedMeters ? kept : any;
        }

        private static int Cheapest(IReadOnlyList<float?> distances, IReadOnlyList<int> turnBacks, IReadOnlyList<int> carsInTheWay, int carCost, IReadOnlyList<bool> only, out float bestCost)
        {
            int best = -1;
            bestCost = 0f;
            for (int i = 0; i < distances.Count; i++)
            {
                if (distances[i] is not float distance || only != null && !only[i])
                {
                    continue;
                }
                float cost = distance + TurnBackMeters * turnBacks[i] + (float)carCost * carsInTheWay[i];
                if (best < 0 || cost < bestCost)
                {
                    best = i;
                    bestCost = cost;
                }
            }
            return best;
        }

        // Whether a way to lie takes the picked legs: at least one junction in common, and none of those on another leg. Not
        // the whole list, since the coupler a couple-to-nearest waypoint ends at isn't where the mark was, so the train may
        // reach a junction more or less.
        internal static bool Follows(IReadOnlyList<JunctionTurn> way, IReadOnlyList<JunctionTurn> picked)
        {
            bool any = false;
            foreach (JunctionTurn turn in way)
            {
                foreach (JunctionTurn other in picked)
                {
                    if (other.NodeId != turn.NodeId)
                    {
                        continue;
                    }
                    if (!other.Equals(turn))
                    {
                        return false;
                    }
                    any = true;
                }
            }
            return any;
        }
    }
}
