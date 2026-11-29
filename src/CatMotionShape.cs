using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace DVCat
{
    // Turn/step clips have root paths rather than exported clearance slices.
    // Reuse Unity's native skin sampling once at library load, with the same
    // dominant-bone/tail-triangle policy as the approved profile exporter.
    internal static class CatMotionShape
    {
        internal static HighJumpProfile.Frame[] Measure(GameObject model,AnimationClip clip,CatRootPath turnPath=null,int bins=32)
        {
            var cat=UnityEngine.Object.Instantiate(model);var mesh=new Mesh();OwnedCatAnimation sampler=null;
            try{
                cat.SetActive(true);cat.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);
                foreach(var collider in cat.GetComponentsInChildren<Collider>(true))collider.enabled=false;
                foreach(var script in cat.GetComponentsInChildren<MonoBehaviour>(true))script.enabled=false;
                foreach(var renderer in cat.GetComponentsInChildren<Renderer>(true))renderer.forceRenderingOff=true;
                var skin=cat.GetComponentInChildren<SkinnedMeshRenderer>();
                if(!skin.sharedMesh.isReadable)throw new InvalidDataException("Motion geometry must be CPU-readable; author settings were not modified");
                var owners=skin.sharedMesh.boneWeights.Select(w=>skin.bones[w.boneIndex0].name).ToArray();
                var tail=owners.Select(n=>n.StartsWith("Tail.",StringComparison.Ordinal)).ToArray();
                var tris=skin.sharedMesh.triangles;var triangles=new List<int>();
                for(int k=0;k<tris.Length;k+=3)if(!(tail[tris[k]]&&tail[tris[k+1]]&&tail[tris[k+2]])){
                    triangles.Add(tris[k]);triangles.Add(tris[k+1]);triangles.Add(tris[k+2]);
                }
                sampler=new OwnedCatAnimation(cat,cat.GetComponent<Animator>());
                sampler.Sample(clip,0);skin.BakeMesh(mesh);
                Func<Vector3,Vector3> local=p=>cat.transform.InverseTransformPoint(skin.transform.TransformPoint(p));
                var rest=mesh.vertices.Select(local).ToArray();
                var soles=new[]{"ForePaw.L","ForePaw.R","HindPaw.L","HindPaw.R"}.Select(name=>{
                    var ids=Enumerable.Range(0,owners.Length).Where(i=>owners[i]==name).ToArray();
                    float bottom=ids.Min(i=>rest[i].y);return ids.Where(i=>rest[i].y<=bottom+.006f).ToArray();
                }).ToArray();
                var frames=new HighJumpProfile.Frame[51];
                var triangleArray=triangles.ToArray();
                for(int i=0;i<=50;i++){
                    sampler.Sample(clip,clip.length*i/50f);skin.BakeMesh(mesh);var v=mesh.vertices.Select(local).ToArray();
                    var pads=soles.Select(ids=>ids.Aggregate(Vector3.zero,(sum,j)=>sum+v[j])/ids.Length).ToArray();
                    if(turnPath!=null){var path=turnPath.At(i/50f);var q=Quaternion.Euler(0,path.yaw,0);var offset=new Vector3(path.x,0,path.z);
                        for(int j=0;j<v.Length;j++)v[j]=offset+q*v[j];}
                    var body=Enumerable.Range(0,v.Length).Where(j=>!tail[j]).ToArray();float min=body.Min(j=>v[j].z),max=body.Max(j=>v[j].z);
                    var clipped=new Dictionary<int,Vector3[]>();var bounds=new Bounds(v[body[0]],Vector3.zero);
                    for(int j=0;j<triangleArray.Length;j+=3){
                        var p0=v[triangleArray[j]];var p1=v[triangleArray[j+1]];var p2=v[triangleArray[j+2]];
                        if(p0.z<min||p1.z<min||p2.z<min||p0.z>max||p1.z>max||p2.z>max){
                            var polygon=Clip(Clip(new List<Vector3>{p0,p1,p2},min,true),max,false).ToArray();clipped[j]=polygon;
                            foreach(var p in polygon)bounds.Encapsulate(p);
                        }else {bounds.Encapsulate(p0);bounds.Encapsulate(p1);bounds.Encapsulate(p2);}
                    }
                    var frame=frames[i]=new HighJumpProfile.Frame{t=i/50f,foreL=pads[0],foreR=pads[1],hindL=pads[2],hindR=pads[3],slices=new HighJumpProfile.Slice[bins],bodyVertices=v,bodyTriangles=triangleArray,bodyBounds=bounds,clippedTriangles=clipped,bodyOwners=owners};
                    for(int bin=0;bin<bins;bin++){
                        float a=Mathf.Lerp(min,max,bin/(float)bins),b=Mathf.Lerp(min,max,(bin+1)/(float)bins);
                        var slice=new HighJumpProfile.Slice{min=Vector3.one*999,max=Vector3.one*-999};
                        for(int j=0;j<triangles.Count;j+=3){
                            var p0=v[triangles[j]];var p1=v[triangles[j+1]];var p2=v[triangles[j+2]];
                            if(p0.z<a&&p1.z<a&&p2.z<a||p0.z>b&&p1.z>b&&p2.z>b)continue;
                            var poly=Clip(Clip(new List<Vector3>{p0,p1,p2},a,true),b,false);
                            foreach(var p in poly){slice.min=Vector3.Min(slice.min,p);slice.max=Vector3.Max(slice.max,p);}
                        }
                        if(slice.min.y>slice.max.y)throw new InvalidDataException("Empty motion body slice: "+clip.name);
                        frame.slices[bin]=slice;
                    }
                }
                return frames;
            }finally{
                sampler?.Dispose();cat.SetActive(false);
                if(Application.isPlaying){UnityEngine.Object.Destroy(mesh);UnityEngine.Object.Destroy(cat);}
                else {UnityEngine.Object.DestroyImmediate(mesh);UnityEngine.Object.DestroyImmediate(cat);}
            }
        }
        static List<Vector3> Clip(List<Vector3> input,float z,bool greater){
            var output=new List<Vector3>();if(input.Count==0)return output;
            var previous=input[input.Count-1];bool inside=greater?previous.z>=z:previous.z<=z;
            foreach(var point in input){bool next=greater?point.z>=z:point.z<=z;
                if(next!=inside)output.Add(Vector3.Lerp(previous,point,(z-previous.z)/(point.z-previous.z)));
                if(next)output.Add(point);previous=point;inside=next;
            }return output;
        }
    }
}
