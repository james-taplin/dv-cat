using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

namespace DVCat
{
    // Normalized from the pinned per-clip contracts by retained-authoring/prepare.cjs.
    // This is data for the existing owner/graph, not another animation player.
    internal sealed class CatRetainedMotions : IDisposable
    {
#pragma warning disable 0649 // Fields populated from the pinned JSON manifest.
        internal sealed class Point { public float s,x,y,z,yaw; public float? vx,vy,vz; }
        internal sealed class Motion
        {
            public string name,clip,donor,outgoing,approvalStatus,contractVersion;
            public bool provisional,tight,airborne,committed;
            public float seconds,entrySeconds,runPounceSeconds,exitPhase,exitSpeed;
            public float foreCatch,nominalDrop,nominalSpan;
            public Point sourceCue,sourceOrigin;
            public SupportEpisode[] supports;
            public ContactPoint[] contacts;
            public Point[] samples;
            public Point At(float seconds)
            {
                if(name=="QuarterTurnUpLeft"||name=="QuarterTurnUpRight"){
                    float sign=name.EndsWith("Right")?1:-1,t0=Mathf.Clamp(seconds,0,this.seconds);
                    float jumpU=Mathf.Clamp01((t0-.80f)/.50f),v=Mathf.Clamp01((t0-.80f)/.75f);
                    return new Point{s=t0,x=sign*.548f*Mathf.SmoothStep(0,1,Mathf.Clamp01((t0-.80f)/.60f)),
                        y=.552f*jumpU+1.2f*jumpU*(1-jumpU),yaw=sign*90*Mathf.SmoothStep(0,1,1-Mathf.Pow(1-v,1.5f))};
                }
                float t=Mathf.Clamp(seconds,0,this.seconds);int lo=0,hi=samples.Length-1;
                while(hi-lo>1){int mid=(lo+hi)/2;if(samples[mid].s<=t)lo=mid;else hi=mid;}
                var a=samples[lo];var b=samples[hi];float span=b.s-a.s;
                float u=span<=0?0:Mathf.Clamp01((t-a.s)/span),z=Mathf.Lerp(a.z,b.z,u);
                if(a.vz.HasValue&&b.vz.HasValue){float u2=u*u,u3=u2*u;
                    z=(2*u3-3*u2+1)*a.z+(u3-2*u2+u)*span*a.vz.Value+(-2*u3+3*u2)*b.z+(u3-u2)*span*b.vz.Value;}
                // A catch has a genuine velocity discontinuity. Do not ease its
                // post-impact zero Y velocity backward into the falling interval.
                bool impact=airborne&&a.s<foreCatch&&Mathf.Abs(b.s-foreCatch)<.00001f;
                return new Point{s=t,x=Hermite(a.x,b.x,a.vx,b.vx,span,u),y=impact?Mathf.Lerp(a.y,b.y,u):Hermite(a.y,b.y,a.vy,b.vy,span,u),z=z,yaw=Mathf.Lerp(a.yaw,b.yaw,u)};
            }
            static float Hermite(float a,float b,float? va,float? vb,float span,float u){
                if(!va.HasValue||!vb.HasValue)return Mathf.Lerp(a,b,u);float u2=u*u,u3=u2*u;
                return (2*u3-3*u2+1)*a+(u3-2*u2+u)*span*va.Value+(-2*u3+3*u2)*b+(u3-u2)*span*vb.Value;
            }
        }
        internal sealed class Bundle { public string file,sha256;public string[] names; }
        internal sealed class SupportEpisode { public string foot;public float first,last; }
        internal sealed class ContactPoint { public float s,x,y,z;public string foot; }
        internal sealed class Manifest { public int schema;public Bundle[] bundles,assets;public Motion[] clips;public Dictionary<string,string> selections; }
#pragma warning restore 0649
        readonly List<AssetBundle> bundles=new List<AssetBundle>();
        internal readonly Dictionary<string,Motion> Motions=new Dictionary<string,Motion>();
        internal static CatRetainedMotions Load(string directory,Dictionary<string,AnimationClip> clips)=>Load(directory,clips,Read(directory),AssetBundle.LoadFromFile);
        // File-only work (manifest, membership and bundle hashes) with no Unity calls, so the
        // library may run it on a worker thread. Every hash is checked before any bundle opens.
        internal static Manifest Read(string directory)
        {
            string file=Path.Combine(directory,"retained-cat-runtime.json");if(!File.Exists(file))return null;
            var data=JsonConvert.DeserializeObject<Manifest>(File.ReadAllText(file));
            bool resolved=data!=null&&data.schema==3,extended=data!=null&&data.schema>=2;
            if(data==null||(data.schema!=1&&!extended)||data.schema>3||data.bundles==null||data.bundles.Length!=(resolved?21:extended?14:12)||data.clips==null||data.clips.Length!=(resolved?59:extended?53:47))
                throw new InvalidDataException("Retained cat manifest membership mismatch");
            if(resolved){
                if(data.assets==null||data.assets.Length!=26||data.selections==null||data.selections.Count!=134)throw new InvalidDataException("Resolved asset selection incomplete");
                foreach(var asset in data.assets)Verify(directory,asset);
            }
            foreach(var b in data.bundles){
                if(resolved&&!data.assets.Any(a=>a.file==b.file&&a.sha256==b.sha256))throw new InvalidDataException("Unverified retained bundle selection: "+b.file);
                if(!resolved)Verify(directory,b);
            }
            return data;
        }
        internal static IEnumerable<string> BundleFiles(string directory,Manifest data)=>data==null?Enumerable.Empty<string>():data.bundles.Select(b=>Path.Combine(directory,b.file));
        internal static CatRetainedMotions Load(string directory,Dictionary<string,AnimationClip> clips,Manifest data,Func<string,AssetBundle> open)
        {
            if(data==null)return null;
            var result=new CatRetainedMotions();
            try{
                bool resolved=data.schema==3,extended=data.schema>=2;
                foreach(var b in data.bundles){
                    string path=Path.Combine(directory,b.file);
                    var bundle=open(path);if(!bundle)throw new IOException("Cannot load "+b.file);result.bundles.Add(bundle);
                    var members=bundle.LoadAllAssets<AnimationClip>();
                    if(members.Length!=b.names.Length||members.Any(c=>!c||!b.names.Contains(c.name)))throw new InvalidDataException("Retained bundle members differ: "+b.file);
                    foreach(var c in members){
                        if(resolved){
                            if(!data.selections.TryGetValue(c.name,out var selected))throw new InvalidDataException("Unselected retained clip: "+c.name);
                            if(selected==b.file)clips[c.name]=c;
                        }else{if(clips.ContainsKey(c.name))throw new InvalidDataException("Duplicate retained clip: "+c.name);clips.Add(c.name,c);}
                    }
                }
                foreach(var m in data.clips){
                    if(m.airborne&&(m.sourceCue==null||m.sourceOrigin==null||m.contacts==null||m.contacts.Length==0||m.supports==null||m.supports.Length==0||!clips.ContainsKey(m.donor)))
                        throw new InvalidDataException("Incomplete airborne root/support contract: "+m.name);
                    if(!clips.ContainsKey(m.clip)||!Finite(m.seconds)||m.seconds<=0||Mathf.Abs(clips[m.clip].length-m.seconds)>.003f||m.samples==null||m.samples.Length<2)
                        throw new InvalidDataException("Invalid retained motion: "+m.name);
                    for(int n=0;n<m.samples.Length;n++){var p=m.samples[n];if(p==null||!Finite(p.s)||!Finite(p.x)||!Finite(p.y)||!Finite(p.z)||!Finite(p.yaw)||p.vx.HasValue&&!Finite(p.vx.Value)||p.vy.HasValue&&!Finite(p.vy.Value)||p.vz.HasValue&&!Finite(p.vz.Value)||n>0&&p.s<=m.samples[n-1].s)
                        throw new InvalidDataException("Invalid retained root: "+m.name);}
                    if(Mathf.Abs(m.samples[0].s)>.001f||Mathf.Abs(m.samples[m.samples.Length-1].s-m.seconds)>.002f)throw new InvalidDataException("Retained root duration differs: "+m.name);
                    result.Motions.Add(m.name,m);
                }
                if(extended&&new[]{"FineStepForward","FineStepBackward","FineStepLeft","FineStepRight","QuarterTurnUpLeft","QuarterTurnUpRight"}.Any(n=>!result.Motions.ContainsKey(n)))throw new InvalidDataException("Approved alignment selection differs");
                if(result.Motions.Values.Count(m=>m.provisional)!=(resolved?20:18)||clips.Count!=(resolved?107:extended?101:95))throw new InvalidDataException("Retained selection/status count differs");
                return result;
            }catch{result.Dispose();throw;}
        }
        static bool Finite(float f)=>!float.IsNaN(f)&&!float.IsInfinity(f);
        static void Verify(string directory,Bundle b){
            if(b.file!=Path.GetFileName(b.file))throw new InvalidDataException("Invalid retained bundle path");
            using(var sha=System.Security.Cryptography.SHA256.Create())using(var stream=File.OpenRead(Path.Combine(directory,b.file)))
                if(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant()!=b.sha256)throw new InvalidDataException("Retained bundle differs: "+b.file);
        }
        internal static float SampleTime(float start,float time,float length,bool fixedTime,bool loop)
        {
            if(fixedTime)return start;
            float t=start+time;return loop?t-(float)Math.Floor(t/length)*length:Math.Min(t,length);
        }
        internal static float DropAdvance(float clock,float dt,float height)
        {
            // Retain reviewed timing for the original 1.45..1.80m drops.
            // Below that range scale the reference fall by sqrt(height), rather
            // than subtracting a fixed paw clearance from a very small drop.
            float flight=height<1.45f?.525f*(float)Math.Sqrt(Math.Max(.08f,height)/1.55f):
                (float)Math.Sqrt(2*(height-(1.55f-9.81f*.525f*.525f*.5f))/9.81f),next=clock;
            if(next<1.925f){float a=Math.Min(dt,1.925f-next);next+=a;dt-=a;}
            if(next<2.45f){float rate=.525f/flight,a=Math.Min(dt,(2.45f-next)/rate);next+=a*rate;dt-=a;}
            return next+dt-clock;
        }
        // James enabled all retained provisional assets for active behaviour on5Nov2026.
        // Provisional remains an evidence/status label, not a runtime permission gate.
        internal bool Allowed(string name,bool deliberateReview)=>Motions.ContainsKey(name);
        public void Dispose(){foreach(var b in bundles)if(b)b.Unload(true);bundles.Clear();}
    }
}
