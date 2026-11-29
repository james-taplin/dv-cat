using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace DVCat
{
    // Ctrl+Shift+F11: records the real surface around the cat, so a spot that fails in game
    // (a crossing, a platform edge) can be replayed in the offline lab. Game meshes often
    // can't be read directly, so it samples with rays; steep faces come back as their normals.
    internal static class CatSpotCapture
    {
        const float Spacing = .05f, HalfExtent = 6f;
        internal static void Take(OwnedCatBody body)
        {
            var folder = Path.Combine(Main.Entry.Path, "captures");
            Directory.CreateDirectory(folder);
            var centre = body.transform.position;
            int count = Mathf.RoundToInt(HalfExtent * 2 / Spacing) + 1;
            var text = new StringBuilder(count * count * 16);
            var invariant = CultureInfo.InvariantCulture;
            text.Append("{\"spacing\":").Append(Spacing.ToString(invariant)).Append(",\"count\":").Append(count).Append(",\"catY\":0,\"heights\":[");
            int found = 0;
            for (int z = 0; z < count; z++)
                for (int x = 0; x < count; x++)
                {
                    var origin = centre + new Vector3(x * Spacing - HalfExtent, 4, z * Spacing - HalfExtent);
                    if (x + z > 0) text.Append(',');
                    // Only the world beneath: a train is measured separately.
                    float nearest = float.PositiveInfinity, height = 0;
                    foreach (var ray in Physics.RaycastAll(origin, Vector3.down, 12, OwnedCatPhysics.GroundSupport, QueryTriggerInteraction.Ignore))
                        if (ray.distance < nearest && !TrainCar.Resolve(ray.collider.gameObject)) { nearest = ray.distance; height = ray.point.y - centre.y; }
                    if (float.IsInfinity(nearest)) text.Append("null");
                    else { text.Append(height.ToString("F3", invariant)); found++; }
                }
            text.Append("]}");
            string name = "spot-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json";
            File.WriteAllText(Path.Combine(folder, name), text.ToString());
            CatJournal.Write("CAPTURE " + name + " surface points=" + found + " of " + count * count);
        }
    }
}
