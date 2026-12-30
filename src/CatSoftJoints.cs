using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace DVCat
{
    // Helper joints that only the cat's surface follows. The clips move the cat's own 43 bones as ever; after
    // each picture the helpers are laid between them, so that elbows, knees and the neck keep their flesh and the
    // tail bends in one even curve. tools/cat-model/soft.py explains them and has the same sums; Build-SmoothCat.ps1
    // compares the two.
    internal sealed class CatSoftJoints
    {
        // A helper lies between two bones, halfway in place and turn. As they fold it shifts (metres) and swells, learnt
        // together with the surface. Along the tail it has no two bones of its own. usual: the way that joint bends, in
        // degrees about the cat's side-to-side axis. Some fold past half a turn (a wrist tucked under a loaf); from
        // here "half as far" always means the way the joint really bends.
        internal struct Helper { public string name, parent, child; public Vector3 rest, fold, lean; public float usual, swell; }

        // One line for each helper, in that order: name parent child usual, rest x y z, fold x y z, lean x y z, swell.
        internal static Helper[] Read(string text)
        {
            var found = new List<Helper>();
            foreach (var line in text.Split('\n'))
            {
                var part = line.Split(new[] { ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                if (part.Length == 0 || part[0][0] == '#') continue;
                if (part.Length != 14) throw new InvalidDataException("Cat soft joints: " + line);
                float N(int i) => float.Parse(part[i], NumberStyles.Float, CultureInfo.InvariantCulture);
                found.Add(new Helper { name = part[0], parent = part[1], child = part[2], usual = N(3), rest = new Vector3(N(4), N(5), N(6)), fold = new Vector3(N(7), N(8), N(9)), lean = new Vector3(N(10), N(11), N(12)), swell = N(13) });
            }
            return found.ToArray();
        }

        struct Bone { public Transform bone; public Vector3 rest; public Quaternion undo; }
        struct Joint { public Transform at; public int parent, child; public Vector3 above, below; public float cos, sin; public Helper learnt; }
        struct Segment { public Transform at; public Vector3 keep, way; public float swell; }

        const int Tail = 12;
        readonly Transform root;
        readonly Bone[] bones;
        readonly Vector3[] place;
        readonly Quaternion[] turn;
        readonly Joint[] joints;
        readonly Segment[] tail = new Segment[Tail + 1];
        // Along the tail: three places inside the rump, its twelve bones, its tip and one beyond.
        readonly int[] owner = new int[Tail + 5];
        readonly Vector3[] arm = new Vector3[Tail + 5], at = new Vector3[Tail + 5], centre = new Vector3[Tail + 3];
        readonly Quaternion[] along = new Quaternion[Tail + 5], smooth = new Quaternion[Tail + 1];

        // root: the cat, whose space the helpers live in. skin still wears its own surface, with its own bones.
        internal CatSoftJoints(Transform root, SkinnedMeshRenderer skin, Helper[] helpers, Transform[] places)
        {
            this.root = root;
            var all = skin.bones; var binds = skin.sharedMesh.bindposes; var toCat = root.worldToLocalMatrix * skin.transform.localToWorldMatrix; var index = new Dictionary<string, int>();
            bones = new Bone[all.Length]; place = new Vector3[all.Length]; turn = new Quaternion[all.Length];
            for (int i = 0; i < all.Length; i++)
            {
                var rest = toCat * binds[i].inverse; index.Add(all[i].name, i);
                bones[i] = new Bone { bone = all[i], rest = rest.GetColumn(3), undo = Quaternion.Inverse(rest.rotation) };
            }
            var found = new List<Joint>(); int tails = 0;
            for (int i = 0; i < helpers.Length; i++)
            {
                var h = helpers[i];
                if (h.name.StartsWith("Soft.Tail.", StringComparison.Ordinal)) { tail[int.Parse(h.name.Substring(10), CultureInfo.InvariantCulture)] = new Segment { at = places[i], swell = h.swell }; tails++; continue; }
                int child = index[h.child], parent = index[h.parent]; float half = h.usual * Mathf.Deg2Rad * .5f;
                found.Add(new Joint { at = places[i], child = child, parent = parent, above = h.rest - bones[parent].rest, below = h.rest - bones[child].rest, cos = Mathf.Cos(half), sin = Mathf.Sin(half), learnt = h });
            }
            if (tails != Tail + 1) throw new InvalidDataException("Cat soft joints: " + tails + " helpers for the tail");
            joints = found.ToArray();
            var line = new Vector3[Tail + 5]; int pelvis = index["Pelvis"], last = index["Tail.12"];
            for (int i = 0; i < Tail; i++) { owner[3 + i] = index["Tail." + (i + 1).ToString("00", CultureInfo.InvariantCulture)]; line[3 + i] = bones[owner[3 + i]].rest; }
            var into = line[3] - line[4]; var beyond = line[Tail + 2] - line[Tail + 1];
            for (int i = 0; i < 3; i++) { owner[i] = pelvis; line[i] = line[3] + (3 - i) * into; }
            for (int i = 0; i < 2; i++) { owner[Tail + 3 + i] = last; line[Tail + 3 + i] = line[Tail + 2] + (1 + i) * beyond; }
            for (int i = 0; i < line.Length; i++) arm[i] = line[i] - bones[owner[i]].rest;
            for (int i = 0; i <= Tail; i++)
            {
                var mean = Vector3.zero; for (int k = 0; k < 5; k++) mean += Share(k) * line[i + k];
                tail[i].keep = line[i + 2] - mean; tail[i].way = (line[i + 3] - line[i + 1]).normalized;
            }
        }

        static float Share(int k) => k == 2 ? .375f : k == 1 || k == 3 ? .25f : .0625f;
        static Quaternion Unit(float x, float y, float z, float w) { float n = 1f / Mathf.Max(Mathf.Sqrt(x * x + y * y + z * z + w * w), 1e-9f); return new Quaternion(x * n, y * n, z * n, w * n); }

        // After the bones have been placed for this picture, and before anything is drawn.
        internal void Follow()
        {
            var toCat = root.worldToLocalMatrix; var upright = Quaternion.Inverse(root.rotation);
            for (int i = 0; i < bones.Length; i++) { place[i] = toCat.MultiplyPoint3x4(bones[i].bone.position); turn[i] = upright * bones[i].bone.rotation * bones[i].undo; }
            for (int i = 0; i < joints.Length; i++)
            {
                var j = joints[i]; var above = turn[j.parent]; var r = Quaternion.Inverse(above) * turn[j.child];
                if (r.w * j.cos + r.x * j.sin < 0) r = new Quaternion(-r.x, -r.y, -r.z, -r.w);
                float fold = 1 - r.w, lean = r.x, size = 1 + j.learnt.swell * fold; var half = above * Unit(r.x, r.y, r.z, r.w + 1);
                Put(j.at, (place[j.parent] + above * j.above + place[j.child] + turn[j.child] * j.below) * .5f + half * (fold * j.learnt.fold + lean * j.learnt.lean), half, size);
            }
            for (int i = 0; i < at.Length; i++) { along[i] = turn[owner[i]]; at[i] = place[owner[i]] + along[i] * arm[i]; }
            centre[0] = at[1]; centre[Tail + 2] = at[Tail + 3];
            for (int i = 0; i <= Tail; i++)
            {
                var middle = along[i + 2]; float x = 0, y = 0, z = 0, w = 0; var mean = Vector3.zero;
                for (int k = 0; k < 5; k++)
                {
                    var q = along[i + k]; float share = Share(k), sign = Quaternion.Dot(q, middle) < 0 ? -share : share;
                    x += sign * q.x; y += sign * q.y; z += sign * q.z; w += sign * q.w; mean += share * at[i + k];
                }
                smooth[i] = Unit(x, y, z, w); centre[i + 1] = mean + smooth[i] * tail[i].keep;
            }
            for (int i = 0; i <= Tail; i++)
            {
                var from = smooth[i] * tail[i].way; var to = (centre[i + 2] - centre[i]).normalized; var c = Vector3.Cross(from, to);
                float size = 1 + tail[i].swell * (1 - Mathf.Abs(Quaternion.Dot(along[i], along[i + 4])));
                Put(tail[i].at, centre[i + 1], Unit(c.x, c.y, c.z, 1 + Vector3.Dot(from, to)) * smooth[i], size);
            }
        }

        static void Put(Transform helper, Vector3 at, Quaternion turn, float size)
        {
            helper.localPosition = at; helper.localRotation = turn; helper.localScale = new Vector3(size, size, size);
        }
    }
}
