using UnityEngine;

namespace DVCat
{
    // Everything that decides what the cat must do, in one record. Each transition sets
    // all the fields it owns, so a placement or fallback can't leave a stale flag behind.
    internal sealed class CatIntent
    {
        internal OwnedCatBody.Intention Current;
        internal bool returning, called, outsideCall;
        internal TrainCar settledCab, callCab;
        internal float fastSeconds, slowSeconds, doorWait, recall;

        internal void Call(TrainCar playerCar, bool outside)
        {
            called = true; callCab = playerCar; outsideCall = outside; recall = 30;
            if (outside) settledCab = null;
        }

        // The player has been reached; the recall window keeps the cat close for a while.
        internal void Arrive() { called = false; outsideCall = false; callCab = null; }

        internal void EnterCab(TrainCar car) { settledCab = car; outsideCall = false; called = false; callCab = null; recall = 0; doorWait = 0; }

        // A placement is a fresh start.
        internal void Place() { settledCab = null; called = false; callCab = null; outsideCall = false; returning = false; recall = 0; doorWait = 0; }

        // True when the call has just been answered on foot.
        internal bool Update(float dt, TrainCar car, bool inside, float separation, TrainCar playerCar, float arrival)
        {
            bool arrived = false;
            recall = Mathf.Max(0, recall - dt);
            // A pending call follows the player when they leave or change vehicles.
            // Refresh this before cab residence or arrival can complete the old call.
            if (called && callCab != playerCar)
            {
                callCab = playerCar;
                outsideCall = !playerCar || car && !CatExplorationArea.Of(car).Contains(playerCar);
                if (outsideCall) settledCab = null;
            }
            if (inside && !outsideCall) settledCab = car;
            // The game unloads the interior whenever the player leaves the car,
            // so an unloaded interior must not end the cat's residence.
            if (settledCab && !car) settledCab = null;
            bool fast = car && Mathf.Abs(car.GetForwardSpeed()) > 10f / 3.6f;
            fastSeconds = fast ? fastSeconds + dt : 0;
            slowSeconds = fast ? 0 : slowSeconds + dt;
            if (called && !playerCar && separation < arrival && !car) { Arrive(); arrived = true; }
            if (called && inside && car == callCab) EnterCab(car);
            var old = Current;
            if (settledCab && !outsideCall) Current = OwnedCatBody.Intention.StayCab;
            // From another vehicle, follow to the ground before seeking the called cab.
            else if (called && (callCab && (!car && separation <= OwnedCatBody.ExploreRadius || car && CatExplorationArea.Of(car).Contains(callCab)) || car && !outsideCall && !callCab)) Current = OwnedCatBody.Intention.CabCall;
            else if (called) Current = OwnedCatBody.Intention.Follow;
            else if (car && !inside && !outsideCall && (fastSeconds >= 1.5f || old == OwnedCatBody.Intention.CabSpeed && slowSeconds < 1.5f)) Current = OwnedCatBody.Intention.CabSpeed;
            else if (car) Current = OwnedCatBody.Intention.ExploreTrain;
            else { returning = OwnedCatBody.ReturnRequired(returning, separation); Current = returning ? OwnedCatBody.Intention.Follow : OwnedCatBody.Intention.Roam; }
            return arrived;
        }
    }
}
