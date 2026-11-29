using System;
using System.Collections.Generic;
using DV.CabControls;
using DV.Openables;
using UnityEngine;

namespace DVCat
{
    // Places, cab rooms and door facts from the game's own objects, and the motion
    // a measured link plays. Nothing here searches or sweeps.
    internal sealed class CatNavigationWorld : IDisposable
    {
        internal sealed class Motion
        {
            internal CatNavigation.Place a, b;
            internal int ha, hb;
            internal CatNavigation.Move kind;
            internal string clip;
            internal float seconds;
            internal CatRetainedMotions.Motion authored;
            internal HighJumpProfile profile;
            internal CatRootPath step;
            internal float yaw;
            internal Transform frame;
            internal float lift = .16f;
            // Set for moves from the measured vehicle map, which need no live collider checks.
            internal bool trusted, tightDrop;
            // 1.0.2: the approved landing that takes over from this jump's clip at its entry time.
            // Stand landings keep the jump's root; walk and run exits carry their own root forward.
            internal CatRetainedMotions.Motion landing;
            internal bool landingTakesRoot;
            internal float landingClock = -1, landingScale = 1;
            internal Vector3 landingFrom;
            internal Quaternion landingFacing;
            internal float warpLift, warpCatch, warpScale = 1, clipSeconds, pitch;
            // Real-time progress to clip progress: only the airborne part is slowed.
            internal float Phase(float t)
            {
                if (Mathf.Approximately(warpScale, 1) || clipSeconds <= 0) return t;
                float elapsed = t * seconds, liftAt = warpLift * clipSeconds, landAt = liftAt + (warpCatch - warpLift) * clipSeconds * warpScale;
                if (elapsed < liftAt) return elapsed / clipSeconds;
                if (elapsed < landAt) return warpLift + (elapsed - liftAt) / (clipSeconds * warpScale);
                return warpCatch + (elapsed - landAt) / clipSeconds;
            }
            // Nose-up amount: zero at liftoff and at the catch, so the paws still land.
            internal float PitchAt(float phase)
            {
                if (pitch <= 0) return 0;
                float u = Mathf.InverseLerp(warpLift, warpCatch, phase), wave = Mathf.Sin(u * Mathf.PI);
                return pitch * wave * wave;
            }
            internal Quaternion Facing(int h) => Quaternion.Euler(0, yaw + (frame ? frame.eulerAngles.y : 0), 0) * Quaternion.LookRotation(CatNavigation.Direction(h));
            internal Quaternion Rotation(float t) => authored != null ? Facing(ha) * Quaternion.Euler(0, authored.At(authored.seconds * t).yaw, 0) : Quaternion.Slerp(Facing(ha), Facing(hb), t);
            internal Vector3 Point(float t)
            {
                var from = a.World; var to = b.World;
                if (authored != null && tightDrop)
                {
                    // Plan follows the clip; height is the real drop: on the lip until release, a fall to the catch, then the board.
                    float c = authored.seconds * t;
                    var p = authored.At(c); var end = authored.At(authored.seconds); var q = Facing(ha);
                    var flat = from + q * new Vector3(p.x, 0, p.z);
                    var miss = Vector3.ProjectOnPlane(to - from - q * new Vector3(end.x, 0, end.z), Vector3.up);
                    flat += miss * Mathf.SmoothStep(0, 1, Mathf.InverseLerp(CatSurfaceMap.TightRelease, 2.495f, c));
                    float u = Mathf.InverseLerp(CatSurfaceMap.TightRelease, CatSurfaceMap.TightCatch, c);
                    flat.y = c <= CatSurfaceMap.TightRelease ? from.y : c >= CatSurfaceMap.TightCatch ? to.y : Mathf.Lerp(from.y, to.y, u * u);
                    return flat;
                }
                if (authored != null)
                {
                    var p = authored.At(authored.seconds * t); var end = authored.At(authored.seconds);
                    var q = Facing(ha);
                    // Approved placeholder tolerance adjusts an authored endpoint by
                    // at most 8cm, retaining the clip's turning/climbing trajectory.
                    return from + q * new Vector3(p.x, p.y, p.z) + (to - from - q * new Vector3(end.x, end.y, end.z)) * Mathf.SmoothStep(0, 1, t);
                }
                if (step != null)
                {
                    var sample = step.At(t); var delta = to - from;
                    return from + Vector3.ProjectOnPlane(delta, Vector3.up) * sample.along + Vector3.up * (delta.y * sample.up);
                }
                if (kind == CatNavigation.Move.Walk) return Vector3.Lerp(from, to, t);
                if (profile != null)
                {
                    var d = to - from; var flat = Vector3.ProjectOnPlane(d, Vector3.up); var f = flat.normalized;
                    var front = profile.Front(profile.holdCatchRoot ? profile.catchPhase : Mathf.Clamp(t, profile.catchPhase, profile.gatheredPhase));
                    var catchRoot = to + (kind == CatNavigation.Move.Drop ? f * profile.Front(0).z : -f * profile.catchBack) - f * front.z - Vector3.up * front.y;
                    if (t < profile.catchPhase)
                    {
                        float u = Mathf.InverseLerp(profile.liftPhase, profile.catchPhase, t);
                        var delta = catchRoot - from;
                        return from + Vector3.ProjectOnPlane(delta, Vector3.up) * u + Vector3.up *
                            (delta.y * (kind == CatNavigation.Move.Drop ? u * u : 1 - (1 - u) * (1 - u)) + profile.apexLift * 4 * u * (1 - u));
                    }
                    return Vector3.Lerp(catchRoot, to, Mathf.SmoothStep(0, 1, Mathf.InverseLerp(profile.gatherStart, profile.gatheredPhase, t)));
                }
                float hop = Mathf.InverseLerp(.23f, .76f, t);
                var travel = to - from; float rise = travel.y;
                float along = rise >= 0 ? Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.25f, .90f, hop)) : Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0, .55f, hop));
                float vertical = rise >= 0 ? Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0, .65f, hop)) : Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.35f, 1, hop));
                return from + Vector3.ProjectOnPlane(travel, Vector3.up) * along + Vector3.up * (rise * vertical + lift * 4 * hop * (1 - hop));
            }
        }
        readonly Dictionary<TrainCar, OwnedCatCab> rooms = new Dictionary<TrainCar, OwnedCatCab>();
        readonly Dictionary<TrainCar, GameObject> interiors = new Dictionary<TrainCar, GameObject>();
        readonly Dictionary<TrainCar, GameObject> externals = new Dictionary<TrainCar, GameObject>();
        internal float Yaw;
        internal GameObject Ignore;
        internal int Heading(Vector3 direction) => CatNavigation.Heading(Quaternion.Euler(0, -Yaw, 0) * direction);
        internal Quaternion Facing(int heading) => Quaternion.LookRotation(Quaternion.Euler(0, Yaw, 0) * CatNavigation.Direction(heading));
        internal OwnedCatCab Room(TrainCar car)
        {
            if (!car) return null;
            // The game reloads a cab as the player comes and goes, so a held room can go stale.
            if (rooms.TryGetValue(car, out var known) && interiors[car] == car.loadedInterior && externals[car] == car.loadedExternalInteractables) return known;
            known?.Dispose();
            OwnedCatCab.TryCreate(car, out var room, out _);
            rooms[car] = room; interiors[car] = car.loadedInterior; externals[car] = car.loadedExternalInteractables;
            return room;
        }
        internal static bool Guide(Collider c)
        {
            if (!(c is BoxCollider) || c.name != "Collision" || c.bounds.size.y < .3f) return false;
            for (var t = c.transform; t; t = t.parent) if (t.name == "Ladders") return true;
            return false;
        }
        // The game moves [walkable] and [items] onto car.interior, which it syncs in LateUpdate.
        // Measuring against that frame keeps queries aligned with the colliders on a moving car.
        internal static Transform CarFrame(TrainCar car) => car.interior ? car.interior : car.transform;
        internal static bool Usable(Collider c) => c && c.enabled && !c.isTrigger && !OwnedCatCab.FallSafety(c) && !Guide(c);
        internal bool Inside(TrainCar car, Vector3 point)
        {
            var room = Room(car);
            if (room == null || room.ExteriorOnly || !room.InteriorReady) return false;
            var area = car.transform.Find("[internal area]")?.GetComponent<BoxCollider>();
            if (!area) return false;
            // The volume hangs off the car body; the point is measured from the walkable colliders' frame.
            var aligned = car.transform.TransformPoint(CarFrame(car).InverseTransformPoint(point));
            var p = area.transform.InverseTransformPoint(aligned + Vector3.up * .20f) - area.center;
            var half = area.size * .5f;
            return Mathf.Abs(p.x) < half.x && Mathf.Abs(p.y) < half.y && Mathf.Abs(p.z) < half.z;
        }
        internal CatNavigation.Place Anchor(Vector3 world, TrainCar car)
        {
            var frame = car ? CarFrame(car) : WorldMover.OriginShiftParent;
            return new CatNavigation.Place { frame = frame, local = frame ? frame.InverseTransformPoint(world) : world, car = car, inside = car && Inside(car, world) };
        }
        internal bool Support(CatNavigation.Place place, int heading)
        {
            if (place == null || !place.frame || !OwnedCatBody.Loaded(place.World)) return false;
            var q = Facing(heading);
            // A small planted patch supports narrow treads. It is the same rule
            // on ground, decks and interior furniture; the skin decides body room.
            foreach (var patch in new[] { Vector3.zero, Vector3.forward * .20f, Vector3.back * .20f, Vector3.right * .06f, Vector3.left * .06f })
            {
                bool planted = true;
                foreach (var offset in new[] { Vector3.zero, new Vector3(.055f, 0, .055f), new Vector3(-.055f, 0, .055f), new Vector3(.055f, 0, -.055f), new Vector3(-.055f, 0, -.055f) })
                {
                    bool found = false;
                    foreach (var h in Physics.RaycastAll(place.World + q * (patch + offset) + Vector3.up * .07f, Vector3.down, .14f, OwnedCatPhysics.Support, QueryTriggerInteraction.Ignore))
                        if (Usable(h.collider) && !Ignored(h.collider) && h.normal.y >= .82f && TrainCar.Resolve(h.collider.gameObject) == place.car && Mathf.Abs(h.point.y - place.World.y) <= .055f) { found = true; break; }
                    if (!found) { planted = false; break; }
                }
                if (planted) return true;
            }
            return false;
        }
        internal static bool IsDoor(OpenableControl control)
        {
            if (!control) return false;
            for (var t = control.transform; t && !t.GetComponent<TrainCar>(); t = t.parent)
            {
                if (t.name.IndexOf("window", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                if (t.name.IndexOf("door", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }
        static float Value(OpenableControl d)
        {
            var c = d ? d.GetComponent<ControlImplBase>() : null;
            return c ? d.closedAtZero ? c.Value : 1 - c.Value : 0;
        }
        internal static bool Open(OpenableControl d) => d && d.isActiveAndEnabled && Value(d) >= .20f;
        internal static Vector3 Threshold(TrainCar car, OpenableControl door)
        {
            var panel = door.transform.Find("colliders/bot")?.GetComponent<BoxCollider>();
            var center = door.transform.position;
            if (panel)
            {
                var offset = door.transform.InverseTransformPoint(panel.transform.TransformPoint(panel.center));
                center = door.transform.parent ? door.transform.parent.TransformPoint(door.transform.localPosition + offset) : center + offset;
            }
            if (car.cabTeleportDestination) center.y = car.cabTeleportDestination.transform.position.y;
            return center;
        }
        public void Dispose() { foreach (var room in rooms.Values) room?.Dispose(); rooms.Clear(); }
        bool Ignored(Collider c) => Ignore && c.transform.IsChildOf(Ignore.transform);
    }
}
