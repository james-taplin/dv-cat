using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DV;
using DV.Openables;
using UnityEngine;

namespace DVCat
{
    // A vehicle's standable surfaces and the moves between them, in the vehicle's
    // own coordinates. Measured once per loco type; nothing here touches physics
    // again after the bake, so a moving train or unloaded colliders don't matter.
    internal sealed partial class CatSurfaceMap
    {
        internal const float Cell = .05f;
        const float Step = .07f, BodyLow = .06f, BodyHigh = .27f, BodyRadius = .075f, Normal = .82f, CabCeiling = 1.5f;

        // 1.0.1: the smallest patch the cat will treat as somewhere to stand, from the ledge slider.
        internal const float LedgeAreaMin = .01f, LedgeAreaMax = .30f;
        internal static float LedgeArea => Mathf.Clamp(Main.Settings.CatLedgeArea, LedgeAreaMin, LedgeAreaMax);
        internal float AreaUsed { get; private set; }

        internal const float NarrowWidth = .9f;

        // Principal axis of the patch's cells in the horizontal plane.
        static void MeasureAxis(Patch p)
        {
            float mx = 0, mz = 0; foreach (var q in p.points) { mx += q.x; mz += q.z; }
            mx /= p.points.Count; mz /= p.points.Count;
            float sxx = 0, szz = 0, sxz = 0;
            foreach (var q in p.points) { float dx = q.x - mx, dz = q.z - mz; sxx += dx * dx; szz += dz * dz; sxz += dx * dz; }
            float angle = .5f * Mathf.Atan2(2 * sxz, sxx - szz);
            var along = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)); var across = new Vector3(-along.z, 0, along.x);
            float a0 = float.MaxValue, a1 = float.MinValue, c0 = float.MaxValue, c1 = float.MinValue;
            foreach (var q in p.points) { float a = q.x * along.x + q.z * along.z, c = q.x * across.x + q.z * across.z; a0 = Mathf.Min(a0, a); a1 = Mathf.Max(a1, a); c0 = Mathf.Min(c0, c); c1 = Mathf.Max(c1, c); }
            p.length = a1 - a0 + Cell; p.width = c1 - c0 + Cell;
            p.alongYaw = Mathf.Atan2(along.x, along.z) * Mathf.Rad2Deg;
        }

        internal sealed class SurfaceCell
        {
            internal int x, z;
            internal float y;
            internal bool cab;
            internal int edge = -1;
            internal Patch patch;
            internal Vector3 Point => new Vector3((x + .5f) * Cell, y, (z + .5f) * Cell);
        }

        internal sealed class Patch
        {
            internal int id;
            internal float y, area;
            internal bool cab;
            internal Vector3 min, max;
            // 1.0.1: the patch's long axis (map-local yaw) and its width across it; a narrow,
            // long patch is a running board or walkway, where the cat should face along it.
            internal float alongYaw, width, length;
            internal bool Narrow => width <= NarrowWidth && length >= 2.5f * width;
            internal readonly List<Vector3> points = new List<Vector3>();
            internal readonly List<SurfaceCell> cells = new List<SurfaceCell>();
        }

        internal readonly List<Patch> Patches = new List<Patch>();
        internal readonly List<Vector3> LadderTops = new List<Vector3>();
        internal readonly List<Vector3> LadderNormals = new List<Vector3>();
        internal readonly List<Vector3> Doors = new List<Vector3>();
        internal readonly List<string> DoorNames = new List<string>();
        readonly Dictionary<Vector2Int, List<SurfaceCell>> grid = new Dictionary<Vector2Int, List<SurfaceCell>>();
        internal Vector3? CabAnchor;
        internal bool Complete, DoorsKnown;
        internal int Columns;
        Transform frame;
        HashSet<Collider> ignored;
        readonly List<BoxCollider> guides = new List<BoxCollider>();
        static int Mask => OwnedCatPhysics.TrainSupport | (1 << (int)Layers.DVLayer.Train_Interior);
        static readonly Collider[] overlaps = new Collider[32];

        static Vector2Int Key(Vector3 p) => new Vector2Int(Mathf.FloorToInt(p.x / Cell), Mathf.FloorToInt(p.z / Cell));

        // The cell at this point, if one lies within the height tolerance.
        internal SurfaceCell Find(Vector3 local, float tolerance = .08f)
        {
            if (!grid.TryGetValue(Key(local), out var list)) return null;
            SurfaceCell best = null; float bestGap = tolerance;
            foreach (var cell in list)
            {
                float gap = Mathf.Abs(cell.y - local.y);
                if (gap <= bestGap) { best = cell; bestGap = gap; }
            }
            return best;
        }

        internal SurfaceCell Nearest(Vector3 local, float radius = .3f, float tolerance = .12f)
        {
            var exact = Find(local, tolerance); if (exact != null) return exact;
            var key = Key(local); int reach = Mathf.CeilToInt(radius / Cell);
            SurfaceCell best = null; float bestDistance = float.PositiveInfinity;
            for (int x = -reach; x <= reach; x++) for (int z = -reach; z <= reach; z++)
                if (grid.TryGetValue(key + new Vector2Int(x, z), out var list))
                    foreach (var cell in list)
                    {
                        if (Mathf.Abs(cell.y - local.y) > tolerance) continue;
                        float distance = (cell.Point - local).sqrMagnitude;
                        if (distance < bestDistance) { best = cell; bestDistance = distance; }
                    }
            return best;
        }

        internal IEnumerable<bool> Bake(TrainCar car, OwnedCatLibrary library = null)
        {
            AreaUsed = LedgeArea;
            frame = CatNavigationWorld.CarFrame(car);
            var all = car.GetComponentsInChildren<Collider>().Concat(car.interior ? car.interior.GetComponentsInChildren<Collider>() : new Collider[0]).Distinct().ToArray();
            ignored = new HashSet<Collider>(all.Where(c => CatNavigationWorld.Guide(c) || IsDoorPanel(c)));
            var own = new HashSet<Collider>(all.Where(c => ((1 << c.gameObject.layer) & Mask) != 0 && CatNavigationWorld.Usable(c) && !ignored.Contains(c)));
            guides.AddRange(all.OfType<BoxCollider>().Where(CatNavigationWorld.Guide));
            if (own.Count == 0) yield break;
            Vector3 min = Vector3.one * float.PositiveInfinity, max = Vector3.one * float.NegativeInfinity;
            foreach (var collider in own)
            {
                var b = collider.bounds;
                for (int x = -1; x <= 1; x += 2) for (int y = -1; y <= 1; y += 2) for (int z = -1; z <= 1; z += 2)
                {
                    var p = frame.InverseTransformPoint(b.center + Vector3.Scale(b.extents, new Vector3(x, y, z)));
                    min = Vector3.Min(min, p); max = Vector3.Max(max, p);
                }
            }
            yield return false;
            var area = car.transform.Find("[internal area]")?.GetComponent<BoxCollider>();
            float? floorHeight = car.cabTeleportDestination ? frame.InverseTransformPoint(car.cabTeleportDestination.transform.position).y : (float?)null;
            bool InCab(Vector3 local)
            {
                if (!area) return false;
                // Roof gutters and the like can fall inside the volume; they are not in the cab.
                if (floorHeight.HasValue && local.y > floorHeight.Value + CabCeiling) return false;
                var p = area.transform.InverseTransformPoint(car.transform.TransformPoint(local) + car.transform.up * .2f) - area.center;
                var half = area.size * .5f;
                return Mathf.Abs(p.x) < half.x && Mathf.Abs(p.y) < half.y && Mathf.Abs(p.z) < half.z;
            }
            var tops = new Dictionary<Vector2Int, List<float>>();
            int x0 = Mathf.FloorToInt(min.x / Cell), x1 = Mathf.CeilToInt(max.x / Cell), z0 = Mathf.FloorToInt(min.z / Cell), z1 = Mathf.CeilToInt(max.z / Cell);
            var halfBody = new Vector3(BodyRadius, (BodyHigh - BodyLow) * .5f, BodyRadius);
            var down = -frame.up;
            for (int ix = x0; ix <= x1; ix++)
            {
                for (int iz = z0; iz <= z1; iz++)
                {
                    Columns++;
                    float x = (ix + .5f) * Cell, z = (iz + .5f) * Cell;
                    // Unity reports one hit per collider, and a single mesh can hold both
                    // a roof and the floor below it, so step down hit by hit.
                    var origin = frame.TransformPoint(new Vector3(x, max.y + .25f, z));
                    float remaining = max.y - min.y + .5f;
                    bool belowFloor = false;
                    for (int guard = 0; guard < 24 && remaining > 0; guard++)
                    {
                        if (!Physics.Raycast(origin, down, out var hit, remaining, Mask, QueryTriggerInteraction.Ignore)) break;
                        remaining -= hit.distance + .012f;
                        origin = hit.point + down * .012f;
                        if (!own.Contains(hit.collider) || Vector3.Dot(hit.normal, frame.up) < Normal) continue;
                        float y = frame.InverseTransformPoint(hit.point).y;
                        // Anything inside the cab volume beneath its real floor is inside the structure.
                        if (belowFloor) continue;
                        if (floorHeight.HasValue && Mathf.Abs(y - floorHeight.Value) <= .15f && InCab(new Vector3(x, floorHeight.Value, z))) belowFloor = true;
                        var key = new Vector2Int(ix, iz);
                        if (!tops.TryGetValue(key, out var list)) tops[key] = list = new List<float>();
                        if (list.Count > 0 && Mathf.Abs(list[list.Count - 1] - y) < .015f) continue;
                        // Ladder guides and door panels aren't obstacles to standing here.
                        var centre = frame.TransformPoint(new Vector3(x, y + (BodyLow + BodyHigh) * .5f, z));
                        int touching = Physics.OverlapBoxNonAlloc(centre, halfBody, overlaps, frame.rotation, Mask, QueryTriggerInteraction.Ignore);
                        bool blocked = false;
                        for (int i = 0; i < touching && !blocked; i++) blocked = !ignored.Contains(overlaps[i]);
                        if (!blocked) list.Add(y);
                    }
                    if (Columns % 32 == 0) yield return false;
                }
            }
            int reach = Mathf.CeilToInt(BodyRadius / Cell);
            var disk = new List<Vector2Int>();
            for (int i = -reach; i <= reach; i++) for (int j = -reach; j <= reach; j++)
                if ((i * Cell) * (i * Cell) + (j * Cell) * (j * Cell) <= BodyRadius * BodyRadius + 1e-6f) disk.Add(new Vector2Int(i, j));
            int work = 0;
            foreach (var entry in tops)
            {
                foreach (float y in entry.Value)
                {
                    int supported = disk.Count(d => tops.TryGetValue(entry.Key + d, out var other) && other.Any(v => Mathf.Abs(v - y) <= .05f));
                    if (supported < .55f * disk.Count) continue;
                    if (!grid.TryGetValue(entry.Key, out var list)) grid[entry.Key] = list = new List<SurfaceCell>();
                    var cell = new SurfaceCell { x = entry.Key.x, z = entry.Key.y, y = y };
                    cell.cab = InCab(cell.Point);
                    list.Add(cell);
                }
                if (++work % 256 == 0) yield return false;
            }
            // Patches never cross the cab boundary, so a flush doorway stays a door.
            foreach (var entry in grid)
            {
                foreach (var seed in entry.Value)
                {
                    if (seed.patch != null) continue;
                    var patch = new Patch { cab = seed.cab }; var stack = new Stack<SurfaceCell>();
                    seed.patch = patch; stack.Push(seed);
                    while (stack.Count > 0)
                    {
                        var c = stack.Pop(); patch.cells.Add(c);
                        if (patch.cells.Count % 1024 == 0) yield return false;
                        for (int dx = -1; dx <= 1; dx++) for (int dz = -1; dz <= 1; dz++)
                        {
                            if (!grid.TryGetValue(new Vector2Int(c.x + dx, c.z + dz), out var list)) continue;
                            foreach (var n in list)
                                if (n.patch == null && n.cab == c.cab && Mathf.Abs(n.y - c.y) < Step) { n.patch = patch; stack.Push(n); }
                        }
                    }
                    patch.area = patch.cells.Count * Cell * Cell;
                    if (patch.area >= AreaUsed)
                    {
                        var heights = patch.cells.Select(c => c.y).OrderBy(v => v).ToArray();
                        patch.y = heights[heights.Length / 2];
                        Patches.Add(patch);
                    }
                    if (++work % 256 == 0) yield return false;
                }
            }
            // Drop slivers from the lookup so nothing routes across them.
            var kept = new HashSet<Patch>(Patches);
            foreach (var key in grid.Keys.ToArray())
            {
                grid[key].RemoveAll(c => !kept.Contains(c.patch));
                if (grid[key].Count == 0) grid.Remove(key);
            }
            var ordered = Patches.OrderByDescending(p => p.area).ToArray();
            Patches.Clear(); Patches.AddRange(ordered);
            for (int i = 0; i < Patches.Count; i++)
            {
                var p = Patches[i]; p.id = i;
                p.points.AddRange(p.cells.Select(c => c.Point));
                p.min = p.points.Aggregate(p.points[0], Vector3.Min); p.max = p.points.Aggregate(p.points[0], Vector3.Max);
                MeasureEdges(p); MeasureAxis(p);
                if (++work % 16 == 0) yield return false;
            }
            foreach (var guide in guides)
            {
                LadderTops.Add(frame.InverseTransformPoint(guide.transform.TransformPoint(guide.center + Vector3.up * guide.size.y * .5f)));
                LadderNormals.Add(Vector3.ProjectOnPlane(frame.InverseTransformDirection(guide.transform.forward), Vector3.up).normalized);
            }
            DoorsKnown = car.loadedExternalInteractables;
            if (DoorsKnown)
                foreach (var door in car.loadedExternalInteractables.GetComponentsInChildren<OpenableControl>().Where(CatNavigationWorld.IsDoor))
                {
                    Doors.Add(frame.InverseTransformPoint(CatNavigationWorld.Threshold(car, door)));
                    DoorNames.Add(door.name);
                }
            if (car.cabTeleportDestination) CabAnchor = frame.InverseTransformPoint(car.cabTeleportDestination.transform.position);
            if (library != null) foreach (var slice in BakeLinks(car, library)) yield return slice;
            ignored = null; frame = null;
            Complete = true;
        }

        static bool IsDoorPanel(Collider c)
        {
            for (var t = c.transform; t; t = t.parent)
            {
                var door = t.GetComponent<OpenableControl>();
                if (door && CatNavigationWorld.IsDoor(door)) return true;
            }
            return false;
        }

        // Distance in cells to the nearest patch boundary.
        static void MeasureEdges(Patch patch)
        {
            var keys = new Dictionary<Vector2Int, SurfaceCell>();
            foreach (var c in patch.cells) keys[new Vector2Int(c.x, c.z)] = c;
            var queue = new Queue<SurfaceCell>();
            foreach (var c in patch.cells)
            {
                bool border = !keys.ContainsKey(new Vector2Int(c.x + 1, c.z)) || !keys.ContainsKey(new Vector2Int(c.x - 1, c.z)) || !keys.ContainsKey(new Vector2Int(c.x, c.z + 1)) || !keys.ContainsKey(new Vector2Int(c.x, c.z - 1));
                if (border) { c.edge = 0; queue.Enqueue(c); }
            }
            while (queue.Count > 0)
            {
                var c = queue.Dequeue();
                foreach (var d in new[] { Vector2Int.right, Vector2Int.left, Vector2Int.up, Vector2Int.down })
                    if (keys.TryGetValue(new Vector2Int(c.x, c.z) + d, out var n) && n.edge < 0) { n.edge = c.edge + 1; queue.Enqueue(n); }
            }
        }
    }

    // One measured map per loco type, baked a slice at a time.
    internal static class CatVehicleMaps
    {
        static readonly Dictionary<TrainCar, CatSurfaceMap> perCar = new Dictionary<TrainCar, CatSurfaceMap>();
        static readonly Dictionary<string, CatSurfaceMap> shared = new Dictionary<string, CatSurfaceMap>();
        static TrainCar baking;
        static string bakingKey;
        static CatSurfaceMap bakingMap;
        static IEnumerator<bool> task;
        static float bakeStarted, sharedArea = -1;

        static string LiveryKey(TrainCar car) => (car.carLivery ? car.carLivery.id : car.name) + (car.loadedExternalInteractables ? "|doors" : "|nodoors");
        internal static int BakedColumns => bakingMap != null ? bakingMap.Columns : 0;
        internal static bool IsBaking(TrainCar car) => baking == car && task != null;

        sealed class DoorSet { internal GameObject owner; internal readonly Dictionary<string, OpenableControl> byName = new Dictionary<string, OpenableControl>(); }
        static readonly Dictionary<TrainCar, DoorSet> doorSets = new Dictionary<TrainCar, DoorSet>();

        // Doors found once per loaded set of controls; a name maps to its first door.
        internal static OpenableControl Door(TrainCar car, string name)
        {
            if (!car || !car.loadedExternalInteractables) return null;
            if (!doorSets.TryGetValue(car, out var set) || set.owner != car.loadedExternalInteractables)
            {
                if (doorSets.Count >= 64) doorSets.Clear();
                doorSets[car] = set = new DoorSet { owner = car.loadedExternalInteractables };
                foreach (var door in car.loadedExternalInteractables.GetComponentsInChildren<OpenableControl>())
                    if (CatNavigationWorld.IsDoor(door) && !set.byName.ContainsKey(door.name)) set.byName[door.name] = door;
            }
            return set.byName.TryGetValue(name, out var found) ? found : null;
        }

        internal static void Reset() { sharedArea = -1; task?.Dispose(); task = null; baking = null; bakingMap = null; perCar.Clear(); shared.Clear(); doorSets.Clear(); }

        // The map if it is ready; otherwise advances the bake by about 5 ms and returns null.
        internal static CatSurfaceMap Get(TrainCar car, OwnedCatLibrary library)
        {
            if (!car || library == null) return null;
            // A changed ledge slider re-measures every vehicle as it is next needed.
            if (sharedArea != CatSurfaceMap.LedgeArea) { if (perCar.Count > 0 || shared.Count > 0) CatJournal.Write("MAP ledge size now " + Mathf.RoundToInt(CatSurfaceMap.LedgeArea * 10000) + " cm2; re-measuring vehicles"); perCar.Clear(); shared.Clear(); sharedArea = CatSurfaceMap.LedgeArea; }
            bool stale = perCar.TryGetValue(car, out var known) && !known.DoorsKnown && car.loadedExternalInteractables;
            if (known != null && !stale) return known;
            string key = LiveryKey(car);
            if (shared.TryGetValue(key, out var ready) && car.carLivery && car.carLivery.id != "unidentified fixture") { perCar[car] = ready; return ready; }
            if (task == null || !baking)
            {
                task?.Dispose();
                baking = car; bakingKey = key; bakingMap = new CatSurfaceMap(); bakeStarted = Time.realtimeSinceStartup;
                task = bakingMap.Bake(car, library).GetEnumerator();
                CatJournal.Write("MAP measuring " + car.name);
            }
            var budget = Stopwatch.StartNew();
            try
            {
                while (budget.Elapsed.TotalMilliseconds < 5.0)
                {
                    if (task.MoveNext()) continue;
                    var finished = bakingMap; var owner = baking; string finishedKey = bakingKey;
                    task.Dispose(); task = null; baking = null; bakingMap = null;
                    if (!owner) return null;
                    if (finished.Patches.Count == 0) { CatJournal.Write("MAP no walkable surfaces yet on " + owner.name); return null; }
                    if (finished.AreaUsed != CatSurfaceMap.LedgeArea) return null; // the slider moved mid-bake; measure again
                    perCar[owner] = finished; shared[finishedKey] = finished;
                    CatJournal.Write("MAP " + owner.name + " ready in " + (Time.realtimeSinceStartup - bakeStarted).ToString("F1") + " s: " + finished.Describe());
                    return owner == car ? finished : null;
                }
            }
            catch (Exception ex)
            {
                CatJournal.Write("MAP failed on " + car.name + ": " + ex.GetType().Name + " " + ex.Message);
                UnityEngine.Debug.LogException(ex);
                task?.Dispose(); task = null; baking = null; bakingMap = null;
            }
            return null;
        }
    }
}
