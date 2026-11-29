using System;
using System.Linq;
using System.Collections.Generic;
using DV.ThingTypes;
using UnityEngine;

namespace DVCat
{
    // Geometry/context only. OwnedCatBody remains the sole movement/animation owner.
    public sealed class OwnedCatCab : IDisposable
    {
        public TrainCar Home { get; private set; }
        public Transform Frame => Home ? (Home.interior?Home.interior:Home.transform) : null;
        public bool ExteriorOnly { get; private set; }
        public string Guid { get; private set; }
        public bool InteriorReady { get; private set; }
        public Action<string> HoldRequested;
        public Action FrameDestroying;
        Bounds region;
        float floorY;
        public const float Radius = .28f, Height = .65f;
        static int Mask => OwnedCatPhysics.Clearance;

        public static bool TryCreate(TrainCar home, out OwnedCatCab cab, out string reason)
        {
            cab = null; reason = "Waiting for native cab metadata and loaded interior";
            if(home&&home.carLivery&&home.logicCar!=null&&!home.transform.Find("[internal area]")&&(!home.carLivery.prefab||!home.carLivery.prefab.transform.Find("[internal area]"))){
                var frame=home.interior?home.interior:home.transform;
                if(!frame.GetComponentsInChildren<Collider>().Concat(home.GetComponentsInChildren<Collider>()).Any(c=>c.enabled&&!c.isTrigger&&((1<<c.gameObject.layer)&OwnedCatPhysics.Support)!=0&&TrainCar.Resolve(c.gameObject)==home)){reason="No owned exterior support";return false;}
                cab=ExteriorContext(home);
                reason=null;return true;
            }
            if (!home || !home.interior || !home.loadedInterior || home.logicCar == null ||
                !home.carLivery || !home.cabTeleportDestination) return false;
            var area = home.transform.Find("[internal area]")?.GetComponent<BoxCollider>();
            if (!area) { reason = "Native cab volume unavailable"; return false; }
            // Capture native authored bounds in car-local coordinates, independent of per-frame sync.
            Bounds bounds = new Bounds(); bool first = true;
            for (int x = -1; x <= 1; x += 2)
                for (int y = -1; y <= 1; y += 2)
                    for (int z = -1; z <= 1; z += 2)
                    {
                        var corner = area.center + Vector3.Scale(area.size * .5f, new Vector3(x, y, z));
                        var p = home.transform.InverseTransformPoint(area.transform.TransformPoint(corner));
                        if (first) { bounds = new Bounds(p, Vector3.zero); first = false; } else bounds.Encapsulate(p);
                    }
            cab = new OwnedCatCab {
                Home = home, Guid = home.CarGUID, region = bounds,
                floorY = home.interior.InverseTransformPoint(home.cabTeleportDestination.transform.position).y,
                InteriorReady = true
            };
            home.InteriorAboutToBeUnloaded += cab.BeforeUnload;
            home.InteriorLoaded += cab.Loaded;
            home.InteriorAboutToBeDestroyed += cab.BeforeDestroy;
            reason = null; return true;
        }

        internal static OwnedCatCab ExteriorContext(TrainCar home){
            var cab=new OwnedCatCab{Home=home,Guid=home.CarGUID,InteriorReady=true,ExteriorOnly=true};
            home.InteriorAboutToBeUnloaded+=cab.BeforeUnload;home.InteriorLoaded+=cab.Loaded;home.InteriorAboutToBeDestroyed+=cab.BeforeDestroy;return cab;
        }
        void BeforeUnload(GameObject _) { if(ExteriorOnly)return;InteriorReady = false; HoldRequested?.Invoke("Cab interior unloading"); }
        void Loaded(GameObject value) { if(!ExteriorOnly)InteriorReady = value; }
        void BeforeDestroy(TrainCar _) { InteriorReady = false; FrameDestroying?.Invoke(); }
        public void Dispose()
        {
            if (Home)
            {
                Home.InteriorAboutToBeUnloaded -= BeforeUnload;
                Home.InteriorLoaded -= Loaded;
                Home.InteriorAboutToBeDestroyed -= BeforeDestroy;
            }
            HoldRequested = null; FrameDestroying = null;
        }

        public bool InWorkingArea(TrainCar current)
        {
            if (!Home || !current) return false;
            if (current == Home) return true;
            if (!current.carLivery || !CarTypes.IsTender(current.carLivery)) return false;
            foreach (var coupling in Home.couplers)
                if (coupling && coupling.coupledTo && coupling.coupledTo.coupledTo == coupling && coupling.coupledTo.train == current)
                    return true;
            return false;
        }

        bool Within(Vector3 local, float radius)
        {
            return !ExteriorOnly && local.x >= region.min.x + radius && local.x <= region.max.x - radius &&
                local.z >= region.min.z + radius && local.z <= region.max.z - radius &&
                Mathf.Abs(local.y - floorY) <= .16f;
        }
        internal static bool FallSafety(Collider collider)
        {
            for (var t = collider.transform; t; t = t.parent)
                if (t.name == "[fall safety]" || t.name == "FallSafety") return true;
            return false;
        }
        internal bool Floor(Vector3 local, out Vector3 foot)
        {
            foot = local;
            if (!Frame || !InteriorReady || !Within(local, 0f)) return false;
            var world = Frame.TransformPoint(new Vector3(local.x, floorY + .4f, local.z));
            var hits = Physics.RaycastAll(world, -Frame.up, .8f, OwnedCatPhysics.TrainSupport, QueryTriggerInteraction.Ignore);
            foreach (var hit in hits.OrderBy(h => h.distance))
            {
                if (TrainCar.Resolve(hit.collider.gameObject) != Home || FallSafety(hit.collider) ||
                    Vector3.Dot(hit.normal, Frame.up) < .95f) continue;
                var p = Frame.InverseTransformPoint(hit.point);
                if (Mathf.Abs(p.y - floorY) > .12f) continue;
                foot = new Vector3(local.x,p.y,local.z); return true;
            }
            return false;
        }

    }
}

