using System.Collections.Generic;
using UnityEngine;

namespace Project.Geometry.Unity.Materials
{
    /// <summary>
    /// Consumer-owned contract supplying regional street-dressing prefabs (urban trees, streetlamps,
    /// utility poles, sidewalk clutter) and cable materials to Geometry.Unity and WorldStreaming.
    /// </summary>
    public interface IStreetDressingProvider
    {
        IReadOnlyList<GameObject> GetTreePrefabs();
        GameObject GetArterialPolePrefab();
        GameObject GetAlleyPolePrefab();
        GameObject GetPlanterBoxPrefab();
        IReadOnlyList<GameObject> GetSidewalkClutterPrefabs();
        GameObject GetScooterPrefab(int variantIndex);
        Material GetPowerlineMaterial();
        IReadOnlyList<GameObject> GetCharacterPrefabs();
        GameObject GetTrafficPolicePrefab();
    }
}
