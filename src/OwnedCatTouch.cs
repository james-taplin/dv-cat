using System.Collections.Generic;
using DV.InventorySystem;
using DV.Interaction;
using DV.Utils;
using UnityEngine;

namespace DVCat
{
    // 0.9.3: the owned cat highlights under an empty hand and can be clicked, like a cab button.
    // The game's own grabber does the hover, highlight and click; this only supplies the target.
    // It lives on the Interactable layer, which the cat's own footing and clearance checks never see.
    public sealed class OwnedCatTouch : MonoBehaviour
    {
        internal const float Reach = 2.2f;
        const int InteractableLayer = 13;
        OwnedCatBody body;
        BoxCollider area;
        SkinnedMeshRenderer skin;
        GrabHandlerButton handler;

        internal static OwnedCatTouch Attach(OwnedCatBody body)
        {
            var skin = body.Visual ? body.Visual.GetComponentInChildren<SkinnedMeshRenderer>(true) : null;
            if (!skin) return null;
            // Follows the skin's root bone, so the box turns and lies down with the cat.
            var go = new GameObject("DV CAT touch") { layer = InteractableLayer };
            go.transform.SetParent(skin.rootBone ? skin.rootBone : skin.transform, false);
            var touch = go.AddComponent<OwnedCatTouch>();
            touch.body = body; touch.skin = skin;
            touch.area = go.AddComponent<BoxCollider>();
            touch.area.isTrigger = true; touch.area.enabled = false;
            var tag = go.AddComponent<HighlightTag>();
            tag.renderers = new List<Renderer> { skin };
            touch.handler = AGrabHandler.AddGrabHandler<GrabHandlerButton>(go, new[] { go });
            touch.handler.interactionAllowed = false;
            touch.handler.Pressed += _ => { if (touch.body) touch.body.Touch(); };
            touch.Fit();
            return touch;
        }

        // The skin's animated local bounds, trimmed a little so the tail tip and whisker fringe don't catch clicks.
        void Fit()
        {
            var bounds = skin.localBounds;
            if (skin.rootBone) { area.center = bounds.center; area.size = bounds.size * .9f; }
            else { var b = skin.bounds; transform.position = b.center; area.center = Vector3.zero; area.size = transform.InverseTransformVector(b.size * .9f); }
        }

        void LateUpdate()
        {
            bool on = Allowed();
            if (on) Fit();
            if (area.enabled != on) area.enabled = on;
            handler.interactionAllowed = on;
        }

        // Only within arm's reach, in normal play, with nothing in hand (an item in hand keeps its own use).
        bool Allowed()
        {
            if (!body || !body.isActiveAndEnabled || !body.Visual || !body.Visual.activeSelf || !OwnedCatRuntime.GameplayAllowed()) return false;
            var player = PlayerManager.PlayerTransform;
            if (!player || (player.position - transform.position).sqrMagnitude > Reach * Reach) return false;
            var inventory = SingletonBehaviour<Inventory>.Instance;
            return inventory && !inventory.IsVREnabled() && !inventory.GetEquippedItemAtSlot(0);
        }
    }
}
