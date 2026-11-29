using System;
using DVCat.RabbitHarvest;
using UnityEngine;

namespace DVCat
{
    internal sealed class MeatParcelShortcut : MonoBehaviour
    {
        void Update()
        {
            if (!Input.GetKeyDown(KeyCode.F8)) return;
            bool control = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            bool alt = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            if (!control || !shift || alt || !OwnedCatRuntime.GameplayAllowed()) return;
            try
            {
                if (RabbitMeatDelivery.DeliverOne()) Main.Entry.Logger.Log("Rabbit Meat added to inventory");
            }
            catch (Exception ex) { Main.Entry.Logger.LogException(ex); }
        }
    }
}
