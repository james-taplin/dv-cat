using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using DV;
using DV.CabControls;
using DV.Common;
using DV.Interaction;
using DV.InventorySystem;
using DV.UI;
using DV.Utils;
using DV.VFX;
using DVCat.RabbitHarvest;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DVCat
{
    [HarmonyPatch(typeof(CattleZone), "InitializeAgents")]
    internal static class CatZoneSpawnListener
    {
        static void Postfix(CattleZone __instance, bool reInstantiateAgents, bool __result)
        {
            if (__result && reInstantiateAgents && Main.Cats) Main.Cats.ZoneSpawned(__instance);
        }
    }

    public sealed class OwnedCatRuntime : MonoBehaviour
    {
        static readonly FieldInfo Agents = AccessTools.Field(typeof(CattleZone), "agents");
        readonly Dictionary<string, GameObject> templates = new Dictionary<string, GameObject>();
        readonly List<CatFeedTarget> targets = new List<CatFeedTarget>();
        GameObject assetHost;
        OwnedCatLibrary library;
        string libraryError;
        OwnedCatLibrary Library {
            get {
                if (library == null) try { library = OwnedCatLibrary.Load(Main.Entry.Path); }
                catch (Exception e) { libraryError = e.Message; throw; }
                return library;
            }
        }
        internal OwnedCatLibrary LoadedLibrary => library;
        SaveGameManager saves;
        OwnedCatState state;
        JToken preservedRaw;
        bool legacyRecord;
        bool dataBlocked;
        readonly HashSet<CattleZone> earlyZones = new HashSet<CattleZone>();
        bool lateAttach;
        float nextRestore;
        float restoreSince = -1;
        bool followRestore;
        internal bool CanAbandon => saves && !dataBlocked && state?.Cat != null && !state.ConsumptionUncertain;
        OwnedCatBody body, touchFor;
        internal OwnedCatBody RadioBody => body && body.isActiveAndEnabled ? body : null;
        ItemBase held;
        GrabHandlerItem heldHandler;
        bool oldUsable;
        CatFeedTarget hover, queued;
        GameObject queuedParcel;
        int queuedFrame;
        float nextError;
        public string Status { get; private set; } = "Cat: waiting for session";

        int choice;
        string[] actionChoices;
        internal void DrawActionSelector()
        {
            if(actionChoices==null || (body && actionChoices.Length==OwnedCatBody.Choices.Length)){
                var values=new List<string>(OwnedCatBody.Choices);if(body)values.AddRange(body.RetainedChoices);actionChoices=values.ToArray();
            }
            GUILayout.BeginHorizontal();
            if(GUILayout.Button("<"))choice=(choice+actionChoices.Length-1)%actionChoices.Length;
            GUILayout.Label(actionChoices[choice]);
            if(GUILayout.Button(">"))choice=(choice+1)%actionChoices.Length;
            if(GUILayout.Button("Trigger") && body)body.Request(actionChoices[choice]);
            GUILayout.EndHorizontal();
            if(body && body.DebugResult!=null)GUILayout.Label(body.DebugResult);
        }
        void Awake()
        {
            lateAttach = WorldStreamingInit.IsLoaded;
            UnloadWatcher.UnloadRequested += CloseSession;
        }

        internal static bool SimulationAllowed()
        {
            if (!WorldStreamingInit.IsLoaded || UnloadWatcher.isUnloading || FastTravelController.IsFastTravelling ||
                !PlayerManager.PlayerTransform || Main.CatDebugFrozen) return false;
            var app = SingletonBehaviour<AppUtil>.Instance;
            return app && !app.IsTimePaused;
        }

        internal static bool GameplayAllowed()
        {
            if (Cursor.lockState != CursorLockMode.Locked || !SimulationAllowed()) return false;
            var canvas = SingletonBehaviour<ACanvasController<CanvasController.ElementType>>.Instance;
            return canvas &&
                !canvas.IsOn(CanvasController.ElementType.Blockers | CanvasController.ElementType.Hotbar);
        }

        void Update()
        {
            if (!CatVoice.CabGroup && WorldStreamingInit.IsLoaded)
            {
                var sound = FindObjectOfType<AudioManager>();
                if (sound) { CatVoice.CabGroup = sound.cabGroup; CatVoice.OutdoorGroup = sound.switchGroup; }
            }
            try
            {
                if (UnloadWatcher.isUnloading || !WorldStreamingInit.IsLoaded) { ClearHover(); DetachHeld(); return; }
                if (!saves)
                {
                    if (MultiplayerGuard.JoinedRemote)
                    {
                        ClearHover(); DetachHeld();
                        Status = "Cat: stays at home while you are joined to another player's game";
                        return;
                    }
                    SaveGameManager candidate;
                    if (!CatSession.TryGetSaveManager(out candidate)) return;
                    preservedRaw = OwnedCatState.Find(candidate.data.GetJsonObject(), out legacyRecord)?.DeepClone();
                    if (legacyRecord) Report("Cat record from before 1.0 found under " + OwnedCatState.LegacySaveKey + "; it moves to " + OwnedCatState.SaveKey + " on the next save");
                    dataBlocked = !OwnedCatState.TryRead(preservedRaw, out state);
                    saves = candidate;
                    saves.OnInternalDataUpdate += Save;
                    nextRestore = 0f;
                    if (lateAttach) ProbeLoadedZones();
                    else foreach (var zone in earlyZones) ZoneSpawned(zone);
                    earlyZones.Clear();
                    lateAttach = false;
                    if (dataBlocked) Report("Cat data preserved; unsupported or invalid record, adoption blocked");
                    else if (state.ConsumptionUncertain) Report("Cat feeding held: uncertain inventory removal; restore disposable save backup");
                }

                if (dataBlocked || state.ConsumptionUncertain) { ClearHover(); DetachHeld(); return; }
                if (libraryError != null) { Status = "Cat assets unavailable: " + libraryError; return; }
                if (state.Cat == null)
                {
                    TrackHeld();
                    if (queued && Time.frameCount > queuedFrame) CommitQueued();
                    var target = held ? EligibleTarget(held.gameObject) : null;
                    if (hover != target) { ClearHover(); hover = target; if (hover) hover.Highlight(true); }
                }
                // Each new body gets its own empty-hand touch target.
                if (body && touchFor != body) { touchFor = body; OwnedCatTouch.Attach(body); }
                if (body && body.NeedsRestore)
                {
                    followRestore = body.FollowingBeyondRange;
                    body.ReleaseAnimation(); Destroy(body.gameObject); body = null;
                    restoreSince = Time.unscaledTime; nextRestore = 0;
                }
                if (state.Cat != null && !body && Time.unscaledTime >= nextRestore)
                {
                    nextRestore = Time.unscaledTime + 2f;
                    if (restoreSince < 0) restoreSince = Time.unscaledTime;
                    // First retry the recorded owner/pose through normal Restore.
                    // Preserve cab/exterior ownership while it is unavailable.
                    // Only following beyond range may use player-side recovery;
                    // an outdoor save beyond range naturally resumes following.
                    if (Time.unscaledTime - restoreSince >= 45 && SimulationAllowed() &&
                        templates.TryGetValue(state.Cat.Appearance, out var recoveryTemplate) &&
                        OwnedCatBody.TryRebindSaved(Library, recoveryTemplate, state.Cat, out var rebound, followRestore || state.Cat.Mode == "Outdoor"))
                    { body = rebound; body.Diagnostic = message => Main.Entry.Logger.Log(message); Report("Owned cat rebound to checked player-area support"); }
                    else Restore();
                    if (body) { restoreSince = -1; followRestore = false; }
                }
                if (body) Status = "Cat: " + body.Status;
                else if (state.Cat == null) Status = "Cat: hold Rabbit Meat, aim close at a street cat and left-click";
            }
            catch (Exception ex)
            {
                ClearHover(); DetachHeld();
                nextRestore = Time.unscaledTime + 5f;
                Status = "Cat waiting: " + ex.Message;
                if (Time.unscaledTime >= nextError)
                { nextError = Time.unscaledTime + 5f; Main.Entry.Logger.LogException(ex); }
            }
        }

        void TrackHeld()
        {
            var inventory = SingletonBehaviour<Inventory>.Instance;
            GameObject parcel = inventory && !inventory.IsVREnabled() ? inventory.GetEquippedItemAtSlot(0) : null;
            var item = parcel ? parcel.GetComponent<ItemBase>() : null;
            var spec = parcel ? parcel.GetComponent<InventoryItemSpec>() : null;
            if (!spec || spec.ItemPrefabName != RabbitMeatDelivery.ResourcePath) item = null;
            if (held == item) return;
            DetachHeld();
            if (!item) return;
            var handler = parcel.GetComponent<GrabHandlerItem>();
            if (!handler || !handler.GetGrabber() || handler.GetGrabber().CurrentItemHeld != handler) return;
            held = item; heldHandler = handler;
            oldUsable = handler.isUsable;
            handler.isUsable = true;
            held.Used += QueueUse;
        }

        void DetachHeld()
        {
            ClearHover();
            if (held) held.Used -= QueueUse;
            if (heldHandler) heldHandler.isUsable = oldUsable;
            held = null; heldHandler = null;
        }

        CatFeedTarget EligibleTarget(GameObject parcel)
        {
            if (!GameplayAllowed() || !parcel || !held || held.gameObject != parcel || !heldHandler ||
                dataBlocked || state == null || state.ConsumptionUncertain) return null;
            var inventory = SingletonBehaviour<Inventory>.Instance;
            var spec = parcel.GetComponent<InventoryItemSpec>();
            var grabber = heldHandler.GetGrabber();
            if (!inventory || inventory.IsVREnabled() || inventory.GetEquippedItemAtSlot(0) != parcel ||
                !spec || spec.ItemPrefabName != RabbitMeatDelivery.ResourcePath || !grabber ||
                grabber.CurrentItemHeld != heldHandler) return null;
            // Refresh the native hit: no cached hover may authorize consumption.
            grabber.Raycaster.UpdateRaycast();
            var hit = grabber.Raycaster.CurrentlyHit;
            if (!hit.collider) return null;
            var target = hit.collider.GetComponentInParent<CatFeedTarget>();
            if (!target || target.Suppressed || !target.Source || !target.Source.activeInHierarchy ||
                !targets.Contains(target) || !CatRecord.IsAppearance(target.Appearance) ||
                Vector3.Distance(PlayerManager.PlayerTransform.position, hit.point) > 1.8f) return null;
            // Current native hit proves aim; an independent solid ray rejects intervening walls.
            var camera = PlayerManager.PlayerCamera;
            if (!camera) return null;
            var delta = hit.point - camera.transform.position;
            foreach (var obstruction in Physics.RaycastAll(camera.transform.position, delta.normalized, delta.magnitude,
                OwnedCatPhysics.Clearance, QueryTriggerInteraction.Ignore))
                if (!obstruction.collider.transform.IsChildOf(target.Source.transform) &&
                    !obstruction.collider.transform.IsChildOf(parcel.transform) &&
                    !obstruction.collider.transform.IsChildOf(PlayerManager.PlayerTransform)) return null;
            return target;
        }

        void QueueUse()
        {
            // Item use runs inside grabber state transitions. Mutate inventory next frame only.
            if (queued || !held) return;
            var target = EligibleTarget(held.gameObject);
            if (!target) return;
            queued = target; queuedParcel = held.gameObject; queuedFrame = Time.frameCount;
        }

        void CommitQueued()
        {
            var source = queued; var parcel = queuedParcel;
            queued = null; queuedParcel = null;
            if (!source || EligibleTarget(parcel) != source) return;
            GameObject template;
            if (!templates.TryGetValue(source.Appearance, out template) || !template) return;
            var p = source.Source.transform.position; var shift = WorldMover.currentMove;
            var record = new CatRecord {
                Id = Guid.NewGuid().ToString("D"), Appearance = source.Appearance,
                SourceKey = source.ZoneKey, SourceSlot = source.Slot,
                AbsolutePosition = new[] { (double)p.x - shift.x, (double)p.y - shift.y, (double)p.z - shift.z },
                Yaw = source.Source.transform.eulerAngles.y
            };
            OwnedCatBody prepared = null;
            try
            {
                prepared = OwnedCatBody.Prepare(Library, template, record, p, source.Source.transform.rotation, source.Source);
                prepared.Diagnostic = message => Main.Entry.Logger.Log(message);
                // Validate the eating pose as part of preparation, before touching the parcel.
                prepared.PreviewEating();
                if (EligibleTarget(parcel) != source) { Destroy(prepared.gameObject); return; }
                var inventory = SingletonBehaviour<Inventory>.Instance;
                var handler = heldHandler;
                var grabber = handler.GetGrabber();
                string diagnostic;
                var replacement = OwnedCatAdoption.Consume(state, record,
                    () => handler.ForceEndInteraction(),
                    () => {
                        inventory.DropItemFromHandsOrInventory(parcel);
                        if (inventory.Contains(parcel, true)) inventory.PurgeFromInventory(parcel);
                    },
                    () => inventory.GetEquipSlotForItem(parcel) < 0 && !inventory.Contains(parcel, true) &&
                        grabber && grabber.CurrentItemHeld != handler,
                    out diagnostic);
                if (ReferenceEquals(replacement, state))
                {
                    Destroy(prepared.gameObject);
                    ClearHover(); DetachHeld();
                    Report("Cat feeding held: parcel removal uncertain; restore disposable save backup. " + diagnostic);
                    return;
                }
                // All failure-prone preparation is complete. One assignment changes the movement owner.
                var previous = body;
                if (previous) previous.gameObject.SetActive(false);
                state = replacement;
                body = prepared;
                prepared.Commit(true);
                ApplySuppression();
                DetachHeld(); ClearHover();
                parcel.SetActive(false);
                inventory.DestroyItem(parcel);
                if (previous) Destroy(previous.gameObject);
                Report("owned_cat committed " + record.Id + " coat=" + record.Appearance);
            }
            catch (Exception ex)
            {
                if (prepared && prepared != body) Destroy(prepared.gameObject);
                Report("Cat adoption stopped: " + ex.Message);
            }
        }

        internal bool Abandon()
        {
            if (!CanAbandon || !state.TryAbandon()) return false;
            var released = body;

            body = null;
            if (released)
            {
                released.gameObject.SetActive(false);
                try { released.ReleaseAnimation(); }
                catch (Exception ex) { Main.Entry.Logger.LogException(ex); }
                finally { Destroy(released.gameObject); }
            }
            choice = 0;
            actionChoices = null;
            ApplySuppression();
            ProbeLoadedZones();
            Report("owned_cat abandoned; discovery refreshed");
            return true;
        }

        void ProbeLoadedZones()
        {
            foreach (var zone in FindObjectsOfType<CattleZone>()) ZoneSpawned(zone);
        }

        internal void ZoneSpawned(CattleZone zone)
        {
            if (!zone || UnloadWatcher.isUnloading || zone.agentPrefabs == null) return;
            if (!saves) { earlyZones.Add(zone); return; }
            if (dataBlocked || state.ConsumptionUncertain) return;
            try
            {
                var owned = state.Cat;
                bool catZone = false;
                foreach (var entry in zone.agentPrefabs)
                {
                    if (entry == null || !entry.prefab || !CatRecord.IsAppearance(entry.prefab.name)) continue;
                    catZone = true;
                    if (owned != null && entry.prefab.name != owned.Appearance) continue;
                    if (templates.ContainsKey(entry.prefab.name) && templates[entry.prefab.name]) continue;
                    if (!assetHost)
                    {
                        assetHost = new GameObject("DVCat cat session assets");
                        DontDestroyOnLoad(assetHost); assetHost.SetActive(false);
                    }
                    // An inactive clone retains skin/material/avatar/controller references across scene unload.
                    var template = Instantiate(entry.prefab, assetHost.transform);
                    template.name = entry.prefab.name; template.SetActive(false);
                    templates[template.name] = template;
                }
                if (!catZone || Agents == null) return;
                string key = ZoneKey(zone);
                if (owned != null && owned.SourceKey != key) return;
                var agents = Agents.GetValue(zone) as Array;
                if (agents == null) return;
                targets.RemoveAll(t => !t);
                int start = owned?.SourceSlot ?? 0;
                for (int i = start; i < agents.Length; i++)
                {
                    if (owned != null && i != start) break;
                    var agent = agents.GetValue(i);
                    var type = agent.GetType();
                    var source = type.GetField("gameObject").GetValue(agent) as GameObject;
                    var definition = type.GetField("definition").GetValue(agent) as CattleZone.PrefabEntry;
                    if (!source || definition == null || !definition.prefab || !CatRecord.IsAppearance(definition.prefab.name)) continue;
                    var target = source.GetComponentInChildren<CatFeedTarget>(true);
                    if (!target) target = CatFeedTarget.Create(source, definition.prefab.name, key, i);
                    if (!targets.Contains(target)) targets.Add(target);
                    target.SetSuppressed(owned != null);
                }
            }
            catch (Exception ex) { Main.Entry.Logger.LogException(ex); }
        }

        static string ZoneKey(CattleZone zone)
        {
            var relative = "";
            var root = zone.transform;
            // Stop at the streamed scene's boundary, before the origin-shift container.
            while (root.parent && root.parent.gameObject.scene == zone.gameObject.scene)
            {
                relative = "/" + root.name + "[" + root.GetSiblingIndex() + "]" + relative;
                root = root.parent;
            }
            int componentIndex = Array.IndexOf(zone.GetComponents<CattleZone>(), zone);
            return zone.gameObject.scene.name + ":/" + root.name + relative + ":CattleZone[" + componentIndex + "]";
        }

        void ApplySuppression()
        {
            var cat = state?.Cat;
            foreach (var target in targets)
                if (target) target.SetSuppressed(cat != null && target.ZoneKey == cat.SourceKey && target.Slot == cat.SourceSlot);
        }

        void Restore()
        {
            GameObject template;
            if (!templates.TryGetValue(state.Cat.Appearance, out template) || !template)
            { Status = "Cat: ownership retained, restoration pending a normal cat-zone load"; return; }
            if (state.Cat.Mode == "Cab")
            {
                var registry = SingletonBehaviour<TrainCarRegistry>.Instance;
                var home = registry ? registry.GetTrainCarByCarGuid(state.Cat.HomeGuid) : null;
                OwnedCatCab context; string reason;
                if (!OwnedCatCab.TryCreate(home, out context, out reason))
                { Status = "Cat: vehicle ownership retained; waiting for home vehicle and interior"; return; }
                if(state.Cat.ExteriorPlacement){
                    var support=registry?registry.GetTrainCarByCarGuid(state.Cat.SupportGuid):null;
                    if(!support||!context.InWorkingArea(support)){context.Dispose();Status="Cat: exterior ownership retained; waiting for support/coupling";return;}
                    var frame=support.transform;var ep=state.Cat.SupportPosition;OwnedCatBody placed=null;
                    try{placed=OwnedCatBody.Prepare(Library,template,state.Cat,frame.TransformPoint(new Vector3(ep[0],ep[1],ep[2])),frame.rotation*Quaternion.Euler(0,state.Cat.SupportYaw,0),cab:context,exteriorSupport:support);placed.Diagnostic=message=>Main.Entry.Logger.Log(message);placed.Commit(false);body=placed;context=null;Report("owned_cat restored on exterior support "+state.Cat.Id);}
                    catch{if(placed)Destroy(placed.gameObject);throw;}finally{if(context!=null)context.Dispose();}return;
                }
                var p = state.Cat.CabPosition;
                // Preparation uses the same measured standing/support rule as
                // movement and placement. Do not reject a valid saved narrow
                // stance through the old independent cab-radius validator.
                var local = new Vector3(p[0], p[1], p[2]);
                OwnedCatBody restored = null;
                try
                {
                    restored = OwnedCatBody.Prepare(Library, template, state.Cat, context.Frame.TransformPoint(local),
                        context.Frame.rotation * Quaternion.Euler(0f, state.Cat.CabYaw, 0f), cab: context);
                    restored.Diagnostic = message => Main.Entry.Logger.Log(message);
                    restored.Commit(false); body = restored;
                    Report("owned_cat restored in home cab " + state.Cat.Id);
                }
                catch { if (restored) Destroy(restored.gameObject); context.Dispose(); throw; }
                return;
            }
            var a = state.Cat.AbsolutePosition; var shift = WorldMover.currentMove;
            var position = new Vector3((float)(a[0] + shift.x), (float)(a[1] + shift.y), (float)(a[2] + shift.z));
            if (!OwnedCatBody.Loaded(position))
            {
                Status = "Cat: ownership retained, waiting for recorded outdoor support or ranged follow recovery"; return;
            }
            OwnedCatBody prepared = null;
            try
            {
                prepared = OwnedCatBody.Prepare(Library, template, state.Cat, position, Quaternion.Euler(0f, state.Cat.Yaw, 0f));
                prepared.Diagnostic = message => Main.Entry.Logger.Log(message);
                prepared.Commit(false);
                body = prepared;
            }
            catch { if (prepared) Destroy(prepared.gameObject); throw; }
            Report("owned_cat restored once " + state.Cat.Id);
        }

        void Save(SaveGameData data)
        {
            try
            {
                if (body) body.Capture();
                if (!dataBlocked && state != null && state.IsValid())
                {
                    var replacement = JObject.FromObject(state);
                    data.SetJObject(OwnedCatState.SaveKey, replacement);
                    preservedRaw = replacement.DeepClone();
                }
                else if (preservedRaw != null) data.GetJsonObject()[OwnedCatState.SaveKey] = preservedRaw.DeepClone();
                if (legacyRecord && data.GetJsonObject()[OwnedCatState.SaveKey] != null)
                {
                    data.GetJsonObject()[OwnedCatState.LegacySaveKey] = OwnedCatState.MovedMarker();
                    legacyRecord = false;
                    Main.Entry.Logger.Log("Cat record moved to " + OwnedCatState.SaveKey);
                }
            }
            catch (Exception ex) { Main.Entry.Logger.Warning("Cat save left existing data intact: " + ex.Message); }
        }

        void ClearHover() { if (hover) hover.Highlight(false); hover = null; }
        void Report(string message) { Status = "Cat: " + message; Main.Entry.Logger.Log(Status); }
        internal void CloseSession()
        {
            ClearHover(); DetachHeld(); queued = null; queuedParcel = null;
            if (saves) saves.OnInternalDataUpdate -= Save;
            saves = null;
            if (body) { body.gameObject.SetActive(false); body.ReleaseAnimation(); Destroy(body.gameObject); } body = null;
            library?.Dispose(); library = null; libraryError = null;
            actionChoices=null;choice=0;
            foreach (var target in targets) if (target) { target.SetSuppressed(false); Destroy(target.gameObject); }
            targets.Clear();
            earlyZones.Clear();
            lateAttach = false;
            if (assetHost) Destroy(assetHost); assetHost = null; templates.Clear();
            state = null; preservedRaw = null; dataBlocked = false; legacyRecord = false;
            nextError = 0f; restoreSince = -1; followRestore = false; nextRestore = 0;
            Status = "Cat: waiting for session";
        }
        void OnDestroy() { UnloadWatcher.UnloadRequested -= CloseSession; CloseSession(); }
    }
}
