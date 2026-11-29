using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace DVCat.CatAnimations
{
    // Insert Output above the enhanced rig's existing body mixer in the same graph.
    public sealed class EnhancedCatOverlays : IDisposable
    {
        public AnimationLayerMixerPlayable Output { get; private set; }
        readonly List<AvatarMask> masks = new List<AvatarMask>();
        readonly AnimationMixerPlayable gaze;
        readonly AnimationClipPlayable tail, lids;
        readonly float tailDuration, blinkDuration;
        float tailAmount, yaw, pitch;
        readonly float[] desired=new float[3];
        bool updated;
        struct Request
        {
            public float raised,tailWeight,gazeWeight,closure,lidWeight,blinkProgress;
            public Vector3 direction;
            public bool loaf;
        }
        bool releasing,hasQueued,hasQueuedTail,gazeLoaf;
        Request queued;
        float queuedTailProgress,queuedTailWeight;

        public EnhancedCatOverlays(PlayableGraph graph, Playable body, Animator animator, Dictionary<string,AnimationClip> clips)
        {
            
            Output = AnimationLayerMixerPlayable.Create(graph, 4);
            Output.ConnectInput(0, body, 0, 1);
            tail = AnimationClipPlayable.Create(graph, clips["TailRaiseLower"]);
            lids = AnimationClipPlayable.Create(graph, clips["SlowBlink"]);
            tailDuration = clips["TailRaiseLower"].length;
            blinkDuration = clips["SlowBlink"].length;
            tail.SetSpeed(0);
            lids.SetSpeed(0);
            gaze = AnimationMixerPlayable.Create(graph, 18);
            int index = 0;
            foreach(string prefix in new[]{"Gaze_","LoafGaze_"})
            foreach (int y in new[] {-42, 0, 42})
                foreach (int p in new[] {-24, 0, 24})
                    {
                        var pose = AnimationClipPlayable.Create(graph, clips[prefix + y + "_" + p]);
                        pose.SetSpeed(0); gaze.ConnectInput(index++, pose, 0, 0);
                    }
            Output.ConnectInput(1, tail, 0, 0);
            Output.ConnectInput(2, gaze, 0, 0);
            Output.ConnectInput(3, lids, 0, 0);
            var bones = animator.GetComponentsInChildren<Transform>(true);
            for (int layer=1;layer<=3;layer++) {
                var mask=new AvatarMask(); mask.transformCount=bones.Length;
                for(int i=0;i<bones.Length;i++) {
                    var b=bones[i]; var names=new Stack<string>();
                    for(var t=b;t!=animator.transform;t=t.parent) names.Push(t.name);
                    mask.SetTransformPath(i,string.Join("/",names.ToArray()));
                    mask.SetTransformActive(i,layer==1?b.name.StartsWith("Tail."):layer==2?(b.name=="Head"||b.name=="Neck"):b.name.StartsWith("Lid"));
                }
                Output.SetLayerMaskFromAvatarMask((uint)layer,mask); masks.Add(mask);
            }
        }

        public void Set(float delta, float raised, float tailWeight, Vector3 localPlayerDirection,
                        float gazeWeight, float closure, float lidWeight, bool loaf=false,float blinkProgress=-1f)
        {
            float dt = Mathf.Max(0, delta);
            var request=new Request{raised=raised,tailWeight=tailWeight,direction=localPlayerDirection,
                gazeWeight=gazeWeight,closure=closure,lidWeight=lidWeight,loaf=loaf,blinkProgress=blinkProgress};
            // Rest/rise can relinquish gaze through Set without an explicit action
            // reset. Release before changing its child grid or a closing lid's time.
            if(!releasing&&((Output.GetInputWeight(2)>0&&(GazeWeight(request)<=0||request.loaf!=gazeLoaf))||
                (Output.GetInputWeight(3)>0&&Mathf.Clamp01(request.lidWeight)<=0)))FadeOut();
            if(releasing){
                // Keep the released source pose intact under its remaining weight.
                // The most recent normal request supersedes any earlier queued tail command.
                queued=request;hasQueued=true;hasQueuedTail=false;
                Advance(dt);updated=true;return;
            }
            Apply(request,dt,false);Advance(dt);updated=true;
        }
        void Apply(Request request,float dt,bool snap)
        {
            gazeLoaf=request.loaf;
            tailAmount = snap?Mathf.Clamp01(request.raised):Mathf.MoveTowards(tailAmount, Mathf.Clamp01(request.raised), dt);
            tail.SetTime(tailDuration * Mathf.Lerp(.04f, .265f, tailAmount));
            var localPlayerDirection=request.direction;
            float targetYaw = Mathf.Atan2(localPlayerDirection.x, localPlayerDirection.z) * Mathf.Rad2Deg;
            float targetPitch = -Mathf.Atan2(localPlayerDirection.y,
                new Vector2(localPlayerDirection.x, localPlayerDirection.z).magnitude) * Mathf.Rad2Deg;
            yaw = snap?Mathf.Clamp(targetYaw,-42,42):Mathf.MoveTowards(yaw, Mathf.Clamp(targetYaw,-42,42), 110*dt);
            pitch = snap?Mathf.Clamp(targetPitch,-24,24):Mathf.MoveTowards(pitch, Mathf.Clamp(targetPitch,-24,24), 80*dt);
            for (int i=0; i<18; i++)
                gaze.SetInputWeight(i, ((i>=9)==request.loaf?1:0)*Mathf.Max(0,1-Mathf.Abs(yaw/42-(i%9/3-1))) *
                                       Mathf.Max(0,1-Mathf.Abs(pitch/24-(i%3-1))));
            lids.SetTime(request.blinkProgress>=0?blinkDuration*Mathf.Clamp01(request.blinkProgress):.38f*blinkDuration*Mathf.Clamp01(request.closure));
            desired[0]=Mathf.Clamp01(request.tailWeight);
            desired[1]=GazeWeight(request);
            desired[2]=Mathf.Clamp01(request.lidWeight);
        }
        static float GazeWeight(Request request)
        {
            float targetYaw=Mathf.Atan2(request.direction.x,request.direction.z)*Mathf.Rad2Deg;
            return request.direction.sqrMagnitude>0?Mathf.Clamp01(request.gazeWeight)*Mathf.Clamp01((155-Mathf.Abs(targetYaw))/30):0;
        }
        void Advance(float dt)
        {
            bool empty=true;
            for(int i=0;i<3;i++){
                float weight=Mathf.MoveTowards(Output.GetInputWeight(i+1),releasing?0:desired[i],Mathf.Max(0,dt)/.18f);
                Output.SetInputWeight(i+1,weight);empty&=weight==0;
            }
            if(!releasing||!empty)return;
            releasing=false;
            // Switch sources only while they contribute zero. The next update fades
            // the queued expression in; movement and the body graph never wait.
            if(hasQueued){Apply(queued,0,true);hasQueued=false;}
            if(hasQueuedTail){SetTailSequence(queuedTailProgress,queuedTailWeight);hasQueuedTail=false;}
        }
        public void FadeOut()
        {
            releasing=false;
            for(int i=0;i<3;i++){desired[i]=0;releasing|=Output.GetInputWeight(i+1)>0;}
            hasQueued=hasQueuedTail=false;updated=false;
        }
        public void SetTailSequence(float progress,float weight)
        {
            if(releasing){queuedTailProgress=progress;queuedTailWeight=weight;hasQueuedTail=true;return;}
            tail.SetTime(tailDuration*Mathf.Clamp01(progress));desired[0]=Mathf.Clamp01(weight);
        }
        public void Tick(float dt){if(!updated)Advance(dt);updated=false;}
        public void Dispose(){foreach(var mask in masks) {
            if(Application.isPlaying)UnityEngine.Object.Destroy(mask);else UnityEngine.Object.DestroyImmediate(mask);
        }masks.Clear();}
        public void ClearImmediately()
        {
            for (int i=1;i<=3;i++){Output.SetInputWeight(i,0);desired[i-1]=0;}
            releasing=hasQueued=hasQueuedTail=false;updated=false;
        }
    }
}

