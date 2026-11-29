using UnityEngine;

namespace DVCat
{
    // Restored from the pre-0.6 build: looking at the player, half and slow
    // blinks, and the everyday tail carried across compatible body clips.
    // Cosmetic only; nothing here takes part in movement decisions.
    public sealed partial class OwnedCatBody
    {
        const string TailPrefix = "TailPilot_";
        float attentionWeight;
        bool tailContext, tailSeeded;
        CatTailPosture tailPosture;
        int tailSeed, tailEvent;
        float tailDwell, tailClock, tailNextAccent, tailAccentClock;
        string tailAccent, tailMood;
        float tailMoodUntil;
        bool tailMoodNear, tailWraps;

        void Attention(float dt, float weight, bool blink = false, bool standing = false, bool loaf = false)
        {
            var player = PlayerManager.PlayerTransform;
            var direction = player ? transform.InverseTransformDirection(player.position + Vector3.up * .9f - posePlayer.EyePosition) : Vector3.zero;
            attentionWeight = Mathf.MoveTowards(attentionWeight, weight, dt * 4);
            float blinkPhase = blink ? actions.Time % 2.4f : clock % 6.3f;
            float closure = Mathf.Clamp01(1f - Mathf.Abs(blinkPhase - .34f) / .27f);
            if (standing || loaf) posePlayer.LookAt(direction, attentionWeight, true);
            bool legacyTail = posePlayer.TailPilot == null || activityName == "TailRaiseLower";
            posePlayer.Overlays?.Set(dt, .5f + .5f * Mathf.Sin(clock * .47f), legacyTail && standing ? attentionWeight : 0, direction, standing || loaf ? attentionWeight : 0, closure, attentionWeight, loaf, blinkPhase < 2.4f ? blinkPhase / 2.4f : 0);
        }

        void ClearExpression()
        {
            attentionWeight = 0;
            posePlayer?.ClearLook();
            posePlayer?.Overlays?.FadeOut();
        }

        void PlayerLook(string clip)
        {
            var player = PlayerManager.PlayerTransform;
            if (!player) return;
            float weight = clip == "CatSimple_Sit_loop_1" ? 1f : clip == "CatSimple_Walk_F_RM" ? .65f : clip == "CatSimple_Run_F_RM" ? .32f : 0f;
            if (weight > 0) posePlayer.LookAt(transform.InverseTransformDirection(player.position + transform.up * .9f - posePlayer.EyePosition), weight);
        }

        // Licks, washes and meals have a paw or food at the muzzle, so the jaw stays shut.
        internal bool MouthBusy => activityName == "Groom" || activityName == "SeatedWash" || activityName == "CatSimple_Lick" || activityName == "CatSimple_Eating";

        internal bool Vocalise(float intensity, float holdSeconds, float rate = 1, float onsetDelay = 0)
        {
            var mouth = posePlayer?.Mouth;
            if (mouth == null || MouthBusy) { Journal("MOUTH skipped: " + (mouth == null ? "no mouth rig" : "busy with " + activityName)); return false; }
            mouth.Speak(intensity, holdSeconds, rate, onsetDelay);
            Journal("MOUTH open intensity=" + intensity.ToString("F2") + " hold=" + holdSeconds.ToString("F2"));
            return true;
        }

        CatVoice voice;
        // One sound may wait a moment for its turn: an answer, a greeting, or chatter.
        CatSound saySound; string sayWhy; bool sayPending;
        float sayDelay, sayWindow, purrAccentIn = 4, doorCryIn = 2;
        CatAction voicedAction;
        internal static float AnswerChance = .7f, GreetChance = .6f;
        internal static float StalkGrowlChance = .5f;
        internal CatVoice Voice => voice;

        // Mouth timing comes from the recording's length, never its loudness. Purrs and mealtime sounds stay shut.
        // A refused sound is journalled with the reason, unless it is still waiting for its turn.
        internal bool Say(CatSound sound, string why = null, bool waiting = false)
        {
            string block = SayBlock(sound);
            var clip = block == null ? voice.Play(sound, support != null && support.inside) : null;
            if (block == null && !clip) block = "another sound is playing";
            if (block != null)
            {
                if (!waiting && voice != null) Journal("VOICE skipped " + sound + (why != null ? " (" + why + ")" : "") + ": " + block);
                return false;
            }
            Journal("VOICE " + clip.name + (why != null ? " (" + why + ")" : ""));
            bool opens = CatVoice.OpensMouth(sound);
            if (opens) { lastSpokeAt = chatterClock; Vocalise(sound == CatSound.Hello ? .6f : sound == CatSound.Answer ? .85f : 1f, Mathf.Max(0, clip.length - .44f), 1, .02f); }
            return true;
        }

        string SayBlock(CatSound sound)
        {
            if (voice == null) return "no voice";
            if (!Visual.activeSelf) return "cat hidden";
            if (!CatVoice.OpensMouth(sound)) return null;
            if (actions.Pose >= CatPose.SideLie) return "lying down";
            if (active != null) return "mid " + active.move;
            if (MouthBusy) return "mouth busy with " + activityName;
            if (activity != null && activity.Committed) return "busy with " + activityName;
            return null;
        }

        // Clicked with an empty hand: one short pleasant sound per click, never over another.
        // Clicking on and on gives sound, short pause, sound.
        internal bool Touch()
        {
            if (voice == null || !Visual.activeSelf || voice.Sounding) return false;
            bool mouthFree = SayBlock(CatSound.Answer) == null;
            var sound = mouthFree && Random.value < TouchMewChance ? CatSound.TouchMew : CatSound.TouchPurr;
            var clip = voice.Play(sound, support != null && support.inside);
            if (!clip) return false;
            Journal("VOICE " + clip.name + " (touched)");
            if (sound == CatSound.TouchMew) Vocalise(.6f, Mathf.Max(0, clip.length - .44f), 1, .02f);
            lastSpokeAt = chatterClock;
            return true;
        }
        internal static float TouchMewChance = .35f;

        // Waits up to `window` seconds after `delay` for the cat to be free to say it.
        void QueueSay(CatSound sound, float delay, float window, string why)
        {
            saySound = sound; sayDelay = delay; sayWindow = window; sayWhy = why; sayPending = true;
        }

        bool Contented => activity != null && Visual.activeSelf && (activityRub || activity.hold && Separation < 3f && (activityName == "SideLie" || activityName.StartsWith("Loaf")));

        static CatSound? ActivitySound(string clip)
        {
            if (clip == "CatSimple_Eating") return CatSound.Eat;
            if (clip == "CatSimple_Lick" || clip == "GroomLegLick" || clip == "SeatedWash") return CatSound.Lick;
            if (clip == "StalkLoop" || clip == "StalkApproach") return CatSound.Growl;
            return null;
        }

        void TickVoice(float dt)
        {
            if (voice == null) return;
            if (sayPending && (sayDelay -= dt) <= 0)
            {
                bool lastTry = sayDelay <= -sayWindow;
                if (Say(saySound, sayWhy, !lastTry) || lastTry) sayPending = false;
            }
            TickChatter(dt);
            bool content = Contented;
            voice.Tick(dt, content, support != null && support.inside);
            if (content)
            {
                purrAccentIn -= dt;
                // The very quiet purr is only for when you are right beside the cat.
                if (purrAccentIn <= 0) { purrAccentIn = Random.Range(8f, 16f); Say(Separation < 1.5f ? CatSound.QuietPurr : CatSound.PurrAccent); }
            }
            else purrAccentIn = Random.Range(3f, 6f);
            if (activity == voicedAction) return;
            if (voicedAction != null)
            {
                var previous = ActivitySound(voicedAction.clip);
                if (previous.HasValue) voice.StopSound(previous.Value);
            }
            voicedAction = activity;
            if (activity == null) return;
            var cue = ActivitySound(activity.clip);
            // One roll at stalking entry, never a new chance every frame.
            if (cue.HasValue && (cue.Value != CatSound.Growl || Random.value < StalkGrowlChance))
                Say(cue.Value, activity.clip);
        }

        // Ctrl+Shift+F10: one press per recording, in order, so each can be heard in the game.
        internal void AuditionNextSound()
        {
            if (voice == null) { Journal("VOICE no sounds loaded"); return; }
            var all = voice.Bank.All; var clip = all[voice.CycleIndex++ % all.Count];
            voice.PlayClip(clip, support != null && support.inside);
            Journal("VOICE test " + voice.CycleIndex + "/" + all.Count + " " + clip.name);
            if (voice.Bank.IsCall(clip)) Vocalise(.85f, Mathf.Max(0, clip.length - .44f), 1, .02f);
        }

        // The authored clip's own tail: the stock cat's lowered carriage, with no tail layer on top.
        internal const string NativeTail = "Native";
        // Standing moods. Near the player the raised hook is likelier; the level tail is rare.
        internal static string PickTailMood(bool near, float roll)
        {
            float hook = near ? .45f : .15f, low = .2f, level = .05f;
            return roll < hook ? "T04_UprightSoftHook" : roll < hook + low ? "T01_LowRelaxed" : roll < hook + low + level ? "T02_LevelRelaxed" : NativeTail;
        }

        static bool FreeTail(CatTailPosture value) => value == CatTailPosture.Standing || value == CatTailPosture.Walking;
        float TailQuietTime() => 8 + (tailSeed / 17 + tailEvent * 5) % 9;
        void ResetEverydayTail() { tailContext = false; tailDwell = 0; tailAccent = null; }

        void EverydayTail(AnimationClip clip, float time, float delta, bool immediate)
        {
            var pilot = posePlayer?.TailPilot; if (pilot == null) return;
            if (immediate) { ResetEverydayTail(); return; }
            // Play, flight, groom, sleep and rest entry or rise keep their own authored tail.
            if (activityName == "TailRaiseLower" || !OwnedCatTailPilot.BodyPosture(clip, time, out var posture))
            {
                pilot.Release(); ResetEverydayTail(); return;
            }
            float dt = Mathf.Max(0, delta); tailClock += dt;
            if (!tailSeeded)
            {
                int seed = 17; foreach (char c in Record?.Id ?? "") unchecked { seed = seed * 31 + c; }
                tailSeed = seed & 0x7fffffff; tailSeeded = true;
            }
            if (!tailContext || posture != tailPosture)
            {
                bool keep = tailContext && FreeTail(posture) && FreeTail(tailPosture);
                tailContext = true; tailPosture = posture; tailDwell = 0; tailWraps = Random.value < .5f;
                // A compatible standing or walking clip keeps the current accent and its timer.
                if (!keep) { tailAccent = null; tailNextAccent = tailClock + TailQuietTime(); }
                if (keep && pilot.Selected != null && !pilot.IsReleasing) pilot.Select(pilot.Selected, posture);
                else if (pilot.Selected != null) pilot.Release();
            }
            tailDwell += dt; if (pilot.IsReleasing) return;
            var player = PlayerManager.PlayerTransform;
            float separation = player ? Vector3.Distance(player.position, transform.position) : float.PositiveInfinity;
            // The cat does what it wants with its tail: being near the player only tips the odds.
            bool near = player && separation < 4f;
            if (tailMood == null || tailClock >= tailMoodUntil || near != tailMoodNear)
            {
                tailMoodNear = near; tailMoodUntil = tailClock + Random.Range(5f, 16f);
                tailMood = PickTailMood(near, Random.value);
            }
            bool social = tailMood == "T04_UprightSoftHook";
            // 1.0.1: standing, the stock cat's own lowered tail is the default. The level tail straight out
            // back belongs to walking and stalking, and is only an occasional standing mood.
            if (posture == CatTailPosture.Standing && tailMood == NativeTail)
            {
                string held = pilot.CurrentCarrier;
                if (held == null && pilot.Selected == null) return;
                if (pilot.IsTransition && pilot.Progress < 1) return;
                if (held == TailPrefix + "T04_UprightSoftHook") { pilot.Select(TailPrefix + "T21_LowerHookToLow", posture, .25f); return; }
                pilot.Release(); return;
            }
            if (pilot.IsTransition && pilot.Progress >= 1) pilot.Select(pilot.CurrentCarrier, posture, 0);
            string current = pilot.CurrentCarrier;
            if (FreeTail(posture))
            {
                // Walking or stalking with the stock tail mood carries the tail level; standing social rises from low.
                string mood = tailMood == NativeTail ? "T02_LevelRelaxed" : tailMood;
                string neutral = social ? (posture == CatTailPosture.Standing ? "T01_LowRelaxed" : "T02_LevelRelaxed") : mood;
                if (current == null) { pilot.Select(TailPrefix + neutral, posture, .35f); return; }
                string wanted = TailPrefix + mood, next = null;
                if (current != wanted)
                {
                    if (social)
                    {
                        if (current == TailPrefix + "T01_LowRelaxed" || pilot.Selected == TailPrefix + "T21_LowerHookToLow") next = "T21_RaiseLowToHook";
                        else if (current == TailPrefix + "T02_LevelRelaxed" || pilot.Selected == TailPrefix + "T21_LowerHookToLevel") next = "T21_RaiseLevelToHook";
                    }
                    else if (current == TailPrefix + "T04_UprightSoftHook" || pilot.Selected.Contains("T21_Raise"))
                    {
                        // Reverse a partial raise along its matching path first.
                        bool fromLow = pilot.Selected.Contains("RaiseLow") || neutral == "T01_LowRelaxed" && !pilot.Selected.Contains("RaiseLevel");
                        next = fromLow ? "T21_LowerHookToLow" : "T21_LowerHookToLevel";
                    }
                    else if (!pilot.IsTransition) next = neutral;
                }
                if (next != null) { pilot.Select(TailPrefix + next, posture, .25f); tailAccent = null; tailNextAccent = tailClock + TailQuietTime(); }
            }
            else
            {
                string stem = posture == CatTailPosture.Seated ? "Seated" : "Loaf", side = tailSeed % 2 == 0 ? "L" : "R";
                bool wrap = tailDwell >= (posture == CatTailPosture.Loaf ? 4f : 9f) && (separation <= 3.2f || tailWraps);
                string drape = TailPrefix + "T06_" + stem + "Drape" + side, wrapped = TailPrefix + "T07_" + stem + "PawWrap" + side;
                if (current == null) { pilot.Select(drape, posture, .35f); return; }
                string next = null;
                if (wrap && (current == drape || pilot.Selected.Contains("Unwrap"))) next = "T22_" + stem + "Wrap" + side;
                if (!wrap && (current == wrapped || pilot.IsTransition && !pilot.Selected.Contains("Unwrap"))) next = "T22_" + stem + "Unwrap" + side;
                if (next != null) { pilot.Select(TailPrefix + next, posture, .25f); tailAccent = null; tailNextAccent = tailClock + TailQuietTime(); }
            }
            if (pilot.IsTransition || pilot.Selected == null || pilot.Selected.Contains("T07_")) return;
            if (tailAccent == null && tailClock >= tailNextAccent)
            {
                bool sweep = posture == CatTailPosture.Standing && (pilot.Selected.Contains("T01_") || pilot.Selected.Contains("T02_")) && (tailSeed + tailEvent) % 4 == 0;
                tailAccent = TailPrefix + (sweep ? "T13_SlowSweep" : "T11_TipFlickSingle" + ((tailSeed + tailEvent) % 2 == 0 ? "L" : "R"));
                tailAccentClock = 0; tailEvent++;
            }
            if (tailAccent != null)
            {
                tailAccentClock += dt; float progress = Mathf.Clamp01(tailAccentClock / pilot.AccentSeconds(tailAccent));
                pilot.SetAccent(tailAccent, progress, progress >= 1 ? 0 : tailAccent.Contains("T13_") ? .35f : .55f);
                if (progress >= 1) { tailAccent = null; tailNextAccent = tailClock + TailQuietTime(); }
            }
        }
    }
}
