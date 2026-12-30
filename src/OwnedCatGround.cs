using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;
using Random = UnityEngine.Random;

namespace DVCat
{
    // Step 0: ground roaming and recall as their own owner, ported from the
    // pre-0.6 outdoor code. It uses cheap capsule checks that tolerate real
    // ballast and never builds the vehicle graph. Vehicle work only starts
    // once the cat is close enough to a stationary car the player has boarded.
    public sealed partial class OwnedCatBody
    {
        const float GroundRadius = .22f, GroundHeight = .48f, GroundNormal = .82f, GroundStep = .18f;
        // Steepest ground a cat walks on: 45 degrees. The real crossing edges measure about 34.
        const float SlopeNormal = .70f;
        const float StopDistance = 2.5f, ResumeDistance = 3.5f, ArrivalTolerance = .1f, BoardApproach = 3.5f, BoardHandoff = 10f;
        const float GaitBlend = .08f, NativeWalkSpeed = .47f, NativeRunSpeed = 2.45f, TrainLeavingSeconds = 1.5f;
        static int GroundMask => OwnedCatPhysics.Clearance;
        static readonly float[] GroundHeadings = { 0f, 30f, -30f, 60f, -60f };
        static readonly Vector3[] GroundFootprint = { Vector3.right * GroundRadius, Vector3.left * GroundRadius, Vector3.forward * GroundRadius, Vector3.back * GroundRadius };
        static readonly HashSet<string> PostureRecipes = new HashSet<string> { "Sit", "Wait at door", "Loaf", "Loaf drowsy", "LoafLookBlink", "SideLie", "Sleep", "CurlHeadLift", "Groom", "SeatedWash" };

        sealed class GroundRub { internal string name; internal Vector3 target, heading, player; internal float elapsed; }

        bool catchingUp, following, groundGoalActive, rubAligned;
        float groundGaitTime, groundBlocked, settledFor, groundCapture, groundProbeY, groundProbeFloor, groundFlatOffset;
        float trainLeaving, boardRetry, footingRetry;
        TrainCar stalledFor;
        readonly CatStallClock boardStall = new CatStallClock(), callStall = new CatStallClock();
        const float BlockedCrawl = .1f; // metres a second
        const string MeasuringStatus = "Measuring this vehicle";
        Vector3 groundGoal;
        float headingBias, headingBiasUntil;
        GroundRub groundRub;

        bool OnGround => support != null && !support.car;
        TrainCar BoardTarget => intent.callCab ? intent.callCab : PlayerManager.Car;
        bool GroundUrgent => intent.called || Intent == Intention.Follow || Intent == Intention.CabCall;
        bool CabHeld => Intent == Intention.StayCab && intent.settledCab && support.car == intent.settledCab && !intent.settledCab.loadedInterior;
        // Colliders on a moving car lag its transform, so raycasts there can give false failures.
        bool MovingSupport => support.car && Mathf.Abs(support.car.GetForwardSpeed()) > .05f;

        void Journal(string line)
        {
            var p = transform.position - WorldMover.currentMove;
            CatJournal.Write("(" + p.x.ToString("F1") + "," + p.y.ToString("F1") + "," + p.z.ToString("F1") + ") " + Intent + " | " + line);
        }

        // A refused fallback is tried again every second or so. Each reason is written once a minute at most.
        readonly Dictionary<string, float> refusalWritten = new Dictionary<string, float>();
        void JournalRefusal(string line)
        {
            if (refusalWritten.TryGetValue(line, out float at) && clock - at < 60f) return;
            refusalWritten[line] = clock; Journal(line);
        }

        internal static bool Ground(Vector3 candidate, out Vector3 support, GameObject ignore = null)
        {
            support = candidate;
            if (!GroundSupport(candidate, out var hit, out _, ignore)) return false;
            support = hit.point;
            if (candidate.y - support.y > .02f && candidate.y - support.y <= GroundStep + .001f && GroundClear(candidate, ignore, out _))
            {
                // Front or rear feet may be on a tread with the centre above its edge.
                foreach (var offset in GroundFootprint)
                    if (GroundSupport(candidate + offset, out var tread, out _, ignore) && Mathf.Abs(tread.point.y - candidate.y) < .025f)
                    { support = candidate; return true; }
            }
            return GroundClear(support, ignore, out _);
        }
        static bool GroundSupport(Vector3 candidate, out RaycastHit hit, out string reason, GameObject ignore = null)
        {
            hit = default(RaycastHit); reason = "ground cell unloaded";
            if (!Loaded(candidate)) return false;
            NearestGround(candidate + Vector3.up * .5f, 1.2f, ignore, out hit);
            if (!hit.collider) { reason = "floor missing"; return false; }
            if (hit.normal.y < SlopeNormal)
            {
                // A rail flange or the lip of a crossing: level ground right beside it still carries a cat.
                if (TrainCar.Resolve(hit.collider.gameObject) || !LevelBeside(candidate, hit.point.y, ignore, out float level)) { reason = "slope: " + hit.collider.name; return false; }
                hit.point = new Vector3(candidate.x, level, candidate.z); hit.normal = Vector3.up;
                reason = null; return true;
            }
            if (TrainCar.Resolve(hit.collider.gameObject)) { reason = "train surface"; return false; }
            reason = null; return true;
        }
        static readonly RaycastHit[] groundRays = new RaycastHit[24];
        static readonly Collider[] groundTouching = new Collider[24];
        static void NearestGround(Vector3 origin, float distance, GameObject ignore, out RaycastHit nearest)
        {
            nearest = default(RaycastHit);
            int count = Physics.RaycastNonAlloc(origin, Vector3.down, groundRays, distance, OwnedCatPhysics.GroundSupport, QueryTriggerInteraction.Ignore);
            float best = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                if (groundRays[i].distance >= best || ignore && groundRays[i].collider.transform.IsChildOf(ignore.transform)) continue;
                best = groundRays[i].distance; nearest = groundRays[i];
            }
        }
        static bool LevelBeside(Vector3 candidate, float height, GameObject ignore, out float level)
        {
            level = height; int found = 0; float best = float.NegativeInfinity;
            foreach (var offset in GroundFootprint)
            {
                NearestGround(candidate + offset * .5f + Vector3.up * .5f, 1.2f, ignore, out var hit);
                if (!hit.collider || hit.normal.y < SlopeNormal || TrainCar.Resolve(hit.collider.gameObject) || Mathf.Abs(hit.point.y - height) > GroundStep) continue;
                found++; best = Mathf.Max(best, hit.point.y);
            }
            if (found < 2) return false;
            level = best; return true;
        }
        // Above step height, with a body-width capsule: rails, lips and crossing edges are stepped over.
        const float StepOverRadius = .12f;
        static void StepOverCapsule(Vector3 foot, out Vector3 low, out Vector3 high) { low = foot + Vector3.up * (GroundStep + .08f); high = foot + Vector3.up * (GroundStep + .18f); }
        static void GroundCapsule(Vector3 foot, out Vector3 low, out Vector3 high)
        {
            float bottom = GroundRadius / GroundNormal + .04f;
            low = foot + Vector3.up * bottom;
            high = foot + Vector3.up * Mathf.Max(bottom, GroundHeight - GroundRadius);
        }
        static bool GroundClear(Vector3 foot, GameObject ignore, out string reason)
        {
            GroundCapsule(foot, out var low, out var high);
            Collider low_contact = null;
            int touching = Physics.OverlapCapsuleNonAlloc(low, high, GroundRadius, groundTouching, GroundMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < touching; i++)
            {
                var collider = groundTouching[i];
                if (ignore && collider.transform.IsChildOf(ignore.transform)) continue;
                if (TrainCar.Resolve(collider.gameObject)) { reason = "clearance: " + collider.name; lastClearanceCar = TrainCar.Resolve(collider.gameObject); return false; }
                low_contact = collider;
            }
            if (low_contact)
            {
                StepOverCapsule(foot, out low, out high);
                touching = Physics.OverlapCapsuleNonAlloc(low, high, StepOverRadius, groundTouching, GroundMask, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < touching; i++)
                    if (!ignore || !groundTouching[i].transform.IsChildOf(ignore.transform))
                    { reason = "clearance: " + groundTouching[i].name; return false; }
            }
            reason = null; return true;
        }
        static bool GroundSweep(Vector3 from, Vector3 to, out string reason)
        {
            reason = null;
            var delta = to - from;
            if (delta.sqrMagnitude < .0000001f) return true;
            GroundCapsule(from, out var low, out var high);
            if (Physics.CapsuleCast(low, high, GroundRadius, delta.normalized, out var hit, delta.magnitude, GroundMask, QueryTriggerInteraction.Ignore))
            {
                if (TrainCar.Resolve(hit.collider.gameObject)) { reason = "route: " + hit.collider.name; return false; }
                StepOverCapsule(from, out low, out high);
                if (Physics.CapsuleCast(low, high, StepOverRadius, delta.normalized, out hit, delta.magnitude, GroundMask, QueryTriggerInteraction.Ignore))
                { reason = "route: " + hit.collider.name; return false; }
            }
            return true;
        }
        static bool GroundSegment(Vector3 from, Vector3 candidate, out Vector3 destination, out string reason)
        {
            destination = from;
            if (!GroundSupport(candidate, out var hit, out reason)) return false;
            var landing = hit.point;
            var forward = candidate - from; forward.y = 0f;
            if (forward.sqrMagnitude > .000001f)
            {
                for (int side = -1; side <= 1; side += 2)
                {
                    if (!GroundSupport(candidate + forward.normalized * (GroundRadius * side), out var toe, out reason)) continue;
                    var offset = toe.point - hit.point;
                    float expectedRise = -(hit.normal.x * offset.x + hit.normal.z * offset.z) / hit.normal.y;
                    // A discrete tread under either end supports a small step; a slope keeps its centre height.
                    // Past a platform edge the floor is further down than that, and the hind paws alone do not hold the cat up.
                    if (toe.point.y - hit.point.y - expectedRise > .04f && toe.point.y - hit.point.y <= GroundStep && toe.point.y - from.y <= GroundStep && toe.point.y > landing.y) landing.y = toe.point.y;
                }
            }
            if (Mathf.Abs(landing.y - from.y) > GroundStep) { reason = "step too high"; return false; }
            if (!GroundClear(landing, null, out reason)) return false;
            if (!GroundSweep(from, landing, out reason))
            {
                var lift = Vector3.up * GroundStep;
                if (!GroundSweep(from, from + lift, out reason) || !GroundSweep(from + lift, landing + lift, out reason) || !GroundSweep(landing + lift, landing, out reason)) return false;
            }
            destination = landing; reason = null; return true;
        }
        internal static bool TryRecoveryNearPlayer(out Vector3 support)
        {
            support = Vector3.zero;
            var player = PlayerManager.PlayerTransform;
            if (!player || PlayerManager.Car || !OwnedCatRuntime.SimulationAllowed()) return false;
            for (int i = 0; i < 8; i++)
            {
                float a = i * Mathf.PI / 4f;
                if (Ground(player.position + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * 3f, out support)) return true;
            }
            return false;
        }
        bool GroundPoseClear(string clip)
        {
            if (!library.Clips.ContainsKey(clip) || !Ground(transform.position, out var floor, world.Ignore) || Vector3.Distance(floor, transform.position) > .2f) return false;
            foreach (var offset in GroundFootprint)
                if (!GroundSupport(floor + offset, out var edge, out _, world.Ignore) || Mathf.Abs(edge.point.y - floor.y) > .12f) return false;
            return true;
        }
        // Is there room here for this pose? Ground and vehicle maps answer with the same numbers.
        bool RoomFor(CatPose pose)
        {
            if (!support.car)
            {
                if (!GroundPoseClear("CatSimple_Idle_1")) return false;
                if (!CatMotionGraph.WholeBody(pose)) return true;
                foreach (var offset in GroundFootprint)
                    if (!GroundSupport(transform.position + offset * 1.5f, out var edge, out _, world.Ignore) || Mathf.Abs(edge.point.y - transform.position.y) > .12f) return false;
                return true;
            }
            var map = CurrentMap; if (map == null) return true;
            var cell = map.Nearest(support.frame.InverseTransformPoint(transform.position), .3f, .15f);
            return cell != null && cell.edge >= CatMotionGraph.RoomCells(pose);
        }
        void SyncGroundSupport() { support.local = support.frame.InverseTransformPoint(transform.position); }
        void SetGroundPlanted()
        {
            support = world.Anchor(transform.position, null);
            transform.SetParent(support.frame, true); RememberSafe(); loco.Halt();
        }
        void ClearGroundTravel() { groundGoalActive = false; groundRub = null; GoalAfterGait = null; rubAligned = false; }
        void GroundCaptureThrottled(float dt) { groundCapture -= dt; if (groundCapture <= 0) { groundCapture = 1; Capture(); } }

        bool GroundBoardingNow()
        {
            var car = BoardTarget;
            if (!car || Mathf.Abs(car.GetForwardSpeed()) > .05f) return false;
            return Separation <= BoardHandoff || groundBlocked > 1.5f;
        }

        // Interim until the link system: the cab teleport the mod always had.
        bool TickBoardFallback(float dt)
        {
            var car = BoardTarget;
            if (!car || !car.cabTeleportDestination) { trainLeaving = 0; boardStall.Reset(); return false; }
            trainLeaving = Mathf.Abs(car.GetForwardSpeed()) > 10f / 3.6f ? trainLeaving + dt : 0;
            // Counts a planned route that is getting nowhere, as well as having no route at all.
            if (GroundBoardingNow()) boardStall.Tick(dt, transform.parent, transform.localPosition, Status == MeasuringStatus);
            // Pacing off along a platform and back is not a fresh start, or it could go on for ever.
            else if (car != stalledFor || Mathf.Abs(car.GetForwardSpeed()) > .05f) boardStall.Reset();
            stalledFor = car;
            if (trainLeaving < TrainLeavingSeconds && !boardStall.Expired) return false;
            boardRetry -= dt; if (boardRetry > 0) return false;
            boardRetry = 1;
            string why = trainLeaving >= TrainLeavingSeconds ? "train moving" : "no progress boarding in " + CatStallClock.Limit + " s";
            CancelActivity(); ClearGroundTravel();
            if (TryCabFallback(car)) { Journal("FALLBACK teleported into cab: " + why); trainLeaving = 0; boardStall.Reset(); return true; }
            if (trainLeaving > 6f && car.loadedInterior)
            {
                CancelPlan(); CancelActivity(); Plant(world.Anchor(car.cabTeleportDestination.transform.position, car), Heading);
                intent.EnterCab(car); trainLeaving = 0; boardStall.Reset();
                Journal("FALLBACK placed at cab anchor: " + why); return true;
            }
            JournalRefusal("FALLBACK into cab refused: " + why);
            return false;
        }

        // A call from outside must never leave the cat stuck on a vehicle.
        bool TickCallRecovery(float dt)
        {
            if (!support.car || !intent.called || Intent != Intention.Follow) { callStall.Reset(); return false; }
            callStall.Tick(dt, transform.parent, transform.localPosition, Status == MeasuringStatus);
            if (!callStall.Expired || active != null || !TryRecoveryNearPlayer(out var ground)) return false;
            CancelPlan(); CancelActivity();
            transform.SetParent(WorldMover.OriginShiftParent, true); transform.position = ground;
            SetGroundPlanted(); Capture(); callStall.Reset();
            Journal("FALLBACK returned to player: no progress off the vehicle in " + CatStallClock.Limit + " s");
            return true;
        }

        void TickCabHold(float dt)
        {
            if (active != null) { var motion = (CatNavigationWorld.Motion)active.contract; active = null; Plant(motion.b, motion.hb); }
            CancelActivity(); CancelPlan();
            if (!Visual.activeSelf) Visual.SetActive(true);
            Attention(dt, 1f);
            Sample("CatSimple_Sit_loop_1", clock, dt);
            SetStatus("Waiting in cab; cab interior is unloaded");
        }

        // How far the floor under the cat's centre may be from where it stands, and how far past an edge its centre may be.
        // Kilometres from the world's origin, positions round to about a millimetre, so a cat stopped right at a platform
        // edge can end up a hair over it. Nothing steps further out than that: each step needs floor under its centre.
        const float FootingReach = .2f, BrinkSlack = .02f;
        bool Footed(Vector3 at, out string why)
        {
            if (GroundSupport(at, out var floor, out why, world.Ignore) && Vector3.Distance(floor.point, at) <= FootingReach) return true;
            if (why != null && why != "floor missing") return false;
            foreach (var offset in GroundFootprint)
                if (GroundSupport(at + offset * (BrinkSlack / GroundRadius), out floor, out _, world.Ignore) && Vector3.Distance(floor.point, at) <= BrinkSlack * 2) { why = null; return true; }
            return false;
        }

        // Where a cat saved or found at this point can stand: there, or just beside it if it had stopped right at an edge.
        static bool StandingSpot(Vector3 at, out Vector3 spot, GameObject ignore)
        {
            if (Ground(at, out spot, ignore) && Vector3.Distance(at, spot) <= .4f) return true;
            foreach (var offset in GroundFootprint)
                if (Ground(at + offset * (BrinkSlack / GroundRadius), out spot, ignore) && Vector3.Distance(at, spot) <= BrinkSlack * 2) return true;
            return false;
        }

        void TickGround(float dt)
        {
            if (!Footed(transform.position, out var unsupported))
            {
                TickLostFooting(dt, unsupported);
                return;
            }
            if (!Visual.activeSelf) { Visual.SetActive(true); Journal("GROUND support found"); }
            if (task != null)
            {
                var budget = Stopwatch.StartNew(); int steps = 0;
                while (task != null && steps++ < 128 && budget.Elapsed.TotalMilliseconds < 2.0)
                    if (!task.MoveNext()) { task.Dispose(); task = null; }
                if (activity == null) Sample("CatSimple_Idle_1", clock, dt);
                return;
            }
            if (requestedActivity != null)
            {
                string name = requestedActivity; requestedActivity = null;
                if (name.StartsWith("Rub")) BeginGroundRub(name); else StartGroundActivity(name);
                return;
            }
            var player = PlayerManager.PlayerTransform;
            if (!player) { GroundRest("Waiting for player", dt); return; }
            float separation = Separation;
            bool closeFollow = intent.recall > 0 || BoardTarget;
            float stopAt = closeFollow ? (BoardTarget ? BoardApproach : StopDistance) : ExploreRadius - ArrivalTolerance;
            if (closeFollow)
            {
                if (following && separation <= stopAt + ArrivalTolerance) following = false;
                else if (!following && separation > (BoardTarget ? BoardApproach + 1 : ResumeDistance)) following = true;
            }
            else following = Intent == Intention.Follow;
            if (TickGroundBoarding(dt)) return;
            // A cat already moving brakes to a stop rather than freezing mid-stride.
            if (following || !loco.Still && !groundGoalActive && groundRub == null) { ClearGroundTravel(); TickGroundFollow(dt, player.position, separation, stopAt); return; }
            groundBlocked = 0;
            if (closeFollow) { ClearGroundTravel(); GroundRest("Sitting nearby", dt); return; }
            TickGroundRoam(dt, player, separation);
        }

        // Steep footing keeps the cat in view and moves it to level ground. Only a floor that
        // really is missing hides it, and it always has a way back, even with the player aboard.
        void TickLostFooting(float dt, string why)
        {
            bool steep = why != null && (why.StartsWith("slope") || why.StartsWith("train"));
            why = why ?? "floor moved";
            if (steep)
            {
                if (!Visual.activeSelf) Visual.SetActive(true);
                if (groundBlocked == 0) Journal("GROUND footing too steep: " + why);
                Sample("CatSimple_Idle_1", clock, dt);
            }
            else if (Visual.activeSelf) { Visual.SetActive(false); Journal("GROUND support lost: " + why); }
            SetStatus("Finding footing: " + why);
            CancelPlan(); ClearGroundTravel(); loco.Halt();
            groundBlocked += dt;
            if (steep && groundBlocked > .5f && TryStepToLevel(out var level))
            {
                transform.position = level; groundBlocked = 0;
                SetGroundPlanted(); Capture(); Journal("GROUND stepped off steep footing");
                return;
            }
            if (groundBlocked <= 4f) { footingRetry = 0; return; }
            footingRetry -= dt; if (footingRetry > 0) return;
            footingRetry = 1;
            if (TryRecoveryNearPlayer(out var found)) { Regain(found, "GROUND recovered near player"); return; }
            var car = PlayerManager.Car;
            if (car && car.cabTeleportDestination && TryCabFallback(car)) { groundBlocked = 0; Journal("FALLBACK teleported into cab: lost footing beside the train"); return; }
            // The player is aboard something with no cab floor to go to: solid ground close by, or else where it last stood.
            if (TryStepToLevel(out found)) Regain(found, "GROUND found footing close by");
            else if (Ground(safeAbsolute + WorldMover.currentMove, out found, world.Ignore)) Regain(found, "GROUND went back to where it last stood");
        }

        void Regain(Vector3 ground, string line)
        {
            transform.position = ground; groundBlocked = 0; following = false;
            SetGroundPlanted(); Capture(); Journal(line);
        }

        // The vehicle whose body last blocked a ground step, so a boarding cat pressed against it knows to step clear.
        static TrainCar lastClearanceCar;
        Vector3? stepClearTo; float stepClearFor, stepClearedUntil; CatLink stepClearedLink;
        static readonly float[] ClearRadii = { .12f, .2f, .3f, .45f, .6f };
        static readonly float[] ClearAngles = { 0f, 45f, -45f, 90f, -90f, 135f, -135f, 180f };

        // Standing hard against a vehicle, every step forward lands in its body. The nearest spot with
        // room, preferring the side away from the vehicle, lets the route be planned again from there.
        bool FindClearSpot(TrainCar car, out Vector3 spot)
        {
            spot = transform.position;
            var right = Vector3.ProjectOnPlane(car.transform.right, Vector3.up).normalized;
            var away = Vector3.Dot(transform.position - car.transform.position, right) >= 0 ? right : -right;
            foreach (float radius in ClearRadii)
                foreach (float angle in ClearAngles)
                {
                    var candidate = transform.position + Quaternion.Euler(0, angle, 0) * away * radius;
                    if (!Ground(candidate, out var point, world.Ignore) || Mathf.Abs(point.y - transform.position.y) > GroundStep) continue;
                    if (!GroundClear(point, null, out _)) continue;
                    spot = point; return true;
                }
            return false;
        }

        // A short shuffle: turn to the spot, then walk to it. The start overlaps the vehicle, so only the
        // end is checked; it is at most 0.6 m away.
        bool TickStepClear(float dt)
        {
            if (!stepClearTo.HasValue) return false;
            stepClearFor += dt;
            var to = stepClearTo.Value; var flat = Vector3.ProjectOnPlane(to - transform.position, Vector3.up);
            if (flat.magnitude <= .02f || stepClearFor > 4f)
            {
                stepClearTo = null; groundBlocked = 0; loco.Halt(); SetGroundPlanted(); Capture();
                Journal("GROUND stepped clear of the vehicle; planning again");
                CancelPlan(); return true;
            }
            var facing = Quaternion.LookRotation(flat.normalized);
            float angle = Quaternion.Angle(transform.rotation, facing);
            transform.rotation = Quaternion.RotateTowards(transform.rotation, facing, 240f * dt);
            groundGaitTime += angle > 15f ? Mathf.Min(angle, 240f * dt) * Mathf.Deg2Rad * .13f / NativeWalkSpeed : dt;
            if (angle <= 15f) transform.position = Vector3.MoveTowards(transform.position, to, NativeWalkSpeed * dt);
            Sample("CatSimple_Walk_F_RM", groundGaitTime, dt); SetStatus("Stepping clear");
            return true;
        }

        static readonly float[] LevelSearchRadii = { .25f, .5f, .8f, 1.2f, 1.6f };
        bool TryStepToLevel(out Vector3 level)
        {
            level = transform.position;
            foreach (float radius in LevelSearchRadii)
                for (int i = 0; i < 8; i++)
                {
                    var candidate = transform.position + Quaternion.Euler(0, i * 45, 0) * Vector3.forward * radius;
                    if (Ground(candidate, out var point, world.Ignore) && Mathf.Abs(point.y - transform.position.y) <= .4f) { level = point; return true; }
                }
            return false;
        }

        void GroundRest(string status, float dt)
        {
            settledFor += dt;
            // After a while settled it stands up alert and watches the player.
            bool attentive = settledFor >= 8f && !PlayerManager.Car;
            Attention(dt, 1f, false, attentive);
            if (attentive) { Sample("Gate_Loaf", 0, dt); SetStatus("Watching nearby"); return; }
            if (MaybeSitDown(dt, wait >= 7f || status == "Sitting nearby", status == "Sitting nearby" ? 5f : wait - 5.4f)) return;
            Sample("CatSimple_Idle_1", clock, dt);
            SetStatus(status);
        }

        // The direct recall that worked before the rewrite: no route, no planning delay.
        void TickGroundFollow(float dt, Vector3 target, float separation, float stopAt, bool recovery = true, string status = null, float beyond = 0)
        {
            if (recovery && (separation > Mathf.Max(ReturnRadius, Main.Settings.CatRoamingLimit) || groundBlocked > 4f))
            {
                if (TryRecoveryNearPlayer(out var recovered))
                {
                    transform.position = recovered; groundBlocked = 0; following = false;
                    SetGroundPlanted(); Capture(); Journal("GROUND recovered near player after blockage or distance");
                    GroundRest("Recovered near player", dt); return;
                }
                GroundRest("Waiting for safe recovery ground", dt); return;
            }
            float remaining = separation - stopAt + beyond;
            var start = transform.position; var facing = transform.rotation;
            // Braking past or onto the target carries straight on rather than turning back.
            var wanted = target - start; wanted.y = 0;
            bool carryOn = remaining <= .02f || wanted.sqrMagnitude < .0001f;
            wanted = carryOn ? transform.forward : wanted.normalized;
            Vector3 supportPoint; string reason = "route blocked";
            float budget = .06f;
            // Keep to a way round for a moment, or the cat flips between headings every frame.
            bool biased = clock < headingBiasUntil && headingBias != 0;
            for (int h = biased ? -1 : 0; h < GroundHeadings.Length; h++)
            {
                float angle = h < 0 ? headingBias : GroundHeadings[h];
                var heading = Quaternion.Euler(0, angle, 0) * wanted;
                if (!GroundSegment(start, start + heading * Mathf.Min(.1f, budget), out supportPoint, out reason)) continue;
                facing = Quaternion.LookRotation(heading);
                if (angle != 0) { if (h >= 0 || !biased) headingBias = angle; if (h >= 0) headingBiasUntil = clock + .6f; }
                break;
            }
            float pivotDegrees = Mathf.Min(Quaternion.Angle(transform.rotation, facing), 240f * dt);
            // A standing cat turns first; the stride only starts once it faces the way it will go.
            if (loco.Still && remaining > .03f && Quaternion.Angle(transform.rotation, facing) >= SmallTurnMin)
            {
                float off = Vector3.SignedAngle(transform.forward, facing * Vector3.forward, transform.up);
                // 1.0.5: a calm cat a little off line takes one shuffle round. A hurrying or recovering cat
                // does not stop for that: it turns into its first steps instead of spinning on the walk cycle.
                bool small = Mathf.Abs(off) < PlantedTurnMin;
                if (!recovery && small && SmallTurn(off, "on the ground")) return;
                if (small && (recovery || !CalmForTurn)) goto stride;
                if (!recovery && PlantedTurn(Vector3.SignedAngle(transform.forward, facing * Vector3.forward, transform.up), "on the ground")) return;
                posePlayer.SetSteering(Vector3.SignedAngle(transform.forward, facing * Vector3.forward, transform.up));
                transform.rotation = Quaternion.RotateTowards(transform.rotation, facing, 240f * dt);
                // A turn that never settles counts toward being stuck, so the usual ways out still apply.
                groundBlocked += dt; settledFor = 0;
                groundGaitTime += pivotDegrees * Mathf.Deg2Rad * .13f / NativeWalkSpeed;
                Sample("CatSimple_Walk_F_RM", groundGaitTime, dt); SetStatus(recovery ? "Turning toward player" : "Lining up");
                return;
            }
            stride:
            // Well behind the player, the old catch-up speed still applies, on the run only.
            bool wasCatchingUp = catchingUp;
            catchingUp = recovery && separation > (catchingUp ? 12f : 15f);
            if (catchingUp && !wasCatchingUp) Say(CatSound.Urgent);
            float catchUp = catchingUp ? Mathf.Min(Mathf.Clamp(Main.Settings.CatRunSpeed, 8.5f, 15f), NativeRunSpeed * 4f) : 0;
            var stride = loco.Step(dt, remaining, recovery && (intent.called || Intent == Intention.Follow), catchUp);
            if (!stride.moving)
            {
                if (remaining <= .03f) { groundBlocked = 0; Sample("CatSimple_Idle_1", clock, dt); return; }
                stride = loco.Creep(dt, remaining);
            }
            budget = stride.distance;
            float wantedDistance = budget;
            posePlayer.SetSteering(Vector3.SignedAngle(transform.forward, facing * Vector3.forward, transform.up));
            transform.rotation = Quaternion.RotateTowards(transform.rotation, facing, 240f * dt);
            // 1.0.5: up to the small-turn threshold the stride keeps a little travel, so the start-of-walk clip is never swapped for a walk-cycle pivot.
            budget *= Mathf.Clamp01(1f - Quaternion.Angle(transform.rotation, facing) / 16f);
            while (budget > .0001f)
            {
                float distance = Mathf.Min(budget, .1f), consumed = distance;
                var direction = target - transform.position; direction.y = 0;
                direction = carryOn || direction.sqrMagnitude < .0001f ? transform.forward : direction.normalized;
                bool moved = false;
                // The heading already found to have footing goes first.
                for (int h = -1; h < GroundHeadings.Length; h++)
                {
                    var heading = h < 0 ? facing * Vector3.forward : Quaternion.Euler(0, GroundHeadings[h], 0) * direction;
                    if (Vector3.Angle(transform.forward, heading) > 16f) continue;
                    if (!GroundSegment(transform.position, transform.position + heading * distance, out supportPoint, out reason)) continue;
                    consumed = (supportPoint - transform.position).magnitude;
                    transform.position = supportPoint; moved = consumed > .00001f; break;
                }
                if (!moved) break;
                budget -= consumed;
            }
            SyncGroundSupport();
            float travelled = Vector3.Distance(start, transform.position);
            // The tail of a stop clip moves too little to count; that is not being blocked.
            // Nor is a first step under a millimetre with nothing in the way: kilometres from the world's origin, positions round it off.
            // Only getting along properly clears the time spent blocked, so a cat edging along a wall still counts as stuck.
            if (travelled < .000001f && wantedDistance <= (reason == null ? .001f : .0001f)) { if (groundBlocked > 0) groundBlocked += dt; settledFor = 0; Attention(dt, .6f); Sample(stride.clip, stride.time, dt, GaitBlend); return; }
            if (travelled < .000001f && pivotDegrees > .001f)
            {
                groundBlocked += dt;
                // 1.0.5: a start or stop already under way keeps playing; swapping it for the walk cycle threw the paws about.
                if (stride.clip != "CatSimple_Walk_F_RM") { Sample(stride.clip, stride.time, dt, GaitBlend); SetStatus(recovery ? "Turning toward player" : "Lining up"); return; }
                groundGaitTime += pivotDegrees * Mathf.Deg2Rad * .13f / NativeWalkSpeed;
                Sample("CatSimple_Walk_F_RM", groundGaitTime, dt); SetStatus(recovery ? "Turning toward player" : "Lining up"); return;
            }
            if (travelled < .000001f)
            {
                if (groundBlocked == 0) Journal("GROUND blocked: " + (reason ?? "no footing ahead"));
                loco.Halt();
                groundBlocked += dt; GroundRest("Sitting; " + reason, dt); return;
            }
            groundBlocked = groundBlocked > 0 && travelled < BlockedCrawl * dt ? groundBlocked + dt : 0; settledFor = 0;
            // Paws keep pace with the ground actually covered, as when slowing for a corner.
            stride.time = loco.ApplyTravel(wantedDistance > 0 ? travelled / wantedDistance : 1, stride.time);
            Attention(dt, .6f);
            Sample(stride.clip, stride.time, dt, GaitBlend);
            SetStatus(status ?? (!recovery ? "Heading for the vehicle" : loco.Gait == CatGait.Run ? "Running to player" : "Following outdoors"));
            GroundCaptureThrottled(dt);
        }

        void TickGroundRoam(float dt, Transform player, float separation)
        {
            if (groundRub != null && TickGroundRub(dt)) return;
            if (groundGoalActive) { TickGroundExplore(dt); return; }
            wait -= dt;
            if (wait > 0) { GroundRest("Resting nearby", dt); return; }
            if (activityDecisions++ % 2 == 1)
            {
                string choice = AutomaticActivities[activityChoice++ % AutomaticActivities.Length];
                if (!choice.StartsWith("Rub")) { StartGroundActivity(choice); return; }
                if (separation < 3 && BeginGroundRub(choice)) return;
            }
            for (int attempt = 0; attempt < 4; attempt++)
            {
                var offset = Random.insideUnitCircle * 9f;
                if (offset.sqrMagnitude < 1f) continue;
                var target = transform.position + new Vector3(offset.x, 0, offset.y);
                if (Vector3.ProjectOnPlane(target - player.position, Vector3.up).sqrMagnitude > ExploreRadius * ExploreRadius) continue;
                if (!Ground(target, out var point) || !GroundLineClear(transform.position, point)) continue;
                ClearExpression(); settledFor = 0;
                groundGoal = support.frame.InverseTransformPoint(point); groundGoalActive = true;
                Journal("GROUND exploring toward " + offset.magnitude.ToString("F1") + " m away");
                return;
            }
            wait = 2; Journal("GROUND no explore target found");
        }

        // Walk the proposed line in advance, so the cat doesn't set off toward a ramp it can't climb.
        static bool GroundLineClear(Vector3 from, Vector3 to)
        {
            var flat = Vector3.ProjectOnPlane(to - from, Vector3.up);
            int steps = Mathf.CeilToInt(flat.magnitude / .3f);
            var current = from;
            for (int i = 1; i <= steps; i++)
            {
                var candidate = from + flat * (i / (float)steps);
                candidate.y = current.y;
                if (!GroundSegment(current, candidate, out var next, out _)) return false;
                current = next;
            }
            return true;
        }

        void TickGroundExplore(float dt)
        {
            var goal = support.frame.TransformPoint(groundGoal);
            var delta = goal - transform.position; delta.y = 0;
            if (delta.magnitude < .07f && loco.Still) { EndGroundExplore(); return; }
            if (GoalAfterGait == null) GoalAfterGait = world.Anchor(goal, null);
            TickGroundFollow(dt, goal, delta.magnitude, .03f, false, "Exploring near player");
            if (groundBlocked > 1f) { Journal("GROUND explore stopped: blocked"); groundBlocked = 0; EndGroundExplore(); }
        }        // Some rests run long enough for the cat to settle and watch the player.
        float GroundRestLength() => Random.value < .35f ? Random.Range(9f, 14f) : Random.Range(2f, 6f);
        void EndGroundExplore() { groundGoalActive = false; GoalAfterGait = null; wait = GroundRestLength(); Capture(); }

        void StartGroundActivity(string name)
        {
            CancelPlan(); ClearExpression(); settledFor = 0;
            if (BeginRestRecipe(name)) return;
            if (RestRecipes.ContainsKey(name)) return;
            task = ReserveActivity(name).GetEnumerator();
        }

        bool BeginGroundRub(string name)
        {
            var player = PlayerManager.PlayerTransform;
            if (!player || Vector3.Distance(player.position, transform.position) > 3.5f) return false;
            var heading = Vector3.ProjectOnPlane(player.position - transform.position, Vector3.up);
            if (heading.sqrMagnitude < .01f) return false;
            heading.Normalize();
            var approach = library.Retained.Motions["Affection" + name + "_Approach"];
            var target = player.position + Vector3.Cross(Vector3.up, heading) * (name == "RubLeft" ? .145f : -.145f) - heading * (.24f + approach.At(approach.seconds).z);
            groundRub = new GroundRub { name = name, target = support.frame.InverseTransformPoint(target), heading = heading, player = support.frame.InverseTransformPoint(player.position) };
            return true;
        }

        bool TickGroundRub(float dt)
        {
            var rub = groundRub; var player = PlayerManager.PlayerTransform;
            rub.elapsed += dt;
            if (!player || rub.elapsed > 14f || Vector3.Distance(support.frame.TransformPoint(rub.player), player.position) > .3f) { groundRub = null; wait = 1; Journal("GROUND rub cancelled"); return false; }
            var target = support.frame.TransformPoint(rub.target); target.y = transform.position.y;
            var delta = target - transform.position;
            var facing = Quaternion.LookRotation(delta.magnitude >= .03f ? delta : rub.heading);
            float yaw = Quaternion.Angle(transform.rotation, facing);
            transform.rotation = Quaternion.RotateTowards(transform.rotation, facing, 100f * dt);
            float distance = Mathf.Min(delta.magnitude, .43f * dt * Mathf.Clamp01(1 - Quaternion.Angle(transform.rotation, facing) / 12f));
            if (distance > 0)
            {
                if (!GroundSegment(transform.position, transform.position + delta.normalized * distance, out var floor, out var why)) { groundRub = null; wait = 1; Journal("GROUND rub approach blocked: " + why); return false; }
                transform.position = floor; SyncGroundSupport();
            }
            groundGaitTime += Mathf.Max(distance, Mathf.Min(yaw, 100f * dt) * Mathf.Deg2Rad * .13f) / NativeWalkSpeed;
            Sample("CatSimple_Walk_F_RM", groundGaitTime, dt); SetStatus("Walking into rub");
            if (delta.magnitude < .03f && Quaternion.Angle(transform.rotation, Quaternion.LookRotation(rub.heading)) < 1f)
            {
                groundRub = null; rubAligned = true;
                StartGroundActivity(rub.name);
            }
            return true;
        }

        bool GroundActivityStep(CatAction s, Transform frame, float a, float b)
        {
            var pa = frame.TransformPoint(s.root + s.facing * s.Offset(a)); var pb = frame.TransformPoint(s.root + s.facing * s.Offset(b));
            var player = PlayerManager.PlayerTransform;
            if (Intent == Intention.Roam && player && Vector3.ProjectOnPlane(pb - player.position, Vector3.up).magnitude > ExploreRadius) return false;
            if (s.airborne) return GroundSweep(pa + Vector3.up * groundFlatOffset, pb + Vector3.up * groundFlatOffset, out _);
            var previous = new Vector3(pa.x, groundProbeY, pa.z);
            if (!Ground(new Vector3(pb.x, groundProbeY, pb.z), out var floor, world.Ignore) || Mathf.Abs(floor.y - groundProbeY) > GroundStep + .001f) return false;
            if (!GroundSweep(previous, floor, out _)) return false;
            if (s.hold)
                foreach (var offset in GroundFootprint)
                    if (!GroundSupport(floor + offset, out var edge, out _, world.Ignore) || Mathf.Abs(edge.point.y - floor.y) > .12f) return false;
            groundProbeY = groundProbeFloor = floor.y;
            groundFlatOffset = floor.y - pb.y;
            return true;
        }

        void EndGroundActivity(string why)
        {
            Journal("ACTIVITY " + activityName + " ended: " + why);
            groundFlatOffset = 0; wait = GroundUrgent ? 0 : Random.Range(1.5f, 4f);
            var car = activityCar; CancelActivity();
            if (car) { support = AnchorOnVehicle(transform.position, car); transform.SetParent(support.frame, true); RememberSafe(); }
            else SetGroundPlanted();
        }

        // Debug overlay: world-space segments of the cat's current intended travel.
        internal void DebugPath(List<Vector3> points, List<Color> colours)
        {
            void Line(Vector3 a, Vector3 b, Color c) { points.Add(a + Vector3.up * .03f); points.Add(b + Vector3.up * .03f); colours.Add(c); colours.Add(c); }
            Color ColourOf(CatNavigation.Move m) => m == CatNavigation.Move.Walk ? Color.green : m == CatNavigation.Move.Climb ? Color.red : m == CatNavigation.Move.Drop ? Color.blue : m == CatNavigation.Move.Hop ? new Color(1, .55f, 0) : new Color(.8f, .2f, 1);
            void Edge(CatNavigation.Edge edge)
            {
                var motion = (CatNavigationWorld.Motion)edge.contract;
                if (motion == null || !motion.a.frame || !motion.b.frame) return;
                var previous = motion.Point(0);
                for (int i = 1; i <= 8; i++) { var next = motion.Point(i / 8f); Line(previous, next, ColourOf(motion.kind)); previous = next; }
            }
            if (active != null) Edge(active);
            if (OnGround && groundGoalActive) Line(transform.position, support.frame.TransformPoint(groundGoal), Color.green);
            if (OnGround && following && PlayerManager.PlayerTransform) Line(transform.position, PlayerManager.PlayerTransform.position, Color.white);
        }
    }
}
