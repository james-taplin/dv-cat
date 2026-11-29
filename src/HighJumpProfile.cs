using System;
using System.IO;
using UnityEngine;
using Newtonsoft.Json;

namespace DVCat
{
    [Serializable] internal sealed class HighJumpProfile
    {
        // Populated by Json.NET from the measured clip profile.
#pragma warning disable 0649
        [Serializable] internal sealed class Slice { public Vector3 min,max; }
        [Serializable] internal sealed class Frame {
            public float t;
            public Vector3 foreL,foreR,hindL,hindR;
            public Slice[] slices;
            [JsonIgnore] public Vector3[] bodyVertices;
            [JsonIgnore] public int[] bodyTriangles;
            [JsonIgnore] public Bounds bodyBounds;
            [JsonIgnore] public System.Collections.Generic.Dictionary<int,Vector3[]> clippedTriangles;
            [JsonIgnore] public string[] bodyOwners;
            public Vector3 Front => (foreL+foreR)*.5f;
        }
        public Frame[] frames;
        // Optional authoring contract; omitted fields reproduce the existing trajectory.
        public float liftPhase=.22f, catchPhase=.60f, gatherStart=.68f, gatheredPhase=.86f;
        public int[] padCheckFrames={29,33,42};
        public float slowStart=.36f, slowEnd=.60f, apexLift=.28f;
        public float setbackBase=.56f, setbackRise=.42f;
        public bool holdCatchRoot,drop;
        public float? recommendedSetback;
        // How far short of the landing root the forepaws catch; zero for the older jump.
        [JsonIgnore] public float catchBack;
        public bool EventTiming { get; private set; }
        [JsonProperty("liftoff")] public float Liftoff { get=>liftPhase; set {liftPhase=value;EventTiming=true;} }
        [JsonProperty("catchT")] public float CatchT { get=>catchPhase; set {catchPhase=value;EventTiming=true;} }
        [JsonProperty("gathered")] public float Gathered { get=>gatheredPhase; set {gatheredPhase=value;EventTiming=true;} }
        public int[] PadFrames => EventTiming?new[]{Mathf.RoundToInt(catchPhase*50),Mathf.RoundToInt(gatherStart*50),Mathf.RoundToInt(gatheredPhase*50)}:padCheckFrames;
        public float Setback(float inset,float rise,float offset=0) =>
            inset+(holdCatchRoot&&!drop&&recommendedSetback.HasValue ? recommendedSetback.Value-.18f : setbackBase+setbackRise*rise)+offset;
#pragma warning restore 0649
        public static HighJumpProfile Load(string directory,string filename="highjump-profile.json"){
            var profile=JsonConvert.DeserializeObject<HighJumpProfile>(File.ReadAllText(Path.Combine(directory,filename)));
            if(profile==null || profile.frames==null || profile.frames.Length!=51)throw new InvalidDataException("High jump clearance profile must contain 51 frames");
            if(profile.recommendedSetback.HasValue&&!(profile.recommendedSetback.Value>=.18f&&profile.recommendedSetback.Value<=2.25f))throw new InvalidDataException("Invalid recommended setback");
            if(!(profile.liftPhase>=0 && profile.liftPhase<profile.catchPhase && profile.catchPhase<=profile.gatherStart &&
                profile.gatherStart<profile.gatheredPhase && profile.gatheredPhase<=1 && profile.slowStart>=0 &&
                (profile.slowStart<profile.slowEnd || profile.drop&&profile.slowStart==0&&profile.slowEnd==0 || profile.holdCatchRoot&&profile.slowStart==profile.slowEnd) && profile.slowEnd<=1 && profile.apexLift>=0 && profile.apexLift<=1 &&
                profile.setbackBase>=0 && profile.setbackBase<=2.25f && profile.setbackRise>=0 && profile.setbackRise<=2))
                throw new InvalidDataException("Invalid high jump phase or setback fields");
            if(profile.padCheckFrames==null || profile.padCheckFrames.Length!=3 || profile.padCheckFrames[0]<0 ||
                profile.padCheckFrames[0]>=profile.padCheckFrames[1] || profile.padCheckFrames[1]>=profile.padCheckFrames[2] || profile.padCheckFrames[2]>49)
                throw new InvalidDataException("Invalid high jump pad check frames");
            for(int i=0;i<51;i++){
                var frame=profile.frames[i];
                if(frame==null || Mathf.Abs(frame.t-i*.02f)>.0001f || frame.slices==null || frame.slices.Length!=8)
                    throw new InvalidDataException("Invalid high jump clearance frame "+i);
            }
            return profile;
        }
        public Vector3 Front(float t){
            float index=Mathf.Clamp01(t)*50;
            int a=Mathf.FloorToInt(index);
            return Vector3.Lerp(frames[a].Front,frames[Mathf.Min(a+1,50)].Front,index-a);
        }
    }
}
