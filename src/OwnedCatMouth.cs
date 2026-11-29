using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace DVCat
{
    // The jaw, on its own override layer above everything else (MouthV1 contract). Layer weight
    // is intensity. Calls are triggered explicitly; audio level must never drive the jaw.
    internal sealed class OwnedCatMouth
    {
        enum Stage { Closed, Open, Hold, Close }
        const float MinimumRamp = .1f;
        readonly AnimationMixerPlayable clips;
        readonly AnimationClipPlayable open, hold, close;
        readonly float openSeconds, holdSeconds, closeSeconds;
        Stage stage;
        float progress, holdClock, holdLeft, speed = 1, weight, targetWeight, rampRate;
        float delay = -1, delayedIntensity, delayedHold, delayedSpeed;
        internal AnimationLayerMixerPlayable Output { get; }
        internal bool Closed => stage == Stage.Closed && delay < 0;

        internal OwnedCatMouth(PlayableGraph graph, AnimationLayerMixerPlayable below, Dictionary<string, AnimationClip> mouthClips, AvatarMask mask)
        {
            open = Clip(graph, mouthClips["MouthOpen"]); hold = Clip(graph, mouthClips["MouthOpenHold"]); close = Clip(graph, mouthClips["MouthClose"]);
            openSeconds = mouthClips["MouthOpen"].length; holdSeconds = mouthClips["MouthOpenHold"].length; closeSeconds = mouthClips["MouthClose"].length;
            clips = AnimationMixerPlayable.Create(graph, 3);
            clips.ConnectInput(0, open, 0, 1); clips.ConnectInput(1, hold, 0, 0); clips.ConnectInput(2, close, 0, 0);
            Output = AnimationLayerMixerPlayable.Create(graph, 2);
            Output.ConnectInput(0, below, 0, 1); Output.ConnectInput(1, clips, 0, 0);
            Output.SetLayerMaskFromAvatarMask(1, mask);
        }

        static AnimationClipPlayable Clip(PlayableGraph graph, AnimationClip clip)
        {
            var playable = AnimationClipPlayable.Create(graph, clip);
            playable.SetSpeed(0); playable.SetApplyFootIK(false); playable.SetApplyPlayableIK(false);
            return playable;
        }

        static float Smoother(float u) => u * u * u * (u * (6 * u - 15) + 10);
        static float InverseSmoother(float a)
        {
            float low = 0, high = 1;
            for (int i = 0; i < 24; i++) { float middle = (low + high) * .5f; if (Smoother(middle) < a) low = middle; else high = middle; }
            return (low + high) * .5f;
        }

        // Opening as a fraction of the full 20 degrees.
        float Openness
        {
            get
            {
                switch (stage)
                {
                    case Stage.Open: return Smoother(progress);
                    case Stage.Hold: return 1 - .08f * (1 - Mathf.Cos(2 * Mathf.PI * holdClock / holdSeconds)) * .5f;
                    case Stage.Close: return 1 - Smoother(progress);
                    default: return 0;
                }
            }
        }

        // A call: intensity 0-1, seconds held open, optional clip speed and delay from the audio start.
        internal void Speak(float intensity, float seconds, float rate = 1, float onsetDelay = 0)
        {
            if (onsetDelay > 0) { delay = onsetDelay; delayedIntensity = intensity; delayedHold = seconds; delayedSpeed = rate; return; }
            delay = -1;
            speed = Mathf.Max(.05f, rate);
            float wanted = Mathf.Clamp01(intensity);
            switch (stage)
            {
                case Stage.Closed:
                    // Only safe to jump while the mouth is shut.
                    weight = targetWeight = wanted; rampRate = 0; stage = Stage.Open; progress = 0; holdLeft = Mathf.Max(0, seconds);
                    break;
                case Stage.Close:
                    Ramp(wanted); stage = Stage.Open; progress = 1 - progress; holdLeft = Mathf.Max(0, seconds);
                    break;
                default:
                    Ramp(wanted); holdLeft = Mathf.Max(holdLeft, seconds);
                    break;
            }
        }

        void Ramp(float wanted)
        {
            targetWeight = wanted;
            rampRate = Mathf.Abs(wanted - weight) / MinimumRamp;
        }

        // Ends the call early, or when its sound finishes.
        internal void Release()
        {
            delay = -1;
            if (stage == Stage.Open) { stage = Stage.Close; progress = 1 - progress; }
            else if (stage == Stage.Hold) { progress = 1 - InverseSmoother(Mathf.Clamp01(Openness)); stage = Stage.Close; }
        }

        internal void Tick(float dt)
        {
            dt = Mathf.Max(0, dt);
            if (delay >= 0) { delay -= dt; if (delay < 0) Speak(delayedIntensity, delayedHold, delayedSpeed); }
            if (rampRate > 0) { weight = Mathf.MoveTowards(weight, targetWeight, rampRate * dt); if (weight == targetWeight) rampRate = 0; }
            switch (stage)
            {
                case Stage.Open:
                    progress += dt * speed / openSeconds;
                    if (progress >= 1) { stage = Stage.Hold; holdClock = 0; progress = 0; }
                    break;
                case Stage.Hold:
                    holdClock = Mathf.Repeat(holdClock + dt, holdSeconds); holdLeft -= dt;
                    if (holdLeft <= 0) Release();
                    break;
                case Stage.Close:
                    progress += dt * speed / closeSeconds;
                    if (progress >= 1) { stage = Stage.Closed; progress = 0; weight = targetWeight = rampRate = 0; }
                    break;
            }
            clips.SetInputWeight(0, stage == Stage.Open ? 1 : 0); clips.SetInputWeight(1, stage == Stage.Hold ? 1 : 0); clips.SetInputWeight(2, stage == Stage.Close ? 1 : 0);
            open.SetTime(Mathf.Clamp01(progress) * openSeconds); hold.SetTime(holdClock); close.SetTime(Mathf.Clamp01(progress) * closeSeconds);
            Output.SetInputWeight(1, stage == Stage.Closed ? 0 : weight);
        }
    }
}
