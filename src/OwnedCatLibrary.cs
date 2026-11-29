using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace DVCat
{
    internal sealed class OwnedCatLibrary : IDisposable
    {
        AssetBundle local, motions, refined, approved, tailPilot, verticalLeap, mouth;
        internal HighJumpProfile VerticalProfile;
        internal Dictionary<string,AnimationClip> MouthClips;
        internal AvatarMask MouthMask;
        internal CatVoiceBank Voices;
        internal Dictionary<string,AnimationClip> TailPilotClips;
        internal CatRetainedMotions Retained;
        internal CatNaturalMotion Natural;
        internal bool ResolvedContracts;
        string directory,identity;
        internal string ProbeIdentity(){
            if(identity!=null)return identity;
            using(var sha=System.Security.Cryptography.SHA256.Create()){
                var files=new[]{typeof(OwnedCatLibrary).Assembly.Location,Path.Combine(directory,"catjumprefinement"),Path.Combine(directory,"highjump-profile.json"),Path.Combine(directory,"catmotionv2"),Path.Combine(directory,"dropdown-profile.json"),Path.Combine(directory,"retained-cat-runtime.json"),Path.Combine(directory,"cattailpilot"),Path.Combine(directory,"companionmotions"),Path.Combine(directory,"catverticalleapv1"),Path.Combine(directory,"verticalleap-profile.json"),Path.Combine(directory,"ownedcatmouth")}.Where(File.Exists);
                identity=string.Join(" ",files.Select(path=>{using(var stream=File.OpenRead(path))return Path.GetFileName(path)+"="+BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");}).ToArray());
            }
            return identity;
        }
        internal OwnedCatFur.Assets Fur;
        public GameObject Model;
        public HighJumpProfile Profile;
        public HighJumpProfile DropProfile;
        public CatRootPath TurnRight,TurnLeft,StepUp,StepDown,Pounce,Stalk,RunPounce;
        public Vector3 PounceForeAtLand {
            get {
                float index=Pounce.forepawLandT*50;int i=Mathf.FloorToInt(index);var frames=RootShapes["Pounce"];
                return Vector3.Lerp((frames[i].foreL+frames[i].foreR)*.5f,(frames[i+1].foreL+frames[i+1].foreR)*.5f,index-i);
            }
        }
        public float PounceTargetDistance => Pounce.At(Pounce.forepawLandT).z+PounceForeAtLand.z;
        public Vector3 RunPounceForeAtLand {
            get {
                float index=RunPounce.forepawLandT*50;int i=Mathf.FloorToInt(index);var frames=RootShapes["RunPounce"];
                return Vector3.Lerp((frames[i].foreL+frames[i].foreR)*.5f,(frames[i+1].foreL+frames[i+1].foreR)*.5f,index-i);
            }
        }
        public float RunPounceTargetDistance => RunPounce.At(RunPounce.forepawLandT).z+RunPounceForeAtLand.z;
        public Dictionary<string,HighJumpProfile.Frame[]> RootShapes=new Dictionary<string,HighJumpProfile.Frame[]>();
        internal readonly Dictionary<string,CatRootPath> PlantedTurns=new Dictionary<string,CatRootPath>();
        public Dictionary<string, AnimationClip> Clips;
        public static OwnedCatLibrary Load(string modDirectory)
        {
            var result = new OwnedCatLibrary{directory=modDirectory};
            try {
                result.local = AssetBundle.LoadFromFile(Path.Combine(modDirectory, "ownedcatlocal"));
                result.motions = AssetBundle.LoadFromFile(Path.Combine(modDirectory, "companionmotions"));
                result.refined=AssetBundle.LoadFromFile(Path.Combine(modDirectory,"catjumprefinement"));
                if (!result.local || !result.motions || !result.refined) throw new IOException("Owned-cat local model or motion bundle missing");
                result.Model = result.local.LoadAsset<GameObject>("assets/ownedcatlocal/enhancedownedcat.prefab");
                // The mouth rig: same bones plus Jaw, so every existing clip still binds.
                string mouthPath=Path.Combine(modDirectory,"ownedcatmouth");
                if(File.Exists(mouthPath)){
                    result.mouth=AssetBundle.LoadFromFile(mouthPath);
                    if(!result.mouth)throw new IOException("Mouth bundle unavailable");
                    result.Model=result.mouth.LoadAsset<GameObject>("EnhancedOwnedCatMouth");
                    result.MouthMask=result.mouth.LoadAsset<AvatarMask>("MouthJawMask");
                    result.MouthClips=result.mouth.LoadAllAssets<AnimationClip>().ToDictionary(c=>c.name);
                    if(!result.Model||!result.MouthMask||new[]{"MouthOpen","MouthOpenHold","MouthClose"}.Any(n=>!result.MouthClips.ContainsKey(n)))throw new InvalidDataException("Incomplete mouth bundle");
                }
                result.Clips = result.local.LoadAllAssets<AnimationClip>().Concat(result.motions.LoadAllAssets<AnimationClip>()).ToDictionary(c => c.name);
                var revised=result.refined.LoadAllAssets<AnimationClip>().ToDictionary(c=>c.name);
                foreach(var name in new[]{"Hop","Pounce","HighLadderJump"})result.Clips[name]=revised[name];
                bool v2=File.Exists(Path.Combine(modDirectory,"catmotionv2"));
                if(v2){
                    result.approved=AssetBundle.LoadFromFile(Path.Combine(modDirectory,"catmotionv2"));
                    if(!result.approved)throw new IOException("Approved catmotionv2 bundle unavailable");
                    var clips=result.approved.LoadAllAssets<AnimationClip>().ToDictionary(c=>c.name);
                    var names=new[]{"HighLadderJump","DropDown","TurnAroundRight","TurnAroundLeft","StepUp","Pounce","Hop","StepDown","StalkApproach","RunPounce"};
                    if(clips.Count!=(clips.ContainsKey("SeatedWash")?11:10)||names.Any(n=>!clips.ContainsKey(n)))throw new InvalidDataException("Approved motion membership mismatch");
                    foreach(var name in names)result.Clips[name]=clips[name];
                    if(clips.TryGetValue("SeatedWash",out var wash))result.Clips["SeatedWash"]=wash;
                    result.DropProfile=HighJumpProfile.Load(modDirectory,"dropdown-profile.json");
                    if(!result.DropProfile.drop)throw new InvalidDataException("DropDown requires a drop profile");
                    result.TurnRight=CatRootPath.Load(Path.Combine(modDirectory,"turnaroundright-rootpath.json"),false);
                    result.TurnLeft=CatRootPath.Load(Path.Combine(modDirectory,"turnaroundleft-rootpath.json"),false);
                    result.StepUp=CatRootPath.Load(Path.Combine(modDirectory,"stepup-rootpath.json"),true);
                    result.StepDown=CatRootPath.Load(Path.Combine(modDirectory,"stepdown-rootpath.json"),true,true);
                    result.Pounce=CatRootPath.LoadTravel(Path.Combine(modDirectory,"pounce-rootpath.json"),false);
                    result.Stalk=CatRootPath.LoadTravel(Path.Combine(modDirectory,"stalkapproach-rootpath.json"),true);
                    result.RunPounce=CatRootPath.LoadTravel(Path.Combine(modDirectory,"runpounce-rootpath.json"),false,true);
                }
                if(!result.Model || !result.Clips.ContainsKey("HighLadderJump") || result.Clips.Count!=(v2?(result.Clips.ContainsKey("SeatedWash")?51:50):43) || result.Clips.Any(p=>!p.Value || p.Value.length<=0f))
                    throw new InvalidDataException("Incomplete 0.4.0 enhanced cat library");
                foreach(var name in new[]{"StandToSit","SitToStand"})
                    if(!result.Clips.ContainsKey(name)||Mathf.Abs(result.Clips[name].length-2.4f)>.002f)
                        throw new InvalidDataException("Approved sit/rise transition missing or duration changed: "+name);
                result.Profile=HighJumpProfile.Load(modDirectory);
                // Resolve same-name replacements before measuring any skin/body
                // geometry. The master deliberately still contains old StepDown.
                result.Retained=CatRetainedMotions.Load(modDirectory,result.Clips);
                result.ResolvedContracts=result.Retained!=null&&result.Retained.Motions.ContainsKey("SeatedWash");
                // 1.0.3: re-authored clips take over by name. A fault here keeps the older clips.
                try { result.Natural=CatNaturalMotion.Load(modDirectory,result.Clips,result.Retained); }
                catch(Exception ex){Debug.LogWarning("[DVCat] Natural-motion clips unavailable: "+ex.Message);}
                CatMotionGraph.Natural=result.Natural?.Names;
                string leapPath=Path.Combine(modDirectory,"catverticalleapv1");
                if(File.Exists(leapPath)){
                    result.verticalLeap=AssetBundle.LoadFromFile(leapPath);
                    var leap=result.verticalLeap?result.verticalLeap.LoadAsset<AnimationClip>("VerticalLeap"):null;
                    if(!leap||Mathf.Abs(leap.length-2.4f)>.01f)throw new InvalidDataException("VerticalLeap missing or duration changed");
                    result.Clips["VerticalLeap"]=leap;
                    result.VerticalProfile=HighJumpProfile.Load(modDirectory,"verticalleap-profile.json");
                    result.VerticalProfile.catchBack=CatSurfaceMap.VerticalCatchBack;
                }
                if(v2)foreach(var name in new[]{"TurnAroundRight","TurnAroundLeft","StepUp","StepDown","Pounce","RunPounce"})
                    result.RootShapes[name]=CatMotionShape.Measure(result.Model,result.Clips[name],name=="TurnAroundRight"?result.TurnRight:name=="TurnAroundLeft"?result.TurnLeft:null);
                if(v2)result.RootShapes["DropDown"]=CatMotionShape.Measure(result.Model,result.Clips["DropDown"]);
                string tailPath=Path.Combine(modDirectory,"cattailpilot");
                if(File.Exists(tailPath)){
                    result.tailPilot=AssetBundle.LoadFromFile(tailPath);
                    if(!result.tailPilot)throw new IOException("Tail pilot bundle unavailable");
                    result.TailPilotClips=result.tailPilot.LoadAllAssets<AnimationClip>().ToDictionary(c=>c.name);
                    OwnedCatTailPilot.Validate(result.TailPilotClips);
                }
                if(result.Retained!=null)foreach(var name in new[]{"HopLandingToWalk","HopLandingToRun","DropLandingToWalk","DropLandingToRun"})
                    if(result.Clips.ContainsKey(name))result.RootShapes[name]=CatMotionShape.Measure(result.Model,result.Clips[name]);
                if(result.Clips.ContainsKey("SeatedWash"))result.RootShapes["SeatedWash"]=CatMotionShape.Measure(result.Model,result.Clips["SeatedWash"]);
                if(result.Retained!=null)foreach(var name in new[]{"StepTurn45Left","StepTurn45Right","StepTurn90Left","StepTurn90Right"}){
                    var motion=result.Retained.Motions[name];
                    var path=new CatRootPath{seconds=motion.seconds,samples=new CatRootPath.Point[51]};
                    for(int i=0;i<=50;i++){
                        var p=motion.At(motion.seconds*i/50f);
                        path.samples[i]=new CatRootPath.Point{t=i/50f,x=p.x,y=p.y,z=p.z,yaw=p.yaw};
                    }
                    result.PlantedTurns[name]=path;
                    result.RootShapes[name]=CatMotionShape.Measure(result.Model,result.Clips[name]);
                }
                if(result.Retained!=null)foreach(var name in new[]{"TightEdgeDropLeft","TightEdgeDropRight","TightEdgeDropStraight"})
                    result.RootShapes[name]=CatMotionShape.Measure(result.Model,result.Clips[name]);
                if(result.Retained!=null)foreach(var name in new[]{"FineStepForward","FineStepBackward","FineStepLeft","FineStepRight","QuarterTurnUpLeft","QuarterTurnUpRight","ShortBackstep"})
                    if(result.Clips.ContainsKey(name))result.RootShapes[name]=CatMotionShape.Measure(result.Model,result.Clips[name]);
                result.RootShapes["Hop"]=CatMotionShape.Measure(result.Model,result.Clips["Hop"]);
                // A problem with the sounds must never cost the player their cat.
                try { result.Voices=CatVoiceBank.Load(modDirectory); }
                catch(Exception ex){Debug.LogWarning("[DVCat] Cat voices unavailable: "+ex.Message);}
                string furPath=Path.Combine(modDirectory,"ownedcatfur");
                if(File.Exists(furPath)){
                    try { result.Fur=new OwnedCatFur.Assets(furPath); }
                    catch(Exception ex){Debug.LogWarning("[DVCat] Owned cat fur unavailable: "+ex.Message);}
                }
                // Measure the selected clips once during library initialization,
                // before an owned cat starts its time-sliced navigation. Runtime
                // clearance never instantiates/bakes an avatar on a decision tick.
                foreach(var name in new[]{"CatSimple_Idle_1","CatSimple_Walk_F_RM","CatSimple_Sit_loop_1","StandToSit","SitToStand","HighLadderJump","CatSimple_Eating","CatSimple_Lick","CatSimple_Scratching"})
                    if(!result.RootShapes.ContainsKey(name))result.RootShapes[name]=CatMotionShape.Measure(result.Model,result.Clips[name]);
                return result;
            } catch { result.Dispose(); throw; }
        }
        public void Dispose() { Natural?.Dispose();Natural=null;Voices?.Dispose();Voices=null;Retained?.Dispose();Retained=null;Fur?.Dispose();Fur=null;if(verticalLeap)verticalLeap.Unload(true);if(mouth)mouth.Unload(true);if(tailPilot)tailPilot.Unload(true);if(approved)approved.Unload(true);if(refined) refined.Unload(true); if(motions) motions.Unload(true); if(local) local.Unload(true); }
    }
}



