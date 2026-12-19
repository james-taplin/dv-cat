using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DVCat
{
    // Plain optional save data: never a required item/vehicle or a Unity object.
    public sealed class OwnedCatState
    {
        public const string SaveKey = "DVCat.OwnedCat";
        // Before 1.0 DV CAT used DV HUNTING's id and key; read once, then replaced by a marker.
        public const string LegacySaveKey = "DVHunting.OwnedCat";
        public int Version = 1;
        public CatRecord Cat;
        public bool ConsumptionUncertain;
        public string PendingCatId;
        [JsonExtensionData] public IDictionary<string, JToken> Extra;

        public bool IsValid()
        {
            Guid id;
            return Version == 1 && (Cat == null || Cat.IsValid()) &&
                (!ConsumptionUncertain || Guid.TryParse(PendingCatId, out id));
        }

        public static bool TryRead(JToken raw, out OwnedCatState state)
        {
            state = null;
            if (raw == null) { state = new OwnedCatState(); return true; }
            try
            {
                var obj = raw as JObject;
                if (obj == null || obj["Version"]?.Type != JTokenType.Integer || obj["Version"].Value<int>() != 1)
                    return false;
                var value = raw.ToObject<OwnedCatState>();
                if (value == null || !value.IsValid()) return false;
                state = value;
                return true;
            }
            catch { return false; }
        }

        // The record to load: the 1.0 key, or else a pre-1.0 record under DV HUNTING's old key.
        // A "moved" marker under the old key means it was already carried over.
        public static JToken Find(JObject root, out bool fromLegacy)
        {
            fromLegacy = false;
            if (root == null) return null;
            var current = root[SaveKey];
            if (current != null && current.Type != JTokenType.Null) return current;
            var old = root[LegacySaveKey] as JObject;
            if (old == null || old["MovedTo"] != null) return null;
            fromLegacy = true;
            return old;
        }

        // Left under the old key once the cat is saved under the new one. DV HUNTING's owned-cat alpha
        // reads that key too; it sees an unsupported version and blocks adoption instead of spawning a stale cat.
        public static JObject MovedMarker() => new JObject { ["Version"] = 2, ["MovedTo"] = SaveKey, ["Note"] = "DV CAT 1.0 moved this cat to " + SaveKey };

        public bool TryAbandon()
        {
            // 1.2: a named cat is never released; its name has to be cleared first.
            if (Cat == null || ConsumptionUncertain || Cat.Named) return false;
            Cat = null;
            return true;
        }

        // Construct before consumption; failure never changes the current owner.
        public OwnedCatState WithCat(CatRecord cat)
        {
            if (cat == null || !cat.IsValid()) throw new ArgumentException("Invalid cat record");
            var copy = JObject.FromObject(this).ToObject<OwnedCatState>();
            copy.Cat = cat;
            copy.ConsumptionUncertain = false;
            copy.PendingCatId = null;
            return copy;
        }
    }

    public sealed class CatRecord
    {
        public string Id;
        // 1.2: optional, chosen in the mod settings. Null means unnamed; a named cat can't be abandoned.
        public string Name;
        public string Appearance;
        // SourceKey/Slot identifies an allocation in a native zone, not an individual cat.
        public string SourceKey;
        public int SourceSlot;
        public double[] AbsolutePosition;
        public float Yaw;
        public string Mode = "Outdoor";
        public string HomeGuid;
        public float[] CabPosition;
        public float CabYaw;
        public bool ExteriorPlacement;
        public string SupportGuid;
        public float[] SupportPosition;
        public float SupportYaw;
        public const int MaximumName = 32;
        [JsonIgnore] public bool Named => !string.IsNullOrWhiteSpace(Name);

        // Null when nothing readable was typed.
        public static string CleanName(string typed)
        {
            if (typed == null) return null;
            var text = new System.Text.StringBuilder();
            foreach (char c in typed) if (!char.IsControl(c)) text.Append(c);
            var name = text.ToString().Trim();
            if (name.Length > MaximumName) name = name.Substring(0, MaximumName).TrimEnd();
            return name.Length == 0 ? null : name;
        }
        [JsonExtensionData] public IDictionary<string, JToken> Extra;

        public bool IsValid()
        {
            Guid id;
            if (!Guid.TryParse(Id, out id) || !IsAppearance(Appearance) ||
                string.IsNullOrEmpty(SourceKey) || SourceSlot < 0 ||
                AbsolutePosition == null || AbsolutePosition.Length != 3 ||
                float.IsNaN(Yaw) || float.IsInfinity(Yaw) || (Mode != "Outdoor" && Mode != "Cab")) return false;
            foreach (var n in AbsolutePosition)
                if (double.IsNaN(n) || double.IsInfinity(n) || Math.Abs(n) > 10000000) return false;
            if(ExteriorPlacement){
                if(Mode!="Cab"||!Guid.TryParse(SupportGuid,out id)||SupportPosition==null||SupportPosition.Length!=3||float.IsNaN(SupportYaw)||float.IsInfinity(SupportYaw))return false;
                foreach(float n in SupportPosition)if(float.IsNaN(n)||float.IsInfinity(n)||Math.Abs(n)>100f)return false;
            }
            if (Mode == "Cab")
            {
                Guid home;
                if (!Guid.TryParse(HomeGuid, out home) || CabPosition == null || CabPosition.Length != 3 ||
                    float.IsNaN(CabYaw) || float.IsInfinity(CabYaw)) return false;
                foreach (float n in CabPosition) if (float.IsNaN(n) || float.IsInfinity(n) || Math.Abs(n) > 100f) return false;
            }
            return true;
        }

        public static bool IsAppearance(string name)
        {
            return name == "CatSimpleWhiteSpotted_rigged" || name == "CatSimpleYellow_rigged" ||
                name == "CatSimpleBlack_rigged" || name == "CatSimpleGray_rigged";
        }
    }
}
