using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using DV.InventorySystem;
using DV.UI;
using DV.UIFramework;
using DV.Utils;
using DVCat.RabbitHarvest;
using HarmonyLib;
using UnityEngine;

namespace DVCat
{
    // 1.2: shows a named cat's thoughts in the game's own message box, the one its tutorial uses.
    internal sealed class CatThoughtDisplay : MonoBehaviour
    {
        const float Interval = 1f, Duration = 6f;
        // Private to the game; read only so a thought never joins a message that is already up.
        static readonly FieldInfo Showing = AccessTools.Field(typeof(NotificationManager), "notifications");

        // Add further sources here, such as game telemetry.
        internal static readonly List<ICatThoughtSource> Sources = new List<ICatThoughtSource> { new CatBehaviourThoughts(), new RabbitMeatThoughts() };

        readonly CatThoughtPacer pacer = new CatThoughtPacer(() => UnityEngine.Random.value);
        readonly List<CatThought> thoughts = new List<CatThought>();
        OwnedCatBody cat;
        float next;

        void Update()
        {
            if (Time.unscaledTime < next) return;
            next = Time.unscaledTime + Interval;
            var cats = Main.Cats;
            var body = cats ? cats.RadioBody : null;
            string name = body ? cats.CatName : null;
            // No name, no thoughts. Paused or switched off, the clock stands still too.
            if (!Main.Settings.CatThoughts || name == null || !OwnedCatRuntime.SimulationAllowed()) return;
            if (cat != body) { cat = body; pacer.Reset(); }
            try
            {
                thoughts.Clear();
                var moment = body.Moment();
                foreach (var source in Sources) source.Collect(moment, thoughts);
                var manager = Manager();
                string line = pacer.Tick(Interval, thoughts, manager && OwnedCatRuntime.GameplayAllowed() && !Busy(manager), Plain(name));
                if (line == null) return;
                manager.ShowNotification(line, null, Duration, clearExisting: false, localize: false,
                    sizeOverrides: new NotificationManager.SizeOverrides { textScale = .85f, verticalMarginScale = .5f },
                    ordering: NotificationManager.Ordering.Last);
                CatJournal.Write("THOUGHT " + line);
            }
            catch (Exception ex)
            {
                // Decoration only: one report, then silence until the next start.
                Main.Entry.Logger.LogException(ex);
                enabled = false;
            }
        }

        static NotificationManager Manager()
        {
            var canvas = SingletonBehaviour<ACanvasController<CanvasController.ElementType>>.Instance;
            return canvas && canvas.uiReferences ? canvas.NotificationManager : null;
        }

        static bool Busy(NotificationManager manager) => Showing?.GetValue(manager) is ICollection list && list.Count > 0;

        // The message box reads <tags>; a name is only ever text.
        static string Plain(string name) => name.Replace('<', '(').Replace('>', ')');
    }

    // Hungry only when there's a reason: the player is holding Rabbit Meat close by.
    internal sealed class RabbitMeatThoughts : ICatThoughtSource
    {
        static readonly CatThought Hungry = new CatThought("hungry", true, "{0} is feeling hungry.", "{0} can smell that rabbit.");

        public void Collect(CatMoment cat, List<CatThought> thoughts)
        {
            if (cat.Separation > 6f || cat.Pose >= CatPose.SideLie) return;
            var inventory = SingletonBehaviour<Inventory>.Instance;
            var item = inventory && !inventory.IsVREnabled() ? inventory.GetEquippedItemAtSlot(0) : null;
            var spec = item ? item.GetComponent<InventoryItemSpec>() : null;
            if (spec && spec.ItemPrefabName == RabbitMeatDelivery.ResourcePath) thoughts.Add(Hungry);
        }
    }
}
