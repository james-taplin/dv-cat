using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DV.Openables;
using UnityEngine;
using Random = UnityEngine.Random;

namespace DVCat
{
    // Life on a vehicle: a route lookup over the measured surfaces and links, and a
    // mover in the vehicle's own coordinates. No raycasts, so a moving train or
    // switched-off colliders change nothing. Deboarding and reboarding are ordinary
    // route legs through the ground beside the vehicle.
    public sealed partial class OwnedCatBody
    {
        const float VehicleWalkSpeed = .47f, HurryWalkSpeed = .8f, GroundLegSpeed = 2.2f, MaxLinkRise = CatSurfaceMap.MaxGroundLeap + .15f;

        sealed class PlanLink { internal CatLink link; internal int fromMap, toMap; }
        sealed class PlanNode
        {
            internal int map; internal CatSurfaceMap.Patch patch; internal float cost, yaw; internal Vector3 at;
            internal PlanNode previous; internal PlanLink via; internal int order;
        }
        sealed class VehicleArea
        {
            internal readonly List<TrainCar> cars = new List<TrainCar>();
            internal readonly List<CatSurfaceMap> maps = new List<CatSurfaceMap>();
            internal readonly List<PlanLink> links = new List<PlanLink>();
            internal readonly Dictionary<long, List<PlanLink>> outgoing = new Dictionary<long, List<PlanLink>>();
            internal string couplings;
            internal static long Key(int map, CatSurfaceMap.Patch patch) => patch == null ? -1 : ((long)map << 20) | (uint)patch.id;
            internal Transform Frame(int index) => CatNavigationWorld.CarFrame(cars[index]);
        }
        enum LegType { Walk, GroundWalk, Link, DoorWait, StartActivity }
        sealed class Leg
        {
            internal LegType type; internal CatSurfaceMap map; internal CatSurfaceMap.Patch patch; internal TrainCar car, toCar;
            internal List<Vector3> path; internal int index; internal float? faceYaw; internal CatLink link; internal string door, activity; internal bool hurry;
            // 1.0.1: one planted-turn attempt per waypoint, and one for the final facing.
            internal int plantedAt = -1; internal bool facePlanted;
            // 1.0.2: whether this walk leg has walked yet, and fine steps used on it.
            internal bool walked; internal int fineSteps;
        }

        readonly Queue<Leg> legs = new Queue<Leg>();
        readonly Dictionary<CatLink, float> avoided = new Dictionary<CatLink, float>();
        readonly List<Vector3> visited = new List<Vector3>();
        CatSurfaceMap.Patch activityPatch;
        CatSurfaceMap.SurfaceCell lostAt;
        float noRouteTime;
        string lastPlanFailure;

        CatSurfaceMap CurrentMap => support.car ? CatVehicleMaps.Get(support.car, library) : null;
        void AddVisited(Vector3 local) { visited.Add(local); if (visited.Count > 12) visited.RemoveAt(0); }

        internal bool OnMapped(Vector3 world, TrainCar car)
        {
            var map = CatVehicleMaps.Get(car, library);
            return map != null && map.Nearest(CatNavigationWorld.CarFrame(car).InverseTransformPoint(world), .15f, .12f) != null;
        }

        VehicleArea cachedArea;

        // Rebuilt only when the coupling or a measured map changes.
        VehicleArea BuildArea(TrainCar primary)
        {
            string couplings = CatExplorationArea.Links(primary);
            if (cachedArea != null && cachedArea.cars[0] == primary && cachedArea.couplings == couplings)
            {
                bool same = true;
                for (int i = 0; i < cachedArea.cars.Count && same; i++) same = cachedArea.cars[i] && CatVehicleMaps.Get(cachedArea.cars[i], library) == cachedArea.maps[i];
                if (same) return cachedArea;
            }
            var area = new VehicleArea { couplings = couplings }; area.cars.Add(primary);
            foreach (var car in CatExplorationArea.Of(primary)) if (car != primary) area.cars.Add(car);
            foreach (var car in area.cars)
            {
                var map = CatVehicleMaps.Get(car, library);
                if (map == null) return null;
                area.maps.Add(map);
            }
            for (int m = 0; m < area.maps.Count; m++)
                foreach (var link in area.maps[m].Links) area.links.Add(new PlanLink { link = link, fromMap = m, toMap = m });
            for (int i = 0; i < area.cars.Count; i++)
                for (int j = 0; j < area.cars.Count; j++)
                    if (i != j) AddCouplingLinks(area, i, j);
            foreach (var p in area.links)
            {
                long key = VehicleArea.Key(p.fromMap, p.link.from);
                if (!area.outgoing.TryGetValue(key, out var list)) area.outgoing[key] = list = new List<PlanLink>();
                list.Add(p);
            }
            cachedArea = area;
            return area;
        }

        // Coupled tenders are joined at plan time, because the gap changes with the track.
        void AddCouplingLinks(VehicleArea area, int fromIndex, int toIndex)
        {
            Transform fromFrame = area.Frame(fromIndex), toFrame = area.Frame(toIndex);
            foreach (var from in area.maps[fromIndex].Patches.Where(p => !p.cab))
                foreach (var to in area.maps[toIndex].Patches.Where(p => !p.cab))
                {
                    CatLink best = null; float bestScore = float.PositiveInfinity;
                    foreach (var a in from.cells.Where(c => c.edge == 0).Where((c, i) => i % 3 == 0))
                    {
                        var aWorld = fromFrame.TransformPoint(a.Point);
                        foreach (var b in to.cells.Where(c => c.edge == 0).Where((c, i) => i % 3 == 0))
                        {
                            var delta = toFrame.TransformPoint(b.Point) - aWorld;
                            float flat = Vector3.ProjectOnPlane(delta, Vector3.up).magnitude, dy = Mathf.Abs(delta.y);
                            if (flat > .9f || dy > .34f || flat + dy >= bestScore || flat < .02f) continue;
                            bestScore = flat + dy;
                            var direction = fromFrame.InverseTransformDirection(delta); direction.y = 0;
                            float yaw = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
                            best = new CatLink { kind = flat <= .22f && dy <= .18f ? CatLinkKind.WalkOver : CatLinkKind.Hop, from = from, to = to, a = a.Point, b = b.Point, yaw = yaw, endYaw = yaw, cost = 2 };
                        }
                    }
                    if (best != null) area.links.Add(new PlanLink { link = best, fromMap = fromIndex, toMap = toIndex });
                }
        }

        bool DoorOpen(TrainCar car, string name)
        {
            return CatNavigationWorld.Open(CatVehicleMaps.Door(car, name));
        }

        // Links are in the vehicle's own frame, so speed doesn't change them. Off the cab the cat
        // only jumps about on a moving train when it has a reason to get somewhere.
        bool MayJumpWhileMoving(CatLink l) => l.from != null && l.to != null && (l.from.cab && l.to.cab || SeekingCab || intent.called);

        bool LinkAllowed(VehicleArea area, PlanLink p, bool assumeDoorsOpen, bool cabOnly, bool exteriorOnly)
        {
            var l = p.link;
            if (avoided.TryGetValue(l, out float until) && until > clock) return false;
            var car = area.cars[p.fromMap]; bool moving = Mathf.Abs(car.GetForwardSpeed()) > .05f;
            if ((l.kind == CatLinkKind.Board || l.kind == CatLinkKind.Deboard) && moving) return false;
            bool staysInCab = l.from != null && l.to != null && l.from.cab && l.to.cab;
            if (moving && (l.kind == CatLinkKind.Leap || l.kind == CatLinkKind.Drop) && !MayJumpWhileMoving(l)) return false;
            if (cabOnly && !staysInCab) return false;
            // 1.1.3: console ban. In the cab only walks and single steps, never onto a surface more than
            // a step above the cab floor; a cat already up high may still take a way down.
            if (cabOnly && ConsoleBanned)
            {
                var fromMap = area.maps[p.fromMap]; var toMap = area.maps[p.toMap];
                bool wayDown = Raised(fromMap, l.from) && l.to.y < l.from.y;
                bool smallStep = l.kind == CatLinkKind.WalkOver || l.kind == CatLinkKind.StepUp || l.kind == CatLinkKind.StepDown;
                if (!wayDown && (!smallStep || Raised(toMap, l.to))) return false;
            }
            if (exteriorOnly && l.to != null && l.to.cab) return false;
            if (l.door != null && !assumeDoorsOpen && !DoorOpen(car, l.door)) return false;
            return true;
        }

        // Ground distance, going round the end of the vehicle if the spot is on its far side.
        float GroundRouteLength(Vector3 from, Vector3 to, CatSurfaceMap map, Transform frame, List<Vector3> waypoints)
        {
            var a = frame.InverseTransformPoint(from); var b = frame.InverseTransformPoint(to);
            float halfWidth = map.Patches.Max(p => Mathf.Max(Mathf.Abs(p.min.x), Mathf.Abs(p.max.x))) + .5f;
            if (Mathf.Sign(a.x) == Mathf.Sign(b.x) || Mathf.Abs(a.x) < halfWidth * .5f || Mathf.Abs(b.x) < halfWidth * .5f)
                return Vector3.ProjectOnPlane(to - from, frame.up).magnitude;
            float zLow = map.Patches.Min(p => p.min.z) - .8f, zHigh = map.Patches.Max(p => p.max.z) + .8f;
            float Around(float end) => Mathf.Abs(a.z - end) + Mathf.Abs(b.z - end) + Mathf.Abs(a.x - b.x);
            float z = Around(zLow) <= Around(zHigh) ? zLow : zHigh;
            if (waypoints != null) { waypoints.Add(new Vector3(a.x, 0, z)); waypoints.Add(new Vector3(b.x, 0, z)); }
            return Around(z);
        }

        Dictionary<long, PlanNode> Reach(VehicleArea area, int startMap, CatSurfaceMap.Patch startPatch, Vector3 at, float yaw, Func<PlanLink, bool> allow)
        {
            int order = 0;
            var first = new PlanNode { map = startMap, patch = startPatch, at = at, yaw = yaw };
            var nodes = new Dictionary<long, PlanNode> { [VehicleArea.Key(startMap, startPatch)] = first };
            var open = new SortedSet<PlanNode>(NodeOrder) { first };
            while (open.Count > 0)
            {
                var here = open.Min; open.Remove(here);
                long hereKey = VehicleArea.Key(here.map, here.patch);
                if (nodes[hereKey] != here) continue;
                // The ground is one node shared by every vehicle in the area.
                if (!area.outgoing.TryGetValue(hereKey, out var candidates)) continue;
                foreach (var p in candidates)
                {
                    var l = p.link;
                    if (!allow(p)) continue;
                    float step;
                    if (here.patch == null) step = GroundRouteLength(here.at, area.Frame(p.fromMap).TransformPoint(l.a), area.maps[p.fromMap], area.Frame(p.fromMap), null) / GroundLegSpeed;
                    else step = Vector3.Distance(here.at, l.a) / VehicleWalkSpeed + Mathf.Abs(Mathf.DeltaAngle(here.yaw, l.yaw)) / 180f * .6f;
                    float cost = here.cost + step + l.cost;
                    long key = VehicleArea.Key(p.toMap, l.to);
                    if (nodes.TryGetValue(key, out var known) && known.cost <= cost) continue;
                    var node = new PlanNode { map = p.toMap, patch = l.to, cost = cost, yaw = l.endYaw, at = l.to == null ? area.Frame(p.fromMap).TransformPoint(l.b) : l.b, previous = here, via = p, order = ++order };
                    nodes[key] = node; open.Add(node);
                }
            }
            return nodes;
        }

        static readonly Comparer<PlanNode> NodeOrder = Comparer<PlanNode>.Create((x, y) => x.cost != y.cost ? x.cost.CompareTo(y.cost) : x.order.CompareTo(y.order));

        static List<PlanLink> RouteTo(PlanNode node)
        {
            var route = new List<PlanLink>();
            for (var n = node; n.via != null; n = n.previous) route.Add(n.via);
            route.Reverse();
            return route;
        }

        void QueueRoute(VehicleArea area, PlanNode start, List<PlanLink> route, Vector3? finish, string activity, bool hurry)
        {
            legs.Clear(); boardStall.RoutePlanned(); callStall.RoutePlanned();
            var at = start.at; var patch = start.patch; int map = start.map;
            foreach (var p in route)
            {
                var l = p.link; int fromMap = p.fromMap; var frame = area.Frame(fromMap);
                if (patch == null)
                {
                    var waypoints = new List<Vector3>();
                    GroundRouteLength(at, frame.TransformPoint(l.a), area.maps[fromMap], frame, waypoints);
                    waypoints.Add(l.a);
                    legs.Enqueue(new Leg { type = LegType.GroundWalk, car = area.cars[fromMap], map = area.maps[fromMap], path = waypoints, faceYaw = l.yaw, link = l, hurry = hurry });
                }
                else legs.Enqueue(new Leg { type = LegType.Walk, car = area.cars[fromMap], map = area.maps[fromMap], patch = patch, path = area.maps[fromMap].WalkPath(patch, at, l.a), faceYaw = l.yaw, hurry = hurry });
                legs.Enqueue(new Leg { type = LegType.Link, car = area.cars[fromMap], toCar = area.cars[p.toMap], map = area.maps[fromMap], link = l, door = l.door });
                patch = l.to; at = l.to == null ? frame.TransformPoint(l.b) : l.b; map = p.toMap;
            }
            if (patch != null && finish.HasValue)
                legs.Enqueue(new Leg { type = LegType.Walk, car = area.cars[map], map = area.maps[map], patch = patch, path = area.maps[map].WalkPath(patch, at, finish.Value), hurry = hurry });
            if (activity != null) legs.Enqueue(new Leg { type = LegType.StartActivity, activity = activity });
        }

        void JournalRoute(string purpose, List<PlanLink> route, float cost)
        {
            lastPlanFailure = null;
            Journal("ROUTE " + purpose + " cost=" + cost.ToString("F1") + " links: " + (route.Count == 0 ? "none" : string.Join(" ", route.Select(p => p.link.kind + (p.link.ladder ? "*" : "") + (p.link.door != null ? "[" + p.link.door + "]" : "")).ToArray())));
        }

        void JournalNoRoute(string purpose)
        {
            if (lastPlanFailure == purpose) return;
            lastPlanFailure = purpose;
            Journal("NO ROUTE " + purpose);
        }

        // 1.1.3: the cat lives in a cab, where the cab temperament and console ban apply.
        bool CabResident => Intent == Intention.StayCab && support != null && support.car;
        static bool ConsoleBanned => Main.Settings.CatConsoleBan;
        // One StepUp's largest rise, with a little measuring tolerance.
        internal const float ConsoleRise = .38f;

        // The cab floor is its largest cab surface; anything more than a step above it counts as the console.
        internal static bool Raised(CatSurfaceMap map, CatSurfaceMap.Patch patch)
        {
            if (map == null || patch == null || !patch.cab) return false;
            CatSurfaceMap.Patch floor = null;
            foreach (var p in map.Patches) if (p.cab && (floor == null || p.area > floor.area)) floor = p;
            return floor != null && patch.y > floor.y + ConsoleRise;
        }

        static IEnumerable<CatSurfaceMap.Patch> FloorPatches(CatSurfaceMap map)
        {
            var cab = map.Patches.Where(p => p.cab).ToList();
            if (cab.Count == 0) return cab;
            float largest = cab.Max(p => p.area);
            return cab.Where(p => p.area >= largest * .4f);
        }

        // Pick a spot on a surface that isn't right at its edge, and hasn't been visited lately.
        Vector3 ChooseSpot(CatSurfaceMap.Patch patch, Vector3 from, float maximum = 5f)
        {
            int wanted = Mathf.Min(2, patch.cells.Max(c => c.edge));
            var usable = patch.cells.Where(c => c.edge >= wanted).ToList();
            var best = usable[0].Point; float bestScore = float.NegativeInfinity;
            for (int i = 0; i < 12; i++)
            {
                var point = usable[Random.Range(0, usable.Count)].Point;
                float distance = Vector3.Distance(point, from);
                if (distance > maximum) continue;
                float novelty = visited.Count == 0 ? 3 : visited.Min(v => Vector3.Distance(v, point));
                float score = Mathf.Min(novelty, 3) + Mathf.Min(distance, 2) + Random.value;
                if (score > bestScore) { bestScore = score; best = point; }
            }
            return best;
        }

        // -------- Decisions --------

        void DecideOnVehicle(CatSurfaceMap map)
        {
            var car = support.car; var frame = CatNavigationWorld.CarFrame(car);
            var local = frame.InverseTransformPoint(transform.position);
            var cell = map.Nearest(local, .3f, .15f);
            if (cell == null)
            {
                if (lostAt == null) Journal("VEHICLE standing off the measured surfaces at local " + local.ToString("F2"));
                lostAt = new CatSurfaceMap.SurfaceCell(); wait = 2; return;
            }
            lostAt = null;
            var area = BuildArea(car);
            if (area == null)
            {
                // Coupled vehicles are still being measured.
                if (Intent == Intention.Follow || SeekingCab) SetStatus(MeasuringStatus);
                wait = .2f; return;
            }
            if (Status == MeasuringStatus) SetStatus("Choosing a route");
            float yaw = Quaternion.Inverse(frame.rotation).eulerAngles.y + transform.eulerAngles.y;
            var start = new PlanNode { map = 0, patch = cell.patch, at = local, yaw = yaw };
            if (Intent == Intention.Follow) { PlanToGround(area, start); return; }
            if (SeekingCab) { PlanToCab(area, start, true); return; }
            bool cabOnly = Intent == Intention.StayCab;
            // 1.1.3: with the console banned, a cat already up there makes its way down first.
            bool descend = cabOnly && ConsoleBanned && Raised(map, cell.patch);
            float temperament = CatCabTemperament.Value;
            // Outside the cab, moving or resting turn and turn about; in the cab the temperament decides.
            bool activityTurn = cabOnly ? Random.value >= CatCabTemperament.WalkChance(temperament) : activityDecisions++ % 2 == 1;
            if (activityTurn && !descend && cell.edge >= 2)
            {
                string choice = cabOnly ? CatCabTemperament.Pick(temperament) : AutomaticActivities[activityChoice++ % AutomaticActivities.Length];
                if (choice.StartsWith("Rub")) { if (Separation < 3 && BeginVehicleRub(choice, map, cell.patch)) return; }
                // On a running board a turn on the spot would leave it facing across, into the body.
                else if (!(cell.patch.Narrow && choice.StartsWith("StepTurn"))) { StartGroundActivity(choice); return; }
            }
            // Exploring stays up on the vehicle; only now and then does the cat use the ground to get about.
            bool viaGround = !cabOnly && Random.value < .12f;
            var reachable = Reach(area, 0, cell.patch, local, yaw, p => LinkAllowed(area, p, false, cabOnly, !cabOnly) && (viaGround || (p.link.kind != CatLinkKind.Board && p.link.kind != CatLinkKind.Deboard)));
            var places = reachable.Values.Where(n => n.patch != null && (!cabOnly || n.patch.cab) && (cabOnly || !n.patch.cab)
                && !(cabOnly && ConsoleBanned && Raised(area.maps[n.map], n.patch))).ToList();
            var others = places.Where(n => n.patch != cell.patch && n.patch.area >= .05f).ToList();
            if (descend && others.Count == 0)
            {
                if (TryCabFallback(car)) { Journal("FALLBACK teleported to the cab floor: console banned and no way down"); return; }
                wait = Random.Range(2f, 5f); return;
            }
            if (places.Count == 0) { wait = Random.Range(2f, 5f); return; }
            PlanNode target;
            bool roomHere = cell.patch.area >= .6f;
            if (others.Count > 0 && (descend || !roomHere || Random.value < .35f))
            {
                // Nearer surfaces are likelier, but anywhere reachable can be chosen.
                float total = others.Sum(n => 1f / (2f + n.cost));
                float roll = Random.value * total; target = others[others.Count - 1];
                foreach (var node in others) { roll -= 1f / (2f + node.cost); if (roll <= 0) { target = node; break; } }
            }
            else target = reachable.Values.First(n => n.patch == cell.patch && n.map == 0);
            var spot = ChooseSpot(target.patch, target.at);
            var route = RouteTo(target);
            if (route.Count == 0 && Vector3.Distance(spot, local) < .25f) { wait = Random.Range(1f, 3f); return; }
            JournalRoute(cabOnly ? "cab" : "exterior", route, target.cost);
            QueueRoute(area, start, route, spot, null, false);
        }

        bool PlanToGround(VehicleArea area, PlanNode start)
        {
            var reachable = Reach(area, start.map, start.patch, start.at, start.yaw, p => LinkAllowed(area, p, false, false, false));
            if (!reachable.TryGetValue(-1, out var ground)) { JournalNoRoute("to ground"); wait = 2; return false; }
            var route = RouteTo(ground);
            JournalRoute("to ground", route, ground.cost);
            QueueRoute(area, start, route, null, null, true);
            return true;
        }

        bool PlanToCab(VehicleArea area, PlanNode start, bool hurry)
        {
            var homeIndex = area.cars.FindIndex(c => c.cabTeleportDestination && area.maps[area.cars.IndexOf(c)].Patches.Any(p => p.cab));
            if (homeIndex < 0) { JournalNoRoute("to cab: no cab on this vehicle"); wait = 2; return false; }
            var floors = new HashSet<CatSurfaceMap.Patch>(FloorPatches(area.maps[homeIndex]));
            bool IsFloor(PlanNode n) => n.map == homeIndex && n.patch != null && floors.Contains(n.patch);
            var open = Reach(area, start.map, start.patch, start.at, start.yaw, p => LinkAllowed(area, p, false, false, false)).Values.Where(IsFloor).OrderBy(n => n.cost).FirstOrDefault();
            if (open != null)
            {
                noRouteTime = 0;
                var route = RouteTo(open);
                JournalRoute("to cab", route, open.cost);
                QueueRoute(area, start, route, ChooseSpot(open.patch, open.at, 2.5f), null, hurry);
                return true;
            }
            // Doors closed: go and wait beside the one on the best route.
            var blocked = Reach(area, start.map, start.patch, start.at, start.yaw, p => LinkAllowed(area, p, true, false, false)).Values.Where(IsFloor).OrderBy(n => n.cost).FirstOrDefault();
            if (blocked == null)
            {
                JournalNoRoute("to cab"); wait = 2; noRouteTime += 2;
                if (noRouteTime >= 30 && TryCabFallback(area.cars[homeIndex])) Journal("FALLBACK teleported into cab: no route found");
                return false;
            }
            noRouteTime = 0;
            var full = RouteTo(blocked);
            int firstDoor = full.FindIndex(p => p.link.door != null);
            if (firstDoor < 0) return false;
            var doorLink = full[firstDoor].link;
            var before = full.Take(firstDoor).ToList();
            var outside = area.maps[full[firstDoor].fromMap];
            var stance = outside.Walked(doorLink.from, doorLink.a, -(Quaternion.Euler(0, doorLink.yaw, 0) * Vector3.forward), .7f);
            JournalRoute("to closed door " + doorLink.door, before, blocked.cost);
            QueueRoute(area, start, before, stance, null, hurry);
            legs.Enqueue(new Leg { type = LegType.DoorWait, car = area.cars[full[firstDoor].fromMap], door = doorLink.door, faceYaw = doorLink.yaw, map = outside, patch = doorLink.from });
            return true;
        }

        bool BeginVehicleRub(string name, CatSurfaceMap map, CatSurfaceMap.Patch patch)
        {
            var player = PlayerManager.PlayerTransform;
            if (!player || Vector3.Distance(player.position, transform.position) > 3.5f) return false;
            var frame = support.frame;
            var heading = Vector3.ProjectOnPlane(player.position - transform.position, frame.up);
            if (heading.sqrMagnitude < .01f) return false;
            heading.Normalize();
            var approach = library.Retained.Motions["Affection" + name + "_Approach"];
            var target = frame.InverseTransformPoint(player.position + Vector3.Cross(frame.up, heading) * (name == "RubLeft" ? .145f : -.145f) - heading * (.24f + approach.At(approach.seconds).z));
            var local = frame.InverseTransformPoint(transform.position);
            target.y = local.y;
            if (map.FindOn(patch, target) == null) return false;
            var localHeading = frame.InverseTransformDirection(heading);
            legs.Clear();
            legs.Enqueue(new Leg { type = LegType.Walk, car = support.car, map = map, patch = patch, path = map.WalkPath(patch, local, target), faceYaw = Mathf.Atan2(localHeading.x, localHeading.z) * Mathf.Rad2Deg });
            legs.Enqueue(new Leg { type = LegType.StartActivity, activity = name });
            rubAligned = true;
            return true;
        }

        // -------- Each frame --------

        void TickVehicle(float dt)
        {
            if (!Visual.activeSelf) Visual.SetActive(true);
            var map = CurrentMap;
            if (map == null) { Sample("CatSimple_Idle_1", clock, dt); SetStatus(MeasuringStatus); return; }
            if (legs.Count > 0 && legs.Peek().type == LegType.DoorWait) { TickDoorWait(legs.Peek(), dt); return; }
            if (TickLocalTask(dt)) return;
            if (requestedActivity != null)
            {
                string name = requestedActivity; requestedActivity = null;
                var cell = map.Nearest(support.frame.InverseTransformPoint(transform.position), .3f, .15f);
                if (name.StartsWith("Rub")) { if (cell == null || !BeginVehicleRub(name, map, cell.patch)) DebugResultSet("Rub needs the player close by"); }
                else StartGroundActivity(name);
                return;
            }
            if (legs.Count > 0) { TickLeg(legs.Peek(), dt); return; }
            if (alignPending && AlignAlongBoard(map)) return;
            bool purposeful = Intent == Intention.Follow || SeekingCab;
            wait -= dt;
            if (wait > 0 && !purposeful)
            {
                var cell = map.Nearest(support.frame.InverseTransformPoint(transform.position), .3f, .15f);
                VehicleRest(dt, cell != null && cell.edge >= 2);
                return;
            }
            if (wait > 0) { Sample("CatSimple_Idle_1", clock, dt); return; }
            DecideOnVehicle(map);
        }

        void VehicleRest(float dt, bool roomy)
        {
            settledFor += dt;
            var player = PlayerManager.PlayerTransform;
            bool attentive = settledFor >= 8f && player && Separation < 8f;
            Attention(dt, 1f, false, attentive);
            if (attentive) { Sample("Gate_Loaf", 0, dt); SetStatus("Watching nearby"); return; }
            if (roomy && MaybeSitDown(dt, wait >= 7f, wait - 5.4f)) return;
            Sample("CatSimple_Idle_1", clock, dt);
            SetStatus("Resting");
        }

        void TickLeg(Leg leg, float dt)
        {
            switch (leg.type)
            {
                case LegType.Walk: TickWalkLeg(leg, dt); break;
                case LegType.GroundWalk: TickGroundLeg(leg, dt); break;
                case LegType.Link: StartLink(leg); break;
                case LegType.StartActivity:
                    legs.Dequeue();
                    StartGroundActivity(leg.activity);
                    break;
            }
        }

        // Walks in the vehicle's own frame, reading height from the measured surface.
        void TickWalkLeg(Leg leg, float dt)
        {
            var local = transform.localPosition;
            if (leg.index >= leg.path.Count) { if (!FaceYaw(leg, dt)) return; FinishLeg(); return; }
            var target = leg.path[leg.index]; target.y = local.y;
            var delta = target - local;
            if (delta.magnitude < .03f) { leg.index++; return; }
            // A last few centimetres from a standstill: the approved fine steps, not a walk cycle.
            if (!leg.walked && leg.index == leg.path.Count - 1 && delta.magnitude <= FineStepReach && leg.fineSteps < 2 && !leg.hurry)
            {
                leg.fineSteps++;
                if (FineStep(Quaternion.Inverse(transform.localRotation) * delta, "to line up")) return;
            }
            var desired = Quaternion.LookRotation(delta);
            float yaw = Mathf.DeltaAngle(transform.localEulerAngles.y, desired.eulerAngles.y);
            // A big turn from a standstill is stepped round with the planted turns, not skated on the walk.
            // 1.0.5: from a standstill a smaller turn is one shuffle; once walking, small bends are simply steered.
            if (leg.plantedAt != leg.index && !leg.hurry && (Mathf.Abs(yaw) >= PlantedTurnMin || !leg.walked && Mathf.Abs(yaw) >= SmallTurnMin))
            {
                leg.plantedAt = leg.index;
                if (PlantedTurn(yaw, "to walk on")) return;
            }
            transform.localRotation = Quaternion.RotateTowards(transform.localRotation, desired, 140f * dt);
            float align = Mathf.Clamp01(1f - Quaternion.Angle(transform.localRotation, desired) / 40f);
            float speed = leg.hurry ? HurryWalkSpeed : VehicleWalkSpeed;
            float distance = Mathf.Min(delta.magnitude, speed * align * dt);
            var next = local + delta.normalized * distance;
            var cell = leg.map.FindOn(leg.patch, next) ?? leg.map.Nearest(next, .15f, .15f);
            if (cell != null) next.y = Mathf.MoveTowards(local.y, cell.y, .8f * dt);
            transform.localPosition = next;
            if (distance > .001f) leg.walked = true;
            SyncGroundSupport();
            settledFor = 0;
            groundGaitTime += Mathf.Max(distance, Mathf.Abs(yaw) * Mathf.Deg2Rad * .13f * dt) / NativeWalkSpeed;
            posePlayer.SetSteering(yaw);
            Sample("CatSimple_Walk_F_RM", groundGaitTime, dt);
            SetStatus(support.inside ? "Walking about the cab" : "Exploring the vehicle");
        }

        bool FaceYaw(Leg leg, float dt)
        {
            if (!leg.faceYaw.HasValue) return true;
            var desired = Quaternion.Euler(0, leg.faceYaw.Value, 0);
            float angle = Quaternion.Angle(transform.localRotation, desired);
            if (!leg.facePlanted && angle >= SmallTurnMin && !leg.hurry)
            {
                leg.facePlanted = true;
                if (PlantedTurn(Mathf.DeltaAngle(transform.localEulerAngles.y, leg.faceYaw.Value), "to face the way on")) return false;
            }
            if (angle < 2f) { transform.localRotation = desired; return true; }
            float step = Mathf.Min(angle, 120f * dt);
            transform.localRotation = Quaternion.RotateTowards(transform.localRotation, desired, 120f * dt);
            groundGaitTime += step * Mathf.Deg2Rad * .13f / NativeWalkSpeed;
            Sample("CatSimple_Walk_F_RM", groundGaitTime, dt);
            return false;
        }

        // For the lab: one measured link from where the cat stands, optionally followed by a walk
        // (map-local points), then whatever the cat decides next.
        internal void QueueForLab(CatLink link, TrainCar car, CatSurfaceMap map, List<Vector3> walk = null, CatSurfaceMap.Patch walkPatch = null, bool hurry = false)
        {
            CancelPlan(); wait = 0;
            if (link != null) legs.Enqueue(new Leg { type = LegType.Link, car = car, toCar = car, link = link });
            if (walk != null) legs.Enqueue(new Leg { type = LegType.Walk, car = car, map = map, patch = walkPatch, path = walk, hurry = hurry });
        }

        void FinishLeg() { legs.Dequeue(); if (legs.Count == 0) { AddVisited(support.car ? support.local : Vector3.zero); wait = CabResident ? CatCabTemperament.Pause(CatCabTemperament.Value) : Random.Range(4f, 11f); Capture(); alignPending = true; } }

        // The cab test uses the measured surface, so a paw over the volume's edge doesn't count as leaving.
        CatNavigation.Place AnchorOnVehicle(Vector3 point, TrainCar car)
        {
            var place = world.Anchor(point, car);
            var map = car ? CatVehicleMaps.Get(car, library) : null;
            var cell = map?.Nearest(place.local, .3f, .15f);
            if (cell != null) place.inside = cell.cab && (!map.DoorsKnown || car.loadedInterior);
            return place;
        }

        void TickGroundLeg(Leg leg, float dt)
        {
            var frame = CatNavigationWorld.CarFrame(leg.car);
            if (leg.index >= leg.path.Count)
            {
                // Ground facing is measured against the vehicle frame the leap uses.
                var desired = frame.rotation * Quaternion.Euler(0, leg.faceYaw ?? 0, 0);
                desired = Quaternion.LookRotation(Vector3.ProjectOnPlane(desired * Vector3.forward, Vector3.up));
                float angle = Quaternion.Angle(transform.rotation, desired);
                if (angle > 2f)
                {
                    transform.rotation = Quaternion.RotateTowards(transform.rotation, desired, 140f * dt);
                    groundGaitTime += Mathf.Min(angle, 140f * dt) * Mathf.Deg2Rad * .13f / NativeWalkSpeed;
                    Sample("CatSimple_Walk_F_RM", groundGaitTime, dt);
                    SetStatus("Lining up to jump");
                    return;
                }
                transform.rotation = desired;
                legs.Dequeue();
                return;
            }
            var target = frame.TransformPoint(leg.path[leg.index]); target.y = transform.position.y;
            float separation = Vector3.ProjectOnPlane(target - transform.position, Vector3.up).magnitude;
            bool last = leg.index == leg.path.Count - 1;
            // Corners are passed through; only the launch point is stopped at.
            if (separation <= (last ? .07f : .3f)) { if (last) loco.Halt(); leg.index++; return; }
            float beyond = 0;
            for (int i = leg.index; i + 1 < leg.path.Count; i++) beyond += Vector3.ProjectOnPlane(leg.path[i + 1] - leg.path[i], Vector3.up).magnitude;
            if (TickStepClear(dt)) return;
            lastClearanceCar = null;
            TickGroundFollow(dt, target, separation, .04f, false, null, beyond);
            // Pressed against a vehicle's body, retrying the same approach only fails again: step clear first.
            // Once per approach: if the same link presses it against the body again, it is avoided as before.
            bool repeat = leg.link != null && leg.link == stepClearedLink && clock < stepClearedUntil;
            if (groundBlocked > .75f && lastClearanceCar && !repeat && FindClearSpot(lastClearanceCar, out var clear))
            {
                stepClearedLink = leg.link; stepClearedUntil = clock + 30;
                Journal("GROUND pressed against " + lastClearanceCar.name + "; stepping clear " + Vector3.Distance(transform.position, clear).ToString("F2") + " m");
                stepClearTo = clear; stepClearFor = 0; groundBlocked = 0; loco.Halt();
                return;
            }
            if (groundBlocked > 2f)
            {
                Journal("BOARD ground route blocked; trying another way");
                if (leg.link != null) avoided[leg.link] = clock + 45;
                groundBlocked = 0; CancelPlan(); boardStall.RoutePlanned(); // a way that turned out shut counts as a failed try
            }
        }

        // Starts a measured link from wherever the cat actually is, with live ground height.
        void StartLink(Leg leg)
        {
            var l = leg.link; var fromCar = leg.car; var toCar = leg.toCar ?? leg.car;
            var fromFrame = CatNavigationWorld.CarFrame(fromCar); var toFrame = CatNavigationWorld.CarFrame(toCar);
            bool stationary = Mathf.Abs(fromCar.GetForwardSpeed()) <= .05f;
            string refusal = null;
            if ((l.kind == CatLinkKind.Board || l.kind == CatLinkKind.Deboard) && !stationary) refusal = "vehicle moving";
            else if (!stationary && l.Airborne && !MayJumpWhileMoving(l)) refusal = "vehicle moving";
            else if (l.door != null && !DoorOpen(fromCar, l.door)) refusal = "door " + l.door + " closed";
            CatNavigation.Place a = null, b = null;
            if (refusal == null)
            {
                a = world.Anchor(transform.position, support.car);
                if (l.to != null) b = AnchorOnVehicle(toFrame.TransformPoint(l.b), toCar);
                else
                {
                    var flat = toFrame.TransformPoint(l.b);
                    if (GroundBelow(flat, transform.position.y + .3f, out var floor)) b = world.Anchor(floor, null);
                    else refusal = "no ground to land on";
                }
            }
            if (refusal == null)
            {
                float rise = b.World.y - a.World.y;
                if (l.kind == CatLinkKind.Board && rise > (l.ladder || l.vertical ? MaxLinkRise : CatSurfaceMap.MaxPlainGroundLeap + .15f)) refusal = "leap too high from this ground (" + rise.ToString("F2") + " m)";
                if (l.kind == CatLinkKind.Deboard && -rise > CatSurfaceMap.MaxDrop + .15f) refusal = "drop too far to this ground (" + (-rise).ToString("F2") + " m)";
                if (l.kind == CatLinkKind.Board && rise < .1f) refusal = "ground is level with the landing";
                // A coupling is measured once, and the gap changes on curves.
                if (leg.toCar && leg.toCar != leg.car && Vector3.ProjectOnPlane(b.World - transform.position, Vector3.up).magnitude > 1.1f) refusal = "coupling gap has moved";
            }
            if (refusal != null)
            {
                Journal("LINK refused " + l.kind + ": " + refusal);
                avoided[l] = clock + 30;
                CancelPlan(); wait = .2f;
                return;
            }
            legs.Dequeue();
            var motion = CatSurfaceMap.BuildMotion(l, a, b, fromFrame, library);
            ChooseLanding(motion, b);
            if (l.kind != CatLinkKind.WalkOver) ClearExpression();
            active = new CatNavigation.Edge { clip = motion.clip, seconds = motion.seconds, contract = motion, move = motion.kind };
            activeTime = 0;
            transform.SetParent(a.frame, true); RememberSafe();
            Journal("LINK " + l.kind + (l.ladder ? " ladder" : "") + " clip=" + motion.clip + " rise=" + (b.World.y - a.World.y).ToString("F2") + " seconds=" + motion.seconds.ToString("F2") + (motion.landing != null ? " landing=" + motion.landing.name : ""));
            SetStatus(l.kind + (b.car ? b.inside ? " into the cab" : " on the vehicle" : " to the ground"));
        }

        static readonly Vector3[] GroundBelowProbes = { Vector3.zero, Vector3.right * .12f, Vector3.left * .12f, Vector3.forward * .12f, Vector3.back * .12f };
        static bool GroundBelow(Vector3 at, float top, out Vector3 floor)
        {
            floor = at;
            // Rail flanges and crossing lips are steep underfoot, so try just beside them too.
            foreach (var offset in GroundBelowProbes)
            {
                int count = Physics.RaycastNonAlloc(new Vector3(at.x + offset.x, top + .1f, at.z + offset.z), Vector3.down, groundRays, CatSurfaceMap.MaxDrop + 3.5f, OwnedCatPhysics.GroundSupport, QueryTriggerInteraction.Ignore);
                int nearest = -1;
                for (int i = 0; i < count; i++)
                    if ((nearest < 0 || groundRays[i].distance < groundRays[nearest].distance) && !TrainCar.Resolve(groundRays[i].collider.gameObject)) nearest = i;
                if (nearest < 0) continue;
                if (groundRays[nearest].normal.y >= SlopeNormal && Loaded(groundRays[nearest].point)) { floor = new Vector3(at.x, groundRays[nearest].point.y, at.z); return true; }
            }
            return false;
        }

        // Stand landings when the cat stops after the jump. After a drop of about the authored
        // 1 m onto a vehicle surface, with the walk carrying on straight ahead on the same surface,
        // the drop flows into the walk (or the run, when hurrying) through the approved exits.
        // HopLandingToWalk/ToRun are still provisional, awaiting James's review, so are not used.
        void ChooseLanding(CatNavigationWorld.Motion motion, CatNavigation.Place b)
        {
            var retained = library.Retained; if (retained == null || motion.tightDrop) return;
            var next = legs.Count > 0 ? legs.Peek() : null;
            bool stops = next == null || next.type == LegType.DoorWait || next.type == LegType.StartActivity;
            string stand = motion.clip == "Hop" ? "HopLandingToStand" : motion.clip == "DropDown" ? "DropLandingToStand" : motion.clip == "HighLadderJump" ? "HighLadderLandingToStand" : null;
            if (stops)
            {
                if (stand != null && retained.Motions.TryGetValue(stand, out var settle)) motion.landing = settle;
                return;
            }
            if (motion.clip != "DropDown" || next.type != LegType.Walk || !b.car || next.path == null || next.path.Count == 0) return;
            float height = motion.a.World.y - b.World.y;
            if (height < .85f || height > 1.15f) return;
            string exitName = next.hurry ? "DropLandingToRun" : "DropLandingToWalk";
            if (!retained.Motions.TryGetValue(exitName, out var exit)) return;
            var end = exit.At(exit.seconds);
            var frame = b.frame; var landLocal = frame.InverseTransformPoint(b.World);
            var forward = Vector3.ProjectOnPlane(frame.InverseTransformDirection(b.World - motion.a.World), Vector3.up).normalized;
            // The exit lands this far past where the drop would have, then walks on.
            float carry = end.z;
            var target = next.path[next.path.Count - 1]; var along = Vector3.ProjectOnPlane(target - landLocal, Vector3.up);
            if (along.magnitude < carry + .3f || Vector3.Angle(along, forward) > 25f) return;
            var finish = next.map?.Nearest(landLocal + forward * carry, .05f, .1f);
            if (finish == null || next.patch != null && finish.patch != next.patch) return;
            motion.landing = exit; motion.landingTakesRoot = true;
        }

        void AdvanceTrusted(CatNavigationWorld.Motion motion, float dt)
        {
            float next = Mathf.Min(1, (activeTime + dt) / active.seconds);
            activeTime = next * active.seconds;
            float phase = motion.Phase(next);
            float clipTime = phase * library.Clips[active.clip].length;
            var landing = motion.landing;
            if (landing != null && motion.landingClock < 0 && clipTime >= landing.entrySeconds)
            {
                motion.landingClock = 0;
                // In the vehicle's own frame, so a moving train carries the landing with it.
                var parent = transform.parent;
                motion.landingFrom = transform.localPosition;
                var facing = parent ? parent.InverseTransformDirection(transform.forward) : transform.forward;
                motion.landingFacing = Quaternion.LookRotation(Vector3.ProjectOnPlane(facing, Vector3.up));
                // The exit's fall is authored for 1 m; it is scaled to finish exactly on the surface.
                float authoredFall = landing.At(landing.seconds).y;
                float landY = parent ? parent.InverseTransformPoint(motion.b.World).y : motion.b.World.y;
                motion.landingScale = Mathf.Abs(authoredFall) > .01f ? (landY - motion.landingFrom.y) / authoredFall : 1;
                Journal("LANDING " + landing.name);
            }
            if (motion.landingClock >= 0)
            {
                motion.landingClock += dt;
                float t = Mathf.Min(motion.landingClock, landing.seconds);
                if (motion.landingTakesRoot)
                {
                    var p = landing.At(t);
                    transform.localPosition = motion.landingFrom + motion.landingFacing * new Vector3(p.x, p.y * motion.landingScale, p.z);
                    transform.localRotation = motion.landingFacing;
                    Sample(landing.clip, t, dt, .06f);
                    if (motion.landingClock >= landing.seconds) FinishExit(motion);
                    return;
                }
                transform.SetPositionAndRotation(motion.Point(phase), motion.Rotation(phase));
                Sample(landing.clip, t, dt, .06f);
                if (next >= 1) { FinishLink(motion); SettleLanding(landing, t); }
                return;
            }
            transform.SetPositionAndRotation(motion.Point(phase), motion.Rotation(phase));
            Sample(active.clip, clipTime, dt);
            float pitch = motion.PitchAt(phase);
            if (pitch > 0)
            {
                // Tips the body up about the hips; it is reset by the next sampled pose.
                var hips = new Vector3(0, .2f, -.15f); var tilt = Quaternion.Euler(-pitch, 0, 0);
                Visual.transform.localRotation = tilt;
                Visual.transform.localPosition = hips - tilt * hips;
            }
            if (next >= 1) FinishLink(motion);
        }

        // The rest of a stand landing plays where the jump ended, then the cat stands.
        void SettleLanding(CatRetainedMotions.Motion landing, float played)
        {
            if (played >= landing.seconds - .02f) return;
            var settle = new List<CatAction> { new CatAction { clip = landing.clip, start = played, seconds = landing.seconds - played } };
            using (var reserve = ReserveActivity(landing.name, settle).GetEnumerator())
                for (int guard = 0; guard < 5000 && reserve.MoveNext(); guard++) { }
        }

        // A walk or run exit ends with the cat already moving: plant there and carry the gait on.
        void FinishExit(CatNavigationWorld.Motion motion)
        {
            var landing = motion.landing; var b = motion.b;
            var place = b.car ? AnchorOnVehicle(transform.position, b.car) : world.Anchor(transform.position, null);
            support = place; transform.SetParent(place.frame, true);
            Visual.SetActive(true); RememberSafe();
            active = null; Capture();
            if (library.Clips.TryGetValue(landing.outgoing, out var gait)) groundGaitTime = landing.exitPhase * gait.length;
            if (legs.Count > 0) legs.Peek().walked = true;
        }

        void FinishLink(CatNavigationWorld.Motion motion)
        {
            var place = motion.b; var rotation = motion.Rotation(1);
            support = place; transform.SetParent(place.frame, true);
            transform.SetPositionAndRotation(place.World, rotation);
            Visual.SetActive(true); RememberSafe();
            active = null; Capture();
            if (legs.Count == 0) { wait = Random.Range(3f, 8f); alignPending = true; }
        }

        void DebugResultSet(string value) { DebugResult = value; }

        void TickDoorWait(Leg leg, float dt)
        {
            var car = leg.car;
            if (DoorOpen(car, leg.door))
            {
                Journal("DOOR " + leg.door + " opened; going in");
                if (actions.IsRest) actions.RequestStop(false);
                intent.doorWait = 0; legs.Clear(); wait = 0;
                return;
            }
            if (activity == null)
            {
                if (!FaceYaw(leg, dt)) return;
                if (actions.Pose == CatPose.Stand && StartRest("Wait at door", CatPose.Sit, float.MaxValue)) return;
                Sample("CatSimple_Idle_1", clock, dt);
            }
            else if (activity.hold && actions.Pose == CatPose.Sit)
            {
                intent.doorWait += dt; doorCryIn -= dt;
                // Asks to be let in, more insistently the longer it waits.
                if (doorCryIn <= 0) { doorCryIn = Random.Range(7f, 14f); Say(intent.doorWait > 20 ? CatSound.Urgent : CatSound.Cry); }
            }
            SetStatus("Waiting facing closed cab door (" + Mathf.FloorToInt(intent.doorWait) + "/30 s)");
            if (intent.doorWait >= 30 && TryCabFallback(car)) { Journal("FALLBACK teleported in after waiting at closed door " + leg.door); legs.Clear(); }
        }

        // Called from the ground when the player has boarded something stationary nearby.
        bool TickGroundBoarding(float dt)
        {
            if (legs.Count > 0) { TickLeg(legs.Peek(), dt); return true; }
            if (!GroundBoardingNow()) return false;
            // Comes to a proper stop before standing to work out a route.
            if (!loco.Still) { TickGroundFollow(dt, transform.position + transform.forward, 1f, 1f, false, "Slowing down"); return true; }
            var car = BoardTarget;
            var area = BuildArea(car);
            if (area == null) { Sample("CatSimple_Idle_1", clock, dt); SetStatus(MeasuringStatus); return true; }
            wait -= dt;
            if (wait > 0) { GroundRest("Looking for a way aboard", dt); return true; }
            var start = new PlanNode { map = 0, patch = null, at = transform.position, yaw = 0 };
            if (SeekingCab || intent.called) { if (!PlanToCab(area, start, true)) wait = 2; return true; }
            var reachable = Reach(area, 0, null, transform.position, 0, p => LinkAllowed(area, p, false, false, true));
            var target = reachable.Values.Where(n => n.patch != null && !n.patch.cab).OrderBy(n => n.cost).FirstOrDefault();
            if (target == null) { JournalNoRoute("aboard " + car.name); wait = 2; return true; }
            var route = RouteTo(target);
            JournalRoute("aboard " + car.name, route, target.cost);
            QueueRoute(area, start, route, null, null, true);
            return true;
        }

        bool TickLocalTask(float dt)
        {
            if (task == null) return false;
            var budget = Stopwatch.StartNew(); int steps = 0;
            while (task != null && steps++ < 128 && budget.Elapsed.TotalMilliseconds < 2.0)
                if (!task.MoveNext()) { task.Dispose(); task = null; }
            if (activity == null) Sample("CatSimple_Idle_1", clock, dt);
            return true;
        }

        bool VehicleActivityStep(CatAction s, Transform frame, float a, float b)
        {
            var map = CurrentMap; if (map == null) return false;
            var local = s.root + s.facing * s.Offset(b);
            if (s.airborne) return true;
            var cell = activityPatch != null ? map.FindOn(activityPatch, local) : null;
            if (cell == null) return false;
            if (s.hold && cell.edge < 2) return false;
            return true;
        }
    }
}
