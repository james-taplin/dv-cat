using System;
using System.Linq;
using UnityEngine;
using DV.Openables;

namespace DVCat
{
    public sealed partial class OwnedCatBody
    {
        internal enum Intention { Roam, Follow, ExploreTrain, CabCall, CabSpeed, StayCab }
        readonly CatIntent intent = new CatIntent();
        internal CatIntent IntentState => intent;
        internal Intention Intent => intent.Current;
        internal float DoorWaitSeconds => intent.doorWait;
        internal bool FollowingBeyondRange => Intent == Intention.Follow && Separation > ReturnRadius;
        bool SeekingCab => Intent == Intention.CabCall || Intent == Intention.CabSpeed;
        float Separation => PlayerManager.PlayerTransform ? Vector3.ProjectOnPlane(PlayerManager.PlayerTransform.position - transform.position, Vector3.up).magnitude : 0;

        void UpdateIntention(float dt)
        {
            var old = Intent;
            bool targetChanged = intent.called && intent.callCab != PlayerManager.Car;
            if (intent.Update(dt, support.car, support.inside, Separation, PlayerManager.Car, 2.5f + ArrivalTolerance))
            {
                Journal("CALL arrived");
                if (UnityEngine.Random.value < GreetChance) QueueSay(CatSound.Hello, UnityEngine.Random.Range(.3f, .9f), 3f, "arrived");
            }
            if (targetChanged) Journal("CALL target changed; player car=" + (PlayerManager.Car ? PlayerManager.Car.name : "none"));
            if (Intent == old && !targetChanged) return;
            Journal("INTENT " + old + " -> " + Intent + " called=" + intent.called + " outsideCall=" + intent.outsideCall + " settled=" + (intent.settledCab ? intent.settledCab.name : "none") + " separation=" + Separation.ToString("F1"));
            intent.doorWait = 0; GoalAfterGait = null;
            // Finish an already checked action; reconsider its onward route.
            CancelPlan(); wait = 0;
            SetStatus("Intention: " + Intent);
        }
        // Puts the cat in the cab the player is in, beside them, so a call never lands it at the far end.
        // Any other case uses the cab the game marks for the car.
        bool TryCabFallback(TrainCar car)
        {
            var room = world.Room(car);
            if (room == null || !room.InteriorReady || !car.cabTeleportDestination) return false;
            var player = PlayerManager.PlayerTransform;
            if (player && PlayerManager.Car == car)
            {
                var feet = player.position;
                var ring = new[] { Vector3.back * .6f, Vector3.right * .6f, Vector3.left * .6f, Vector3.forward * .6f, Vector3.back * 1f, Vector3.right * 1f, Vector3.left * 1f, Vector3.forward * 1f };
                if (TryCabSpot(car, room, feet, ring, feet.y, "beside the player")) return true;
                Journal("FALLBACK no cab floor beside the player; using the cab anchor");
            }
            var anchor = car.cabTeleportDestination.transform.position;
            return TryCabSpot(car, room, anchor, new[] { Vector3.zero, Vector3.right * .3f, Vector3.left * .3f, Vector3.forward * .3f, Vector3.back * .3f }, null, "at the cab anchor");
        }

        bool TryCabSpot(TrainCar car, OwnedCatCab room, Vector3 origin, Vector3[] offsets, float? nearY, string where)
        {
            foreach (var offset in offsets)
            {
                if (!room.Floor(room.Frame.InverseTransformPoint(origin + car.transform.TransformDirection(offset)), out var floor)) continue;
                Vector3 world3 = room.Frame.TransformPoint(floor);
                // A floor far below the player is another room, not this spot.
                if (nearY.HasValue && Mathf.Abs(world3.y - nearY.Value) > 1.2f) continue;
                var place = world.Anchor(world3, car);
                if (!place.inside || !world.Support(place, Heading)) continue;
                CancelPlan(); CancelActivity(); Plant(place, Heading); Capture(); intent.EnterCab(car);
                SetStatus("Moved into the cab"); Journal("FALLBACK cab spot " + where); return true;
            }
            return false;
        }
    }
}
