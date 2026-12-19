using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

namespace DVCat
{
    // 1.0.3: clips re-authored for natural paw movement (tools/cat-motion). They load after the
    // approved set; a clip of the same name takes over, along with its root travel. Without the
    // bundle the cat simply keeps the older clips.
    internal sealed class CatNaturalMotion : IDisposable
    {
#pragma warning disable 0649 // Filled from natural-motion.json.
        internal sealed class Manifest { public int schema; public string bundle; public string[] names; public CatRetainedMotions.Motion[] clips; }
#pragma warning restore 0649
        AssetBundle bundle;
        internal readonly HashSet<string> Names = new HashSet<string>();

        internal static CatNaturalMotion Load(string directory, Dictionary<string, AnimationClip> clips, CatRetainedMotions retained)
        {
            if (!File.Exists(Path.Combine(directory, "natural-motion.json")) || retained == null) return null;
            return Load(directory, clips, retained, Read(directory), AssetBundle.LoadFromFile);
        }

        // File-only work with no Unity calls, so the library may run it on a worker thread.
        internal static Manifest Read(string directory)
        {
            string file = Path.Combine(directory, "natural-motion.json");
            if (!File.Exists(file)) return null;
            var data = JsonConvert.DeserializeObject<Manifest>(File.ReadAllText(file));
            if (data == null || data.schema != 1 || data.names == null || data.clips == null || data.bundle != Path.GetFileName(data.bundle)) throw new InvalidDataException("Natural-motion manifest unreadable");
            return data;
        }

        internal static string BundleFile(string directory, Manifest data) => data == null ? null : Path.Combine(directory, data.bundle);

        internal static CatNaturalMotion Load(string directory, Dictionary<string, AnimationClip> clips, CatRetainedMotions retained, Manifest data, Func<string, AssetBundle> open)
        {
            if (data == null || retained == null) return null;
            var result = new CatNaturalMotion();
            try
            {
                result.bundle = open(BundleFile(directory, data));
                if (!result.bundle) throw new IOException("Cannot load " + data.bundle);
                var members = result.bundle.LoadAllAssets<AnimationClip>().ToDictionary(c => c.name);
                if (members.Count != data.names.Length || data.names.Any(n => !members.ContainsKey(n))) throw new InvalidDataException("Natural-motion bundle members differ");
                // Check everything before changing anything, so a bad file leaves the older clips whole.
                foreach (var motion in data.clips)
                {
                    if (motion == null || !members.ContainsKey(motion.name) || motion.samples == null || motion.samples.Length < 2 || Mathf.Abs(members[motion.name].length - motion.seconds) > .003f)
                        throw new InvalidDataException("Invalid natural-motion root: " + motion?.name);
                    for (int i = 1; i < motion.samples.Length; i++)
                        if (motion.samples[i].s <= motion.samples[i - 1].s) throw new InvalidDataException("Natural-motion root is out of order: " + motion.name);
                }
                foreach (var member in members) { clips[member.Key] = member.Value; result.Names.Add(member.Key); }
                foreach (var motion in data.clips) { motion.clip = motion.name; retained.Motions[motion.name] = motion; }
                return result;
            }
            catch { result.Dispose(); throw; }
        }

        public void Dispose() { if (bundle) bundle.Unload(true); bundle = null; }
    }
}
