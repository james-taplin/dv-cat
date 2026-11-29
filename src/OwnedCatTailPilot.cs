using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace DVCat
{
    public enum CatTailPosture { Standing, Walking, Seated, Loaf }

    // The first nine semantic tail families, in the existing manual body graph.
    // Explicitly requested presentation only: never queries physics or delays body work.
    public sealed class OwnedCatTailPilot : IDisposable
    {
        const string Prefix="TailPilot_";
        public static readonly string[] ExpectedNames=BuildExpectedNames();
        static string[] BuildExpectedNames(){
            var names=new List<string>{"T01_LowRelaxed","T02_LevelRelaxed","T04_UprightSoftHook","Reference_LevelRelaxed","T11_TipFlickSingleL","T11_TipFlickSingleR","T13_SlowSweep","T21_RaiseLowToHook","T21_LowerHookToLow","T21_RaiseLevelToHook","T21_LowerHookToLevel"};
            foreach(string posture in new[]{"Seated","Loaf"})foreach(string side in new[]{"L","R"}){
                names.Add("T06_"+posture+"Drape"+side);names.Add("T07_"+posture+"PawWrap"+side);
                names.Add("T22_"+posture+"Wrap"+side);names.Add("T22_"+posture+"Unwrap"+side);
            }
            return names.Select(n=>Prefix+n).ToArray();
        }
        public static void Validate(Dictionary<string,AnimationClip> clips){
            if(clips==null||clips.Count!=ExpectedNames.Length||ExpectedNames.Any(n=>!clips.ContainsKey(n)||!clips[n]||clips[n].length<=0))throw new InvalidOperationException("Tail pilot membership differs from the nine-family contract");
        }
        struct HoldTail : IAnimationJob {
            public TransformStreamHandle b0,b1,b2,b3,b4,b5,b6,b7,b8,b9,b10,b11;
            public Quaternion q0,q1,q2,q3,q4,q5,q6,q7,q8,q9,q10,q11;
            public void ProcessRootMotion(AnimationStream stream){}
            public void ProcessAnimation(AnimationStream s){b0.SetLocalRotation(s,q0);b1.SetLocalRotation(s,q1);b2.SetLocalRotation(s,q2);b3.SetLocalRotation(s,q3);b4.SetLocalRotation(s,q4);b5.SetLocalRotation(s,q5);b6.SetLocalRotation(s,q6);b7.SetLocalRotation(s,q7);b8.SetLocalRotation(s,q8);b9.SetLocalRotation(s,q9);b10.SetLocalRotation(s,q10);b11.SetLocalRotation(s,q11);}
        }
        readonly Dictionary<string,AnimationClip> clips;
        readonly Dictionary<string,AnimationClipPlayable> playables=new Dictionary<string,AnimationClipPlayable>();
        readonly AnimationMixerPlayable carrier;
        readonly AnimationLayerMixerPlayable layers;
        readonly AnimationScriptPlayable hold;
        readonly Transform[] bones;
        readonly AvatarMask mask;
        HoldTail job;
        AnimationClipPlayable target,accent;
        string selected;
        CatTailPosture posture;
        float clock,blendClock,blendSeconds,releaseClock,releaseSeconds,releaseWeight,releaseAccent;
        bool releasing;
        public AnimationLayerMixerPlayable Output => layers;
        public string Selected => selected;
        public float Progress => selected==null?0:Mathf.Clamp01(clock/clips[selected].length);
        internal bool IsReleasing => releasing;
        internal bool IsTransition => selected!=null&&(selected.Contains("T21_")||selected.Contains("T22_"));
        internal string CurrentCarrier => selected!=null&&Progress>=1?TransitionEnd(selected,false):selected;
        internal float AccentSeconds(string name) => clips[name].length;
        static readonly HashSet<string> GaitClips=new HashSet<string>{"CatSimple_Walk_F_RM","CatSimple_Run_F_RM","NativeTrot","WalkStart","WalkStop","WalkStartToPhase050","WalkStopFromPhase050","WalkToTrot","TrotToWalk","TrotToRun","RunToTrot"};
        internal static bool BodyPosture(AnimationClip body,float time,out CatTailPosture value){
            value=CatTailPosture.Standing;
            if(body.name=="CatSimple_Idle_1"||body.name=="Gate_Loaf"&&time<=.015f)return true;
            if(GaitClips.Contains(body.name)){value=CatTailPosture.Walking;return true;}
            if(body.name=="CatSimple_Sit_loop_1"){value=CatTailPosture.Seated;return true;}
            if(body.name=="LoafDrowsyLoop"||body.name=="LoafLookBlink"||body.name=="Gate_Loaf"&&time>=body.length*.45f&&time<=body.length*.55f){value=CatTailPosture.Loaf;return true;}
            return false;
        }
        public OwnedCatTailPilot(PlayableGraph graph,Playable body,Animator animator,Dictionary<string,AnimationClip> assets){
            Validate(assets);clips=assets;
            var all=animator.GetComponentsInChildren<Transform>(true);
            bones=Enumerable.Range(1,12).Select(i=>all.Single(b=>b.name=="Tail."+i.ToString("00"))).ToArray();
            var handles=bones.Select(animator.BindStreamTransform).ToArray();
            job=new HoldTail{b0=handles[0],b1=handles[1],b2=handles[2],b3=handles[3],b4=handles[4],b5=handles[5],b6=handles[6],b7=handles[7],b8=handles[8],b9=handles[9],b10=handles[10],b11=handles[11]};
            // A snapshot is a tail-only source, not a second consumer of the live
            // body graph. Sharing that animated stream across both branches can
            // disturb the body's evaluation even when the overlay weight is zero.
            hold=AnimationScriptPlayable.Create(graph,job,0);
            carrier=AnimationMixerPlayable.Create(graph,2);carrier.ConnectInput(0,hold,0,1);
            layers=AnimationLayerMixerPlayable.Create(graph,3);layers.ConnectInput(0,body,0,1);layers.ConnectInput(1,carrier,0,0);layers.SetLayerAdditive(2,true);
            mask=new AvatarMask{transformCount=all.Length};
            for(int i=0;i<all.Length;i++){
                var path=new Stack<string>();for(var t=all[i];t!=animator.transform;t=t.parent)path.Push(t.name);
                mask.SetTransformPath(i,string.Join("/",path.ToArray()));mask.SetTransformActive(i,bones.Contains(all[i]));
            }
            layers.SetLayerMaskFromAvatarMask(1,mask);layers.SetLayerMaskFromAvatarMask(2,mask);
            foreach(var entry in clips){var playable=AnimationClipPlayable.Create(graph,entry.Value);playable.SetSpeed(0);playable.SetApplyFootIK(false);playable.SetApplyPlayableIK(false);playables.Add(entry.Key,playable);}
        }
        void Capture(){
            job.q0=bones[0].localRotation;job.q1=bones[1].localRotation;job.q2=bones[2].localRotation;job.q3=bones[3].localRotation;job.q4=bones[4].localRotation;job.q5=bones[5].localRotation;job.q6=bones[6].localRotation;job.q7=bones[7].localRotation;job.q8=bones[8].localRotation;job.q9=bones[9].localRotation;job.q10=bones[10].localRotation;job.q11=bones[11].localRotation;hold.SetJobData(job);
        }
        static bool Compatible(string name,CatTailPosture p){
            if(name.Contains("Loaf"))return p==CatTailPosture.Loaf;
            if(name.Contains("Seated"))return p==CatTailPosture.Seated;
            return p==CatTailPosture.Standing||p==CatTailPosture.Walking;
        }
        static string TransitionEnd(string name,bool entry){
            if(name.Contains("T22_")){
                string rest=name.Substring((Prefix+"T22_").Length),side=rest.Substring(rest.Length-1),stem=rest.StartsWith("Seated")?"Seated":"Loaf";
                bool wrap=!rest.Contains("Unwrap");
                return Prefix+((wrap==entry)?"T06_"+stem+"Drape":"T07_"+stem+"PawWrap")+side;
            }
            if(name.Contains("T21_")){
                bool raise=name.Contains("Raise"),low=name.Contains("Low");
                return Prefix+((raise==entry)?(low?"T01_LowRelaxed":"T02_LevelRelaxed"):"T04_UprightSoftHook");
            }
            return name;
        }
        public bool Select(string name,CatTailPosture bodyPosture,float seconds=.18f){
            if(name==null||!clips.ContainsKey(name)||name.Contains("Reference_")||name.Contains("T11_")||name.Contains("T13_")||!Compatible(name,bodyPosture)){Release();return false;}
            // A wrapped side changes through Unwrap, never through the body to the other side.
            bool arranged=selected!=null&&(selected.Contains("T06_")||selected.Contains("PawWrap")||selected.Contains("T22_"));
            if(arranged&&((selected.EndsWith("L")&&name.EndsWith("R"))||(selected.EndsWith("R")&&name.EndsWith("L")))){Release();return false;}
            if(selected==name&&!releasing){posture=bodyPosture;return true;}
            bool isTransition=name.Contains("T21_")||name.Contains("T22_");
            bool reversal=selected!=null&&isTransition&&(selected.Contains("T21_")||selected.Contains("T22_"))&&TransitionEnd(selected,true)==TransitionEnd(name,false)&&TransitionEnd(selected,false)==TransitionEnd(name,true);
            string current=selected!=null&&Progress>=1?TransitionEnd(selected,false):selected;
            // Dynamic rest changes follow the named same-side path. A caller may
            // initialize a static carrier when inactive, but cannot bypass Wrap.
            if((isTransition&&!reversal&&current!=TransitionEnd(name,true))||(!isTransition&&selected!=null&&name.Contains("T07_")&&current!=name)){Release();return false;}
            float start=0;
            if(reversal)start=(1-Progress)*clips[name].length;
            Capture();carrier.DisconnectInput(1);target=playables[name];carrier.ConnectInput(1,target,0,0);
            selected=name;posture=bodyPosture;clock=start;blendClock=0;blendSeconds=Mathf.Max(0,seconds);releasing=false;
            target.SetTime(clock);carrier.SetInputWeight(0,1);carrier.SetInputWeight(1,0);layers.SetInputWeight(1,1);layers.SetInputWeight(2,0);
            return true;
        }
        public bool SetAccent(string name,float progress,float weight){
            if(selected==null||!clips.ContainsKey(name)||!(name.Contains("T11_")||name.Contains("T13_"))||releasing)return false;
            if(name.Contains("T11_")&&!(selected.Contains("T01_")||selected.Contains("T02_")||selected.Contains("T04_")||selected.Contains("T06_")))return false;
            if(name.Contains("T13_")&&!(selected.Contains("T01_")||selected.Contains("T02_")))return false;
            layers.DisconnectInput(2);accent=playables[name];layers.ConnectInput(2,accent,0,Mathf.Clamp01(weight));accent.SetTime(clips[name].length*Mathf.Clamp01(progress));return true;
        }
        public void Release(float seconds=.18f){
            if(releasing||selected==null)return;
            releasing=true;releaseClock=0;releaseSeconds=Mathf.Max(0,seconds);releaseWeight=layers.GetInputWeight(1);releaseAccent=layers.GetInputWeight(2);
        }
        internal void Tick(AnimationClip body,float time,float delta){
            if(selected==null)return;
            CatTailPosture actual;bool valid=BodyPosture(body,time,out actual)&&actual==posture;
            if(!valid)Release();
            float dt=Mathf.Max(0,delta);
            if(releasing){releaseClock+=dt;float w=releaseSeconds<=0?0:1-Mathf.Clamp01(releaseClock/releaseSeconds);layers.SetInputWeight(1,releaseWeight*w);layers.SetInputWeight(2,releaseAccent*w);if(w==0)ClearImmediately();return;}
            blendClock+=dt;float blend=blendSeconds<=0?1:Mathf.SmoothStep(0,1,Mathf.Clamp01(blendClock/blendSeconds));
            carrier.SetInputWeight(0,1-blend);carrier.SetInputWeight(1,blend);
            if(selected.Contains("T21_")||selected.Contains("T22_")){clock=Mathf.Min(clock+dt,clips[selected].length);target.SetTime(clock);}
        }
        public void ClearImmediately(){layers.SetInputWeight(1,0);layers.SetInputWeight(2,0);selected=null;releasing=false;}
        internal void AdoptRaised(){Select("TailPilot_T04_UprightSoftHook",CatTailPosture.Standing,.35f);}
        public void Dispose(){if(mask){if(Application.isPlaying)UnityEngine.Object.Destroy(mask);else UnityEngine.Object.DestroyImmediate(mask);}}
    }
}
