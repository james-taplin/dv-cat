// Compile into the integration assembly against installed Build 99 references.
using System;
using DV.InventorySystem;
using DV.Utils;
using DV.CabControls;
using UnityEngine;

namespace DVCat.RabbitHarvest
{
    public static class RabbitMeatDelivery
    {
        public const string ItemName = "Rabbit Meat";
        // 1.0: sold in every shop through Custom Item Mod (RabbitMeat/item_info.json carries the same values).
        public const int Price = 200, ShelfStock = 10;
        public const string ResourcePath = "custom_item_mod/" + ItemName + "/prefab";
        // A non-null pending item requires integration to reconcile the inventory before retrying.
        public static GameObject Pending { get; private set; }
        public static string LastFailure { get; private set; }
        static bool Failed(string reason)
        {
            LastFailure = reason;
            Debug.LogWarning("[DVCat] Harvest delivery blocked: " + reason);
            return false;
        }
        public static bool DeliverOne()
        {
            LastFailure = null;
            if (Pending) throw new InvalidOperationException("Previous Rabbit Meat delivery requires reconciliation");
            var inventory=SingletonBehaviour<Inventory>.Instance;
            // CIM patches the one-string Object overload, not Unity's generic Load<T>.
            var prefab=Resources.Load(ResourcePath) as GameObject;
            if (!inventory) return Failed("Player inventory is unavailable");
            if (!prefab) return Failed("Rabbit Meat prefab is not registered");
            GameObject item=null;
            try {
                item=UnityEngine.Object.Instantiate(prefab);
                if(!item.activeSelf) item.SetActive(true);
                var spec=item.GetComponent<InventoryItemSpec>();
                // InventoryDV needs its spawned ItemBase. Never insert an uninitialized prefab.
                if(!spec || !item.GetComponent<ItemBase>() || !inventory.CanAddItem(item)) {
                    string reason = !spec ? "Rabbit Meat has no inventory spec" :
                        !item.GetComponent<ItemBase>() ? "Rabbit Meat has no runtime item" : "Inventory is full or cannot accept Rabbit Meat";
                    UnityEngine.Object.Destroy(item);
                    return Failed(reason);
                }
                spec.BelongsToPlayer=true;
            } catch(Exception ex) {
                if(item) UnityEngine.Object.Destroy(item);
                Debug.LogError("Rabbit Meat could not be prepared: "+ex); return Failed("Item preparation failed");
            }
            // From here, the native method may have modified its slot before throwing.
            try {
                int slot=inventory.AddItemToInventory(item,false);
                if(slot>=0 && inventory.Contains(item,includeDropped:false)) return true;
                if(slot<0 && !inventory.Contains(item,includeDropped:false)) { UnityEngine.Object.Destroy(item); return Failed("Inventory refused the parcel"); }
                Pending=item;
                throw new InvalidOperationException("Inventory returned an inconsistent insertion result");
            } catch(Exception ex) {
                Pending=item;
                throw new InvalidOperationException("Rabbit Meat insertion may be partial; retain Pending and reconcile before retry",ex);
            }
        }
        // Call only after integration has reconciled or safely removed the pending item.
        public static void ClearReconciledPending() { Pending=null; }
    }
}

