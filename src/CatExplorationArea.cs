using System.Collections.Generic;
using System.Linq;
using DV.ThingTypes;

namespace DVCat
{
    internal static class CatExplorationArea
    {
        internal static IEnumerable<TrainCar> Neighbours(TrainCar car) => car ? car.couplers
            .Where(c => c && c.coupledTo && c.coupledTo.coupledTo == c && c.coupledTo.train)
            .Select(c => c.coupledTo.train).Distinct() : Enumerable.Empty<TrainCar>();
        internal static HashSet<TrainCar> Of(TrainCar support)
        {
            var area = new HashSet<TrainCar>(); if (!support) return area;
            bool Tender(TrainCar car) => car && car.carLivery && CarTypes.IsTender(car.carLivery);
            // A tender's other coupling may be a freight wagon. Native cab
            // metadata identifies its locomotive; coupling order is not identity.
            var home = Tender(support) ? Neighbours(support).FirstOrDefault(c => !Tender(c) && c.cabTeleportDestination) : support;
            if (!home) { area.Add(support); return area; }
            area.Add(home);
            foreach (var tender in Neighbours(home).Where(Tender)) area.Add(tender);
            return area;
        }
        internal static string Links(TrainCar car) => string.Join("/", Neighbours(car).Select(c => c.GetInstanceID()).OrderBy(i => i));
    }
}
