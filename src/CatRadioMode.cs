using System.Collections.Generic;
using DV;
using HarmonyLib;
using UnityEngine;

namespace DVCat
{
    [HarmonyPatch(typeof(CommsRadioController), "Awake")]
    internal static class CatRadioRegistration
    {
        static void Postfix(CommsRadioController __instance, List<ICommsRadioMode> ___allModes)
        {
            if (___allModes == null || !__instance.deleteControl || !__instance.deleteControl.display) return;
            var mode = __instance.GetComponent<CatRadioMode>();
            if (!mode) mode = __instance.gameObject.AddComponent<CatRadioMode>();
            mode.Initialize(__instance);
            if (!___allModes.Contains(mode)) ___allModes.Add(mode);
        }
    }

    internal sealed class CatRadioMode : MonoBehaviour, ICommsRadioMode
    {
        enum Page { Home, Call, Place, Abandon, Back, Confirm }
        Page page;
        CommsRadioController radio;
        Transform origin;
        bool valid;
        float nextPreview;
        float refreshStationaryAim;
        Vector3 lastOrigin, lastDirection;

        internal void Initialize(CommsRadioController controller)
        {
            radio = controller;
            origin = controller.deleteControl.signalOrigin;
        }

        public ButtonBehaviourType ButtonBehaviour =>
            page == Page.Home ? ButtonBehaviourType.Regular : ButtonBehaviourType.Override;

        public Color GetLaserBeamColor() =>
            page == Page.Place ? (valid ? Color.blue : Color.red) : Color.cyan;

        public void OverrideSignalOrigin(Transform signalOrigin)
        {
            origin = signalOrigin;
            refreshStationaryAim = nextPreview = 0;
        }

        public void Enable() { SetPage(Page.Home); }
        public void Disable() { page = Page.Home; valid = false; }
        public void SetStartingDisplay() { Show(); }

        static string Refusal => (Main.Cats ? Main.Cats.RadioBody : null)?.PlacementRefusal ?? "No safe surface";

        void Show()
        {
            var display = radio.deleteControl.display;
            switch (page)
            {
                case Page.Home: display.SetDisplay("DV CAT", "Cat commands", "Open"); break;
                case Page.Call: display.SetDisplay("DV CAT", "CALL CAT", "Call"); break;
                case Page.Place: display.SetDisplay("DV CAT", "PLACE CAT", valid ? "Place" : Refusal); break;
                case Page.Abandon: display.SetDisplay("DV CAT", "ABANDON", "Release cat?"); break;
                case Page.Confirm: display.SetDisplay("DV CAT", "Release owned cat?", "Confirm"); break;
                case Page.Back: display.SetDisplay("DV CAT", "BACK", "Exit commands"); break;
            }
        }

        void SetPage(Page selected)
        {
            page = selected;
            valid = false;
            refreshStationaryAim = nextPreview = 0;
            Show();
            radio.laserBeam.SetBeamColor(GetLaserBeamColor());
        }

        public bool ButtonACustomAction()
        {
            SetPage(page == Page.Confirm ? Page.Abandon : page <= Page.Call ? Page.Back : page - 1);
            return true;
        }

        public bool ButtonBCustomAction()
        {
            SetPage(page == Page.Confirm ? Page.Abandon : page >= Page.Back ? Page.Call : page + 1);
            return true;
        }

        public void OnUse()
        {
            if (!OwnedCatRuntime.GameplayAllowed()) return;
            if (page == Page.Home) { SetPage(Page.Call); return; }
            if (page == Page.Back) { SetPage(Page.Home); return; }
            if (page == Page.Abandon || page == Page.Confirm)
            {
                var cats = Main.Cats;
                // 1.2: a named cat stays; the name is cleared in the mod settings.
                if (cats && cats.CatNamed)
                {
                    SetPage(Page.Abandon);
                    radio.deleteControl.display.SetAction("Clear name first");
                }
                else if (!cats || !cats.CanAbandon) radio.deleteControl.display.SetAction("No owned cat");
                else if (page == Page.Abandon) SetPage(Page.Confirm);
                else if (cats.Abandon())
                {
                    SetPage(Page.Home);
                    radio.deleteControl.display.SetAction("Cat released");
                }
                return;
            }
            var body = Main.Cats ? Main.Cats.RadioBody : null;
            if (!body)
            {
                // 1.2: a saved cat that has not appeared yet can be called to the player; it only boards something standing still.
                if (page == Page.Call && Main.Cats && Main.Cats.Summon())
                    radio.deleteControl.display.SetAction(PlayerManager.Car && Mathf.Abs(PlayerManager.Car.GetForwardSpeed()) > .05f ? "Comes when stopped" : "Cat is coming");
                // Otherwise it is still not "no cat"; its reason is in Player.log and the settings status.
                else radio.deleteControl.display.SetAction(Main.Cats && Main.Cats.OwnsCat ? "Cat not here yet" : "No owned cat");
                return;
            }
            if (page == Page.Call)
            {
                body.CallCat();
                radio.deleteControl.display.SetAction("Called");
                return;
            }
            // Revalidate the actual trigger ray even if the displayed preview is fresh.
            valid = origin && body.RadioPlacement(origin.position, origin.forward, true);
            radio.laserBeam.SetBeamColor(GetLaserBeamColor());
            radio.deleteControl.display.SetAction(valid ? "Placed" : Refusal);
            refreshStationaryAim = nextPreview = 0;
        }

        public void OnUpdate()
        {
            float now = Time.unscaledTime;
            if (page != Page.Place || now < nextPreview) return;
            nextPreview = now + .15f;
            if (origin && now < refreshStationaryAim &&
                (origin.position - lastOrigin).sqrMagnitude < .000025f &&
                (origin.forward - lastDirection).sqrMagnitude < .000001f) return;
            if (origin)
            {
                lastOrigin = origin.position;
                lastDirection = origin.forward;
            }
            // Doors and cars can move through a stationary ray.
            refreshStationaryAim = now + .5f;
            var body = Main.Cats ? Main.Cats.RadioBody : null;
            bool allowed = body && origin && OwnedCatRuntime.GameplayAllowed() &&
                body.RadioPlacement(origin.position, origin.forward, false);
            if (allowed == valid) return;
            valid = allowed;
            radio.laserBeam.SetBeamColor(GetLaserBeamColor());
            Show();
        }
    }
}
