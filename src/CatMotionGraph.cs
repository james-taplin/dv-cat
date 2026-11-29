using System.Collections.Generic;
using System.Linq;

namespace DVCat
{
    // Poses the cat can hold are nodes; authored transition clips are the edges.
    // A new clip is a new row here, with no code change elsewhere.
    internal enum CatPose { Stand, Sit, Loaf, SideLie, Curl, AwakeCurl, CurlHeadUp, LoweredCurl }

    internal sealed class CatPoseEdge
    {
        internal CatPose from, to; internal string clip; internal bool reverse;
        internal CatPoseEdge(CatPose from, CatPose to, string clip, bool reverse = false) { this.from = from; this.to = to; this.clip = clip; this.reverse = reverse; }
    }

    internal sealed class CatPoseHold
    {
        internal string clip; internal float start; internal bool loop, fixedPose;
    }

    internal static class CatMotionGraph
    {
        static readonly CatPoseEdge[] Edges =
        {
            new CatPoseEdge(CatPose.Stand, CatPose.Sit, "StandToSit"),
            new CatPoseEdge(CatPose.Sit, CatPose.Stand, "SitToStand"),
            new CatPoseEdge(CatPose.Sit, CatPose.Loaf, "SitToLoaf"),
            new CatPoseEdge(CatPose.Loaf, CatPose.Sit, "LoafToSit"),
            new CatPoseEdge(CatPose.Loaf, CatPose.SideLie, "LoafToSideLieLeft"),
            new CatPoseEdge(CatPose.SideLie, CatPose.Loaf, "SideLieLeftToLoaf"),
            new CatPoseEdge(CatPose.SideLie, CatPose.Curl, "SideLieLeftToCurl"),
            new CatPoseEdge(CatPose.Curl, CatPose.AwakeCurl, "CurlAwaken"),
            new CatPoseEdge(CatPose.AwakeCurl, CatPose.CurlHeadUp, "CurlHeadLift"),
            new CatPoseEdge(CatPose.CurlHeadUp, CatPose.LoweredCurl, "CurlHeadLower"),
            new CatPoseEdge(CatPose.LoweredCurl, CatPose.SideLie, "AwakeCurlToSideLieLeft"),
            // Going back to sleep plays the waking clip backwards.
            new CatPoseEdge(CatPose.LoweredCurl, CatPose.Curl, "CurlAwaken", true),
            new CatPoseEdge(CatPose.AwakeCurl, CatPose.Curl, "CurlAwaken", true),
        };

        static readonly Dictionary<CatPose, CatPoseHold> Holds = new Dictionary<CatPose, CatPoseHold>
        {
            [CatPose.Stand] = new CatPoseHold { clip = "CatSimple_Idle_1", loop = true },
            [CatPose.Sit] = new CatPoseHold { clip = "CatSimple_Sit_loop_1", loop = true },
            [CatPose.Loaf] = new CatPoseHold { clip = "Gate_Loaf", start = 3.5f, fixedPose = true },
            [CatPose.SideLie] = new CatPoseHold { clip = "SideLieLeftHold", loop = true },
            [CatPose.Curl] = new CatPoseHold { clip = "SleepBreathingLoop", loop = true },
            [CatPose.CurlHeadUp] = new CatPoseHold { clip = "AwakeCurlHeadUpHold", loop = true },
        };

        // 0.9.3: the authored transitions ease in and out slowly and read as stiff, sitting and rising
        // above all. They play faster; the clips themselves are unchanged.
        static readonly Dictionary<string, float> Rates = new Dictionary<string, float>
        {
            ["StandToSit"] = 1.6f, ["SitToStand"] = 1.7f,        // 2.4 s -> 1.5 s and 1.4 s
            ["SitToLoaf"] = 1.4f, ["LoafToSit"] = 1.4f,          // 3.0 s -> 2.1 s
            ["LoafToSideLieLeft"] = 1.4f, ["SideLieLeftToLoaf"] = 1.4f, // 4.25 s -> 3.0 s
            ["SideLieLeftToCurl"] = 1.25f, ["AwakeCurlToSideLieLeft"] = 1.25f, // 1.9 s -> 1.5 s
            // 1.0.1: planted turns now carry navigation, so they should not dawdle.
            ["FineStepForward"] = 1.3f, ["FineStepBackward"] = 1.3f, ["FineStepLeft"] = 1.3f, ["FineStepRight"] = 1.3f,
            ["StepTurn45Left"] = 1.4f, ["StepTurn45Right"] = 1.4f, ["StepTurn90Left"] = 1.5f, ["StepTurn90Right"] = 1.5f,
        };
        // 1.0.3: a re-authored clip is made at the speed it should play, so it gets no speed-up.
        internal static HashSet<string> Natural;
        internal static float Rate(string clip) => clip != null && (Natural == null || !Natural.Contains(clip)) && Rates.TryGetValue(clip, out var rate) ? rate : 1f;
        internal const float MaxRate = 2.2f;
        // Crossfade into and out of a sped-up transition, a little longer than the default.
        internal const float TransitionBlend = .3f;

        internal static CatPoseHold Hold(CatPose pose) => Holds[pose];
        internal static IEnumerable<string> Clips => Edges.Select(e => e.clip).Concat(Holds.Values.Select(h => h.clip)).Distinct();

        // The first edge on the shortest way from one pose to another; null if already there.
        internal static CatPoseEdge NextToward(CatPose from, CatPose to)
        {
            if (from == to) return null;
            var firstEdge = new Dictionary<CatPose, CatPoseEdge>();
            var open = new Queue<CatPose>(); open.Enqueue(from);
            var seen = new HashSet<CatPose> { from };
            while (open.Count > 0)
            {
                var here = open.Dequeue();
                foreach (var edge in Edges)
                {
                    if (edge.from != here || !seen.Add(edge.to)) continue;
                    firstEdge[edge.to] = here == from ? edge : firstEdge[here];
                    if (edge.to == to) return firstEdge[edge.to];
                    open.Enqueue(edge.to);
                }
            }
            return null;
        }

        internal static CatPoseEdge Edge(CatPose from, CatPose to) => Edges.First(e => e.from == from && e.to == to);

        // Clear cells (5 cm each) a pose needs between the root and the edge of a surface.
        internal static int RoomCells(CatPose pose)
        {
            switch (pose)
            {
                case CatPose.Stand: return 0;
                case CatPose.Sit: case CatPose.Loaf: return 2;
                default: return 5;
            }
        }
        internal static bool WholeBody(CatPose pose) => RoomCells(pose) >= 5;
    }
}
