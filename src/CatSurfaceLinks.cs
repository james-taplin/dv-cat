using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DVCat
{
    internal enum CatLinkKind { WalkOver, StepUp, StepDown, QuarterLeft, QuarterRight, Hop, Leap, Drop, Board, Deboard }

    // One move between two surfaces, measured to fit the animation that performs it.
    // A null patch means the ground beside the vehicle.
    internal sealed class CatLink
    {
        internal CatLinkKind kind;
        internal CatSurfaceMap.Patch from, to;
        internal Vector3 a, b;
        internal float yaw, endYaw, cost, lift = .16f;
        internal string door;
        // 1.0.1: a drop onto a narrow board that lands turned along it (TightEdgeDropLeft/Right).
        internal string tight;
        internal bool ladder, vertical;
        internal bool Airborne => kind == CatLinkKind.Leap || kind == CatLinkKind.Drop || kind == CatLinkKind.Board || kind == CatLinkKind.Deboard;
    }

    internal sealed partial class CatSurfaceMap
    {
        internal const float GroundEstimate = -.2f, MaxPatchLeap = 1.6f, MaxDrop = 2.2f, MaxGroundLeap = 2.2f, MaxPlainGroundLeap = 1.6f;
        // VerticalLeap's authored geometry: take off 0.40 m out from the face, land 0.30 m past
        // the edge with the forepaws hooking 0.05 m past it, and 0.70 m of deck to land on.
        internal const float VerticalMin = 1.6f, VerticalMax = 2.2f, VerticalTakeoff = .40f, VerticalLanding = .30f, VerticalDepth = .70f, VerticalCatchBack = .25f;
        const float WalkOverRise = .18f;
        internal readonly List<CatLink> Links = new List<CatLink>();
        // Why edges did or didn't get a vertical leap, for the journal and tests.
        internal int VerticalInBand, VerticalShallow, VerticalBlocked, TightDrops;
        // Why drops onto narrow boards didn't become tight drops, for the journal and tests.
        internal readonly List<string> TightBlocks = new List<string>();
        internal string TightBlock => string.Join("; ", TightBlocks.ToArray());
        void NoteTight(string why) { if (TightBlocks.Count < 12 && !TightBlocks.Contains(why)) TightBlocks.Add(why); }
        internal string VerticalBlock;
        readonly HashSet<string> doorsOntoGround = new HashSet<string>();
        // Why each door did or did not make a ground entry, for the journal.
        readonly Dictionary<string, Dictionary<string, int>> doorNotes = new Dictionary<string, Dictionary<string, int>>();
        void NoteDoor(string door, string what)
        {
            door = door ?? "(none)";
            if (!doorNotes.TryGetValue(door, out var counts)) doorNotes[door] = counts = new Dictionary<string, int>();
            counts[what] = (counts.TryGetValue(what, out var n) ? n : 0) + 1;
        }

        internal string Describe()
        {
            var counts = Links.GroupBy(l => l.kind).OrderBy(g => g.Key).Select(g => g.Key + "=" + g.Count());
            return Patches.Count + " surfaces (" + Patches.Count(p => p.cab) + " cab, " + Patches.Count(p => p.Narrow) + " narrow), " + LadderTops.Count + " ladder tops, " + Doors.Count + " doors, links " + string.Join(" ", counts.ToArray()) + (TightDrops > 0 ? " (" + TightDrops + " tight drops)" : "");
        }

        sealed class Candidate { internal CatLinkKind kind; internal SurfaceCell a, b; internal float score; }

        static float Yaw(Vector3 direction) => Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
        static Vector3 Forward(float yaw) => Quaternion.Euler(0, yaw, 0) * Vector3.forward;

        // Builds the same motion the runtime will play, so a checked link is the link performed.
        internal static CatNavigationWorld.Motion BuildMotion(CatLink l, CatNavigation.Place a, CatNavigation.Place b, Transform frame, OwnedCatLibrary library)
        {
            var m = new CatNavigationWorld.Motion { a = a, b = b, ha = 0, hb = 0, frame = frame, yaw = l.yaw, trusted = true, lift = l.lift };
            float rise = b.World.y - a.World.y;
            switch (l.kind)
            {
                case CatLinkKind.WalkOver: m.kind = CatNavigation.Move.Walk; m.clip = "CatSimple_Walk_F_RM"; m.seconds = Mathf.Max(Vector3.Distance(a.World, b.World) / .47f, .15f); break;
                case CatLinkKind.StepUp: m.kind = CatNavigation.Move.StepUp; m.clip = "StepUp"; m.step = library.StepUp; m.seconds = library.Clips[m.clip].length; break;
                case CatLinkKind.StepDown: m.kind = CatNavigation.Move.StepDown; m.clip = "StepDown"; m.step = library.StepDown; m.seconds = library.Clips[m.clip].length; break;
                case CatLinkKind.QuarterLeft:
                case CatLinkKind.QuarterRight:
                    m.kind = l.kind == CatLinkKind.QuarterLeft ? CatNavigation.Move.QuarterLeft : CatNavigation.Move.QuarterRight;
                    m.clip = l.kind == CatLinkKind.QuarterLeft ? "QuarterTurnUpLeft" : "QuarterTurnUpRight";
                    m.authored = library.Retained.Motions[m.clip]; m.seconds = m.authored.seconds; break;
                case CatLinkKind.Hop: m.kind = CatNavigation.Move.Hop; m.clip = "Hop"; m.seconds = library.Clips[m.clip].length; break;
                case CatLinkKind.Leap:
                case CatLinkKind.Board:
                    // One clip for the whole band; only the root path changes, with no airborne slow-down.
                    if (l.vertical && library.VerticalProfile != null && rise >= VerticalMin - .05f)
                    {
                        m.kind = CatNavigation.Move.Climb; m.clip = "VerticalLeap"; m.profile = library.VerticalProfile; m.seconds = library.Clips[m.clip].length;
                        break;
                    }
                    m.kind = CatNavigation.Move.Climb; m.clip = "HighLadderJump"; m.profile = library.Profile; m.seconds = library.Clips[m.clip].length;
                    Stretch(m, Mathf.Max(0, rise - .15f) + .08f);
                    m.pitch = Mathf.Lerp(0, 25, Mathf.InverseLerp(1f, 1.6f, rise));
                    break;
                default:
                    if (l.tight != null && library.Retained != null && library.Retained.Motions.TryGetValue(l.tight, out var tight))
                    {
                        // Authored at 1.55 m: only the flight between release and catch follows the real height.
                        m.kind = CatNavigation.Move.Drop; m.clip = l.tight; m.authored = tight; m.tightDrop = true;
                        m.clipSeconds = tight.seconds; m.warpLift = TightRelease / tight.seconds; m.warpCatch = TightCatch / tight.seconds;
                        float flight = TightFlight(-rise);
                        m.warpScale = flight / (TightCatch - TightRelease);
                        m.seconds = tight.seconds + flight - (TightCatch - TightRelease);
                        break;
                    }
                    m.kind = CatNavigation.Move.Drop; m.clip = "DropDown"; m.profile = library.DropProfile; m.seconds = library.Clips[m.clip].length;
                    Stretch(m, Mathf.Max(.05f, -rise));
                    break;
            }
            return m;
        }

        // TightEdgeDrop's approved timeline and height law (CAT_TIGHT_EDGE_DROP_HANDOFF.md):
        // release 1.925 s, catch 2.45 s, flight(H) = sqrt(2 (H - d) / g), d = 1.55 - g * 0.525 * 0.525 / 2.
        internal const float TightRelease = 1.925f, TightCatch = 2.45f, TightMin = 1.40f, TightMax = 1.85f;
        // Root travel over the drop: 0.191 m behind the lip to 0.20 m out from the face.
        internal const float TightBack = .17f, TightTravel = .391063f;
        internal static float TightFlight(float height) => Mathf.Sqrt(2 * Mathf.Max(.05f, height - (1.55f - 9.81f * .525f * .525f * .5f)) / 9.81f);

        // A drop from a lip onto a narrow board below, turning along the board as it lands.
        // Null unless the height suits the clip, the board is narrow across the drop and there is
        // room along it on the side the cat turns to.
        CatLink TightDropLink(Patch from, Patch to, SurfaceCell lip, Vector3 direction)
        {
            float height = lip.y - to.y;
            if (height < TightMin || height > TightMax) { NoteTight("height " + height.ToString("F2")); return null; }
            if (!to.Narrow) { NoteTight("board not narrow (" + to.width.ToString("F2") + " x " + to.length.ToString("F2") + ")"); return null; }
            var start = Walked(from, lip.Point, -direction, TightBack);
            var land = start + direction * TightTravel; land.y = to.y;
            var cell = Find(land, .1f);
            if (cell == null || cell.patch != to) { NoteTight("landing " + land.ToString("F2") + " is not on the board"); return null; }
            land.y = cell.y;
            float ahead = Vector3.Distance(land, Walked(to, land, direction, 1f)), behind = Vector3.Distance(land, Walked(to, land, -direction, 1f));
            if (ahead < .2f || ahead + behind > NarrowWidth + .05f) { NoteTight("board across the drop: ahead " + ahead.ToString("F2") + ", behind " + behind.ToString("F2")); return null; }
            var right = Quaternion.Euler(0, 90, 0) * direction;
            float roomRight = Vector3.Distance(land, Walked(to, land, right, 1.5f)), roomLeft = Vector3.Distance(land, Walked(to, land, -right, 1.5f));
            if (Mathf.Max(roomRight, roomLeft) < .3f) { NoteTight("no room along the board"); return null; }
            bool turnRight = roomRight >= roomLeft;
            float yaw = Yaw(direction);
            var link = Link(CatLinkKind.Drop, from, to, start, land, yaw, LinkCost(CatLinkKind.Drop, land.y - start.y) * .8f);
            link.tight = turnRight ? "TightEdgeDropRight" : "TightEdgeDropLeft";
            link.endYaw = yaw + (turnRight ? 90 : -90);
            return link;
        }

        // Slow only the airborne part of a leap so its height matches real gravity.
        static void Stretch(CatNavigationWorld.Motion m, float height)
        {
            float clip = m.seconds, air = (m.profile.catchPhase - m.profile.liftPhase) * clip, needed = Mathf.Sqrt(2 * height / 9.81f);
            m.warpLift = m.profile.liftPhase; m.warpCatch = m.profile.catchPhase;
            m.warpScale = Mathf.Max(1, needed / Mathf.Max(.01f, air));
            m.seconds = clip + air * (m.warpScale - 1);
            m.clipSeconds = clip;
        }

        CatNavigation.Place Local(Vector3 local, TrainCar car) => new CatNavigation.Place { frame = frame, local = local, car = car };

        bool NearGuide(Vector3 world)
        {
            foreach (var guide in guides)
            {
                var p = guide.transform.InverseTransformPoint(world) - guide.center;
                var h = guide.size * .5f;
                if (Mathf.Abs(p.x) <= h.x + .25f && Mathf.Abs(p.z) <= h.z + .5f && p.y >= -h.y - .25f && p.y <= h.y + .3f) return true;
            }
            // Boarding steps beside a doorway are part of the way in, not an obstacle to it.
            var local = frame.InverseTransformPoint(world);
            foreach (var door in Doors)
                if (Vector2.Distance(new Vector2(local.x, local.z), new Vector2(door.x, door.z)) < 1f && local.y < door.y + .45f) return true;
            return false;
        }

        bool Solid(Collider c, Vector3 at, bool ladder) => c && !ignored.Contains(c) && !(ladder && NearGuide(at));

        static readonly RaycastHit[] rayHits = new RaycastHit[16];
        bool LineBlocked(Vector3 from, Vector3 to, bool ladder)
        {
            var delta = to - from; float length = delta.magnitude;
            if (length < .001f) return false;
            int count = Physics.RaycastNonAlloc(from, delta / length, rayHits, length, Mask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++) if (Solid(rayHits[i].collider, rayHits[i].point, ladder)) return true;
            return false;
        }

        // Spine spheres plus a two-way line: small contacts pass, walls and roofs do not.
        // The tight drop's chest brushes down a flush face by design (approved contacts up to about
        // 4 cm), so the general spine test can't judge it. Instead: the perch above the lip, the
        // column the cat falls through 0.2-0.4 m out from the face, and the board where it lands
        // must all be open; so must the space it turns into along the board.
        bool ClearTight(CatNavigationWorld.Motion m, CatLink link)
        {
            var a = m.a.World; var b = m.b.World; var outward = Vector3.ProjectOnPlane(b - a, Vector3.up).normalized;
            bool Open(Vector3 at, float radius)
            {
                int touching = Physics.OverlapSphereNonAlloc(at, radius, overlaps, Mask, QueryTriggerInteraction.Ignore);
                for (int c = 0; c < touching; c++) if (Solid(overlaps[c], at, false)) return false;
                return true;
            }
            // Perch: standing on the lip.
            if (!Open(a + Vector3.up * .2f, .07f) || !Open(a + outward * .1f + Vector3.up * .2f, .07f)) return false;
            // The fall: a column beside the face, from just below the lip down to the board.
            var column = b + outward * .05f;
            for (float y = b.y + .22f; y <= a.y - .12f; y += .1f)
                if (!Open(new Vector3(column.x, y, column.z), .07f)) return false;
            // Landing, and room along the board in the direction it turns to.
            var along = Quaternion.Euler(0, link.endYaw - link.yaw, 0) * outward;
            foreach (float d in new[] { -.15f, 0f, .15f })
                if (!Open(b + along * d + Vector3.up * .18f, .07f)) return false;
            return true;
        }

        bool Clear(CatNavigationWorld.Motion m, bool ladder)
        {
            float length = Vector3.Distance(m.Point(0), m.Point(1)) + Mathf.Abs(m.a.World.y - m.b.World.y);
            int n = Mathf.Clamp(Mathf.CeilToInt(length / .07f), 10, 48);
            Vector3 previous = m.Point(.1f) + Vector3.up * .18f;
            for (int i = 2; i <= n; i++)
            {
                float t = Mathf.Lerp(.1f, .92f, (i - 1f) / (n - 1f));
                var p = m.Point(t); var rotation = m.Rotation(t); var centre = p + Vector3.up * .18f;

                foreach (float along in new[] { -.14f, 0f, .14f })
                {
                    var at = centre + rotation * Vector3.forward * along;
                    int touching = Physics.OverlapSphereNonAlloc(at, .05f, overlaps, Mask, QueryTriggerInteraction.Ignore);
                    for (int c = 0; c < touching; c++) if (Solid(overlaps[c], at, ladder)) return false;
                }
                if (LineBlocked(previous, centre, ladder) || LineBlocked(centre, previous, ladder)) return false;
                previous = centre;
            }
            return true;
        }

        // The measured body of a profiled clip, frame by frame, for every leap and drop. Limbs
        // over the edge are allowed: forward of the edge on a climb, or behind it on a drop, the
        // body only has to stay above the deck. Everything else must be in open air. The inset
        // covers the wrist's brief sink at the catch; the tail is not part of these slices.
        bool ClearBody(CatNavigationWorld.Motion m, CatLink link, bool ladder)
        {
            var flat = Vector3.ProjectOnPlane(link.b - link.a, Vector3.up);
            float distance = flat.magnitude;
            if (distance < .02f) return false;
            var direction = flat / distance;
            bool up = link.b.y > link.a.y;
            var deck = up ? link.to : link.from; var anchor = up ? link.b : link.a;
            float sign = up ? -1 : 1, reached = 0;
            for (float d = Cell; d <= distance; d += Cell)
            {
                if (FindOn(deck, anchor + direction * sign * d) == null) break;
                reached = d;
            }
            // The other end lies underneath the surface: the move would pass through it.
            if (reached >= distance - Cell) { VerticalBlock = "other end is under the surface"; return false; }
            var edge = frame.TransformPoint(anchor + direction * sign * reached);
            float deckHeight = frame.TransformPoint(anchor).y;
            for (int i = 0; i <= 50; i++)
            {
                float phase = i / 50f; var root = m.Point(phase); var rotation = m.Rotation(phase);
                var forward = rotation * Vector3.forward;
                // The true edge lies up to one map cell outboard of the edge cell's centre.
                float face = Vector3.Dot(edge - root, forward) + (up ? -Cell : Cell), height = deckHeight - root.y;
                foreach (var slice in m.profile.frames[i].slices)
                {
                    float split = Mathf.Clamp(face, slice.min.z, slice.max.z);
                    if (!SlicePart(root, rotation, slice, slice.min.z, split, !up, height, ladder, i)) return false;
                    if (!SlicePart(root, rotation, slice, split, slice.max.z, up, height, ladder, i)) return false;
                }
            }
            return true;
        }

        bool SlicePart(Vector3 root, Quaternion rotation, HighJumpProfile.Slice slice, float from, float to, bool onDeck, float height, bool ladder, int frameIndex)
        {
            float thickness = to - from, whole = slice.max.z - slice.min.z;
            if (thickness <= 0) return true;
            // A sliver cut off at the edge is the contact the clip is authored to make.
            if (thickness < .05f && thickness < whole) return true;
            var min = new Vector3(slice.min.x, onDeck ? Mathf.Max(slice.min.y, height) : slice.min.y, from);
            var max = new Vector3(slice.max.x, slice.max.y, to);
            if (min.y >= max.y) return true;
            var half = (max - min) * .5f - Vector3.one * .025f;
            half = new Vector3(Mathf.Max(half.x, .005f), Mathf.Max(half.y, .005f), Mathf.Max(half.z, .005f));
            var centre = root + rotation * ((min + max) * .5f);
            int touching = Physics.OverlapBoxNonAlloc(centre, half, overlaps, rotation, Mask, QueryTriggerInteraction.Ignore);
            for (int c = 0; c < touching; c++) if (Solid(overlaps[c], centre, ladder))
            {
                VerticalBlock = "frame " + frameIndex + " hit " + overlaps[c].name + " at " + frame.InverseTransformPoint(centre).ToString("F3");
                return false;
            }
            return true;
        }

        // Door panels are ignored by the collision checks because they swing, so any jump
        // whose path crosses a doorway needs that door open, wherever it starts and ends.
        void GateByDoor(CatLink link, CatNavigationWorld.Motion m)
        {
            if (link.door != null || !(link.Airborne || link.kind == CatLinkKind.Hop)) return;
            for (float t = 0; t <= 1.001f; t += .04f)
            {
                var p = frame.InverseTransformPoint(m.Point(Mathf.Min(1, t)));
                for (int i = 0; i < Doors.Count; i++)
                    if (Vector2.Distance(new Vector2(p.x, p.z), new Vector2(Doors[i].x, Doors[i].z)) < .45f && p.y >= Doors[i].y - .15f && p.y <= Doors[i].y + 1.7f)
                    { link.door = DoorNames[i]; return; }
            }
        }

        bool Accept(TrainCar car, OwnedCatLibrary library, CatLink link)
        {
            var a = Local(link.a, car); var b = Local(link.b, car);
            if (link.kind == CatLinkKind.Hop)
            {
                // A hop may need a taller arc to clear a low lip.
                foreach (float lift in new[] { .16f, .5f, 1f })
                {
                    link.lift = lift;
                    var hop = BuildMotion(link, a, b, frame, library);
                    if (Clear(hop, link.ladder)) { GateByDoor(link, hop); Links.Add(link); return true; }
                }
                return false;
            }
            var motion = BuildMotion(link, a, b, frame, library);
            bool clear = link.vertical && motion.clip != "VerticalLeap" ? false : link.tight != null ? ClearTight(motion, link) : motion.profile != null ? ClearBody(motion, link, link.ladder) : Clear(motion, link.ladder);
            if (!clear) { if (link.vertical) VerticalBlocked++; return false; }
            GateByDoor(link, motion);
            Links.Add(link);
            return true;
        }

        static bool WithinReach(Patch a, Patch b, float reach) =>
            a.min.x - reach <= b.max.x && b.min.x - reach <= a.max.x && a.min.z - reach <= b.max.z && b.min.z - reach <= a.max.z;

        CatLinkKind? Classify(Patch a, Patch b, float flat, float dy)
        {
            bool crossing = a.cab != b.cab;
            if (Mathf.Abs(dy) <= WalkOverRise && flat <= .22f) return CatLinkKind.WalkOver;
            if (dy > WalkOverRise && dy <= .36f && flat >= .15f && flat <= .62f) return CatLinkKind.StepUp;
            if (dy < -WalkOverRise && dy >= -.36f && flat >= .15f && flat <= .72f) return CatLinkKind.StepDown;
            if (crossing) return Mathf.Abs(dy) <= .7f && flat <= .9f ? CatLinkKind.Hop : (CatLinkKind?)null;
            if (Mathf.Abs(dy) <= .34f && flat > .22f && flat <= .9f) return CatLinkKind.Hop;
            if (dy > .34f && dy <= MaxPatchLeap && flat >= .2f && flat <= 1.1f) return CatLinkKind.Leap;
            if (dy < -.34f && dy >= -MaxDrop && flat <= 1.2f) return CatLinkKind.Drop;
            return null;
        }

        // Moves along a surface for as far as it lasts, up to the requested distance.
        internal Vector3 Walked(Patch patch, Vector3 from, Vector3 direction, float distance)
        {
            var best = from;
            for (float d = .05f; d <= distance + .001f; d += .05f)
            {
                var cell = Find(from + direction * d, .08f);
                if (cell == null || cell.patch != patch) break;
                best = new Vector3(from.x + direction.x * d, cell.y, from.z + direction.z * d);
            }
            return best;
        }

        string DoorAt(Vector3 middle)
        {
            string best = null; float bestDistance = .9f;
            for (int i = 0; i < Doors.Count; i++)
            {
                float distance = Vector2.Distance(new Vector2(middle.x, middle.z), new Vector2(Doors[i].x, Doors[i].z));
                if (distance < bestDistance && Mathf.Abs(middle.y - Doors[i].y) < .7f) { best = DoorNames[i]; bestDistance = distance; }
            }
            return best;
        }

        // True when no part of the vehicle is overhead here, so the cat isn't underneath it.
        bool OpenGround(Vector3 p)
        {
            for (int x = -4; x <= 4; x++) for (int z = -4; z <= 4; z++)
                if (grid.ContainsKey(Key(p) + new Vector2Int(x, z))) return false;
            return true;
        }

        string DoorBeside(Vector3 point)
        {
            string best = null; float bestDistance = .75f;
            for (int i = 0; i < Doors.Count; i++)
            {
                float distance = Vector2.Distance(new Vector2(point.x, point.z), new Vector2(Doors[i].x, Doors[i].z));
                if (distance < bestDistance) { best = DoorNames[i]; bestDistance = distance; }
            }
            return best;
        }

        CatLink Link(CatLinkKind kind, Patch from, Patch to, Vector3 a, Vector3 b, float yaw, float cost, bool ladder = false) =>
            new CatLink { kind = kind, from = from, to = to, a = a, b = b, yaw = yaw, endYaw = yaw, cost = cost, ladder = ladder };

        static float LinkCost(CatLinkKind kind, float rise)
        {
            float height = Mathf.Abs(rise);
            switch (kind)
            {
                case CatLinkKind.WalkOver: return .3f;
                case CatLinkKind.StepUp: case CatLinkKind.StepDown: return 1.6f;
                case CatLinkKind.Hop: return 2f;
                case CatLinkKind.Leap: return 4f + height * 2f;
                case CatLinkKind.Drop: return 3f + height * 1.5f;
                default: return 3f;
            }
        }

        IEnumerable<bool> PairLinks(TrainCar car, OwnedCatLibrary library, Patch from, Patch to, List<SurfaceCell> boundaryFrom, List<SurfaceCell> boundaryTo)
        {
            bool crossing = from.cab != to.cab;
            if (crossing && !DoorsKnown) yield break;
            var found = new List<Candidate>();
            // Long boards have thousands of edge cells; a sample is plenty to find their links.
            int stepFrom = Mathf.Max(2, boundaryFrom.Count / 120), stepTo = Mathf.Max(2, boundaryTo.Count / 120);
            for (int i = 0; i < boundaryFrom.Count; i += stepFrom)
            {
                if (i % (stepFrom * 8) == 0) yield return false;
                for (int j = 0; j < boundaryTo.Count; j += stepTo)
                {
                    var a = boundaryFrom[i]; var b = boundaryTo[j];
                    float dx = (b.x - a.x) * Cell, dz = (b.z - a.z) * Cell, flat = Mathf.Sqrt(dx * dx + dz * dz), dy = b.y - a.y;
                    if (flat > 1.25f) continue;
                    var kind = Classify(from, to, flat, dy);
                    if (kind.HasValue) found.Add(new Candidate { kind = kind.Value, a = a, b = b, score = flat + Mathf.Abs(dy) * .5f });
                }
            }
            foreach (var group in found.GroupBy(c => c.kind))
            {
                var accepted = new List<Vector3>();
                foreach (var c in group.OrderBy(x => x.score).Take(160))
                {
                    if (accepted.Count >= 3) break;
                    var a = c.a.Point; var b = c.b.Point;
                    var flat = Vector3.ProjectOnPlane(b - a, Vector3.up);
                    if (flat.sqrMagnitude < .0004f) continue;
                    var direction = flat.normalized;
                    float distance = flat.magnitude;
                    switch (c.kind)
                    {
                        case CatLinkKind.WalkOver: b = Walked(to, b, direction, .05f); break;
                        case CatLinkKind.StepUp: { float extra = Mathf.Max(0, .45f - distance); a = Walked(from, a, -direction, extra * .55f); b = Walked(to, b, direction, extra * .45f); break; }
                        case CatLinkKind.StepDown: { float extra = Mathf.Max(0, .5375f - distance); a = Walked(from, a, -direction, extra * .55f); b = Walked(to, b, direction, extra * .45f); break; }
                        case CatLinkKind.Hop: b = Walked(to, b, direction, .12f); break;
                        case CatLinkKind.Leap: a = Walked(from, a, -direction, .3f); b = Walked(to, b, direction, .18f); break;
                        default: b = Walked(to, b, direction, .18f); break;
                    }
                    if (accepted.Any(p => Vector3.Distance(p, a) < .45f)) continue;
                    // Onto a narrow board, the tight drop lands facing along it; the plain drop stays the fallback.
                    if (c.kind == CatLinkKind.Drop && !crossing)
                    {
                        var tightLink = TightDropLink(from, to, c.a, direction);
                        if (tightLink != null && Accept(car, library, tightLink)) { TightDrops++; accepted.Add(a); yield return false; continue; }
                        if (tightLink != null) NoteTight("path blocked from " + tightLink.a.ToString("F2"));
                    }
                    string door = null;
                    if (crossing && Doors.Count > 0) { door = DoorAt((a + b) * .5f); if (door == null) continue; }
                    var link = Link(c.kind, from, to, a, b, Yaw(direction), LinkCost(c.kind, b.y - a.y));
                    link.door = door;
                    if (Accept(car, library, link)) accepted.Add(a);
                    yield return false;
                }
            }
        }

        IEnumerable<bool> QuarterLinks(TrainCar car, OwnedCatLibrary library, Patch patch)
        {
            var best = new Dictionary<string, CatLink>(); var score = new Dictionary<string, int>();
            for (int i = 0; i < patch.cells.Count; i += 2)
            {
                var cell = patch.cells[i];
                if (i % 64 == 0) yield return false;
                for (int heading = 0; heading < 8; heading++)
                    for (int sign = -1; sign <= 1; sign += 2)
                    {
                        float yaw = heading * 45f;
                        var end = cell.Point + Quaternion.Euler(0, yaw, 0) * new Vector3(sign * .548f, .552f, 0);
                        var target = Find(end, .09f);
                        if (target == null || target.patch == patch || target.patch.cab != patch.cab) continue;
                        string key = target.patch.id + ":" + sign + ":" + heading;
                        int value = Mathf.Min(target.edge, 4) * 2 + Mathf.Min(cell.edge, 2);
                        if (score.TryGetValue(key, out int known) && known >= value) continue;
                        score[key] = value;
                        var link = Link(sign > 0 ? CatLinkKind.QuarterRight : CatLinkKind.QuarterLeft, patch, target.patch, cell.Point, target.Point, yaw, 2.5f);
                        link.endYaw = yaw + sign * 90;
                        best[key] = link;
                    }
            }
            foreach (var link in best.Values.OrderBy(l => l.to.id)) { Accept(car, library, link); yield return false; }
        }

        IEnumerable<bool> GroundLinks(TrainCar car, OwnedCatLibrary library, Patch patch)
        {
            // Stock locos mark their boarding points with ladders.
            for (int l = 0; l < LadderTops.Count; l++)
            {
                var top = LadderTops[l];
                SurfaceCell landing = null; float bestDistance = .45f;
                foreach (var cell in patch.cells)
                {
                    if (Mathf.Abs(cell.y - top.y) > .25f) continue;
                    float distance = Vector2.Distance(new Vector2(cell.Point.x, cell.Point.z), new Vector2(top.x, top.z));
                    if (distance < bestDistance) { landing = cell; bestDistance = distance; }
                }
                if (landing == null) continue;
                // A ladder straight into a cab still has to go through its door.
                string ladderDoor = patch.cab && Doors.Count > 0 ? DoorBeside(landing.Point) : null;
                if (patch.cab && (!DoorsKnown || Doors.Count > 0 && (ladderDoor == null || !doorsOntoGround.Contains(ladderDoor)))) continue;
                float rise = landing.y - GroundEstimate;
                if (rise > MaxGroundLeap) continue;
                var normal = LadderNormals[l]; bool made = false;
                foreach (var facing in new[] { normal, -normal, Vector3.right, Vector3.left, Vector3.forward, Vector3.back })
                {
                    if (made || facing.sqrMagnitude < .5f) continue;
                    foreach (float setback in new[] { .75f, .55f, .95f })
                    {
                        var ground = landing.Point - facing * setback; ground.y = GroundEstimate;
                        if (!OpenGround(ground)) continue;
                        yield return false;
                        var boardLink = Link(CatLinkKind.Board, null, patch, ground, landing.Point, Yaw(facing), 2f + rise, true); boardLink.door = ladderDoor;
                        if (Accept(car, library, boardLink))
                        {
                            var dropLink = Link(CatLinkKind.Deboard, patch, null, landing.Point, ground, Yaw(-facing), 2f + rise, true); dropLink.door = ladderDoor;
                            Accept(car, library, dropLink);
                            made = true; break;
                        }
                    }
                }
            }
            // Anything else with open air outboard is a plain leap or drop point.
            // A cab only opens onto the ground through a door, unless it has none at all.
            if (patch.cab && !DoorsKnown) yield break;
            var spaced = new List<Vector3>();
            int visitedCells = 0;
            foreach (var cell in patch.cells.Where(c => c.edge == 0))
            {
                if (++visitedCells % 24 == 0) yield return false;
                var outward = Vector3.zero;
                foreach (var d in new[] { new Vector3(1, 0, 0), new Vector3(-1, 0, 0), new Vector3(0, 0, 1), new Vector3(0, 0, -1) })
                {
                    var neighbour = Find(cell.Point + d * Cell, .08f);
                    if (neighbour == null || neighbour.patch != patch) outward += d;
                }
                if (outward.sqrMagnitude < .5f) continue;
                outward.Normalize();
                if (spaced.Any(p => Vector3.Distance(p, cell.Point) < .6f) || spaced.Count >= 10) continue;
                string door = patch.cab && Doors.Count > 0 ? DoorBeside(cell.Point) : null;
                if (patch.cab && Doors.Count > 0 && (door == null || !doorsOntoGround.Contains(door))) { NoteDoor(door, door == null ? "no door beside" : "not a ground door"); continue; }
                var ground = cell.Point + outward * .75f; ground.y = GroundEstimate;
                if (!OpenGround(ground)) { if (patch.cab) NoteDoor(door, "no open ground"); continue; }
                float rise = cell.y - GroundEstimate; bool any = false;
                // A ladder or a door close by makes a higher leap believable.
                bool assisted = door != null || LadderTops.Any(top => Vector2.Distance(new Vector2(top.x, top.z), new Vector2(cell.Point.x, cell.Point.z)) < .7f);
                if (rise <= (assisted ? MaxGroundLeap : MaxPlainGroundLeap))
                {
                    var landing = Walked(patch, cell.Point, -outward, .2f);
                    foreach (float setback in new[] { .95f, .75f, .55f })
                    {
                        var launch = new Vector3(landing.x, GroundEstimate, landing.z) + outward * setback;
                        if (!OpenGround(launch)) continue;
                        yield return false;
                        var board = Link(CatLinkKind.Board, null, patch, launch, landing, Yaw(-outward), (assisted ? 3f : 6f) + rise * 2f, assisted); board.door = door;
                        if (Accept(car, library, board)) { any = true; break; }
                    }
                }
                if (rise <= MaxDrop)
                {
                    var drop = Link(CatLinkKind.Deboard, patch, null, cell.Point, ground, Yaw(outward), 3f + rise * 1.5f, assisted); drop.door = door;
                    any |= Accept(car, library, drop);
                }
                if (patch.cab) NoteDoor(door, any ? "entry made" : rise > (assisted ? MaxGroundLeap : MaxPlainGroundLeap) && rise > MaxDrop ? "too high" : "clearance rejected");
                if (any) spaced.Add(cell.Point);
                yield return false;
            }
        }

        Vector3 OutwardAt(SurfaceCell cell, Patch patch)
        {
            var outward = Vector3.zero;
            foreach (var d in new[] { new Vector3(1, 0, 0), new Vector3(-1, 0, 0), new Vector3(0, 0, 1), new Vector3(0, 0, -1) })
            {
                var neighbour = Find(cell.Point + d * Cell, .08f);
                if (neighbour == null || neighbour.patch != patch) outward += d;
            }
            return outward;
        }

        // Near-vertical leaps of 1.6-2.2 m up a clear face onto an exterior surface, from the
        // ground or a lower surface. Only played straight on, with the room the clip was made for.
        IEnumerable<bool> VerticalLinks(TrainCar car, OwnedCatLibrary library, Patch patch)
        {
            if (library.VerticalProfile == null || patch.cab) yield break;
            var made = new Dictionary<int, List<Vector3>>(); var failed = new List<Vector3>();
            int visited = 0;
            foreach (var cell in patch.cells.Where(c => c.edge == 0))
            {
                if (++visited % 24 == 0) yield return false;
                var outward = OutwardAt(cell, patch);
                if (outward.sqrMagnitude < .5f) continue;
                outward.Normalize();
                if (failed.Any(p => Vector3.Distance(p, cell.Point) < .2f)) continue;
                var takeoff = cell.Point + outward * VerticalTakeoff;
                float edgeRise = cell.y - GroundEstimate;
                bool inBand = edgeRise >= VerticalMin && edgeRise <= VerticalMax;
                if (!inBand && grid.TryGetValue(Key(takeoff), out var options)) inBand = options.Any(o => o.patch != patch && !o.patch.cab && cell.y - o.y >= VerticalMin && cell.y - o.y <= VerticalMax);
                if (!inBand) continue;
                VerticalInBand++;
                float Reached(Vector3 end) => Vector3.ProjectOnPlane(end - cell.Point, Vector3.up).magnitude;
                if (Reached(Walked(patch, cell.Point, -outward, VerticalDepth)) < VerticalDepth - .03f) { VerticalShallow++; continue; }
                var landing = Walked(patch, cell.Point, -outward, VerticalLanding);
                bool Spaced(int from) => !made.TryGetValue(from, out var list) || list.Count < 6 && !list.Any(p => Vector3.Distance(p, cell.Point) < .6f);
                bool any = false;
                float rise = landing.y - GroundEstimate;
                if (rise >= VerticalMin && rise <= VerticalMax && Spaced(-1))
                {
                    var launch = new Vector3(takeoff.x, GroundEstimate, takeoff.z);
                    if (OpenGround(launch))
                    {
                        var board = Link(CatLinkKind.Board, null, patch, launch, landing, Yaw(-outward), 5f + rise * 2f);
                        board.vertical = true;
                        yield return false;
                        if (Accept(car, library, board))
                        {
                            if (!made.ContainsKey(-1)) made[-1] = new List<Vector3>();
                            made[-1].Add(cell.Point); any = true;
                        }
                    }
                }
                if (grid.TryGetValue(Key(takeoff), out var below))
                    foreach (var start in below.ToArray())
                    {
                        float climb = landing.y - start.y;
                        if (start.patch == patch || start.patch.cab || climb < VerticalMin || climb > VerticalMax || !Spaced(start.patch.id)) continue;
                        // The whole cat has to stand there to take off, hind paws included.
                        var hind = Find(start.Point + outward * .18f, .08f); var fore = Find(start.Point - outward * .18f, .08f);
                        if (hind == null || fore == null || hind.patch != start.patch || fore.patch != start.patch) continue;
                        var leap = Link(CatLinkKind.Leap, start.patch, patch, start.Point, landing, Yaw(-outward), LinkCost(CatLinkKind.Leap, climb) + 2f);
                        leap.vertical = true;
                        yield return false;
                        if (Accept(car, library, leap))
                        {
                            if (!made.ContainsKey(start.patch.id)) made[start.patch.id] = new List<Vector3>();
                            made[start.patch.id].Add(cell.Point); any = true;
                        }
                    }
                if (!any) failed.Add(cell.Point);
            }
        }

        // A door reachable along a board or step is used that way. Only a door with
        // no surface route into it is leapt into directly from the ground.
        void FindDoorsOntoGround()
        {
            for (int i = 0; i < Doors.Count; i++)
            {
                var door = new Vector2(Doors[i].x, Doors[i].z);
                bool reachable = Links.Any(l => l.from != null && l.to != null && l.from.cab != l.to.cab && Vector2.Distance(door, new Vector2((l.a.x + l.b.x) * .5f, (l.a.z + l.b.z) * .5f)) < .9f);
                if (!reachable) doorsOntoGround.Add(DoorNames[i]);
                CatJournal.Write("MAP door " + DoorNames[i] + " at " + Doors[i].ToString("F2") + (reachable ? ": reached along a step or board, not a ground door" : ": ground door") + (DoorNames.Count(n => n == DoorNames[i]) > 1 ? " (NAME SHARED by " + DoorNames.Count(n => n == DoorNames[i]) + " doors)" : ""));
            }
        }

        void JournalDoorNotes()
        {
            foreach (var pair in doorNotes)
                CatJournal.Write("MAP door " + pair.Key + " ground entries: " + string.Join(", ", pair.Value.Select(kv => kv.Key + "=" + kv.Value).ToArray()));
        }

        IEnumerable<bool> BakeLinks(TrainCar car, OwnedCatLibrary library)
        {
            var boundary = Patches.ToDictionary(p => p, p => p.cells.Where(c => c.edge == 0).ToList());
            foreach (var from in Patches)
                foreach (var to in Patches)
                {
                    if (from == to || !WithinReach(from, to, 1.25f)) continue;
                    foreach (var slice in PairLinks(car, library, from, to, boundary[from], boundary[to])) yield return slice;
                }
            if (library.Retained != null)
                foreach (var patch in Patches) foreach (var slice in QuarterLinks(car, library, patch)) yield return slice;
            FindDoorsOntoGround();
            foreach (var patch in Patches) foreach (var slice in GroundLinks(car, library, patch)) yield return slice;
            JournalDoorNotes();
            foreach (var patch in Patches) foreach (var slice in VerticalLinks(car, library, patch)) yield return slice;
        }

        // ---- Runtime lookups, in vehicle coordinates. No physics below this line. ----

        internal bool LineOnPatch(Patch patch, Vector3 a, Vector3 b)
        {
            int steps = Mathf.CeilToInt(Vector3.ProjectOnPlane(b - a, Vector3.up).magnitude / Cell);
            for (int i = 0; i <= steps; i++)
            {
                var p = Vector3.Lerp(a, b, steps == 0 ? 0 : i / (float)steps);
                var cell = FindOn(patch, p);
                if (cell == null) return false;
            }
            return true;
        }

        internal SurfaceCell FindOn(Patch patch, Vector3 local)
        {
            if (!grid.TryGetValue(Key(local), out var list)) return null;
            foreach (var cell in list) if (cell.patch == patch) return cell;
            return null;
        }

        // A walking line across a surface: straight when it can be, around things when not.
        internal List<Vector3> WalkPath(Patch patch, Vector3 from, Vector3 to)
        {
            var result = new List<Vector3> { from };
            if (LineOnPatch(patch, from, to)) { result.Add(to); return result; }
            var start = Nearest(from, .3f, .15f); var goal = Nearest(to, .3f, .15f);
            if (start == null || goal == null || start.patch != patch || goal.patch != patch) { result.Add(to); return result; }
            float Estimate(SurfaceCell c) => Vector2.Distance(new Vector2(c.x, c.z), new Vector2(goal.x, goal.z));
            int order = 0;
            var open = new SortedDictionary<Vector2, SurfaceCell>(Comparer<Vector2>.Create((l, r) => l.x != r.x ? l.x.CompareTo(r.x) : l.y.CompareTo(r.y)));
            open[new Vector2(Estimate(start), order++)] = start;
            var cost = new Dictionary<SurfaceCell, float> { [start] = 0 };
            var parent = new Dictionary<SurfaceCell, SurfaceCell>();
            var closed = new HashSet<SurfaceCell>();
            while (open.Count > 0)
            {
                var first = open.First(); open.Remove(first.Key);
                var here = first.Value;
                if (!closed.Add(here)) continue;
                if (here == goal) break;
                for (int dx = -1; dx <= 1; dx++) for (int dz = -1; dz <= 1; dz++)
                {
                    if (dx == 0 && dz == 0) continue;
                    if (!grid.TryGetValue(new Vector2Int(here.x + dx, here.z + dz), out var list)) continue;
                    foreach (var n in list)
                    {
                        if (n.patch != patch || closed.Contains(n)) continue;
                        // Keep away from board edges where there is room to.
                        float next = cost[here] + (dx != 0 && dz != 0 ? 1.414f : 1f) + (n.edge < 2 ? .6f : 0);
                        if (cost.TryGetValue(n, out float known) && known <= next) continue;
                        cost[n] = next; parent[n] = here;
                        open[new Vector2(next + Estimate(n), order++)] = n;
                    }
                }
            }
            if (!parent.ContainsKey(goal)) { result.Add(to); return result; }
            var cells = new List<Vector3> { to };
            for (var c = goal; c != start; c = parent[c]) cells.Add(c.Point);
            cells.Reverse();
            // Shortcut every corner the surface allows.
            var cursor = from;
            for (int i = 0; i < cells.Count;)
            {
                int far = i;
                for (int j = cells.Count - 1; j > i; j--) if (LineOnPatch(patch, cursor, cells[j])) { far = j; break; }
                result.Add(cells[far]); cursor = cells[far]; i = far + 1;
            }
            return result;
        }
    }
}
