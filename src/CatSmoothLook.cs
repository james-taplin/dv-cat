using System;
using System.IO;
using System.Linq;
using UnityEngine;

namespace DVCat
{
    // 1.2: a finer surface for the companion cat, over the same bones and the same clips. The cat's own model stays
    // as it is, because every route and leap was measured with it; this changes only what is drawn.
    internal sealed class CatSmoothLook : IDisposable
    {
        readonly AssetBundle bundle;
        internal readonly Mesh Body, Fur;
        internal readonly Texture2D Mask;
        internal readonly Shader[] Shaders;
        internal readonly CatSoftJoints.Helper[] Helpers;

        internal CatSmoothLook(string path, Func<string, AssetBundle> open, GameObject model)
        {
            bundle = open(path);
            if (!bundle) throw new IOException("Cannot open " + path);
            try
            {
                Body = Load<Mesh>("SmoothCat"); Fur = Load<Mesh>("SmoothFur"); Mask = Load<Texture2D>("SmoothMask");
                Shaders = new[] { Load<Shader>("low"), Load<Shader>("medium"), Load<Shader>("high") };
                Helpers = CatSoftJoints.Read(Load<TextAsset>("SoftJoints").text);
                if (Body.bindposes.Length != model.GetComponentInChildren<SkinnedMeshRenderer>(true).bones.Length + Helpers.Length) throw new InvalidDataException("made for another model");
            }
            catch { Dispose(); throw; }
        }

        T Load<T>(string name) where T : UnityEngine.Object
        {
            var asset = bundle.LoadAsset<T>(name);
            if (!asset) throw new InvalidDataException("Missing cat surface asset " + name);
            return asset;
        }

        public void Dispose() { if (bundle) bundle.Unload(true); }
    }

    // One cat's surface: its own, or the finer one with the helper joints that carry it.
    internal sealed class CatDress
    {
        readonly SkinnedMeshRenderer skin;
        readonly CatSmoothLook look;
        readonly Mesh own;
        readonly Transform[] bones, all;
        readonly SkinQuality quality;
        readonly CatSoftJoints soft;
        internal bool Worn { get; private set; }

        internal CatDress(Transform cat, SkinnedMeshRenderer skin, CatSmoothLook look)
        {
            this.skin = skin; this.look = look; own = skin.sharedMesh; bones = skin.bones; quality = skin.quality;
            var holder = new GameObject("Soft joints").transform; holder.SetParent(cat, false);
            var places = look.Helpers.Select(h => { var place = new GameObject(h.name).transform; place.SetParent(holder, false); return place; }).ToArray();
            all = bones.Concat(places).ToArray();
            soft = new CatSoftJoints(cat, skin, look.Helpers, places);
        }

        internal void Wear(bool finer)
        {
            if (finer == Worn) return;
            Worn = finer;
            skin.sharedMesh = finer ? look.Body : own;
            skin.bones = finer ? all : bones;
            skin.quality = finer ? SkinQuality.Bone4 : quality;     // the finer surface needs all four bones, whatever the game's quality settings
            Follow();
        }

        // The fur that belongs to the surface now worn.
        internal Mesh Fur(Mesh ownFur) => Worn ? look.Fur : ownFur;

        // Where that fur may grow. The one that came with the old surface leaves the root of the right ear bald, and a strip of the throat.
        internal Texture2D Mask(Texture2D ownMask) => Worn ? look.Mask : ownMask;

        // And how it is lit. The old fur is lit along the cat's outline as if nothing stood between it and the sun: a bright line round a cat in a cab.
        internal Shader[] Shaders(Shader[] ownShaders) => Worn ? look.Shaders : ownShaders;

        // After each picture's bones are in place.
        internal void Follow() { if (Worn) soft.Follow(); }
    }
}
