using UnityEngine;
using Random = UnityEngine.Random;

namespace DVCat
{
    // 1.1.3: how settled the cat is while it lives in a cab (StayCab). 0 is Ragdoll, the
    // calmest; 1 is Ginger, the liveliest. Exterior, ground, follow and call behaviour never read it.
    internal static class CatCabTemperament
    {
        internal static readonly string[] Names = { "Ragdoll", "Torty", "Tuxedo", "Ginger" };
        internal static float Value => Mathf.Clamp01(Main.Settings.CatCabTemperament);
        internal static string Name(float r) => Names[Mathf.Clamp(Mathf.RoundToInt(Mathf.Clamp01(r) * 3), 0, 3)];

        // Every cat may sleep 5 to 30 minutes, resettles included; temperament only changes how often.
        internal const float SleepMin = 300, SleepMax = 1800;
        // No restful hold in the cab is shorter than this.
        internal const float HoldFloor = 20;
        // One sleep stretch between stirrings.
        internal const float SleepStretchMin = 90, SleepStretchMax = 360;

        static float Range(float r, float calmMin, float calmMax, float livelyMin, float livelyMax)
            => Random.Range(Mathf.Lerp(calmMin, livelyMin, r), Mathf.Lerp(calmMax, livelyMax, r));

        // Standing pause before the next decision.
        internal static float Pause(float r) => Range(r, 20, 45, 5, 12);
        internal static float LoafSeconds(float r) => Range(r, 60, 180, 20, 45);
        internal static float SitSeconds(float r) => Range(r, 30, 90, 20, 30);
        internal static float SleepSeconds() => Random.Range(SleepMin, SleepMax);
        // Chance that a decision is a walk to another spot rather than an activity.
        internal static float WalkChance(float r) => Mathf.Lerp(.10f, .40f, r);

        internal static readonly string[] Sleeps = { "Sleep", "CurlHeadLift" };
        internal static readonly string[] Rests = { "Loaf", "Loaf drowsy", "LoafLookBlink", "SideLie", "Groom", "SeatedWash" };
        internal static readonly string[] Gentle = { "ShortWalk", "WalkStartToPhase050", "StepTurn45Left", "StepTurn45Right", "StepTurn90Left", "StepTurn90Right", "ShortBackstep", "CautiousStepProbe", "RubLeft", "RubRight" };
        internal static readonly string[] Lively = { "NativeTrot", "RunPounce", "Play sequence", "TrotToRun", "RunToTrot", "StalkLoop", "Pounce walk exit", "Pounce run exit", "RunPounce walk exit", "RunPounce run exit" };
        internal static readonly string[] LoafRests = { "Loaf", "Loaf drowsy", "LoafLookBlink", "SideLie" };

        // Family weights: sleep, rest, gentle, lively. Lively play is absent at Ragdoll and rare at Torty.
        internal static void Weights(float r, out float sleep, out float rest, out float gentle, out float lively)
        {
            r = Mathf.Clamp01(r);
            sleep = Mathf.Lerp(.45f, .08f, r); rest = Mathf.Lerp(.40f, .30f, r); gentle = Mathf.Lerp(.15f, .37f, r); lively = .25f * r * r;
        }

        internal static float SleepShare(float r)
        {
            Weights(r, out var s, out var l, out var g, out var e);
            return s / (s + l + g + e);
        }

        internal static string Pick(float r)
        {
            Weights(r, out var s, out var l, out var g, out var e);
            float roll = Random.value * (s + l + g + e);
            string[] family;
            if (roll < s) family = Sleeps;
            else if (roll < s + l) family = Rests;
            else if (roll < s + l + g) family = Gentle;
            else family = Lively;
            return family[Random.Range(0, family.Length)];
        }
    }
}
