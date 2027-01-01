using System;

namespace RunningOrders.Services
{
    // "Then change speed": the speed the order starts out with, and the one it gives. Plain numbers only, so the unit
    // tests can run it.
    internal static class SpeedChange
    {
        internal const int DefaultMph = 35;
        internal const int LowestMph = 1;

        // What switching the order on fills in: the locomotive's own maximum speed now, or 35 mph when there is none to go
        // by (a route, or an engineer told to stop), within the railroad's speed limit (0: not known). A speed the player
        // has set before is kept.
        internal static int StartingSpeed(int alreadySet, int ordersMph, int limitMph)
        {
            int mph = alreadySet > 0 ? alreadySet : ordersMph > 0 ? ordersMph : DefaultMph;
            return limitMph > 0 ? Math.Min(mph, limitMph) : mph;
        }

        // The maximum speed to order; null: leave it as it is. Up to 3.5.2 the order started out at 0 mph, so queues and
        // routes saved by then can hold a 0 nobody chose: it would stop the train with the rest of its queue waiting.
        internal static int? SpeedToOrder(int setMph, int limitMph) =>
            setMph <= 0 ? null : Math.Min(setMph, Math.Max(limitMph, LowestMph));
    }
}
