using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Random = UnityEngine.Random;

namespace DVCat
{
    // Recipes reuse 0.5.8's explicit posture edges, root contracts and gait seams.
    // They run through this same body owner and the shared navigation geometry.
    public sealed partial class OwnedCatBody
    {
        internal static readonly string[] AutomaticActivities = {
            "ShortWalk", "Play sequence", "NativeTrot", "Loaf", "RunPounce", "ShortBackstep", "RubLeft",
            "CurlHeadLift", "CautiousStepProbe", "SideLie", "RubRight", "WalkStartToPhase050",
            "StepTurn45Right", "Loaf drowsy", "StepTurn45Left", "Sleep", "StepTurn90Right",
            "Groom", "RunToTrot", "LoafLookBlink", "StepTurn90Left", "StalkLoop", "TrotToRun", "SeatedWash",
            "Attention", "SlowBlink", "TailRaiseLower", "Pounce walk exit", "Pounce run exit", "RunPounce walk exit", "RunPounce run exit" };
        internal int activityChoice;
        internal string ActivityName => activityName;
        readonly CatActionRunner actions = new CatActionRunner();
        CatAction activity => actions.Current;
        string activityName => actions.Name;
        Transform activityFrame => actions.Frame;
        TrainCar activityCar => actions.Car;
        string requestedActivity;
        bool activityRub;
        internal CatNavigation.Place GoalAfterGait { get; private set; }
        Vector3 rubPlayerLocal;
        internal int activityDecisions;

        // Rest recipes are walks along the posture graph, not fixed lists.
        sealed class RestPlan { internal CatPose target; internal float seconds; internal CatPoseHold variant; }
        static readonly Dictionary<string, RestPlan> RestRecipes = new Dictionary<string, RestPlan>
        {
            ["Loaf"] = new RestPlan { target = CatPose.Loaf, seconds = 8 },
            ["Loaf drowsy"] = new RestPlan { target = CatPose.Loaf, seconds = 8, variant = new CatPoseHold { clip = "LoafDrowsyLoop", loop = true } },
            ["LoafLookBlink"] = new RestPlan { target = CatPose.Loaf, seconds = 8, variant = new CatPoseHold { clip = "LoafLookBlink", loop = true } },
            ["SideLie"] = new RestPlan { target = CatPose.SideLie, seconds = 8 },
            ["Sleep"] = new RestPlan { target = CatPose.Curl, seconds = 12 },
            ["CurlHeadLift"] = new RestPlan { target = CatPose.Curl, seconds = 12 },
        };
        Vector3 restRoot; Quaternion restFacing;

        CatAction EdgeAction(CatPoseEdge edge)
        {
            var action = new CatAction { clip = edge.clip, reverse = edge.reverse, exit = edge.to, root = restRoot, facing = restFacing, rate = CatMotionGraph.Rate(edge.clip) };
            if (library.Retained != null && library.Retained.Motions.TryGetValue(edge.clip, out var motion)) { action.seconds = motion.seconds; if (!edge.reverse) action.motion = motion; }
            else action.seconds = library.Clips[edge.clip].length;
            return action;
        }

        CatAction HoldAction(CatPose pose, float seconds, CatPoseHold variant = null)
        {
            var hold = variant ?? CatMotionGraph.Hold(pose);
            return new CatAction { clip = hold.clip, start = hold.start, seconds = seconds, loop = hold.loop, fixedPose = hold.fixedPose, hold = true, root = restRoot, facing = restFacing };
        }

        // 1.1.3: a positive sleepBudget is a cab sleep: stretches of sleep with a stir between them,
        // resettling until the whole budget is slept rather than at most once.
        IEnumerable<CatAction> RestScript(CatPose target, float seconds, CatPoseHold variant, float sleepBudget = 0)
        {
            while (actions.Pose != target && !actions.Stopping) yield return EdgeAction(CatMotionGraph.NextToward(actions.Pose, target));
            float slept = 0;
            for (int cycle = 0; !actions.Stopping; cycle++)
            {
                yield return HoldAction(target, seconds, variant);
                slept += seconds;
                if (actions.Stopping || target != CatPose.Curl) break;
                // Eyes, then head; then either back to sleep or up.
                yield return EdgeAction(CatMotionGraph.Edge(CatPose.Curl, CatPose.AwakeCurl));
                yield return EdgeAction(CatMotionGraph.Edge(CatPose.AwakeCurl, CatPose.CurlHeadUp));
                if (!actions.Stopping) yield return HoldAction(CatPose.CurlHeadUp, 3);
                yield return EdgeAction(CatMotionGraph.Edge(CatPose.CurlHeadUp, CatPose.LoweredCurl));
                if (sleepBudget > 0)
                {
                    float left = sleepBudget - slept;
                    if (actions.Stopping || left < CatCabTemperament.HoldFloor) break;
                    yield return EdgeAction(CatMotionGraph.Edge(CatPose.LoweredCurl, CatPose.Curl));
                    seconds = Mathf.Min(left, Random.Range(CatCabTemperament.SleepStretchMin, CatCabTemperament.SleepStretchMax));
                    continue;
                }
                if (actions.Stopping || cycle >= 1 || Random.value > ResettleChance) break;
                yield return EdgeAction(CatMotionGraph.Edge(CatPose.LoweredCurl, CatPose.Curl));
                seconds = Random.Range(6f, 10f);
            }
            while (actions.Pose != CatPose.Stand) yield return EdgeAction(CatMotionGraph.NextToward(actions.Pose, CatPose.Stand));
        }
        internal static float ResettleChance = .4f;

        bool StartRest(string name, CatPose target, float seconds, CatPoseHold variant = null, float sleepBudget = 0)
        {
            if (!RoomFor(target)) { Journal("ACTIVITY refused: " + name + " has no room here"); return false; }
            var frame = support.frame;
            restRoot = frame.InverseTransformPoint(transform.position); restFacing = Quaternion.Inverse(frame.rotation) * transform.rotation;
            groundProbeY = groundProbeFloor = transform.position.y; groundFlatOffset = 0;
            if (support.car) activityPatch = CurrentMap?.Nearest(restRoot, .3f, .15f)?.patch;
            if (!actions.Start(name, RestScript(target, seconds, variant, sleepBudget), frame, support.car, true)) return false;
            Journal("ACTIVITY " + name + (CabResident ? " for " + (sleepBudget > 0 ? sleepBudget : seconds).ToString("F0") + " s (" + CatCabTemperament.Name(CatCabTemperament.Value) + " cab)" : ""));
            Diagnostic?.Invoke("Cat " + Record.Id + " automatic activity " + name);
            return true;
        }

        bool BeginRestRecipe(string name)
        {
            if (!RestRecipes.TryGetValue(name, out var plan)) return false;
            // 1.1.3: in the cab, loafs last at least 20 s and sleeps 5 to 30 minutes, set by the cab temperament.
            if (CabResident)
            {
                if (plan.target == CatPose.Curl)
                {
                    float budget = CatCabTemperament.SleepSeconds();
                    return StartRest(name, plan.target, Mathf.Min(budget, Random.Range(CatCabTemperament.SleepStretchMin, CatCabTemperament.SleepStretchMax)), plan.variant, budget);
                }
                return StartRest(name, plan.target, CatCabTemperament.LoafSeconds(CatCabTemperament.Value), plan.variant);
            }
            return StartRest(name, plan.target, plan.seconds, plan.variant);
        }

        // A single clip played from standing, such as eating.
        bool StartClip(string name)
        {
            if (!library.Clips.TryGetValue(name, out var clip) || !RoomFor(CatPose.Sit)) return false;
            var frame = support.frame;
            restRoot = frame.InverseTransformPoint(transform.position); restFacing = Quaternion.Inverse(frame.rotation) * transform.rotation;
            groundProbeY = groundProbeFloor = transform.position.y; groundFlatOffset = 0;
            if (support.car) activityPatch = CurrentMap?.Nearest(restRoot, .3f, .15f)?.patch;
            return actions.Start(name, new[] { new CatAction { clip = name, seconds = clip.length, root = restRoot, facing = restFacing } }, frame, support.car, true);
        }

        const float CasualSitDelay = 3f;
        // Sits once, a few seconds after coming to rest, when the rest will be long enough to be worth it.
        bool MaybeSitDown(float dt, bool longRest, float seconds)
        {
            if (!longRest || settledFor < CasualSitDelay || settledFor - dt >= CasualSitDelay || actions.Pose != CatPose.Stand) return false;
            if (CabResident) seconds = CatCabTemperament.SitSeconds(CatCabTemperament.Value);
            return StartRest("Sit", CatPose.Sit, Mathf.Max(1f, seconds));
        }

        // Should a rest give way? A casual sit only yields to real need; deep rests also to a recent call.
        bool RestInterrupted()
        {
            if (activityName == "Wait at door") return legs.Count == 0 || legs.Peek().type != LegType.DoorWait;
            if (intent.called || Intent == Intention.Follow || SeekingCab || requestedActivity != null) return true;
            if (activityName != "Sit" && intent.recall > 0) return true;
            if (!OnGround) return false;
            if (intent.recall > 0 || BoardTarget) return Separation > (BoardTarget ? BoardApproach + 1 : ResumeDistance);
            return false;
        }

        static List<CatAction> ActivityRecipe(OwnedCatLibrary library, string name)
        {
            var list = new List<CatAction>();
            void Native(string clip, float start = 0, float seconds = -1, float speed = 0, bool loop = false, bool fixedPose = false, bool hold = false)
            {
                if (!library.Clips.ContainsKey(clip)) throw new InvalidOperationException("Activity clip missing: " + clip);
                list.Add(new CatAction { clip = clip, start = start, seconds = seconds < 0 ? library.Clips[clip].length - start : seconds, speed = speed, loop = loop, fixedPose = fixedPose, hold = hold, rate = hold || loop ? 1 : CatMotionGraph.Rate(clip) });
            }
            void Retained(string clip)
            {
                if (library.Retained == null || !library.Retained.Motions.TryGetValue(clip, out var m)) throw new InvalidOperationException("Activity contract missing: " + clip);
                list.Add(new CatAction { clip = m.clip, seconds = m.seconds, motion = m, rate = CatMotionGraph.Rate(m.clip) });
            }
            void BrakeRun()
            {
                Retained("RunToTrot"); Native("NativeTrot", .3f, .8666667f, 1.17728698f, true);
                Retained("TrotToWalk"); Retained("WalkStopFromPhase050");
            }
            void Gait(string choice)
            {
                bool half = choice == "WalkStartToPhase050";
                Retained(half ? "WalkStartToPhase050" : "WalkStart");
                if (choice == "ShortWalk" || half) { Native("CatSimple_Walk_F_RM", half ? .5f : 0, 1, .47f, true); Retained(half ? "WalkStopFromPhase050" : "WalkStop"); return; }
                Native("CatSimple_Walk_F_RM", 0, 1.3f, .47f, true); Retained("WalkToTrot");
                Native("NativeTrot", .6f, choice == "TrotToRun" ? .3166667f : 1.2333334f, 1.17728698f, true);
                if (choice == "TrotToRun") { Retained("TrotToRun"); Native("CatSimple_Run_F_RM", .43333334f, .8666667f, 2.45f, true); BrakeRun(); }
                else { Retained("TrotToWalk"); Retained("WalkStopFromPhase050"); }
            }
            void Pounce(bool running, string exit = null)
            {
                if (running) Native("CatSimple_Run_F_RM", .3f, .3f, 2.45f, true); // Ends at the pinned .60s entry phase.
                var path = running ? library.RunPounce : library.Pounce;
                var landing = library.Retained.Motions[exit ?? "PounceLandingToStand"];
                float cue = running && landing.name == "PounceLandingToStand" ? landing.runPounceSeconds : landing.entrySeconds;
                list.Add(new CatAction { clip = running ? "RunPounce" : "Pounce", path = path, seconds = cue, airborne = true });
                Retained(landing.name);
                if (exit != null)
                {
                    bool runExit = landing.outgoing == "CatSimple_Run_F_RM";
                    float phase = landing.exitPhase, length = library.Clips[landing.outgoing].length;
                    float lead = 1 + Mathf.Repeat((runExit ? .3f : 0) - phase, length);
                    Native(landing.outgoing, phase, lead, landing.exitSpeed, true);
                    if (runExit) BrakeRun(); else Retained("WalkStop");
                }
            }
            switch (name)
            {
                case "ShortWalk": case "NativeTrot": case "WalkStartToPhase050": case "TrotToRun": Gait(name); break;
                case "RunToTrot": Native("CatSimple_Run_F_RM", 0, 1.3f, 2.45f, true); BrakeRun(); break;
                case "Play sequence":
                    list.Add(new CatAction { clip = "StalkApproach", path = library.Stalk, seconds = library.Stalk.seconds });
                    Native("Wiggle"); Pounce(false); break;
                case "RunPounce": Pounce(true); break;
                case "Pounce walk exit": Pounce(false, "PounceLandingToWalk"); break;
                case "Pounce run exit": Pounce(false, "PounceLandingToRun"); break;
                case "RunPounce walk exit": Pounce(true, "RunPounceLandingToWalk"); break;
                case "RunPounce run exit": Pounce(true, "RunPounceLandingToRun"); break;
                case "Groom":
                    Retained("GroomStart"); Native("GroomLegLick", 1.75f, 3); Retained("GroomPause"); Retained("GroomResume"); Native("GroomLegLick", 1.75f, 3); Retained("GroomPause"); Retained("GroomFinish"); break;
                case "SeatedWash": Native("StandToSit"); Retained("SeatedWash"); Native("SitToStand"); break;
                case "RubLeft": case "RubRight":
                    foreach (string stage in new[] { "_Approach", "_Pass", "_Release" }) Retained("Affection" + name + stage); break;
                case "FineStepForward": case "FineStepBackward": case "FineStepLeft": case "FineStepRight":
                case "ShortBackstep": case "CautiousStepProbe": case "StepTurn45Left": case "StepTurn45Right": case "StepTurn90Left": case "StepTurn90Right": Retained(name); break;
                case "Attention": case "SlowBlink":
                    Native("Gate_Loaf", 0, 5, fixedPose: true); list[list.Count - 1].attentive = true; break;
                case "TailRaiseLower":
                    Native("Gate_Loaf", 0, library.Clips["TailRaiseLower"].length, fixedPose: true); list[list.Count - 1].attentive = true; break;
                case "StalkLoop": case "CatSimple_Lick": case "CatSimple_Scratching": Native(name); break;
                default: throw new InvalidOperationException("Unknown activity " + name);
            }
            return list;
        }
        internal IEnumerable<bool> ReserveActivity(string name, List<CatAction> custom = null)
        {
            var sequence = custom ?? ActivityRecipe(library, name);
            groundProbeY = groundProbeFloor = transform.position.y; groundFlatOffset = 0;
            var frame = support.frame; var car = support.car;
            var cursor = frame.InverseTransformPoint(transform.position); var facing = Quaternion.Inverse(frame.rotation) * transform.rotation;
            var player = PlayerManager.PlayerTransform;
            Vector3 registeredPlayer = Vector3.zero;
            if (name.StartsWith("Rub"))
            {
                if (!player || Vector3.Distance(player.position, transform.position) > 3.5f) yield break;
                registeredPlayer = frame.InverseTransformPoint(player.position);
                if (!rubAligned) yield break;
                rubAligned = false;
            }
            if (car)
            {
                var map = CurrentMap;
                var startCell = map?.Nearest(frame.InverseTransformPoint(transform.position), .3f, .15f);
                if (startCell == null) yield break;
                activityPatch = startCell.patch;
            }
            foreach (var s in sequence)
            {
                s.root = cursor; s.facing = facing;
                float previous = 0; int count = Mathf.Max(1, Mathf.CeilToInt(s.seconds * (car ? 60 : 15)));
                for (int i = 1; i <= count; i++)
                {
                    yield return false;
                    float t = s.seconds * i / count;
                    if (!ActivityStep(s, frame, car, previous, t)) { Journal("ACTIVITY refused: " + name + " at " + s.clip); yield break; }
                    previous = t;
                }
                cursor += facing * s.Offset(s.seconds); facing *= Quaternion.Euler(0, s.Yaw(s.seconds), 0);
            }
            groundFlatOffset = 0;
            activityRub = name.StartsWith("Rub"); rubPlayerLocal = registeredPlayer;
            if (activityRub && (!player || Vector3.Distance(frame.TransformPoint(registeredPlayer), player.position) > .3f)) { activityRub = false; yield break; }
            actions.Start(name, sequence, frame, car, false);
            Journal("ACTIVITY " + name); Diagnostic?.Invoke("Cat " + Record.Id + " automatic activity " + name);
        }
        bool ActivityStep(CatAction s, Transform frame, TrainCar car, float a, float b)
        {
            if (!frame) return false;
            return car ? VehicleActivityStep(s, frame, a, b) : GroundActivityStep(s, frame, a, b);
        }
        void TickActivity(float dt)
        {
            if (!activityFrame) { RequireRestore("Activity support unloaded"); return; }
            // A call cuts straight across movement and play. Lying-down recipes
            // take their authored exit, which the hold skip below hurries along.
            if (GroundUrgent && !activity.airborne && !PostureRecipes.Contains(activityName)) { EndGroundActivity("called away"); return; }
            if (activityRub && (!PlayerManager.PlayerTransform || Vector3.Distance(activityFrame.TransformPoint(rubPlayerLocal), PlayerManager.PlayerTransform.position) > .3f))
            {
                EndGroundActivity("player moved"); return;
            }
            if (actions.IsRest)
            {
                settledFor += dt;
                if (!actions.Stopping && RestInterrupted()) actions.RequestStop(intent.called || Intent == Intention.Follow || SeekingCab);
            }
            else if ((intent.recall > 0 || SeekingCab || Intent == Intention.Follow) && activity.hold) actions.RequestStop(true);
            // Barely begun sitting: straighten back up rather than finish going down.
            if (actions.Stopping && activity.clip == "StandToSit" && !activity.reverse && actions.Time < activity.seconds * .6f) actions.ReverseCurrent(CatPose.Stand);
            float next = actions.Stopping && activity.hold ? activity.seconds : Mathf.Min(activity.seconds, actions.Time + dt * Mathf.Min(CatMotionGraph.MaxRate, actions.Rate * activity.rate));
            // A hold that is being left shows its current frame; its length can be open-ended.
            float shown = activity.hold ? Mathf.Min(next, actions.Time + dt) : next;
            if (!activityCar) groundProbeY = transform.position.y;
            // Colliders lag a moving car's transform, so a live check there gives false failures.
            // The recipe was fully checked before it started and it moves with the car.
            bool movingCar = activityCar && (Mathf.Abs(activityCar.GetForwardSpeed()) > .05f || CabHeld);
            // A rest stays where it is, so it has nothing to re-check as it plays.
            if (!actions.IsRest && !movingCar && !ActivityStep(activity, activityFrame, activityCar, actions.Time, next))
            {
                EndGroundActivity("surface changed"); return;
            }
            actions.Time = next;
            {
                var position = activityFrame.TransformPoint(activity.root + activity.facing * activity.Offset(next));
                // Ground activities follow real terrain height rather than a flat plane.
                if (!activityCar) position.y = activity.airborne ? position.y + groundFlatOffset : groundProbeFloor;
                transform.SetPositionAndRotation(position, activityFrame.rotation * activity.facing * Quaternion.Euler(0, activity.Yaw(next), 0));
            }
            var sampledClip = library.Clips[activity.clip];
            float sampledTime = activity.Sample(shown, sampledClip.length);
            bool loafing = activity.hold && (activity.clip == "Gate_Loaf" || activity.clip == "LoafDrowsyLoop" || activity.clip == "LoafLookBlink");
            if (activity.attentive)
            {
                Attention(dt, 1, activityName == "SlowBlink", true);
                if (activityName == "TailRaiseLower") posePlayer.Overlays?.SetTailSequence(actions.Time / activity.seconds, attentionWeight);
                Sample(activity.clip, sampledTime, dt);
            }
            else if (loafing) { Attention(dt, .6f, false, false, true); Sample(activity.clip, sampledTime, dt); }
            else if (activity.hold && activity.clip == "CatSimple_Sit_loop_1") { Attention(dt, 1f); Sample(activity.clip, sampledTime, dt); }
            else if (OwnedCatTailPilot.BodyPosture(sampledClip, sampledTime, out _))
            {
                // Walks, trots and runs keep the everyday tail going.
                ClearExpression();
                EverydayTail(sampledClip, sampledTime, dt, false);
                posePlayer.Sample(sampledClip, sampledTime, dt, .12f);
            }
            else
            {
                ClearExpression(); posePlayer.TailPilot?.Release();
                // Sped-up pose transitions get a longer crossfade so they don't snap in and out.
                posePlayer.Sample(sampledClip, sampledTime, dt, activity.rate > 1 ? CatMotionGraph.TransitionBlend : .12f);
            }
            if (activityName != "Wait at door") SetStatus(activityName + ": " + activity.clip);
            if (next < activity.seconds) return;
            var finishedCar = activityCar; bool wasRest = actions.IsRest;
            // A rest transition that travels (the sit settles back over the hind feet) carries the rest's place with it.
            if (wasRest && activity.motion != null) restRoot = activity.root + activity.facing * activity.Offset(activity.seconds);
            if (actions.Next()) return;
            groundFlatOffset = 0;
            if (finishedCar) { support = AnchorOnVehicle(transform.position, finishedCar); transform.SetParent(support.frame, true); RememberSafe(); alignPending = legs.Count == 0; }
            else SetGroundPlanted();
            Capture();
            wait = GroundUrgent || groundGoalActive ? 0 : wasRest ? .2f : CabResident ? CatCabTemperament.Pause(CatCabTemperament.Value) : GroundRestLength();
        }
        void CancelActivity() { actions.Reset(); activityRub = false; requestedActivity = null; }

        // Turns on the spot use the approved TurnAround (a 180-degree turn about the hips, head
        // leading, made for narrow boards). A smaller turn plays it only until the heading is
        // reached, then settles to standing; the StepTurns stay for fine repositioning at rest.
        // Not when hurrying: a call, following, seeking the cab or catching up turns at once.
        internal const float PlantedTurnMin = 30f;
        float plantedRetryAt;
        bool alignPending;
        bool CalmForTurn => !intent.called && Intent != Intention.Follow && !SeekingCab && !catchingUp;

        // Clip time at which TurnAround's root has turned the given number of degrees.
        internal static float TurnAroundSeconds(CatRootPath path, float degrees)
        {
            if (degrees >= 175f) return path.seconds;
            for (int i = 1; i < path.samples.Length; i++)
            {
                float a = Mathf.Abs(path.samples[i - 1].yaw), b = Mathf.Abs(path.samples[i].yaw);
                if (b >= degrees) return Mathf.Lerp(path.samples[i - 1].t, path.samples[i].t, Mathf.InverseLerp(a, b, degrees)) * path.seconds;
            }
            return path.seconds;
        }

        // Positive degrees turn right. True when the turn has started; any small remainder is
        // finished by the usual pivot afterwards.
        internal bool PlantedTurn(float degrees, string why)
        {
            float size = Mathf.Abs(degrees);
            if (size < PlantedTurnMin) return SmallTurn(degrees, why);
            if (active != null || activity != null || !CalmForTurn || clock < plantedRetryAt) return false;
            bool right = degrees > 0;
            string name = right ? "TurnAroundRight" : "TurnAroundLeft";
            var path = right ? library.TurnRight : library.TurnLeft;
            if (path == null || !library.Clips.ContainsKey(name)) return false;
            // 1.0.3: a turn that stops short now stops on a 15-degree mark, where a settle clip steps the paws
            // home from TurnAround's pose at that moment. The old cross-fade to standing dragged the fore paws.
            float turned = Mathf.Min(size, 180f); string settle = null;
            if (turned < 172.5f)
            {
                int mark = Mathf.FloorToInt(turned / 15f) * 15;
                string candidate = name + "_Settle" + mark.ToString("D3");
                if (mark >= 30 && library.Clips.ContainsKey(candidate)) { settle = candidate; turned = mark; }
            }
            // 1.0.7: mid-turn the trunk runs ahead of the owner, so stopping when the owner reached the heading left the
            // cat visibly past it. The settle now carries the owner's last degrees; TurnAround stops that much sooner.
            CatRetainedMotions.Motion finish = null;
            if (settle != null && library.Retained != null) library.Retained.Motions.TryGetValue(settle, out finish);
            float owed = finish != null ? Mathf.Abs(finish.At(finish.seconds).yaw) : 0;
            float seconds = TurnAroundSeconds(path, turned - owed);
            var turn = new List<CatAction> { new CatAction { clip = name, path = path, pathYaw = true, seconds = seconds } };
            if (settle != null) turn.Add(finish != null ? new CatAction { clip = settle, seconds = finish.seconds, motion = finish } : new CatAction { clip = settle, seconds = library.Clips[settle].length });
            using (var reserve = ReserveActivity(name, turn).GetEnumerator())
                for (int guard = 0; guard < 5000 && reserve.MoveNext(); guard++) { }
            bool started = activity != null && activityName == name;
            if (!started) plantedRetryAt = clock + 3f;
            Journal("TURN " + (started ? name + " to " + turned.ToString("F0") + " deg (" + seconds.ToString("F2") + " s)" : "pivot (" + name + " has no room)") + " " + why);
            return started;
        }

        // 1.0.5: a standing cat that is 15 to 30 degrees off its way used to be spun on the walk cycle
        // for a few frames, which threw its paws out and back. It now takes one small shuffle round:
        // the nearest of the 15, 20, 25 and 30 degree step turns, played to the exact angle.
        // Like the planted turns, not when hurrying: a hurrying cat turns into its first steps.
        internal const float SmallTurnMin = 15f;
        static readonly int[] SmallTurns = { 15, 20, 25, 30 };
        float smallTurnRetryAt;
        internal bool SmallTurn(float degrees, string why)
        {
            float size = Mathf.Abs(degrees);
            if (size < SmallTurnMin || size >= PlantedTurnMin + 2.5f || active != null || activity != null || !CalmForTurn || clock < smallTurnRetryAt || library.Retained == null) return false;
            int nearest = SmallTurns.OrderBy(a => Mathf.Abs(a - size)).First();
            string name = "StepTurn" + nearest + (degrees > 0 ? "Right" : "Left");
            if (!library.Clips.ContainsKey(name) || !library.Retained.Motions.TryGetValue(name, out var motion)) return false;
            var turn = new List<CatAction> { new CatAction { clip = name, seconds = motion.seconds, motion = motion, yawScale = size / nearest } };
            using (var reserve = ReserveActivity(name, turn).GetEnumerator())
                for (int guard = 0; guard < 5000 && reserve.MoveNext(); guard++) { }
            bool started = activity != null && activityName == name;
            if (!started) smallTurnRetryAt = clock + 3f;
            Journal("TURN " + (started ? name + " to " + size.ToString("F0") + " deg" : "pivot (" + name + " has no room)") + " " + why);
            return started;
        }

        // 1.0.2: the approved fine-alignment steps (4 cm forward or back, 6 cm sideways) for the
        // last few centimetres into place. Direction is in the cat's own frame.
        internal const float FineStepReach = .12f;
        internal bool FineStep(Vector3 catLocal, string why)
        {
            if (active != null || activity != null || !CalmForTurn || library.Retained == null) return false;
            string name = Mathf.Abs(catLocal.z) >= Mathf.Abs(catLocal.x) ? (catLocal.z >= 0 ? "FineStepForward" : "FineStepBackward") : (catLocal.x >= 0 ? "FineStepRight" : "FineStepLeft");
            if (!library.Retained.Motions.ContainsKey(name)) return false;
            using (var reserve = ReserveActivity(name).GetEnumerator())
                for (int guard = 0; guard < 5000 && reserve.MoveNext(); guard++) { }
            bool started = activity != null && activityName == name;
            Journal("FINE " + (started ? name : name + " has no room") + " " + why + " (" + (catLocal.magnitude * 100).ToString("F0") + " cm)");
            return started;
        }

        // For the lab: settle now, as after arriving.
        internal bool FaceAlongBoardNow() => AlignAlongBoard(CurrentMap);

        // On a narrow board the cat settles facing along it, never across it into the body or over the edge.
        bool AlignAlongBoard(CatSurfaceMap map)
        {
            alignPending = false;
            if (map == null || !support.car) return false;
            var cell = map.Nearest(support.frame.InverseTransformPoint(transform.position), .3f, .15f);
            if (cell == null || !cell.patch.Narrow) return false;
            float current = transform.localEulerAngles.y;
            float a = Mathf.DeltaAngle(current, cell.patch.alongYaw), b = Mathf.DeltaAngle(current, cell.patch.alongYaw + 180);
            float turn = Mathf.Abs(a) <= Mathf.Abs(b) ? a : b;
            if (Mathf.Abs(turn) < 20f) return false;
            Journal("BOARD facing across a " + cell.patch.width.ToString("F2") + " m board; turning " + turn.ToString("F0") + " deg to face along it");
            if (PlantedTurn(turn, "along the board")) return true;
            legs.Enqueue(new Leg { type = LegType.Walk, car = support.car, map = map, patch = cell.patch, path = new List<Vector3>(), faceYaw = current + turn, facePlanted = true });
            return true;
        }
    }
}
