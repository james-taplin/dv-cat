using UnityEngine;

namespace DVCat
{
    // 1.2: times how long the cat has been getting nowhere, for the teleport fallbacks. A cat on its way
    // is left to finish, however long the route is; only a cat that has stopped making progress times out.
    internal sealed class CatStallClock
    {
        internal const float Limit = 30f, Step = .3f, MeasuringGrace = 90f;
        // Planning again and again is going round in circles, not progress. A normal journey needs one or two routes.
        internal const int MaximumRoutes = 6;
        Transform frame; Vector3 spot; float measured; int routes;
        internal float Stalled { get; private set; }
        internal bool Expired => Stalled >= Limit;

        internal void Reset() { Stalled = measured = 0; routes = 0; frame = null; }
        internal void RoutePlanned() { routes++; }

        // Position is local to the frame, so riding on a moving vehicle is not progress.
        internal void Tick(float dt, Transform inFrame, Vector3 local, bool measuring)
        {
            if (inFrame != frame || (local - spot).sqrMagnitude > Step * Step)
            {
                frame = inFrame; spot = local;
                if (routes <= MaximumRoutes) { Stalled = 0; return; }
            }
            // Still measuring the vehicle: no route has been looked for yet. Not for ever, though.
            if (measuring && (measured += dt) <= MeasuringGrace) return;
            Stalled += dt;
        }
    }
}
