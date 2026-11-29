using System.Collections.Generic;
using DV.Highlighting;
using DV.Interaction;
using DV.Utils;
using UnityEngine;

namespace DVCat
{
    // Attached only to an agent verified against CattleZone's live allocation array.
    public sealed class CatFeedTarget : MonoBehaviour
    {
        internal GameObject Source;
        internal string Appearance, ZoneKey;
        internal int Slot;
        internal Renderer[] Renderers;
        internal bool Suppressed;
        BoxCollider area;
        GrabHandlerButton handler;
        bool highlighted;
        bool[] originalRendering;
        Collider[] sourceColliders;
        bool[] originalColliders;

        internal static CatFeedTarget Create(GameObject source, string appearance, string key, int slot)
        {
            var go = new GameObject("DVCat feed street cat");
            go.transform.SetParent(source.transform, false);
            var target = go.AddComponent<CatFeedTarget>();
            target.Source = source; target.Appearance = appearance; target.ZoneKey = key; target.Slot = slot;
            target.Renderers = source.GetComponentsInChildren<Renderer>(true);
            target.sourceColliders = source.GetComponentsInChildren<Collider>(true);
            target.originalColliders = new bool[target.sourceColliders.Length];
            for (int i = 0; i < target.sourceColliders.Length; i++)
                target.originalColliders[i] = target.sourceColliders[i].enabled;
            target.originalRendering = new bool[target.Renderers.Length];
            for (int i = 0; i < target.Renderers.Length; i++)
                target.originalRendering[i] = target.Renderers[i].forceRenderingOff;
            target.area = go.AddComponent<BoxCollider>();
            target.area.isTrigger = true;
            var tag = go.AddComponent<HighlightTag>();
            tag.renderers = new List<Renderer>(target.Renderers);
            target.handler = AGrabHandler.AddGrabHandler<GrabHandlerButton>(go, new[] { go });
            // The button supplies raycast geometry only. Use is owned by the held meat.
            target.handler.interactionAllowed = false;
            target.UpdateBounds();
            return target;
        }

        internal void SetSuppressed(bool value)
        {
            if (!value && !Suppressed) return;
            Suppressed = value;
            if (value) Highlight(false);
            if (area) area.enabled = !value;
            for (int i = 0; i < Renderers.Length; i++)
                if (Renderers[i]) Renderers[i].forceRenderingOff = value || originalRendering[i];
            for (int i = 0; i < sourceColliders.Length; i++)
                if (sourceColliders[i]) sourceColliders[i].enabled = !value && originalColliders[i];
        }

        void UpdateBounds()
        {
            if (Renderers.Length == 0 || !Renderers[0]) return;
            var bounds = Renderers[0].bounds;
            foreach (var r in Renderers) if (r) bounds.Encapsulate(r.bounds);
            transform.SetPositionAndRotation(bounds.center, Quaternion.identity);
            area.center = Vector3.zero;
            var s = transform.lossyScale;
            area.size = new Vector3(bounds.size.x / Mathf.Max(.001f, Mathf.Abs(s.x)),
                bounds.size.y / Mathf.Max(.001f, Mathf.Abs(s.y)),
                bounds.size.z / Mathf.Max(.001f, Mathf.Abs(s.z))) + Vector3.one * .04f;
        }

        void LateUpdate()
        {
            if (Suppressed) SetSuppressed(true); // Native distance changes may reactivate the source.
            else UpdateBounds();
        }

        internal void Highlight(bool on)
        {
            if (highlighted == on) return;
            var highlighter = SingletonBehaviour<AGeneralHighlighter>.Instance;
            if (!highlighter) return;
            foreach (var r in Renderers)
                if (r) highlighter.ToggleHighlight(on, r, AGeneralHighlighter.HighlightType.Control, true, forced: true);
            highlighted = on;
        }

        void OnDisable() { Highlight(false); }
        void OnDestroy()
        {
            if (!UnloadWatcher.isUnloading) { Highlight(false); SetSuppressed(false); }
        }
    }
}
