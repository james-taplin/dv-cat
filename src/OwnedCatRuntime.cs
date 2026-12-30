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
        Coroutine libraryLoad;
        IEnumerator<object> librarySteps;
        // Callers check that loading has finished; nothing loads on demand during play.
        OwnedCatLibrary Library => library ?? throw new InvalidOperationException("Cat library is still loading");

        // 1.1.2: the library loads in the background from session start, instead of all at once
        // on the first adoption or restore. File work runs on a worker thread; bundles open
        // asynchronously; the remaining Unity work is sliced across frames.
        void EnsureLibrary()
        {
            if (library != null || libraryError != null || libraryLoad != null) return;
            libraryLoad = StartCoroutine(LoadLibrary(Main.Entry.Path));
        }

        IEnumerator LoadLibrary(string directory)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var reading = System.Threading.Tasks.Task.Run(() => OwnedCatLibrary.Prepared.Read(directory));
            while (!reading.IsCompleted) yield return null;
            if (reading.IsFaulted) { FailLibrary(reading.Exception.GetBaseException()); yield break; }
            OwnedCatLibrary loaded = null;
            librarySteps = OwnedCatLibrary.LoadStaged(directory, reading.Result, true, l => loaded = l).GetEnumerator();
            var slice = new System.Diagnostics.Stopwatch();
            double longest = 0; int frames = 0;
            while (true)
            {
                object step = null; bool more; Exception failure = null;
                slice.Restart();
                // Light steps may share a frame; a heavy step always gets a frame of its own.
                do
                {
                    var single = System.Diagnostics.Stopwatch.StartNew();
                    try { more = librarySteps.MoveNext(); step = more ? librarySteps.Current : null; }
                    catch (Exception ex) { failure = ex; more = false; }
                    longest = Math.Max(longest, single.Elapsed.TotalMilliseconds);
                } while (more && step == null && slice.ElapsedMilliseconds < 4);
                if (failure != null) { librarySteps = null; FailLibrary(failure); yield break; }
                if (!more) break;
                frames++;
                yield return step;
            }
            librarySteps = null; libraryLoad = null; library = loaded;
            Main.Entry.Logger.Log("Cat library ready in " + clock.Elapsed.TotalSeconds.ToString("F1") + " s over " + frames +
                " frames; longest main-thread step " + longest.ToString("F0") + " ms");
        }

        void FailLibrary(Exception ex)
        {
            libraryLoad = null; libraryError = ex.Message;
            Main.Entry.Logger.LogException(ex);
        }

        void StopLibraryLoad()
        {
            if (libraryLoad != null) StopCoroutine(libraryLoad);
            libraryLoad = null;
            // Disposing the steps releases every bundle a part-built library opened.
            try { librarySteps?.Dispose(); }
            catch (Exception ex) { Main.Entry.Logger.LogException(ex); }
            librarySteps = null;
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
        float nextCoatProbe;
        float homeMissingSince = -1;
        string lastWait;
        bool followRestore;
        // 1.2: CALL CAT was used before the saved cat appeared. Never saved; ends when the cat is here.
        bool summoned;
        bool HasUsableCat => saves && !dataBlocked && state?.Cat != null && !state.ConsumptionUncertain;
        internal bool CatNamed => HasUsableCat && state.Cat.Named;
        internal string CatName => CatNamed ? state.Cat.Name : null;
        internal bool CanAbandon => HasUsableCat && !state.Cat.Named;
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

        string nameDraft = "", draftFor;
        // 1.2: the name is part of the cat's record, so it belongs to this save and is kept when the game saves.
        // The controls are always drawn, only disabled, so the layout never changes between GUI events.
        internal void DrawName()
        {
            bool usable = HasUsableCat;
            string owner = usable ? state.Cat.Id : null;
            if (Event.current.type == EventType.Layout && draftFor != owner)
            { draftFor = owner; nameDraft = usable ? state.Cat.Name ?? "" : ""; }
            bool enabled = GUI.enabled;
            GUILayout.Label("My Name Is...");
            GUI.enabled = enabled && usable;
            nameDraft = GUILayout.TextField(nameDraft, CatRecord.MaximumName, GUILayout.Width(300));
            GUILayout.BeginHorizontal();
            GUI.enabled = enabled && usable && CatRecord.CleanName(nameDraft) != null;
            if (GUILayout.Button("Apply", GUILayout.Width(148))) SetName(CatRecord.CleanName(nameDraft));
            GUI.enabled = enabled && usable && (state.Cat.Named || nameDraft.Length > 0);
            if (GUILayout.Button("Clear", GUILayout.Width(148))) SetName(null);
            GUILayout.EndHorizontal();
            GUI.enabled = enabled;
            GUILayout.Label(!usable ? "Load a save with your own cat to name it."
                : state.Cat.Named ? state.Cat.Name + " can't be abandoned while named. Clear the name to allow it. Kept when the game saves."
                : "Your cat has no name. A named cat can't be abandoned.");
        }

        void SetName(string name)
        {
            if (!HasUsableCat) return;
            // A focused text field keeps showing its own text until it loses focus.
            GUI.FocusControl(null);
            nameDraft = name ?? "";
            if (state.Cat.Name == name) return;
            state.Cat.Name = name;
            Main.Entry.Logger.Log(name == null ? "Cat name cleared; it can be abandoned again" : "Cat named " + name + "; it can't be abandoned");
        }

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
                EnsureLibrary();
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
                if (state.Cat != null && !body && !HasCoat(state.Cat.Appearance)) ProbeCoats();
                if (state.Cat != null && !body && library != null && Time.unscaledTime >= nextRestore)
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
                    else if (summoned) AnswerSummons();
                    else Restore();
                    if (body)
                    {
                        if (summoned) { summoned = false; body.CallCat(); }
                        if (lastWait != null) Main.Entry.Logger.Log("Cat restored after waiting " + (Time.unscaledTime - restoreSince).ToString("F0") + " s");
                        restoreSince = -1; followRestore = false; lastWait = null;
                    }
                }
                if (body) Status = "Cat: " + body.Status;
                else if (library == null) Status = "Cat: getting ready (loading cat assets)";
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
            if (library == null || !GameplayAllowed() || !parcel || !held || held.gameObject != parcel || !heldHandler ||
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

            body = null; summoned = false;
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
                bool catZone = CaptureCoats(zone);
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

        // 1.2: every street-cat coat a zone offers is kept, not only the owned cat's, and the
        // copies last for the whole game run, so a later save load does not depend on a
        // street-cat area streaming in again. Returns whether the zone offers cats at all.
        bool CaptureCoats(CattleZone zone)
        {
            bool catZone = false;
            foreach (var entry in zone.agentPrefabs)
            {
                if (entry == null || !entry.prefab || !CatRecord.IsAppearance(entry.prefab.name)) continue;
                catZone = true;
                if (HasCoat(entry.prefab.name)) continue;
                if (!assetHost)
                {
                    assetHost = new GameObject("DVCat cat coats");
                    DontDestroyOnLoad(assetHost); assetHost.SetActive(false);
                }
                // An inactive clone retains skin/material/avatar/controller references across scene unload.
                if (templates.TryGetValue(entry.prefab.name, out var stale) && stale) Destroy(stale);
                var template = Instantiate(entry.prefab, assetHost.transform);
                template.name = entry.prefab.name; template.SetActive(false);
                templates[template.name] = template;
                Main.Entry.Logger.Log("Cat coat captured: " + template.name);
            }
            return catZone;
        }

        bool HasCoat(string appearance)
        {
            if (!templates.TryGetValue(appearance, out var template) || !template) return false;
            var skin = template.GetComponentInChildren<SkinnedMeshRenderer>(true);
            return skin && skin.sharedMaterial;
        }

        // 1.2: while the owned cat waits for its coat, look through every loaded cat zone,
        // including zones whose street cats have not spawned because the player is not close.
        void ProbeCoats()
        {
            if (Time.unscaledTime < nextCoatProbe) return;
            nextCoatProbe = Time.unscaledTime + 5f;
            foreach (var zone in Resources.FindObjectsOfTypeAll<CattleZone>())
                if (zone && zone.agentPrefabs != null) CaptureCoats(zone);
        }

        // 1.2: the reason the owned cat is not in the world yet goes to Player.log and the
        // journal once per change, not only to the settings status line.
        void Waiting(string message)
        {
            Status = message;
            if (message == lastWait) return;
            lastWait = message;
            Main.Entry.Logger.Log(message);
            CatJournal.Write("RESTORE " + message);
        }

        internal bool OwnsCat => saves && state?.Cat != null;

        // 1.2: CALL CAT for a saved cat that is not in the world yet, such as one in a loco across the map.
        internal bool Summon()
        {
            if (!HasUsableCat || body) return false;
            if (!summoned) CatJournal.Write("SUMMON requested; saved mode=" + state.Cat.Mode);
            summoned = true; nextRestore = 0;
            return true;
        }

        // Its own place comes first, so a cat close by walks over as for any other call.
        // Otherwise it comes to the player, as soon as there is a safe spot on something standing still.
        void AnswerSummons()
        {
            try { Restore(); }
            catch (InvalidOperationException) { } // Its saved spot is blocked; the player's side is tried below.
            if (body || !SimulationAllowed() || !HasCoat(state.Cat.Appearance)) return;
            if (!OwnedCatBody.TryRebindSaved(Library, templates[state.Cat.Appearance], state.Cat, out var beside, besidePlayer: true)) return;
            body = beside; body.Diagnostic = message => Main.Entry.Logger.Log(message);
            homeMissingSince = -1;
            Report("owned_cat called from its saved place; now beside the player " + state.Cat.Id);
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
            TrainCar home = null;
            var registry = SingletonBehaviour<TrainCarRegistry>.Instance;
            if (state.Cat.Mode == "Cab") home = registry ? registry.GetTrainCarByCarGuid(state.Cat.HomeGuid) : null;
            string where = state.Cat.Mode != "Cab" ? "" : home ? "; home loco " + home.ID : "; home loco not found yet";
            if (!HasCoat(state.Cat.Appearance) || !templates.TryGetValue(state.Cat.Appearance, out template))
            { Waiting("Cat: safe in your save; waiting for a street-cat area to load nearby for its coat" + where); return; }
            if (state.Cat.Mode == "Cab" && !home && SimulationAllowed())
            {
                // 1.2: the world has loaded and the home loco is not registered: it has been deleted.
                // After 5 s, the cat comes back beside the player instead of waiting for ever.
                if (homeMissingSince < 0) homeMissingSince = Time.unscaledTime;
                if (Time.unscaledTime - homeMissingSince >= 5f &&
                    OwnedCatBody.TryRebindSaved(Library, template, state.Cat, out var beside, besidePlayer: true))
                {
                    body = beside; body.Diagnostic = message => Main.Entry.Logger.Log(message);
                    Report("owned_cat home loco is gone; returned beside the player " + state.Cat.Id);
                    body.Capture();
                    homeMissingSince = -1;
                    return;
                }
                Waiting("Cat: its home loco is gone; it will return beside you on the ground or in your current cab");
                return;
            }
            homeMissingSince = -1;
            if (state.Cat.Mode == "Cab")
            {
                OwnedCatCab context; string reason;
                if (!OwnedCatCab.TryCreate(home, out context, out reason))
                {
                    Waiting(home ? "Cat: safe in your save; waiting for you to be in or beside its home loco " + home.ID + ", or to use CALL CAT"
                        : "Cat: safe in your save; its home loco is not in the world yet");
                    return;
                }
                if(state.Cat.ExteriorPlacement){
                    var support=registry?registry.GetTrainCarByCarGuid(state.Cat.SupportGuid):null;
                    if(!support||!context.InWorkingArea(support)){context.Dispose();Waiting("Cat: safe in your save; waiting for the car it was sitting on beside "+home.ID);return;}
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
                Waiting("Cat: safe in your save; waiting for the ground where it was left to load (or follow recovery near you)"); return;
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
            StopLibraryLoad();
            library?.Dispose(); library = null; libraryError = null;
            actionChoices=null;choice=0;
            foreach (var target in targets) if (target) { target.SetSuppressed(false); Destroy(target.gameObject); }
            targets.Clear();
            earlyZones.Clear();
            lateAttach = false;
            // 1.2: captured coats stay for the whole game run (see CaptureCoats).
            state = null; preservedRaw = null; dataBlocked = false; legacyRecord = false;
            nextError = 0f; restoreSince = -1; followRestore = false; summoned = false; nextRestore = 0; nextCoatProbe = 0; lastWait = null; homeMissingSince = -1;
            Status = "Cat: waiting for session";
        }
        void OnDestroy()
        {
            UnloadWatcher.UnloadRequested -= CloseSession; CloseSession();
            if (assetHost) Destroy(assetHost); assetHost = null; templates.Clear();
        }
    }
}
