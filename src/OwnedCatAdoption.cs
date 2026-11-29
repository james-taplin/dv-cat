using System;

namespace DVCat
{
    public static class OwnedCatAdoption
    {
        // Called only after body/pose preparation and commit-time eligibility checks.
        // Absence is checked even when a native event throws after modifying a slot.
        public static OwnedCatState Consume(OwnedCatState current, CatRecord candidate,
            Action endInteraction, Action removeExactParcel, Func<bool> exactParcelAbsent, out string diagnostic)
        {
            diagnostic = null;
            if (current == null || !current.IsValid() || current.ConsumptionUncertain)
                throw new InvalidOperationException("Cat adoption is not ready");
            var replacement = current.WithCat(candidate);
            current.ConsumptionUncertain = true;
            current.PendingCatId = candidate.Id;
            try { endInteraction(); removeExactParcel(); }
            catch (Exception ex) { diagnostic = ex.Message; }
            try
            {
                if (exactParcelAbsent()) return replacement;
            }
            catch (Exception ex) { diagnostic = ex.Message; }
            // A second attempt is prohibited until the interrupted mutation is reconciled.
            return current;
        }
    }
}
