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
            OwnedCatLibrary loaded=null;
            foreach(var _ in LoadStaged(modDirectory,Prepared.Read(modDirectory),false,l=>loaded=l)){}
            return loaded;
        }

        // 1.1.2: file-only preparation (hashes, manifests, decoded recordings). It makes no Unity
        // calls, so the runtime reads it on a worker thread. A failure is kept and raised at the
        // point the synchronous load would have raised it, with the same consequences.
        internal sealed class Prepared
        {
            internal sealed class Part<T> {
                T value;Exception error;
                internal static Part<T> Of(Func<T> read){var part=new Part<T>();try{part.value=read();}catch(Exception ex){part.error=ex;}return part;}
                internal T Get(){if(error!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();return value;}
                internal T OrDefault=>error==null?value:default(T);
            }
            internal Part<CatRetainedMotions.Manifest> Retained;
            internal Part<CatNaturalMotion.Manifest> Natural;
            internal Part<List<CatVoiceBank.Recording>> Voices;
            internal static Prepared Read(string modDirectory)=>new Prepared{
                Retained=Part<CatRetainedMotions.Manifest>.Of(()=>CatRetainedMotions.Read(modDirectory)),
                Natural=Part<CatNaturalMotion.Manifest>.Of(()=>CatNaturalMotion.Read(modDirectory)),
                Voices=Part<List<CatVoiceBank.Recording>>.Of(()=>CatVoiceBank.Read(modDirectory))
            };
        }

        // The same library as the synchronous load, built in small steps. Each yielded value is a
        // pause point: an AsyncOperation to wait for, or null for "the next frame is fine". With
        // prefetch, every bundle is opened and its assets loaded asynchronously first, so the
        // ordinary loads below find them already in memory. A failed or abandoned build disposes
        // everything it opened.
        internal static IEnumerable<object> LoadStaged(string modDirectory,Prepared prepared,bool prefetch,Action<OwnedCatLibrary> done)
        {
            var result=new OwnedCatLibrary{directory=modDirectory};
            bool complete=false;
            try{
                foreach(var step in result.Build(prepared,prefetch))yield return step;
                result.ReleaseUnclaimed();
                complete=true;
            }
            finally{if(!complete)result.Dispose();}
            done(result);
        }

        readonly Dictionary<string,AssetBundle> prefetched=new Dictionary<string,AssetBundle>(StringComparer.OrdinalIgnoreCase);
        AssetBundle Open(string path)=>prefetched.TryGetValue(path,out var bundle)&&prefetched.Remove(path)&&bundle?bundle:AssetBundle.LoadFromFile(path);
        void ReleaseUnclaimed(){foreach(var bundle in prefetched.Values)if(bundle)bundle.Unload(true);prefetched.Clear();}

        IEnumerable<string> BundleFiles(Prepared prepared)
        {
            foreach(var name in new[]{"ownedcatlocal","companionmotions","catjumprefinement","ownedcatmouth","catmotionv2","catverticalleapv1","cattailpilot","ownedcatfur"})
                yield return Path.Combine(directory,name);
            foreach(var path in CatRetainedMotions.BundleFiles(directory,prepared.Retained.OrDefault))yield return path;
            var natural=CatNaturalMotion.BundleFile(directory,prepared.Natural.OrDefault);
            if(natural!=null)yield return natural;
        }

        IEnumerable<object> Prefetch(Prepared prepared)
        {
            var requests=new List<KeyValuePair<string,AssetBundleCreateRequest>>();
            try{
                foreach(var path in BundleFiles(prepared).Distinct(StringComparer.OrdinalIgnoreCase))
                    if(File.Exists(path))requests.Add(new KeyValuePair<string,AssetBundleCreateRequest>(path,AssetBundle.LoadFromFileAsync(path)));
                for(int i=0;i<requests.Count;i++){
                    yield return requests[i].Value;
                    var bundle=requests[i].Value.assetBundle;
                    if(bundle)prefetched[requests[i].Key]=bundle;
                }
                requests.Clear();
            }
            finally{
                // Abandoned part way: finish the outstanding opens so nothing is left loaded.
                foreach(var request in requests){var bundle=request.Value.assetBundle;if(bundle&&!prefetched.ContainsValue(bundle))bundle.Unload(true);}
            }
            foreach(var bundle in prefetched.Values.ToList()){
                var assets=bundle.LoadAllAssetsAsync();
                yield return assets;
                _=assets.allAssets;
            }
        }

        IEnumerable<object> Build(Prepared prepared,bool prefetch)
        {
            if(prefetch)foreach(var step in Prefetch(prepared))yield return step;
            local = Open(Path.Combine(directory, "ownedcatlocal"));
            motions = Open(Path.Combine(directory, "companionmotions"));
            refined=Open(Path.Combine(directory,"catjumprefinement"));
            if (!local || !motions || !refined) throw new IOException("Owned-cat local model or motion bundle missing");
            Model = local.LoadAsset<GameObject>("assets/ownedcatlocal/enhancedownedcat.prefab");
            // The mouth rig: same bones plus Jaw, so every existing clip still binds.
            string mouthPath=Path.Combine(directory,"ownedcatmouth");
            if(File.Exists(mouthPath)){
                mouth=Open(mouthPath);
                if(!mouth)throw new IOException("Mouth bundle unavailable");
                Model=mouth.LoadAsset<GameObject>("EnhancedOwnedCatMouth");
                MouthMask=mouth.LoadAsset<AvatarMask>("MouthJawMask");
                MouthClips=mouth.LoadAllAssets<AnimationClip>().ToDictionary(c=>c.name);
                if(!Model||!MouthMask||new[]{"MouthOpen","MouthOpenHold","MouthClose"}.Any(n=>!MouthClips.ContainsKey(n)))throw new InvalidDataException("Incomplete mouth bundle");
            }
            Clips = local.LoadAllAssets<AnimationClip>().Concat(motions.LoadAllAssets<AnimationClip>()).ToDictionary(c => c.name);
            var revised=refined.LoadAllAssets<AnimationClip>().ToDictionary(c=>c.name);
            foreach(var name in new[]{"Hop","Pounce","HighLadderJump"})Clips[name]=revised[name];
            yield return null;
            bool v2=File.Exists(Path.Combine(directory,"catmotionv2"));
            if(v2){
                approved=Open(Path.Combine(directory,"catmotionv2"));
                if(!approved)throw new IOException("Approved catmotionv2 bundle unavailable");
                var clips=approved.LoadAllAssets<AnimationClip>().ToDictionary(c=>c.name);
                var names=new[]{"HighLadderJump","DropDown","TurnAroundRight","TurnAroundLeft","StepUp","Pounce","Hop","StepDown","StalkApproach","RunPounce"};
                if(clips.Count!=(clips.ContainsKey("SeatedWash")?11:10)||names.Any(n=>!clips.ContainsKey(n)))throw new InvalidDataException("Approved motion membership mismatch");
                foreach(var name in names)Clips[name]=clips[name];
                if(clips.TryGetValue("SeatedWash",out var wash))Clips["SeatedWash"]=wash;
                DropProfile=HighJumpProfile.Load(directory,"dropdown-profile.json");
                if(!DropProfile.drop)throw new InvalidDataException("DropDown requires a drop profile");
                TurnRight=CatRootPath.Load(Path.Combine(directory,"turnaroundright-rootpath.json"),false);
                TurnLeft=CatRootPath.Load(Path.Combine(directory,"turnaroundleft-rootpath.json"),false);
                StepUp=CatRootPath.Load(Path.Combine(directory,"stepup-rootpath.json"),true);
                StepDown=CatRootPath.Load(Path.Combine(directory,"stepdown-rootpath.json"),true,true);
                Pounce=CatRootPath.LoadTravel(Path.Combine(directory,"pounce-rootpath.json"),false);
                Stalk=CatRootPath.LoadTravel(Path.Combine(directory,"stalkapproach-rootpath.json"),true);
                RunPounce=CatRootPath.LoadTravel(Path.Combine(directory,"runpounce-rootpath.json"),false,true);
            }
            if(!Model || !Clips.ContainsKey("HighLadderJump") || Clips.Count!=(v2?(Clips.ContainsKey("SeatedWash")?51:50):43) || Clips.Any(p=>!p.Value || p.Value.length<=0f))
                throw new InvalidDataException("Incomplete 0.4.0 enhanced cat library");
            foreach(var name in new[]{"StandToSit","SitToStand"})
                if(!Clips.ContainsKey(name)||Mathf.Abs(Clips[name].length-2.4f)>.002f)
                    throw new InvalidDataException("Approved sit/rise transition missing or duration changed: "+name);
            Profile=HighJumpProfile.Load(directory);
            yield return null;
            // Resolve same-name replacements before measuring any skin/body
            // geometry. The master deliberately still contains old StepDown.
            Retained=CatRetainedMotions.Load(directory,Clips,prepared.Retained.Get(),Open);
            ResolvedContracts=Retained!=null&&Retained.Motions.ContainsKey("SeatedWash");
            yield return null;
            // 1.0.3: re-authored clips take over by name. A fault here keeps the older clips.
            try { Natural=Retained==null?null:CatNaturalMotion.Load(directory,Clips,Retained,prepared.Natural.Get(),Open); }
            catch(Exception ex){Debug.LogWarning("[DVCat] Natural-motion clips unavailable: "+ex.Message);}
            CatMotionGraph.Natural=Natural?.Names;
            yield return null;
            string leapPath=Path.Combine(directory,"catverticalleapv1");
            if(File.Exists(leapPath)){
                verticalLeap=Open(leapPath);
                var leap=verticalLeap?verticalLeap.LoadAsset<AnimationClip>("VerticalLeap"):null;
                if(!leap||Mathf.Abs(leap.length-2.4f)>.01f)throw new InvalidDataException("VerticalLeap missing or duration changed");
                Clips["VerticalLeap"]=leap;
                VerticalProfile=HighJumpProfile.Load(directory,"verticalleap-profile.json");
                VerticalProfile.catchBack=CatSurfaceMap.VerticalCatchBack;
            }
            // Each skin measurement is its own step: together they are the heaviest part of the load.
            if(v2)foreach(var name in new[]{"TurnAroundRight","TurnAroundLeft","StepUp","StepDown","Pounce","RunPounce"}){
                RootShapes[name]=CatMotionShape.Measure(Model,Clips[name],name=="TurnAroundRight"?TurnRight:name=="TurnAroundLeft"?TurnLeft:null);
                yield return null;
            }
            if(v2){RootShapes["DropDown"]=CatMotionShape.Measure(Model,Clips["DropDown"]);yield return null;}
            string tailPath=Path.Combine(directory,"cattailpilot");
            if(File.Exists(tailPath)){
                tailPilot=Open(tailPath);
                if(!tailPilot)throw new IOException("Tail pilot bundle unavailable");
                TailPilotClips=tailPilot.LoadAllAssets<AnimationClip>().ToDictionary(c=>c.name);
                OwnedCatTailPilot.Validate(TailPilotClips);
            }
            if(Retained!=null)foreach(var name in new[]{"HopLandingToWalk","HopLandingToRun","DropLandingToWalk","DropLandingToRun"})
                if(Clips.ContainsKey(name)){RootShapes[name]=CatMotionShape.Measure(Model,Clips[name]);yield return null;}
            if(Clips.ContainsKey("SeatedWash")){RootShapes["SeatedWash"]=CatMotionShape.Measure(Model,Clips["SeatedWash"]);yield return null;}
            if(Retained!=null)foreach(var name in new[]{"StepTurn45Left","StepTurn45Right","StepTurn90Left","StepTurn90Right"}){
                var motion=Retained.Motions[name];
                var path=new CatRootPath{seconds=motion.seconds,samples=new CatRootPath.Point[51]};
                for(int i=0;i<=50;i++){
                    var p=motion.At(motion.seconds*i/50f);
                    path.samples[i]=new CatRootPath.Point{t=i/50f,x=p.x,y=p.y,z=p.z,yaw=p.yaw};
                }
                PlantedTurns[name]=path;
                RootShapes[name]=CatMotionShape.Measure(Model,Clips[name]);
                yield return null;
            }
            if(Retained!=null)foreach(var name in new[]{"TightEdgeDropLeft","TightEdgeDropRight","TightEdgeDropStraight"}){
                RootShapes[name]=CatMotionShape.Measure(Model,Clips[name]);
                yield return null;
            }
            if(Retained!=null)foreach(var name in new[]{"FineStepForward","FineStepBackward","FineStepLeft","FineStepRight","QuarterTurnUpLeft","QuarterTurnUpRight","ShortBackstep"})
                if(Clips.ContainsKey(name)){RootShapes[name]=CatMotionShape.Measure(Model,Clips[name]);yield return null;}
            RootShapes["Hop"]=CatMotionShape.Measure(Model,Clips["Hop"]);
            yield return null;
            // A problem with the sounds must never cost the player their cat.
            try { Voices=CatVoiceBank.Build(prepared.Voices.Get()); }
            catch(Exception ex){Debug.LogWarning("[DVCat] Cat voices unavailable: "+ex.Message);}
            yield return null;
            string furPath=Path.Combine(directory,"ownedcatfur");
            if(File.Exists(furPath)){
                try { Fur=new OwnedCatFur.Assets(furPath,Open); }
                catch(Exception ex){Debug.LogWarning("[DVCat] Owned cat fur unavailable: "+ex.Message);}
            }
            // Measure the selected clips once during library initialization,
            // before an owned cat starts its time-sliced navigation. Runtime
            // clearance never instantiates/bakes an avatar on a decision tick.
            foreach(var name in new[]{"CatSimple_Idle_1","CatSimple_Walk_F_RM","CatSimple_Sit_loop_1","StandToSit","SitToStand","HighLadderJump","CatSimple_Eating","CatSimple_Lick","CatSimple_Scratching"})
                if(!RootShapes.ContainsKey(name)){RootShapes[name]=CatMotionShape.Measure(Model,Clips[name]);yield return null;}
        }
        public void Dispose() { ReleaseUnclaimed();Natural?.Dispose();Natural=null;Voices?.Dispose();Voices=null;Retained?.Dispose();Retained=null;Fur?.Dispose();Fur=null;if(verticalLeap)verticalLeap.Unload(true);if(mouth)mouth.Unload(true);if(tailPilot)tailPilot.Unload(true);if(approved)approved.Unload(true);if(refined) refined.Unload(true); if(motions) motions.Unload(true); if(local) local.Unload(true); }
    }
}



