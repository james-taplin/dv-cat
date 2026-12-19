using System;
using System.Reflection;
using custom_item_mod;
using DVCat.RabbitHarvest;
using HarmonyLib;
using UnityEngine;

namespace DVCat
{
    // Custom Item Mod stands a copy of the item on the shelf by the item's own pivot. Only that display copy is
    // moved here; the item you buy, hold and drop is untouched.
    [HarmonyPatch]
    internal static class RabbitMeatShelf
    {
        static MethodBase Target() => AccessTools.Method(typeof(CustomItem), "AddShelfSample");

        static bool Prepare()
        {
            if (Target() != null) return true;
            Debug.LogWarning("[DVCat] Rabbit Meat keeps Custom Item Mod's own shelf position: this version builds its shelves differently");
            return false;
        }

        static MethodBase TargetMethod() => Target();

        static void Postfix(GameObject shelfObject, CustomItemInfo itemInfo)
        {
            if (itemInfo == null || itemInfo.Name != RabbitMeatDelivery.ItemName || !shelfObject) return;
            try
            {
                var shelf = shelfObject.transform;
                if (shelf.childCount == 0 || !ShelfPreviewLayout.Place(shelf, shelf.GetChild(shelf.childCount - 1)))
                    Debug.LogWarning("[DVCat] Rabbit Meat shelf copy not found; left where Custom Item Mod put it");
            }
            catch (Exception ex) { Debug.LogWarning("[DVCat] Rabbit Meat shelf copy not moved: " + ex); }
        }
    }
}
