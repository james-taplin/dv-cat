using System;
using System.Collections.Generic;
using UnityEngine;

namespace DVCat
{
    // 1.2: what a named cat seems to be thinking, as an occasional one-line message.
    //
    // To add a thought, write an ICatThoughtSource and add it to CatThoughtDisplay.Sources. A source
    // is asked about once a second and adds whatever is true right now; it never decides when anything
    // is shown. CatThoughtPacer does that for every source alike, so a new one can't cause spam.
    // Game telemetry (speed, derail stress, the whistle) belongs in sources of its own.
    internal interface ICatThoughtSource
    {
        void Collect(CatMoment cat, List<CatThought> thoughts);
    }

    internal sealed class CatThought
    {
        internal readonly string Key;
        // True for something the player can act on now; it needn't wait for the long quiet gap.
        internal readonly bool Timely;
        internal readonly string[] Lines;
        internal CatThought(string key, bool timely, params string[] lines) { Key = key; Timely = timely; Lines = lines; }
    }

    // A read-only copy of what the cat is doing. Every field is already known to the cat.
    internal struct CatMoment
    {
        internal OwnedCatBody.Intention Intent;
        internal string Activity;
        internal CatPose Pose;
        internal bool Inside, OnVehicle, Called, Exploring, Settled, PlayerAboard;
        internal float Separation, DoorWait, Speed;
    }

    public sealed partial class OwnedCatBody
    {
        internal CatMoment Moment()
        {
            var car = support?.car;
            bool purposeful = Intent == Intention.Follow || SeekingCab;
            return new CatMoment
            {
                Intent = Intent, Activity = activityName, Pose = actions.Pose,
                Inside = support != null && support.inside, OnVehicle = car, Called = intent.called,
                Exploring = !purposeful && activity == null && (groundGoalActive || legs.Count > 0),
                Settled = activity == null && legs.Count == 0 && settledFor >= 8f,
                PlayerAboard = car && PlayerManager.Car == car,
                Separation = Separation, DoorWait = intent.doorWait,
                Speed = car ? Mathf.Abs(car.GetForwardSpeed()) : 0
            };
        }
    }

    // Thoughts read straight from the cat's own goal, activity and posture. Nothing is invented.
    internal sealed class CatBehaviourThoughts : ICatThoughtSource
    {
        static readonly CatThought
            GetIn = new CatThought("get in", true, "{0} wants to get in."),
            Finding = new CatThought("finding you", true, "{0} is trying to find you."),
            Boarding = new CatThought("boarding", true, "{0} wants to come aboard."),
            Waiting = new CatThought("waiting", false, "{0} is waiting for you in the cab.", "{0} is looking after the cab."),
            Sleepy = new CatThought("sleepy", false, "{0} is feeling sleepy."),
            Asleep = new CatThought("asleep", false, "{0} is having a nap.", "{0} is fast asleep."),
            Cosy = new CatThought("cosy", false, "{0} is getting comfortable.", "{0} is feeling cosy."),
            Washing = new CatThought("washing", false, "{0} is having a wash."),
            Playful = new CatThought("playful", false, "{0} is feeling playful."),
            Affection = new CatThought("affection", false, "{0} wants some attention."),
            Explore = new CatThought("explore", false, "{0} wants to explore.", "{0} is having a look around."),
            Ride = new CatThought("ride", false, "{0} is enjoying the ride."),
            Watching = new CatThought("watching", false, "{0} is keeping an eye on you.", "{0} is wondering what you're up to.");

        public void Collect(CatMoment cat, List<CatThought> thoughts)
        {
            if (cat.DoorWait > 2f) { thoughts.Add(GetIn); return; }
            if ((cat.Called || cat.Intent == OwnedCatBody.Intention.Follow) && cat.Separation > 10f) { thoughts.Add(Finding); return; }
            if (cat.Intent == OwnedCatBody.Intention.CabCall && !cat.Inside) { thoughts.Add(Boarding); return; }
            // Out of sight, only the cat that stayed behind is worth a mention.
            if (cat.Separation > 30f)
            {
                if (cat.Intent == OwnedCatBody.Intention.StayCab && !cat.PlayerAboard) thoughts.Add(Waiting);
                return;
            }
            var doing = Doing(cat);
            if (doing != null) { thoughts.Add(doing); return; }
            if (cat.Exploring) { thoughts.Add(Explore); return; }
            if (cat.PlayerAboard && cat.Speed > 3f) thoughts.Add(Ride);
            if (cat.Settled && cat.Separation < 8f) thoughts.Add(Watching);
        }

        static CatThought Doing(CatMoment cat)
        {
            string name = cat.Activity;
            if (name == null) return null;
            if (name == "Sleep" || name == "CurlHeadLift") return cat.Pose == CatPose.Curl ? Asleep : Sleepy;
            if (name == "Loaf drowsy") return Sleepy;
            if (name == "SideLie" || name.StartsWith("Loaf")) return Cosy;
            if (name == "Groom" || name == "SeatedWash" || name == "CatSimple_Lick") return Washing;
            if (name == "Play sequence" || name == "StalkLoop" || name.Contains("Pounce")) return Playful;
            if (name.StartsWith("Rub")) return Affection;
            return null;
        }
    }

    // Keeps thoughts rare: long random gaps, no thought repeated for a good while, and only things
    // that have stayed true for a few seconds.
    internal sealed class CatThoughtPacer
    {
        internal const float Sustain = 3f, FirstMin = 60f, FirstMax = 150f, GapMin = 240f, GapMax = 480f;
        internal const float TimelyStart = 20f, TimelyGap = 90f, TimelyRepeat = 360f, Repeat = 1200f;
        readonly Dictionary<string, float> since = new Dictionary<string, float>(), shown = new Dictionary<string, float>();
        readonly HashSet<string> current = new HashSet<string>();
        readonly List<string> ended = new List<string>();
        readonly List<CatThought> ready = new List<CatThought>();
        readonly Func<float> roll;
        float clock, quietUntil, timelyFrom;

        internal CatThoughtPacer(Func<float> roll) { this.roll = roll; Reset(); }

        internal void Reset()
        {
            since.Clear(); shown.Clear(); clock = 0;
            quietUntil = Mathf.Lerp(FirstMin, FirstMax, roll()); timelyFrom = TimelyStart;
        }

        // The line to show now, or null. Nothing is used up while the screen isn't free.
        internal string Tick(float dt, List<CatThought> thoughts, bool free, string name)
        {
            clock += dt;
            current.Clear(); ended.Clear(); ready.Clear();
            foreach (var thought in thoughts)
            {
                current.Add(thought.Key);
                if (!since.ContainsKey(thought.Key)) since[thought.Key] = clock;
            }
            foreach (var key in since.Keys) if (!current.Contains(key)) ended.Add(key);
            foreach (var key in ended) since.Remove(key);
            if (!free || string.IsNullOrWhiteSpace(name)) return null;

            bool timely = false;
            foreach (var thought in thoughts)
            {
                if (clock - since[thought.Key] < Sustain) continue;
                if (shown.TryGetValue(thought.Key, out float last) && clock - last < (thought.Timely ? TimelyRepeat : Repeat)) continue;
                if (clock < (thought.Timely ? timelyFrom : quietUntil)) continue;
                if (thought.Timely && !timely) { timely = true; ready.Clear(); }
                if (thought.Timely == timely) ready.Add(thought);
            }
            if (ready.Count == 0) return null;
            var chosen = ready[Pick(ready.Count)];
            shown[chosen.Key] = clock;
            timelyFrom = clock + TimelyGap;
            quietUntil = clock + Mathf.Lerp(GapMin, GapMax, roll());
            return chosen.Lines[Pick(chosen.Lines.Length)].Replace("{0}", name);
        }

        int Pick(int count) => Mathf.Min(count - 1, (int)(roll() * count));
    }
}
