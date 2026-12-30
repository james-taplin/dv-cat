using System;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace DVCat
{
    // Native cat clips contain optimized Mecanim data, not exposed transform curves.
    // One manual native graph drives the avatar, without the controller's random behaviours.
    public sealed class OwnedCatAnimation : IDisposable
    {
        // Modify the evaluated gait in its stream. Preserve the pelvis and leg
        // channels; each successive joint contributes a little more of the bend.
        struct TurnJob : IAnimationJob
        {
            public TransformStreamHandle back, chest, neck, head;
            public Vector3 up,right;
            public Vector2 neckLook,headLook;
            public float angle;
            public void ProcessRootMotion(AnimationStream stream) { }
            public void ProcessAnimation(AnimationStream stream)
            {
                if (Mathf.Abs(angle) >= .001f){
                Bend(stream, back, .20f);
                Bend(stream, chest, .29f);
                Bend(stream, neck, .27f);
                Bend(stream, head, .24f);
                }
                Aim(stream,neck,neckLook);
                Aim(stream,head,headLook);
            }
            void Aim(AnimationStream stream,TransformStreamHandle joint,Vector2 look){
                if(look.sqrMagnitude<.00001f)return;
                var rotation=Quaternion.AngleAxis(look.x,up)*Quaternion.AngleAxis(look.y,right);
                joint.SetRotation(stream,rotation*joint.GetRotation(stream));
            }
            void Bend(AnimationStream stream, TransformStreamHandle joint, float fraction)
            {
                joint.SetRotation(stream, Quaternion.AngleAxis(angle * fraction, up) * joint.GetRotation(stream));
            }
        }
        AnimationScriptPlayable turn;
        TurnJob turnJob;
        float steeringTarget;
        Vector2 lookTarget;
        Transform headBone;
        internal Vector3 EyePosition => headBone ? headBone.position : visual.transform.position+visual.transform.up*.30f;
        internal void LookAt(Vector3 local,float weight,bool extendsGazeGrid=false){
            if(local.sqrMagnitude<.00001f){lookTarget=Vector2.zero;return;}
            float yaw=Mathf.Atan2(local.x,local.z)*Mathf.Rad2Deg;
            float pitch=-Mathf.Atan2(local.y,new Vector2(local.x,local.z).magnitude)*Mathf.Rad2Deg;
            float interest=Mathf.Clamp01((155f-Mathf.Abs(yaw))/30f);
            var aim=new Vector2(Mathf.Clamp(yaw,-68,68),Mathf.Clamp(pitch,-34,36));
            if(extendsGazeGrid)aim-=new Vector2(Mathf.Clamp(yaw,-42,42),Mathf.Clamp(pitch,-24,24));
            lookTarget=aim*(interest*Mathf.Clamp01(weight));
        }
        internal void ClearLook(){
            lookTarget=turnJob.headLook=turnJob.neckLook=Vector2.zero;
        }
        internal void SetSteering(float signedYaw) { steeringTarget = Mathf.Clamp(signedYaw, -45f, 45f); }
        readonly GameObject visual;
        internal readonly CatAnimations.EnhancedCatOverlays Overlays;
        PlayableGraph graph;
        AnimationPlayableOutput output;
        AnimationMixerPlayable mixer;
        readonly AnimationClipPlayable[] playables;
        readonly AnimationClip[] clips;
        readonly float[] weights, from, rates, lastTimes;
        readonly bool[] timed;
        int count, target = -1;
        float elapsed, duration;

        public OwnedCatTailPilot TailPilot { get; private set; }
        internal OwnedCatMouth Mouth { get; private set; }
        // The finer surface, whose helper joints follow every picture.
        internal CatDress Dress;
        public void ClearExpressionImmediately(){Overlays?.ClearImmediately();TailPilot?.ClearImmediately();}
        public OwnedCatAnimation(GameObject visual, Animator animator, System.Collections.Generic.Dictionary<string, AnimationClip> clips = null, System.Collections.Generic.Dictionary<string, AnimationClip> tailClips = null, System.Collections.Generic.Dictionary<string, AnimationClip> mouthClips = null, AvatarMask mouthMask = null)
        {
            this.visual = visual;
            int capacity=Mathf.Max(32,clips==null?32:clips.Count);
            playables=new AnimationClipPlayable[capacity];this.clips=new AnimationClip[capacity];
            weights=new float[capacity];from=new float[capacity];rates=new float[capacity];lastTimes=new float[capacity];timed=new bool[capacity];
            animator.runtimeAnimatorController = null;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.enabled = true;
            animator.Rebind();
            graph = PlayableGraph.Create("DVCat owned cat");
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            output = AnimationPlayableOutput.Create(graph, "Native cat avatar", animator);
            mixer = AnimationMixerPlayable.Create(graph, capacity);
            if (clips != null) {
                Overlays = new CatAnimations.EnhancedCatOverlays(graph, mixer, animator, clips);
                var bones = visual.GetComponentInChildren<SkinnedMeshRenderer>(true).bones;
                headBone=Array.Find(bones,b=>b.name=="Head");
                turnJob = new TurnJob {
                    back = animator.BindStreamTransform(Array.Find(bones, b => b.name == "MidBack")),
                    chest = animator.BindStreamTransform(Array.Find(bones, b => b.name == "Chest")),
                    neck = animator.BindStreamTransform(Array.Find(bones, b => b.name == "Neck")),
                    head = animator.BindStreamTransform(headBone)
                };
                turn = AnimationScriptPlayable.Create(graph, turnJob, 1);
                var below=Overlays.Output;
                if(tailClips!=null){TailPilot=new OwnedCatTailPilot(graph,Overlays.Output,animator,tailClips);below=TailPilot.Output;}
                if(mouthClips!=null&&mouthMask){Mouth=new OwnedCatMouth(graph,below,mouthClips,mouthMask);below=Mouth.Output;}
                turn.ConnectInput(0, below, 0, 1);
                output.SetSourcePlayable(turn);
            } else output.SetSourcePlayable(mixer);
            graph.Play();
        }

        public void Sample(AnimationClip clip, float time, float deltaTime = 0f, float blendSeconds = 0f)
        {
            if (!graph.IsValid() || !clip) throw new InvalidOperationException("Cat animation unavailable");
            int index = Array.IndexOf(clips, clip, 0, count);
            if (index < 0)
            {
                if (count == clips.Length) throw new InvalidOperationException("Unexpected cat animation count");
                index = count++;
                clips[index] = clip;
                playables[index] = AnimationClipPlayable.Create(graph, clip);
                playables[index].SetApplyFootIK(false);
                playables[index].SetApplyPlayableIK(false);
                rates[index]=1f;
                graph.Connect(playables[index], 0, mixer, index);
            }
            bool continuingTarget=index==target;
            if (!continuingTarget)
            {
                Array.Copy(weights, from, count);
                duration = target < 0 ? 0f : Mathf.Max(0f, blendSeconds);
                elapsed = 0f; target = index;
            }
            if (blendSeconds <= 0f) duration = 0f;
            elapsed += Mathf.Max(0f, deltaTime);
            float blend = duration <= 0f ? 1f : Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / duration));
            for (int i = 0; i < count; i++)
            {
                weights[i] = from[i] * (1f - blend) + (i == target ? blend : 0f);
                mixer.SetInputWeight(i, weights[i]);
                if (i != target && weights[i] > 0f)
                {
                    float oldTime = (float)playables[i].GetTime() + Mathf.Max(0f, deltaTime)*rates[i];
                    bool cyclic=clips[i].isLooping||clips[i].name=="CatSimple_Walk_F_RM"||clips[i].name=="CatSimple_Run_F_RM";
                    playables[i].SetTime(cyclic?Mathf.Repeat(oldTime,clips[i].length):Mathf.Clamp(oldTime,0,clips[i].length));
                }
            }
            // A dormant/restarted clip has a new time origin. Its old sampled time
            // cannot establish this entry's cadence; retain the last known rate
            // until two consecutive samples of the current target establish it.
            if(continuingTarget&&timed[index]&&deltaTime>0&&weights[index]>.001f){
                float advance=time-lastTimes[index];
                bool cyclic=clip.isLooping||clip.name=="CatSimple_Walk_F_RM"||clip.name=="CatSimple_Run_F_RM";
                if(cyclic&&advance<0)advance+=clip.length;
                rates[index]=Mathf.Clamp(advance/deltaTime,-4f,4f);
            }
            lastTimes[index]=time;timed[index]=true;
            playables[index].SetTime(time);
            if (turn.IsValid()) {
                turnJob.up = visual.transform.up;
                turnJob.angle = blendSeconds <= 0f ? 0f :
                    Mathf.MoveTowards(turnJob.angle, steeringTarget, (Mathf.Abs(steeringTarget)<Mathf.Abs(turnJob.angle)?55f:135f) * Mathf.Max(0f, deltaTime));
                turnJob.right=visual.transform.right;
                if(blendSeconds<=0f)ClearLook();
                // Share the neck movement with steering; the head leads and the neck follows.
                var targetAim=lookTarget;
                targetAim.x=Mathf.Clamp(targetAim.x,-68f-turnJob.angle,68f-turnJob.angle);
                turnJob.headLook=Vector2.MoveTowards(turnJob.headLook,targetAim*.58f,135f*deltaTime);
                turnJob.neckLook=Vector2.MoveTowards(turnJob.neckLook,targetAim*.42f,78f*deltaTime);
                turn.SetJobData(turnJob);
                lookTarget=Vector2.zero;
                steeringTarget = 0f;
            }
            Overlays?.Tick(deltaTime);
            TailPilot?.Tick(clip,time,deltaTime);
            Mouth?.Tick(deltaTime);
            graph.Evaluate(0f);
            visual.transform.localPosition = Vector3.zero;
            visual.transform.localRotation = Quaternion.identity;
            Dress?.Follow();
        }

        public void Dispose() { if (graph.IsValid()) { graph.Destroy(); Overlays?.Dispose();TailPilot?.Dispose(); } }
    }
}
