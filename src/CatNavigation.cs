using UnityEngine;

namespace DVCat
{
    // The small vocabulary shared by vehicle links and the mover.
    internal static class CatNavigation
    {
        internal enum Move { Walk, Hop, Climb, Drop, QuarterLeft, QuarterRight, StepUp, StepDown, FineLeft, FineRight, FineForward, FineBack, TurnLeft, TurnRight }
        internal sealed class Place
        {
            internal int id;
            internal Transform frame;
            internal Vector3 local;
            internal TrainCar car;
            internal bool inside;
            internal Vector3 World => frame ? frame.TransformPoint(local) : local;
        }
        internal sealed class Edge
        {
            internal Move move;
            internal string clip;
            internal float seconds;
            internal object contract;
        }
        internal static Vector3 Direction(int heading) => Quaternion.Euler(0, heading * 45, 0) * Vector3.forward;
        internal static int Heading(Vector3 direction) => ((Mathf.RoundToInt(Mathf.Atan2(direction.x, direction.z) / 45 / Mathf.Deg2Rad) % 8) + 8) % 8;
    }
}