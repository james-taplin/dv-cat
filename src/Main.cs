using System;
using System.Reflection;
using custom_item_mod;
using DV.InventorySystem;
using DV.Utils;
using DVCat.RabbitHarvest;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;

namespace DVCat
{
    public sealed class Settings : UnityModManager.ModSettings
    {
        public float CatRoamingLimit = 100f;
        public float CatRunSpeed = 10f;
        public int CatFurQuality = 2, CatFurEdgeMode = 0;
        public float CatFurLengthMm = 6f;
        public bool CatCoatDetail = true, CatFurReveal = true;
        // 1.2: the finer surface; off brings back the cat as it was drawn before.
        public bool CatFinerShape = true;
        public bool CatNavOverlay = false, CatFadeLeaps = false;
        public bool CatFreezeDebug;
        public float CatVoiceVolume = 1f;
        public float CatChattiness = 1f;
        public float CatLedgeArea = .03f;
        // 1.1.3: cab temperament, 0 Ragdoll (calmest) to 1 Ginger (liveliest); and the console ban.
        public float CatCabTemperament = 1f;
        public bool CatConsoleBan;
        // 1.2: occasional one-line messages about what a named cat is up to.
        public bool CatThoughts = true;
        public override void Save(UnityModManager.ModEntry entry) { Save(this, entry); }
    }

    public static class Main
    {
        internal static UnityModManager.ModEntry Entry;
        internal static Settings Settings;
        static Harmony harmony;
        static OwnedCatRuntime cats;
        static CatNavOverlay overlay;
        internal static OwnedCatRuntime Cats => cats;
        internal static bool CatDebugFrozen =>
            Settings.CatFreezeDebug && UnityModManager.UI.Instance && UnityModManager.UI.Instance.Opened;

        public static bool Load(UnityModManager.ModEntry entry)
        {
            Entry = entry;
            // A pre-1.0 DV CAT ran under DV HUNTING's id. Two copies would mean two cats.
            var old = UnityModManager.FindMod(LegacyId);
            if (old != null && old != entry && old.Enabled && IsLegacyCat(old.Path))
            {
                entry.Logger.Error("An older DV CAT is still installed at " + old.Path + ". Remove that folder (keep its cat-journal logs if you like) and restart; DV CAT 1.0 won't run alongside it.");
                return false;
            }
            MigrateSettings(entry);
            Settings = UnityModManager.ModSettings.Load<Settings>(entry);
            try
            {
                harmony = new Harmony(entry.Info.Id);
                harmony.PatchAll(Assembly.GetExecutingAssembly());
                var owner = new GameObject("DV CAT session owner");
                UnityEngine.Object.DontDestroyOnLoad(owner);
                owner.AddComponent<MeatParcelShortcut>();
                cats = owner.AddComponent<OwnedCatRuntime>();
                overlay = owner.AddComponent<CatNavOverlay>();
                owner.AddComponent<CatThoughtDisplay>();
                CatJournal.Open(entry.Path);
                entry.OnGUI = DrawSettings;
                entry.OnSaveGUI = e => Settings.Save(e);
                entry.OnUnload = e => {
                    if (cats) cats.CloseSession();
                    CatJournal.Close();
                    UnityEngine.Object.Destroy(owner);
                    harmony.UnpatchAll(entry.Info.Id);
                    return true;
                };
                entry.Logger.Log("DV CAT loaded");
                return true;
            }
            catch (Exception ex)
            {
                entry.Logger.LogException(ex);
                harmony?.UnpatchAll(entry.Info.Id);
                return false;
            }
        }

        internal const string LegacyId = "DVHunting";

        // DV CAT before 1.0 lived in Mods\DVHunting. Its Info.json display name tells it apart from DV HUNTING itself.
        static bool IsLegacyCat(string folder)
        {
            try
            {
                var info = System.IO.Path.Combine(folder, "Info.json");
                return System.IO.File.Exists(info) && System.IO.File.ReadAllText(info).Contains("DV CAT");
            }
            catch { return false; }
        }

        // First run only: carry the old DV CAT settings across, never over existing ones.
        static void MigrateSettings(UnityModManager.ModEntry entry)
        {
            try
            {
                string mine = System.IO.Path.Combine(entry.Path, "Settings.xml");
                if (System.IO.File.Exists(mine)) return;
                string folder = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(entry.Path.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar)), LegacyId);
                string theirs = System.IO.Path.Combine(folder, "Settings.xml");
                if (!System.IO.File.Exists(theirs) || !IsLegacyCat(folder)) return;
                System.IO.File.Copy(theirs, mine);
                entry.Logger.Log("Settings carried over from " + theirs);
            }
            catch (Exception ex) { entry.Logger.Warning("Old DV CAT settings not carried over: " + ex.Message); }
        }

        static void DrawSettings(UnityModManager.ModEntry entry)
        {
            if(cats)cats.DrawName();
            Settings.CatThoughts = GUILayout.Toggle(Settings.CatThoughts,"Show my cat's thoughts now and then (your cat needs a name)");
            GUILayout.Label(cats ? cats.Status : "Cat runtime unavailable");
            GUILayout.Label("Hold Rabbit Meat, aim close at a native street cat and left-click. One owned cat per save.");
            GUILayout.Label("DV CAT radio: call your cat or aim to place it. Blue means supported, red means unavailable.");
            Settings.CatFinerShape = GUILayout.Toggle(Settings.CatFinerShape,"Finer cat shape (smoother body, joints and tail)");
            GUILayout.Label("Owned cat fur");
            Settings.CatFurQuality = GUILayout.Toolbar(Settings.CatFurQuality, new[]{"Off","Low (8)","Medium (12)","High (20)"});
            GUILayout.Label("Fur length "+Settings.CatFurLengthMm.ToString("F1")+" mm");
            Settings.CatFurLengthMm = GUILayout.HorizontalSlider(Settings.CatFurLengthMm,3f,10f);
            GUILayout.Label("Fur edge mode");
            Settings.CatFurEdgeMode = GUILayout.Toolbar(Settings.CatFurEdgeMode,new[]{"Temporal (TAA/DLAA)","FXAA / None","MSAA"});
            Settings.CatCoatDetail = GUILayout.Toggle(Settings.CatCoatDetail,"Fine coat detail");
            Settings.CatFurReveal = GUILayout.Toggle(Settings.CatFurReveal,"Grow fur on adoption");
            GUILayout.Label("Cat voice volume "+Mathf.RoundToInt(Settings.CatVoiceVolume*100)+"%");
            Settings.CatVoiceVolume = GUILayout.HorizontalSlider(Settings.CatVoiceVolume,0f,CatVoice.MaxSetting);
            GUILayout.Label("Above 100% the cat carries further rather than getting louder up close. Ctrl+Shift+F10 plays each cat sound in turn. Click your cat with an empty hand to pet it.");
            GUILayout.Label("Cat chattiness "+(Settings.CatChattiness<.01f?"off (only answers and needs)":Mathf.RoundToInt(Settings.CatChattiness*100)+"%"));
            Settings.CatChattiness = GUILayout.HorizontalSlider(Settings.CatChattiness,0f,2f);
            GUILayout.Label("Cat behaviour in the cab: "+CatCabTemperament.Name(Settings.CatCabTemperament)+"   (Ragdoll · Torty · Tuxedo · Ginger)");
            Settings.CatCabTemperament = GUILayout.HorizontalSlider(Settings.CatCabTemperament,0f,1f);
            GUILayout.Label("Ragdoll moves least and sleeps most; Ginger is the most restless. Only affects the cat while it stays in a cab. Any cat may sleep 5 to 30 minutes.");
            Settings.CatConsoleBan = GUILayout.Toggle(Settings.CatConsoleBan,"Ban cat from the console (in the cab, only small steps up or down; outside surfaces as usual)");
            GUILayout.Label("Smallest ledge the cat will use: "+Mathf.RoundToInt(CatSurfaceMap.LedgeArea*10000)+" cm² (about "+Mathf.RoundToInt(Mathf.Sqrt(CatSurfaceMap.LedgeArea)*100)+" cm square)");
            Settings.CatLedgeArea = GUILayout.HorizontalSlider(Settings.CatLedgeArea,CatSurfaceMap.LedgeAreaMin,CatSurfaceMap.LedgeAreaMax);
            GUILayout.Label("Smaller lets the cat use tiny ledges and steps; larger keeps it to roomier surfaces. Vehicles are re-measured when this changes.");
            GUILayout.Label("Cat navigation testing");
            Settings.CatFreezeDebug = GUILayout.Toggle(Settings.CatFreezeDebug, "Freeze [debug]");
            Settings.CatNavOverlay = GUILayout.Toggle(Settings.CatNavOverlay,"Show navigation overlay (Ctrl+Shift+F9)");
            if(overlay)GUILayout.Label(overlay.Summary);
            Settings.CatFadeLeaps = GUILayout.Toggle(Settings.CatFadeLeaps,"Fade instead of leap (tests routes without jump animations)");
            GUILayout.Label("Decision log: "+(CatJournal.Path??"unavailable"));
            if(cats)cats.DrawActionSelector();
            GUILayout.Label("Rabbit Meat: "+RabbitMeatDelivery.Price+" in shops. Ctrl+Shift+F8 adds one parcel to your inventory (debug).");        }
    }


}
