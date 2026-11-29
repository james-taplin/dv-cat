using System.Collections.Generic;
using UnityEngine;

namespace DVCat
{
    // One clip or held pose, with everything needed to play it and to know what follows.
    internal sealed class CatAction
    {
        internal string clip;
        internal float start, seconds, speed, rate = 1;
        internal bool loop, fixedPose, hold, airborne, attentive, reverse;
        // 1.0.2: a root path that also turns the cat (TurnAround's yaw samples).
        internal bool pathYaw;
        // 1.0.5: a small step turn is played a few degrees more or less than it was authored for.
        internal float yawScale = 1;
        internal CatRetainedMotions.Motion motion;
        internal CatRootPath path;
        internal Vector3 root;
        internal Quaternion facing;
        internal CatPose? exit;
        // The part that must finish once started.
        internal bool Committed => airborne;
        internal float Sample(float time, float length)
        {
            if (fixedPose) return start;
            if (loop) return Mathf.Repeat(start + time, length);
            float t = Mathf.Clamp(start + time, 0, length);
            return reverse ? length - t : t;
        }
        internal Vector3 Offset(float time)
        {
            // A transition played backwards retraces its own travel.
            if (motion != null) { var p = motion.At(reverse ? seconds - time : time); return new Vector3(p.x, p.y, p.z); }
            if (path != null) { var p = path.At(time / path.seconds); return new Vector3(p.x, p.y, p.z); }
            return Vector3.forward * (speed * time);
        }
        internal float Yaw(float time) => (motion != null ? motion.At(time).yaw : pathYaw && path != null ? path.At(time / path.seconds).yaw : 0) * yawScale;
    }

    // The single current action and the script that chooses the next one. Scripts are
    // iterators, so each next action is picked only when the current one has ended.
    internal sealed class CatActionRunner
    {
        IEnumerator<CatAction> script;
        internal CatAction Current { get; private set; }
        internal float Time;
        internal string Name { get; private set; }
        internal Transform Frame { get; private set; }
        internal TrainCar Car { get; private set; }
        internal CatPose Pose { get; private set; } = CatPose.Stand;
        internal bool IsRest { get; private set; }
        internal bool Stopping { get; private set; }
        // Transitions still play when hurried; they just play at the top of the allowed rate.
        internal float Rate { get; private set; } = 1;

        internal bool Start(string name, IEnumerable<CatAction> actions, Transform frame, TrainCar car, bool rest)
        {
            script?.Dispose();
            script = actions.GetEnumerator();
            Name = name; Frame = frame; Car = car; IsRest = rest; Stopping = false; Rate = 1; Time = 0;
            if (script.MoveNext()) { Current = script.Current; return true; }
            Clear();
            return false;
        }

        // Moves to the next action. False when the script has finished.
        internal bool Next()
        {
            if (Current != null && Current.exit.HasValue) Pose = Current.exit.Value;
            Time = 0;
            if (script != null && script.MoveNext()) { Current = script.Current; return true; }
            Clear();
            return false;
        }

        // Ends a hold at once and asks the script to head for standing. A committed
        // window always finishes; no other interruption exists.
        internal void RequestStop(bool urgent)
        {
            if (Current == null) return;
            Stopping = true;
            if (urgent) Rate = 1.3f;
        }

        // Plays the current transition back the way it came.
        internal void ReverseCurrent(CatPose exit)
        {
            if (Current == null) return;
            Current.reverse = !Current.reverse; Current.exit = exit; Time = Mathf.Max(0, Current.seconds - Time);
        }

        void Clear()
        {
            script?.Dispose(); script = null;
            Current = null; Name = null; Frame = null; Car = null; IsRest = false; Stopping = false; Rate = 1; Time = 0;
        }

        // Abandons everything, as when the cat is placed somewhere else.
        internal void Reset() { Clear(); Pose = CatPose.Stand; }
    }
}
