using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using DV.TerrainSystem;
using DV.Utils;
using UnityEngine;
using Random = UnityEngine.Random;

namespace DVCat
{
    // The only movement/animation authority. A route survives each landing; no
    // radio-placement, boarding, exterior or cab-local movement state machines.
    public sealed partial class OwnedCatBody : MonoBehaviour
    {
        internal CatRecord Record;
        internal GameObject Visual;
        internal Action<string> Diagnostic;
        internal static readonly string[] Choices = { "Explore", "Sit", "Stand", "Call" };
        internal string[] RetainedChoices => AutomaticActivities.Concat(new[] { "CatSimple_Lick", "CatSimple_Scratching" }).ToArray();
        internal string DebugResult { get; private set; }
        public string Status { get; private set; }
        internal string NavigationState => active != null ? active.move.ToString() : task != null ? "Planning" : activity?.clip ?? "Standing";
        internal bool IsTravelling => active != null || activity != null || legs.Count > 0 || (OnGround && (groundGoalActive || groundRub != null || following || !loco.Still));
        internal bool IsInside => support != null && support.inside;
        internal bool WaitingOnDeck => support != null && support.car && !support.inside;
        internal bool NeedsRestore { get; private set; }
        internal CatNavigation.Place CurrentPlace => support;
        OwnedCatLibrary library;
        OwnedCatAnimation posePlayer;
        OwnedCatFur fur;
        CatDress dress;
        Renderer[] renderers;
        CatNavigationWorld world;
        CatLocomotion loco;
        CatNavigation.Place support;
        IEnumerator<bool> task;
        CatNavigation.Edge active;
        float clock, wait, activeTime;
        bool committed, released;
        Vector3 safeAbsolute;
        Quaternion safeRotation;
        TrainCar lastPlayerCar;
        internal const float ExploreRadius = 20, ReturnRadius = 30;
        internal static bool ReturnRequired(bool returning, float metres) => metres > (returning ? ExploreRadius : ReturnRadius);

        internal static OwnedCatBody Prepare(OwnedCatLibrary library, GameObject template, CatRecord record, Vector3 position, Quaternion rotation,
            GameObject source = null, OwnedCatCab cab = null, TrainCar exteriorSupport = null)
        {
            if (!record.IsValid() || !WorldMover.OriginShiftParent) throw new InvalidOperationException("Cat record/frame unavailable");
            GameObject owner = null;
            try
            {
                var adapter = new CatNavigationWorld { Ignore = source };
                TrainCar car = exteriorSupport ? exteriorSupport : cab?.Home;
                adapter.Yaw = car ? car.transform.eulerAngles.y : 0;
                var place = adapter.Anchor(position, car);
                int heading = adapter.Heading(rotation * Vector3.forward);
                if (car)
                {
                    // Native adoption/save seeds may sit slightly above the floor.
                    var floor = Physics.RaycastAll(position + Vector3.up * .15f, Vector3.down, .55f, OwnedCatPhysics.Support, QueryTriggerInteraction.Ignore)
                        .Where(h => CatNavigationWorld.Usable(h.collider) && (!source || !h.collider.transform.IsChildOf(source.transform)) && TrainCar.Resolve(h.collider.gameObject) == car && h.normal.y >= .82f)
                        .OrderBy(h => Mathf.Abs(h.point.y - position.y)).FirstOrDefault();
                    if (floor.collider) place = adapter.Anchor(floor.point, car);
                    if (!adapter.Support(place, heading)) { adapter.Dispose(); throw new InvalidOperationException("Cat placement has no supported standing pose"); }
                }
                else
                {
                    if (!StandingSpot(position, out var groundPoint, source)) { adapter.Dispose(); throw new InvalidOperationException("Cat placement is unsupported or obstructed"); }
                    place = adapter.Anchor(groundPoint, null);
                }
                owner = new GameObject("owned_cat prepared " + record.Id);
                var body = owner.AddComponent<OwnedCatBody>();
                body.Record = record; body.library = library; body.world = adapter; body.support = place; body.loco = new CatLocomotion(library);
                owner.transform.SetParent(place.frame, false); owner.transform.SetPositionAndRotation(place.World, car ? adapter.Facing(heading) : Quaternion.LookRotation(Vector3.ProjectOnPlane(rotation * Vector3.forward, Vector3.up)));
                body.Visual = Instantiate(library.Model, owner.transform);
                body.Visual.transform.localPosition = Vector3.zero; body.Visual.transform.localRotation = Quaternion.identity;
                var skin = body.Visual.GetComponentInChildren<SkinnedMeshRenderer>(true);
                skin.sharedMaterial = template.GetComponentInChildren<SkinnedMeshRenderer>(true).sharedMaterial;
                foreach (var collider in body.Visual.GetComponentsInChildren<Collider>(true)) collider.enabled = false;
                foreach (var script in body.Visual.GetComponentsInChildren<MonoBehaviour>(true)) script.enabled = false;
                body.renderers = body.Visual.GetComponentsInChildren<Renderer>(true);
                foreach (var renderer in body.renderers) renderer.forceRenderingOff = true;
                foreach (var renderer in body.Visual.GetComponentsInChildren<SkinnedMeshRenderer>(true)) renderer.updateWhenOffscreen = true;
                body.Visual.SetActive(true);
                if (library.Smooth != null) body.dress = new CatDress(body.Visual.transform, skin, library.Smooth);
                body.posePlayer = new OwnedCatAnimation(body.Visual, body.Visual.GetComponent<Animator>(), library.Clips, library.TailPilotClips, library.MouthClips, library.MouthMask) { Dress = body.dress };
                body.dress?.Wear(Main.Settings.CatFinerShape);
                if (library.Fur != null) body.fur = new OwnedCatFur(skin, library.Fur, body.dress);
                if (library.Voices != null) body.voice = new CatVoice(owner.transform, library.Voices);
                body.Sample("CatSimple_Idle_1", 0, 0);
                body.RememberSafe();
                // Caller transfers the context as before, but navigation owns its
                // own native metadata snapshot and subscriptions from this point.
                cab?.Dispose();
                return body;
            }
            catch { if (owner) Destroy(owner); throw; }
        }
        internal void Commit(bool feeding)
        {
            committed = true; gameObject.name = "owned_cat " + Record.Id;
            UpdateIntention(0);
            foreach (var renderer in renderers) if (renderer) renderer.forceRenderingOff = false;
            fur?.Begin(feeding);
            wait = .25f;
            if (feeding) StartClip("CatSimple_Eating");
            Capture(); SetStatus("Considering surroundings");
        }
        internal void PreviewEating()
        {
            if (!RoomFor(CatPose.Sit)) throw new InvalidOperationException("Feeding pose is obstructed");
            Sample("CatSimple_Idle_1", 0, 0);
        }
        int Heading => world.Heading(transform.forward);
        void Update() { Step(Time.deltaTime); }
        void LateUpdate() { if (!committed) return; dress?.Wear(Main.Settings.CatFinerShape); fur?.Tick(Main.CatDebugFrozen ? 0f : Time.deltaTime); }
        internal void Step(float dt)
        {
            if (!committed || released || NeedsRestore || dt <= 0 || !OwnedCatRuntime.SimulationAllowed()) { voice?.Silence(); return; }
            dt = Mathf.Min(dt, .1f); clock += dt;
            if (support == null || !support.frame) { voice?.Silence(); RecoverMissingFrame(); return; }
            UpdateIntention(dt);
            TickVoice(dt);
            world.Yaw = support.car ? support.car.transform.eulerAngles.y : 0;
            // A lying-down recipe finishes naturally; it needs no colliders once it has started.
            if (CabHeld && !(activity != null && PostureRecipes.Contains(activityName))) { TickCabHold(dt); return; }
            if (TickCallRecovery(dt)) return;
            if (lastPlayerCar != PlayerManager.Car)
            {
                lastPlayerCar = PlayerManager.Car;
                Journal("PLAYER car is now " + (lastPlayerCar ? lastPlayerCar.name : "none"));
                if (active == null && (!OnGround || legs.Count > 0)) { CancelPlan(); wait = 0; }
            }
            if (active != null) { Advance(dt); return; }
            if (activity != null)
            {
                if (legs.Count > 0 && legs.Peek().type == LegType.DoorWait) TickDoorWait(legs.Peek(), dt);
                if (activity != null) TickActivity(dt);
                return;
            }
            if (OnGround) { if (!TickBoardFallback(dt)) TickGround(dt); return; }
            boardStall.Reset();
            TickVehicle(dt);
        }
        void Advance(float dt)
        {
            var motion = (CatNavigationWorld.Motion)active.contract;
            if (CatDebug.FadeLeaps && active.move != CatNavigation.Move.Walk && active.move < CatNavigation.Move.FineLeft && active.move != CatNavigation.Move.StepUp && active.move != CatNavigation.Move.StepDown)
            {
                // Test setting: blink across the leap so routes can be judged apart from animation.
                bool first = activeTime <= 0;
                activeTime += dt;
                if (first) foreach (var renderer in renderers) if (renderer) renderer.forceRenderingOff = true;
                if (activeTime < .3f) return;
                foreach (var renderer in renderers) if (renderer) renderer.forceRenderingOff = false;
                FinishLink(motion);
                return;
            }
            AdvanceTrusted(motion, dt);
        }
        void Plant(CatNavigation.Place place, int heading)
        {
            support = place; transform.SetParent(place.frame, true);
            transform.SetPositionAndRotation(place.World, world.Facing(heading));
            Visual.SetActive(true); RememberSafe();
        }
        void Sample(string name, float time, float dt, float blendOverride = -1)
        {
            if (!library.Clips.TryGetValue(name, out var clip)) throw new InvalidOperationException("Missing cat clip " + name);
            bool loop = name == "CatSimple_Walk_F_RM" || name == "CatSimple_Idle_1" || name == "CatSimple_Sit_loop_1";
            float sampled = loop ? Mathf.Repeat(time, clip.length) : Mathf.Clamp(time, 0, clip.length);
            bool immediate = dt <= 0;
            if (immediate) posePlayer.ClearExpressionImmediately(); else PlayerLook(name);
            EverydayTail(clip, sampled, dt, immediate);
            float blend = name == "CatSimple_Walk_F_RM" || name == "CatSimple_Run_F_RM" ? .12f : name == "CatSimple_Sit_loop_1" || CatMotionGraph.Rate(name) > 1 ? CatMotionGraph.TransitionBlend : name == "CatSimple_Idle_1" ? .22f : .25f;
            if (blendOverride >= 0) blend = blendOverride;
            posePlayer.Sample(clip, sampled, dt, blend);
        }
        internal void CallCat()
        {
            bool outside = !PlayerManager.Car || support.car && !CatExplorationArea.Of(support.car).Contains(PlayerManager.Car);
            intent.Call(PlayerManager.Car, outside);
            requestedActivity = null; callStall.Reset(); following = OnGround; ClearGroundTravel();
            Journal("CALL received; player car=" + (intent.callCab ? intent.callCab.name : "none") + " separation=" + Separation.ToString("F1") + " state=" + NavigationState + " activity=" + (activityName ?? "none"));
            if (active == null && activity == null) { CancelPlan(); wait = 0; }
            // A cat that is properly lying down wakes first and says nothing yet.
            if (actions.Pose < CatPose.SideLie && Random.value < AnswerChance) QueueSay(CatSound.Answer, Random.Range(.2f, .5f), 2f, "answering a call");
        }
        internal void Request(string name)
        {
            if (active != null || activity != null && !actions.IsRest) { DebugResult = "Finish the current movement first"; return; }
            if (name == "Call") { CallCat(); return; }
            GoalAfterGait = null;
            if (actions.IsRest) actions.RequestStop(false);
            if (RetainedChoices.Contains(name))
            {
                CancelPlan(); requestedActivity = name; wait = 0;
                return;
            }
            requestedActivity = null;
            CancelPlan(); wait = 0;
            if (name == "Explore") { activityDecisions = 0; return; }
            if (name == "Stand") return;
            if (name == "Sit") { if (activity == null) StartRest("Sit", CatPose.Sit, 8); return; }
            DebugResult = activity == null && StartClip(name) ? "Playing checked " + name : "Pose unavailable or obstructed";
        }
        // Why the last radio placement check failed, when there is a more useful reason than "no safe surface".
        internal string PlacementRefusal { get; private set; }
        internal bool RadioPlacement(Vector3 origin, Vector3 forward, bool commit)
        {
            PlacementRefusal = null;
            if (!committed || active != null || activity != null && !actions.IsRest || !OwnedCatRuntime.GameplayAllowed()) return false;
            if (!Physics.Raycast(origin, forward, out var hit, 50, OwnedCatPhysics.Clearance, QueryTriggerInteraction.Ignore) || !CatNavigationWorld.Usable(hit.collider) || hit.normal.y < .82f) return false;
            var car = TrainCar.Resolve(hit.collider.gameObject);
            // A moving car is fine if it's the one the player or cat is riding: everything there is relative.
            if (car && Mathf.Abs(car.GetForwardSpeed()) > .05f && car != PlayerManager.Car && car != support.car) { if (commit) Journal("PLACE refused: " + car.name + " is moving and is not the car being ridden"); return false; }
            var place = world.Anchor(hit.point, car);
            int heading = Heading;
            if (car) { if (!OnMapped(hit.point, car) && !world.Support(place, heading)) { if (commit) Journal("PLACE refused on " + car.name + ": no standable surface at that spot"); return false; } }
            else if (!Ground(hit.point, out var groundPoint) || Vector3.Distance(hit.point, groundPoint) > .05f) { if (commit) Journal("PLACE refused on ground"); return false; }
            // 1.1.3: with the console banned, not onto a cab surface more than a step above the cab floor.
            if (car && ConsoleBanned)
            {
                var map = CatVehicleMaps.Get(car, library);
                var cell = map?.Nearest(CatNavigationWorld.CarFrame(car).InverseTransformPoint(hit.point), .15f, .12f);
                if (cell != null && Raised(map, cell.patch)) { PlacementRefusal = "Console banned"; if (commit) Journal("PLACE refused on " + car.name + ": console banned"); return false; }
            }
            if (commit)
            {
                CancelPlan(); CancelActivity(); ClearGroundTravel();
                // A placement is a fresh start: stale cab or call state must not trap the cat.
                intent.Place(); following = false;
                Plant(place, heading); Capture(); wait = .2f;
                Journal("PLACE on " + (car ? car.name : "ground"));
                SetStatus("Placed on supported surface; considering surroundings");
            }
            return true;
        }
        void CancelPlan() { task?.Dispose(); task = null; legs.Clear(); noRouteTime = 0; stepClearTo = null; }
        void RememberSafe() { safeAbsolute = transform.position - WorldMover.currentMove; safeRotation = transform.rotation; }
        void RecoverMissingFrame()
        {
            RequireRestore("Support frame unloaded");
            transform.SetParent(WorldMover.OriginShiftParent, true);
            transform.SetPositionAndRotation(safeAbsolute + WorldMover.currentMove, safeRotation);
            // Preserve the last valid save instead of writing an unsupported point.
            Visual.SetActive(false); SetStatus("Support unloaded; waiting at last recorded location");
        }
        void RequireRestore(string reason)
        {
            Journal("RESTORE required: " + reason);
            CancelPlan(); active = null; NeedsRestore = true;
            CancelActivity();
            transform.SetParent(WorldMover.OriginShiftParent, true);
            Visual.SetActive(false); SetStatus(reason + "; rebinding owned cat");
        }
        internal static bool Loaded(Vector3 point)
        {
            var terrain = SingletonBehaviour<TerrainGrid>.Instance;
            return WorldStreamingInit.IsLoaded && !UnloadWatcher.isUnloading && !FastTravelController.IsFastTravelling && terrain && terrain.IsInLoadedCell(point);
        }
        // 1.2: besidePlayer places the cat with the player whatever the saved position: its home loco no longer exists, or the player called it.
        // The record only changes once the cat stands somewhere safe, so a refusal leaves it as it was.
        internal static bool TryRebindSaved(OwnedCatLibrary library, GameObject template, CatRecord record, out OwnedCatBody rebound, bool following = false, bool besidePlayer = false)
        {
            rebound = null; var player = PlayerManager.PlayerTransform;
            if (!(following || besidePlayer) || !player || !OwnedCatRuntime.SimulationAllowed()) return false;
            if (!besidePlayer)
            {
                if (record.AbsolutePosition == null || record.AbsolutePosition.Length != 3) return false;
                var saved = new Vector3((float)record.AbsolutePosition[0], (float)record.AbsolutePosition[1], (float)record.AbsolutePosition[2]) + WorldMover.currentMove;
                if (Vector3.ProjectOnPlane(player.position - saved, Vector3.up).magnitude <= ReturnRadius) return false;
            }
            // A cat that comes to the player first tries .6 m and 1 m around them, level with their feet and not through
            // a wall or a shut door; the wider search, which starts under the player, is what is left.
            for (int i = besidePlayer ? -16 : 0; i < 17; i++)
            {
                bool near = i < 0;
                float radius = near ? i < -8 ? .6f : 1 : i == 0 ? 0 : i <= 8 ? 1.5f : 3;
                var seed = player.position + Quaternion.Euler(0, i * 45, 0) * Vector3.forward * radius;
                foreach (var hit in Physics.RaycastAll(seed + Vector3.up * .5f, Vector3.down, 3, OwnedCatPhysics.Support, QueryTriggerInteraction.Ignore).OrderBy(h => h.distance))
                {
                    if (!CatNavigationWorld.Usable(hit.collider) || hit.normal.y < .82f || !Loaded(hit.point)) continue;
                    var car = TrainCar.Resolve(hit.collider.gameObject);
                    if (car != PlayerManager.Car || car && Mathf.Abs(car.GetForwardSpeed()) > .05f) continue;
                    if (near && (Mathf.Abs(hit.point.y - player.position.y) > .3f || Physics.Linecast(player.position + Vector3.up * .3f, hit.point + Vector3.up * .3f, OwnedCatPhysics.Clearance, QueryTriggerInteraction.Ignore))) continue;
                    OwnedCatCab room = null;
                    if (car && !OwnedCatCab.TryCreate(car, out room, out _)) continue;
                    // With the player on the cab's own floor, so is the cat: not a step or shelf at its edge.
                    if (near && room != null && room.Floor(room.Frame.InverseTransformPoint(player.position), out _) &&
                        !room.Floor(room.Frame.InverseTransformPoint(hit.point), out _)) { room.Dispose(); continue; }
                    try
                    {
                        rebound = Prepare(library, template, record, hit.point, Quaternion.LookRotation(Vector3.ProjectOnPlane(player.forward, Vector3.up)), cab: room, exteriorSupport: car);
                        rebound.Commit(false); return true;
                    }
                    catch (InvalidOperationException) { room?.Dispose(); if (rebound) Destroy(rebound.gameObject); rebound = null; }
                }
            }
            return false;
        }
        internal void Capture()
        {
            if (NeedsRestore || active != null || activity != null || support == null || !support.frame || !Visual.activeSelf || CabHeld) return;
            if (support.car && CurrentMap == null && !world.Support(support, Heading)) return;
            var p = transform.position - WorldMover.currentMove;
            Record.AbsolutePosition = new[] { (double)p.x, (double)p.y, (double)p.z }; Record.Yaw = transform.eulerAngles.y;
            if (support.car)
            {
                var car = support.car; var room = world.Room(car);
                bool floor = room != null && room.Floor(room.Frame.InverseTransformPoint(transform.position), out var supported) && Vector3.Distance(room.Frame.TransformPoint(supported), transform.position) < .08f;
                Record.Mode = "Cab"; Record.HomeGuid = car.CarGUID;
                var cabLocal = room != null && room.Frame ? room.Frame.InverseTransformPoint(transform.position) : support.local;
                Record.CabPosition = new[] { cabLocal.x, cabLocal.y, cabLocal.z };
                Record.CabYaw = room != null && room.Frame ? (Quaternion.Inverse(room.Frame.rotation) * transform.rotation).eulerAngles.y : transform.localEulerAngles.y;
                Record.ExteriorPlacement = !floor; Record.SupportGuid = !floor ? car.CarGUID : null;
                Record.SupportPosition = !floor ? new[] { support.local.x, support.local.y, support.local.z } : null;
                Record.SupportYaw = transform.localEulerAngles.y;
            }
            else
            {
                Record.Mode = "Outdoor"; Record.HomeGuid = null; Record.CabPosition = null;
                Record.ExteriorPlacement = false; Record.SupportGuid = null; Record.SupportPosition = null;
            }
        }
        void SetStatus(string value)
        {
            if (Status != value && !value.StartsWith("Waiting facing")) Journal("STATUS " + value);
            Status = value;
        }
        internal void ReleaseAnimation()
        {
            if (released) return; released = true;
            CancelPlan(); CancelActivity(); voice?.Dispose(); world?.Dispose(); posePlayer?.Dispose(); fur?.Dispose();
        }
        void OnDisable() { CancelPlan(); }
        void OnDestroy() { ReleaseAnimation(); }
    }
}
