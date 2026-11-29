using UnityEngine;
using DV;
using System.Collections.Generic;
using System.Linq;

namespace DVCat
{
    internal static class OwnedCatPhysics
    {
        internal const float ClipTolerance = .025f;
        internal const float PlaceholderVerticalReach = 2.05f;
        internal const int TrainSupport = 1 << (int)Layers.DVLayer.Train_Walkable;
        internal const int GroundSupport = TrainSupport | (1 << (int)Layers.DVLayer.Default) | (1 << (int)Layers.DVLayer.Terrain);
        internal const int Support = GroundSupport | (1 << (int)Layers.DVLayer.Train_Interior);
        internal static readonly int Clearance = Support;
        internal static Vector3 Inset(Vector3 half) => Vector3.Max(Vector3.one * .001f, half - Vector3.one * ClipTolerance);
    }
}
