using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace DVCat
{
    // The owned-cat body controls visibility and lifetime. Its skin always retains
    // its own renderer, coat and animator; shells share the existing bone transforms.
    internal sealed class OwnedCatFur : IDisposable
    {
        internal sealed class Assets : IDisposable
        {
            readonly AssetBundle bundle;
            internal readonly Mesh Mesh;
            internal readonly Shader[] Shaders;
            internal readonly Texture2D Noise, Detail, Normal, Mask;

            internal Assets(string path) : this(path, AssetBundle.LoadFromFile) { }

            internal Assets(string path, Func<string, AssetBundle> open)
            {
                bundle = open(path);
                if (!bundle) throw new IOException("Cannot open "+path);
                try
                {
                    Mesh = Load<Mesh>("furmesh.asset");
                    Shaders = new[]{Load<Shader>("low.shader"),Load<Shader>("medium.shader"),Load<Shader>("high.shader")};
                    Noise = Load<Texture2D>("noise.asset");
                    Detail = Load<Texture2D>("detail.asset");
                    Normal = Load<Texture2D>("detailnormal.asset");
                    Mask = Load<Texture2D>("mask.asset");
                }
                catch { Dispose(); throw; }
            }

            T Load<T>(string name) where T : Object
            {
                var asset = bundle.LoadAsset<T>("assets/catfur/"+name);
                if (!asset) throw new InvalidDataException("Missing cat fur asset "+name);
                return asset;
            }
            public void Dispose() { if (bundle) bundle.Unload(true); }
        }

        static readonly string[] MapNames = {"_MainTex","_BumpMap","_MetallicGlossMap"};
        static readonly Dictionary<Texture2D,int> mipUsers = new Dictionary<Texture2D,int>();
        readonly Texture2D[] requested = new Texture2D[3];
        readonly Assets assets;
        readonly SkinnedMeshRenderer skin;
        readonly CatDress dress;
        SkinnedMeshRenderer shells;
        Material source, detailCoat, fur;
        int quality = -1, edge = -1;
        float length = -1f, growth;
        bool detail, orphaned;

        internal OwnedCatFur(SkinnedMeshRenderer skin, Assets assets, CatDress dress = null)
        {
            this.dress=dress;
            this.skin=skin;
            this.assets=assets;
        }

        internal void Begin(bool adopting)
        {
            growth=adopting && Main.Settings.CatFurReveal ? 0f : 1f;
            Tick(0f);
        }

        internal void Tick(float dt)
        {
            if (!skin || !skin.sharedMaterial) return;
            var settings=Main.Settings;
            var current=skin.sharedMaterial;
            // The coat is the native cat's material. If the game destroys it while
            // the skin shows our detail copy, keep that copy and stop touching source.
            if(!source && current==detailCoat)
            {
                if(!orphaned){orphaned=true;Debug.LogWarning("DV CAT: native cat coat material was destroyed; keeping the owned detail coat");}
                return;
            }
            bool changed=current!=detailCoat && current!=source;
            if(changed) source=current;
            if(changed || detail!=settings.CatCoatDetail)
            {
                if(detailCoat)
                {
                    if(skin.sharedMaterial==detailCoat)skin.sharedMaterial=source;
                    DestroyOwned(detailCoat);
                    detailCoat=null;
                }
                detail=settings.CatCoatDetail;
                if(detail && source.HasProperty("_DetailAlbedoMap"))
                {
                    detailCoat=new Material(source){name="Owned cat coat detail"};
                    detailCoat.SetTexture("_DetailAlbedoMap",assets.Detail);
                    detailCoat.SetTextureScale("_DetailAlbedoMap",Vector2.one*8f);
                    detailCoat.SetTexture("_DetailNormalMap",assets.Normal);
                    detailCoat.SetTexture("_DetailMask",Furred);
                    detailCoat.EnableKeyword("_DETAIL_MULX2");
                    skin.sharedMaterial=detailCoat;
                }
            }
            for(int i=0;i<MapNames.Length;i++)
            {
                string slot=MapNames[i];
                if(!source.HasProperty(slot)){SetMip(i,null);continue;}
                var texture=source.GetTexture(slot);
                if(detailCoat && detailCoat.GetTexture(slot)!=texture)detailCoat.SetTexture(slot,texture);
                var map=texture as Texture2D;
                SetMip(i,map && map.streamingMipmaps ? map : null);
            }
            if(shells && shells.sharedMesh!=Hair){RemoveShells();quality=-1;}   // the cat changed its surface
            if(detailCoat && detailCoat.GetTexture("_DetailMask")!=Furred)detailCoat.SetTexture("_DetailMask",Furred);
            int selected=Mathf.Clamp(settings.CatFurQuality,0,3);
            if(selected!=quality)
            {
                quality=selected;
                if(quality==0)RemoveShells();
                else
                {
                    if(!shells)CreateShells();
                    fur.shader=Cuts[quality-1];
                    fur.SetTexture("_NoiseTex",assets.Noise);
                    fur.SetTexture("_DetailAlbedoMap",assets.Detail);
                    fur.SetTexture("_DetailMask",Furred);
                    fur.SetFloat("_DetailScale",8f);
                    edge=-1;length=-1f;
                    fur.SetFloat("_FurGrow",growth);
                }
            }
            float nextGrowth=Mathf.Min(1f,growth+Mathf.Max(0f,dt));
            if(fur)
            {
                if(fur.mainTexture!=source.mainTexture)fur.mainTexture=source.mainTexture;
                if(fur.GetFloat("_DetailEnabled")!=(detail?1f:0f))fur.SetFloat("_DetailEnabled",detail?1f:0f);
                float desired=Mathf.Clamp(settings.CatFurLengthMm,3f,10f)*.001f;
                if(length!=desired){length=desired;fur.SetFloat("_FurLength",length);}
                int mode=Mathf.Clamp(settings.CatFurEdgeMode,0,2);
                if(edge!=mode){edge=mode;fur.SetFloat("_EdgeMode",mode);}
                if(nextGrowth!=growth)fur.SetFloat("_FurGrow",nextGrowth);
            }
            growth=nextGrowth;
        }

        Mesh Hair => dress!=null ? dress.Fur(assets.Mesh) : assets.Mesh;
        Texture2D Furred => dress!=null ? dress.Mask(assets.Mask) : assets.Mask;
        Shader[] Cuts => dress!=null ? dress.Shaders(assets.Shaders) : assets.Shaders;

        void CreateShells()
        {
            var owner=new GameObject("Owned cat fur"){layer=skin.gameObject.layer};
            owner.transform.SetParent(skin.transform,false);
            shells=owner.AddComponent<SkinnedMeshRenderer>();
            shells.sharedMesh=Hair;
            shells.bones=skin.bones;
            shells.rootBone=skin.rootBone;
            var bounds=skin.localBounds;bounds.Expand(.035f);shells.localBounds=bounds;
            shells.updateWhenOffscreen=skin.updateWhenOffscreen;
            shells.shadowCastingMode=ShadowCastingMode.Off;
            shells.receiveShadows=true;
            shells.motionVectorGenerationMode=MotionVectorGenerationMode.Object;
            shells.skinnedMotionVectors=true;
            fur=new Material(Cuts[quality-1]){name="Owned cat fur"};
            shells.sharedMaterial=fur;
        }

        void SetMip(int index,Texture2D map)
        {
            var old=requested[index];if(old==map)return;
            if(old && mipUsers.TryGetValue(old,out var count))
            {
                if(count==1){mipUsers.Remove(old);old.ClearRequestedMipmapLevel();}
                else mipUsers[old]=count-1;
            }
            requested[index]=map;
            if(map)
            {
                mipUsers.TryGetValue(map,out var users);mipUsers[map]=users+1;
                if(users==0)map.requestedMipmapLevel=0;
            }
        }

        static void DestroyOwned(Object owned)
        {
            if(Application.isPlaying)Object.Destroy(owned);
            else Object.DestroyImmediate(owned);
        }

        void RemoveShells()
        {
            if(shells){shells.enabled=false;DestroyOwned(shells.gameObject);shells=null;}
            if(fur){DestroyOwned(fur);fur=null;}
        }
        public void Dispose()
        {
            RemoveShells();
            if(detailCoat)
            {
                if(skin && skin.sharedMaterial==detailCoat)skin.sharedMaterial=source;
                DestroyOwned(detailCoat);detailCoat=null;
            }
            for(int i=0;i<requested.Length;i++)SetMip(i,null);
        }
    }
}
