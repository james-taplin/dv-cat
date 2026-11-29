using System;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;

namespace DVCat
{
    internal sealed class CatRootPath
    {
#pragma warning disable 0649
        internal sealed class Point { public float t,x,y,z,yaw,along,up; }
        public float seconds,authoredRise,authoredSpan,authoredEdge,forepawLandT,distance,entryPhase,entrySpeed,liftoffT;
        public string entryClip;
        public Point[] samples,entries;
#pragma warning restore 0649
        public static CatRootPath Load(string file,bool step,bool down=false)
        {
            var p=JsonConvert.DeserializeObject<CatRootPath>(File.ReadAllText(file));
            if(p!=null&&down&&p.seconds==0)p.seconds=3.2f; // Approved StepDown export omits duration; clip is authoritative.
            if(p==null||p.samples==null||p.samples.Length!=51||!(p.seconds>0&&p.seconds<10))throw new InvalidDataException("Invalid root path: "+file);
            for(int i=0;i<51;i++){
                var s=p.samples[i];
                if(s==null||Mathf.Abs(s.t-i*.02f)>.0001f||!Finite(s.x)||!Finite(s.z)||!Finite(s.yaw)||!Finite(s.along)||!Finite(s.up))
                    throw new InvalidDataException("Invalid root sample "+i+": "+file);
            }
            if(step&&((down?Mathf.Abs(p.authoredRise+.25f)>.001f:!(p.authoredRise>0))||Mathf.Abs(p.authoredSpan-(down?.5375f:.45f))>.001f||Mathf.Abs(p.authoredEdge-(down?.19f:.25f))>.001f||Mathf.Abs(p.samples[50].along-1)>.001f||Mathf.Abs(p.samples[50].up-1)>.001f))
                throw new InvalidDataException("Invalid step path contract: "+file);
            if(!step&&(Mathf.Abs(Mathf.Abs(p.samples[50].yaw)-180)>.01f||Mathf.Abs(p.samples[50].z+.304f)>.001f))
                throw new InvalidDataException("Invalid turn path contract: "+file);
            return p;
        }
        public static CatRootPath LoadTravel(string file,bool stalk,bool run=false)
        {
            var p=JsonConvert.DeserializeObject<CatRootPath>(File.ReadAllText(file));
            int count=stalk?265:51;
            if(p==null||p.samples==null||p.samples.Length!=count||!Finite(p.seconds)||Mathf.Abs(p.seconds-(stalk?13.2f:run?.9167f:1.25f))>.002f)
                throw new InvalidDataException("Invalid travel path: "+file);
            for(int i=0;i<count;i++){
                var s=p.samples[i];
                if(s==null||!Finite(s.t)||!Finite(s.z)||!Finite(s.y)||Mathf.Abs(s.t-i/(float)(count-1))>.0002f||i>0&&s.z<p.samples[i-1].z-.0001f)
                    throw new InvalidDataException("Invalid travel sample: "+file);
            }
            if(stalk){
                if(p.entries==null||p.entries.Length!=4||Mathf.Abs(p.samples[count-1].z-p.distance)>.001f)throw new InvalidDataException("Invalid stalk entries");
                foreach(var e in p.entries)if(e==null||!Finite(e.t)||!Finite(e.z)||e.t<0||e.t>=1||Mathf.Abs(p.At(e.t).z-e.z)>.002f)throw new InvalidDataException("Invalid stalk entry");
            }else if(Mathf.Abs(p.authoredSpan-(run?1.2457f:1.16f))>.001f||Mathf.Abs(p.forepawLandT-(run?.4436f:.592f))>.0001f||Mathf.Abs(p.samples[50].z-p.authoredSpan)>.001f)throw new InvalidDataException("Invalid pounce contract");
            if(run&&(p.entryClip!="CatSimple_Run_F_RM"||!Finite(p.entryPhase)||Mathf.Abs(p.entryPhase-.60f)>.0001f||!Finite(p.entrySpeed)||Mathf.Abs(p.entrySpeed-2.45f)>.001f||!Finite(p.liftoffT)||Mathf.Abs(p.liftoffT-.1164f)>.0001f))throw new InvalidDataException("Invalid run entry contract");
            return p;
        }
        static bool Finite(float v)=>!float.IsNaN(v)&&!float.IsInfinity(v);
        public Point At(float t){
            t=Mathf.Clamp01(t);int low=0,high=samples.Length-1;
            while(high-low>1){int mid=(low+high)/2;if(samples[mid].t<=t)low=mid;else high=mid;}
            var a=samples[low];var b=samples[high];float u=Mathf.InverseLerp(a.t,b.t,t);
            return new Point{t=t,x=Mathf.Lerp(a.x,b.x,u),y=Mathf.Lerp(a.y,b.y,u),z=Mathf.Lerp(a.z,b.z,u),yaw=Mathf.Lerp(a.yaw,b.yaw,u),along=Mathf.Lerp(a.along,b.along,u),up=Mathf.Lerp(a.up,b.up,u)};
        }
    }
}
