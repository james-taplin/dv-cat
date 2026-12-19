using UnityEngine;

namespace DVCat
{
    // 1.2: where a parcel's display copy sits on a shop shelf. The shelf's front edge is local Z 0 and goods
    // stand behind it (-Z), on Y 0, centred on X. Measured from the meshes, so the item's pivot doesn't matter.
    internal static class ShelfPreviewLayout
    {
        // Behind the edge, and still inside the 0.2 m depth that item_info.json reserves.
        internal const float Setback = .01f;
        // The front of an item faces the shopper.
        internal static readonly Quaternion Facing = Quaternion.Euler(0, 180, 0);

        internal static bool Place(Transform shelf, Transform preview)
        {
            preview.rotation = shelf.rotation * Facing;
            if (!Measure(shelf, preview, out var bounds)) return false;
            preview.position += shelf.TransformVector(new Vector3(-bounds.center.x, -bounds.min.y, -Setback - bounds.max.z));
            return true;
        }

        internal static bool Measure(Transform shelf, Transform preview, out Bounds bounds)
        {
            bounds = default; bool any = false;
            foreach (var filter in preview.GetComponentsInChildren<MeshFilter>(true))
            {
                if (!filter.sharedMesh) continue;
                var mesh = filter.sharedMesh.bounds; var toShelf = shelf.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                {
                    var corner = toShelf.MultiplyPoint3x4(mesh.center + Vector3.Scale(mesh.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1)));
                    if (any) bounds.Encapsulate(corner); else { bounds = new Bounds(corner, Vector3.zero); any = true; }
                }
            }
            return any;
        }
    }
}
