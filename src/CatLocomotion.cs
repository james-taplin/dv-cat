using System.Collections.Generic;
using UnityEngine;

namespace DVCat
{
    internal enum CatGait { Still, Walk, Trot, Run }

    internal struct CatStride
    {
        internal string clip;
        internal float time, distance;
        internal bool moving;
    }

    // Decides gait and foot phase. It says how far to move each frame; the caller decides where.
    // Speed changes walk the authored transitions at the paw phase each one was made for.
    internal sealed class CatLocomotion
    {
        sealed class GaitEdge
        {
            internal CatGait from, to; internal string clip; internal float entry, exit; internal CatRetainedMotions.Motion motion;
        }
        sealed class GaitCycle { internal string clip; internal float speed, length; }

        internal const float MinRate = .8f, MaxRate = 1.3f, CreepRange = .3f, RateChange = 3f, MinTravelRatio = .35f;
        // Stopping distance from each gait, including the wait for the paws to reach a stopping phase.
        const float WalkStopDistance = .38f, TrotStopDistance = 1.1f, RunStopDistance = 2.6f;
        readonly Dictionary<CatGait, GaitCycle> cycles = new Dictionary<CatGait, GaitCycle>();
        readonly List<GaitEdge> edges = new List<GaitEdge>();
        GaitEdge transition;
        float time, transitionTime, creepTime, stopScale = 1, lastAdvance, runRate = MaxRate;
        bool lastWasCycle;
        internal CatGait Gait { get; private set; }
        internal bool Still => Gait == CatGait.Still && transition == null;
        internal float LastRate { get; private set; }

        internal CatLocomotion(OwnedCatLibrary library)
        {
            void Cycle(CatGait gait, string clip, float speed) => cycles[gait] = new GaitCycle { clip = clip, speed = speed, length = library.Clips[clip].length };
            Cycle(CatGait.Walk, "CatSimple_Walk_F_RM", .47f);
            Cycle(CatGait.Trot, "NativeTrot", 1.17728698f);
            Cycle(CatGait.Run, "CatSimple_Run_F_RM", 2.45f);
            void Edge(CatGait from, CatGait to, string clip, float entry, float exit) => edges.Add(new GaitEdge { from = from, to = to, clip = clip, entry = entry, exit = exit, motion = library.Retained.Motions[clip] });
            Edge(CatGait.Still, CatGait.Walk, "WalkStart", 0, 0);
            Edge(CatGait.Walk, CatGait.Still, "WalkStop", 0, 0);
            Edge(CatGait.Walk, CatGait.Still, "WalkStopFromPhase050", .5f, 0);
            Edge(CatGait.Walk, CatGait.Trot, "WalkToTrot", .3f, .6f);
            Edge(CatGait.Trot, CatGait.Walk, "TrotToWalk", .5f, .5f);
            Edge(CatGait.Trot, CatGait.Run, "TrotToRun", .25f, .43333334f);
            Edge(CatGait.Run, CatGait.Trot, "RunToTrot", .3f, .3f);
        }

        // Which gait the distance calls for, with a gap between speeding up and slowing down.
        CatGait Wanted(float remaining, bool urgent)
        {
            float stop = Gait == CatGait.Run ? RunStopDistance : Gait == CatGait.Trot ? TrotStopDistance : WalkStopDistance;
            if (remaining <= stop) return CatGait.Still;
            float runAbove = urgent ? 5 : 10, trotAbove = urgent ? 2 : 4;
            if (Gait == CatGait.Run) runAbove -= urgent ? 1.5f : 2;
            if (Gait >= CatGait.Trot) trotAbove -= urgent ? .8f : 1;
            return remaining > runAbove ? CatGait.Run : remaining > trotAbove ? CatGait.Trot : CatGait.Walk;
        }

        void Begin(GaitEdge edge, float remaining)
        {
            transition = edge; transitionTime = 0;
            // A stop stretches or shrinks its root travel to end on the spot.
            stopScale = edge.to == CatGait.Still ? Mathf.Clamp(remaining / Mathf.Max(.01f, edge.motion.At(edge.motion.seconds).z), .5f, 2.8f) : 1;
        }

        static bool Crossed(float before, float advance, float seam, float length) => Mathf.Repeat(seam - before, length) < advance;

        // One frame of travel. catchUpSpeed lets a far-behind cat exceed the normal playback limit.
        internal CatStride Step(float dt, float remaining, bool urgent, float catchUpSpeed = 0)
        {
            if (transition == null)
            {
                var wanted = Wanted(remaining, urgent);
                if (Gait == CatGait.Still)
                {
                    if (wanted == CatGait.Still || remaining < CreepRange) return new CatStride { clip = "CatSimple_Idle_1" };
                    Begin(edges[0], remaining);
                }
                else
                {
                    var cycle = cycles[Gait];
                    float rate = 1;
                    if (Gait == CatGait.Run)
                    {
                        // Only the run ever goes past the normal limit, and it eases there and back.
                        float wantedRate = catchUpSpeed > 0 ? Mathf.Max(MaxRate, catchUpSpeed / cycle.speed) : MaxRate;
                        rate = runRate = Mathf.MoveTowards(runRate, wantedRate, RateChange * dt);
                    }
                    else runRate = MaxRate;
                    LastRate = rate;
                    float advance = dt * rate, before = time;
                    lastAdvance = advance; lastWasCycle = true;
                    var next = wanted < Gait ? Gait - 1 : wanted > Gait ? Gait + 1 : Gait;
                    if (next != Gait)
                        foreach (var edge in edges)
                            if (edge.from == Gait && edge.to == next && Crossed(before, advance, edge.entry, cycle.length)) { Begin(edge, remaining - cycle.speed * advance); break; }
                    time = Mathf.Repeat(before + advance, cycle.length);
                    return new CatStride { clip = cycle.clip, time = time, distance = cycle.speed * advance, moving = true };
                }
            }
            LastRate = 1; lastWasCycle = false;
            var clip = transition; float start = transitionTime;
            transitionTime = Mathf.Min(clip.motion.seconds, start + dt);
            var stride = new CatStride { clip = clip.clip, time = transitionTime, distance = Mathf.Max(0, clip.motion.At(transitionTime).z - clip.motion.At(start).z) * stopScale, moving = true };
            if (transitionTime >= clip.motion.seconds) { Gait = clip.to; time = clip.exit; transition = null; }
            return stride;
        }

        // The last few centimetres, too short for a start and stop of their own.
        internal CatStride Creep(float dt, float remaining)
        {
            var cycle = cycles[CatGait.Walk];
            creepTime = Mathf.Repeat(creepTime + dt * MinRate, cycle.length); LastRate = MinRate;
            return new CatStride { clip = cycle.clip, time = creepTime, distance = Mathf.Min(remaining, cycle.speed * MinRate * dt), moving = true };
        }

        // Winds the paw phase back when the body covered less ground than the stride asked for.
        internal float ApplyTravel(float ratio, float sampled)
        {
            if (!lastWasCycle || Gait == CatGait.Still) return sampled;
            lastWasCycle = false;
            time = Mathf.Repeat(time - lastAdvance * (1 - Mathf.Clamp(ratio, MinTravelRatio, 1)), cycles[Gait].length);
            return time;
        }

        internal void Halt() { Gait = CatGait.Still; transition = null; }
    }
}
