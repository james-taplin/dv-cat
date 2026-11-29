using System;
using System.Collections.Generic;
using System.Linq;
using DV;
using UnityEngine;
using UnityEngine.Rendering;

namespace DVCat
{
    // In-game drawing of what the cat system believes about a vehicle.
    internal sealed class CatNavOverlay : MonoBehaviour
    {
        internal string Summary { get; private set; } = "Overlay off";
        Material material;
        GameObject surfaceObject, routeObject;
        Mesh surfaceMesh, routeMesh;
        TrainCar shown;
        CatSurfaceMap shownMap;
        float nextSearch, nextRoute;
        bool wasOn;
        readonly List<Vector3> routePoints = new List<Vector3>();
        readonly List<Color> routeColours = new List<Color>();

        void Update()
        {
            CatDebug.FadeLeaps = Main.Settings.CatFadeLeaps;
            bool control = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl), shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            if (Input.GetKeyDown(KeyCode.F9) && control && shift)
            { Main.Settings.CatNavOverlay = !Main.Settings.CatNavOverlay; Main.Settings.Save(Main.Entry); CatJournal.Write("OVERLAY hotkey pressed"); }
            // Steps through every recording, with the mouth moving on the calls.
            if (Input.GetKeyDown(KeyCode.F10) && control && shift && Main.Cats && Main.Cats.RadioBody) Main.Cats.RadioBody.AuditionNextSound();
            if (Input.GetKeyDown(KeyCode.F11) && control && shift && Main.Cats && Main.Cats.RadioBody) CatSpotCapture.Take(Main.Cats.RadioBody);
            if (Main.Settings.CatNavOverlay != wasOn) { wasOn = Main.Settings.CatNavOverlay; CatJournal.Write("OVERLAY switched " + (wasOn ? "on" : "off")); }
            if (!Main.Settings.CatNavOverlay || !WorldStreamingInit.IsLoaded) { HideAll(); Summary = "Overlay off"; return; }
            if (!EnsureMaterial()) { SetSummary("Overlay unavailable: no line shader"); return; }
            if (Time.unscaledTime >= nextSearch) { nextSearch = Time.unscaledTime + .75f; ChooseCar(); }
            if (Time.unscaledTime >= nextRoute) { nextRoute = Time.unscaledTime + .1f; DrawRoute(); }
        }

        // A short status on screen, so its state is visible without opening mod settings.
        void OnGUI()
        {
            if (!Main.Settings.CatNavOverlay) return;
            GUI.Box(new Rect(16, 16, 760, 26), "");
            GUI.Label(new Rect(24, 19, 750, 22), "DV CAT  " + Summary);
        }

        void SetSummary(string value, bool journal = true)
        {
            if (journal && Summary != value) CatJournal.Write("OVERLAY " + value);
            Summary = value;
        }

        bool EnsureMaterial()
        {
            if (material) return true;
            var shader = Shader.Find("Hidden/Internal-Colored");
            if (!shader) shader = Shader.Find("Sprites/Default");
            if (!shader) { Main.Entry.Logger.Warning("DV CAT overlay: no suitable line shader found"); return false; }
            CatJournal.Write("OVERLAY using shader " + shader.name);
            material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, renderQueue = 4000 };
            if (material.HasProperty("_ZTest")) material.SetInt("_ZTest", (int)CompareFunction.Always);
            if (material.HasProperty("_ZWrite")) material.SetInt("_ZWrite", 0);
            if (material.HasProperty("_Cull")) material.SetInt("_Cull", (int)CullMode.Off);
            return true;
        }

        void ChooseCar()
        {
            var body = Main.Cats ? Main.Cats.RadioBody : null;
            var car = PlayerManager.Car ? PlayerManager.Car : body && body.CurrentPlace != null && body.CurrentPlace.car ? body.CurrentPlace.car : AimedCar();
            if (!car) { if (!shown) SetSummary("Overlay: look at a vehicle or board one"); return; }
            var library = Main.Cats ? Main.Cats.LoadedLibrary : null;
            if (library == null) { SetSummary("Overlay: waiting for your cat to load"); return; }
            var map = CatVehicleMaps.Get(car, library);
            if (map == null)
            {
                SetSummary("Overlay: measuring " + car.name + ", " + CatVehicleMaps.BakedColumns + " columns so far", false);
                nextSearch = 0; // keep the bake moving every frame
                return;
            }
            // A re-measured map (for example after the ledge-size slider moves) is a new object, so redraw.
            if (car != shown || map != shownMap) Show(car, map);
        }

        static TrainCar AimedCar()
        {
            var camera = PlayerManager.PlayerCamera;
            if (!camera) return null;
            int mask = (1 << (int)Layers.DVLayer.Train_Big_Collider) | (1 << (int)Layers.DVLayer.Train_Walkable) | (1 << (int)Layers.DVLayer.Train_Interior);
            return Physics.Raycast(camera.transform.position, camera.transform.forward, out var hit, 60f, mask, QueryTriggerInteraction.Ignore) ? TrainCar.Resolve(hit.collider.gameObject) : null;
        }

        static Color LinkColour(CatLink l)
        {
            switch (l.kind)
            {
                case CatLinkKind.WalkOver: return Color.green;
                case CatLinkKind.StepUp: case CatLinkKind.StepDown: return new Color(.5f, 1, .5f);
                case CatLinkKind.QuarterLeft: case CatLinkKind.QuarterRight: return new Color(.8f, .2f, 1);
                case CatLinkKind.Hop: return new Color(1, .55f, 0);
                case CatLinkKind.Leap: case CatLinkKind.Board: return Color.red;
                default: return Color.blue;
            }
        }

        void Show(TrainCar car, CatSurfaceMap map)
        {
            shown = car; shownMap = map;
            var points = new List<Vector3>(); var colours = new List<Color>();
            void Line(Vector3 a, Vector3 b, Color c) { points.Add(a); points.Add(b); colours.Add(c); colours.Add(c); }
            float half = CatSurfaceMap.Cell * .5f;
            foreach (var patch in map.Patches)
            {
                var colour = patch.cab ? Color.cyan : Color.HSVToRGB(Mathf.Repeat(patch.y * .31f, 1), .85f, 1);
                var cells = new HashSet<Vector2Int>(patch.points.Select(Key));
                foreach (var p in patch.points)
                {
                    var key = Key(p); float y = p.y + .012f;
                    if (!cells.Contains(key + Vector2Int.right)) Line(new Vector3(p.x + half, y, p.z - half), new Vector3(p.x + half, y, p.z + half), colour);
                    if (!cells.Contains(key + Vector2Int.left)) Line(new Vector3(p.x - half, y, p.z - half), new Vector3(p.x - half, y, p.z + half), colour);
                    if (!cells.Contains(key + Vector2Int.up)) Line(new Vector3(p.x - half, y, p.z + half), new Vector3(p.x + half, y, p.z + half), colour);
                    if (!cells.Contains(key + Vector2Int.down)) Line(new Vector3(p.x - half, y, p.z - half), new Vector3(p.x + half, y, p.z - half), colour);
                    if (key.x % 4 == 0 && key.y % 4 == 0) Line(new Vector3(p.x - half, y, p.z - half), new Vector3(p.x + half, y, p.z + half), colour * .7f);
                }
            }
            foreach (var link in map.Links)
            {
                var a = link.a + Vector3.up * .06f; var b = link.b + Vector3.up * .06f; var mid = Vector3.Lerp(a, b, .5f) + Vector3.up * .25f;
                var colour = LinkColour(link);
                Line(a, mid, colour); Line(mid, b, colour);
            }
            foreach (var top in map.LadderTops) Marker(top, Color.yellow, .35f, Line);
            foreach (var door in map.Doors) Marker(door, Color.magenta, 1f, Line);
            if (map.CabAnchor.HasValue) Marker(map.CabAnchor.Value, Color.white, .6f, Line);
            Apply(ref surfaceObject, ref surfaceMesh, CatNavigationWorld.CarFrame(car), points, colours, "DV CAT surface overlay");
            SetSummary("Overlay: " + car.name + ": " + map.Describe());
            var renderer = surfaceObject.GetComponent<MeshRenderer>();
            CatJournal.Write("OVERLAY drawn: lines=" + points.Count / 2 + " active=" + surfaceObject.activeInHierarchy + " layer=" + surfaceObject.layer + " shader=" + renderer.sharedMaterial.shader.name + " bounds=" + renderer.bounds.size.ToString("F1") + " at " + renderer.bounds.center.ToString("F0"));
        }

        static Vector2Int Key(Vector3 p) => new Vector2Int(Mathf.FloorToInt(p.x / CatSurfaceMap.Cell), Mathf.FloorToInt(p.z / CatSurfaceMap.Cell));
        static void Marker(Vector3 p, Color colour, float height, Action<Vector3, Vector3, Color> line)
        {
            line(p, p + Vector3.up * height, colour);
            line(p + Vector3.left * .08f, p + Vector3.right * .08f, colour);
            line(p + Vector3.back * .08f, p + Vector3.forward * .08f, colour);
        }

        void DrawRoute()
        {
            var body = Main.Cats ? Main.Cats.RadioBody : null;
            routePoints.Clear(); routeColours.Clear();
            if (body) body.DebugPath(routePoints, routeColours);
            var frame = body && body.CurrentPlace != null ? body.CurrentPlace.frame : null;
            if (!frame || routePoints.Count == 0) { if (routeObject) routeObject.SetActive(false); return; }
            var local = routePoints.Select(frame.InverseTransformPoint).ToList();
            Apply(ref routeObject, ref routeMesh, frame, local, routeColours, "DV CAT route overlay");
        }

        void Apply(ref GameObject host, ref Mesh mesh, Transform frame, List<Vector3> points, List<Color> colours, string name)
        {
            if (!host)
            {
                host = new GameObject(name) { hideFlags = HideFlags.DontSave };
                mesh = new Mesh { indexFormat = IndexFormat.UInt32, hideFlags = HideFlags.DontSave };
                mesh.MarkDynamic();
                host.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = host.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material; renderer.shadowCastingMode = ShadowCastingMode.Off; renderer.receiveShadows = false;
            }
            if (host.transform.parent != frame) host.transform.SetParent(frame, false);
            host.transform.localPosition = Vector3.zero; host.transform.localRotation = Quaternion.identity; host.transform.localScale = Vector3.one;
            mesh.Clear();
            mesh.SetVertices(points); mesh.SetColors(colours);
            mesh.SetIndices(Enumerable.Range(0, points.Count).ToArray(), MeshTopology.Lines, 0);
            mesh.RecalculateBounds();
            host.SetActive(true);
        }

        void HideAll()
        {
            if (surfaceObject) surfaceObject.SetActive(false);
            if (routeObject) routeObject.SetActive(false);
            shown = null; shownMap = null;
        }

        void OnDestroy()
        {
            if (surfaceObject) Destroy(surfaceObject);
            if (routeObject) Destroy(routeObject);
            if (surfaceMesh) Destroy(surfaceMesh);
            if (routeMesh) Destroy(routeMesh);
            if (material) Destroy(material);
        }
    }
}
