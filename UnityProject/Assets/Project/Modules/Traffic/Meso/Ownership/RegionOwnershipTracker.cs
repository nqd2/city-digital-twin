using System;

namespace Project.Traffic.Meso
{
    /// <summary>
    /// Tracks single-region ownership and active trip identity for every vehicle slot.
    /// Guarantees instant ownership resolution at Voronoi road-length midpoints.
    /// </summary>
    internal sealed class RegionOwnershipTracker
    {
        private readonly VoronoiRegionMap _regionMap;
        private int[] _vehicleOwnerRegion = Array.Empty<int>();
        private uint[] _vehicleTripId = Array.Empty<uint>();

        public RegionOwnershipTracker(VoronoiRegionMap regionMap)
        {
            _regionMap = regionMap ?? throw new ArgumentNullException(nameof(regionMap));
        }

        public void EnsureCapacity(int capacity)
        {
            if (_vehicleOwnerRegion.Length >= capacity)
                return;

            int oldLen = _vehicleOwnerRegion.Length;
            Array.Resize(ref _vehicleOwnerRegion, capacity);
            Array.Resize(ref _vehicleTripId, capacity);
            for (int i = oldLen; i < capacity; i++)
            {
                _vehicleOwnerRegion[i] = -1;
                _vehicleTripId[i] = 0u;
            }
        }

        public void Reset()
        {
            for (int i = 0; i < _vehicleOwnerRegion.Length; i++)
            {
                _vehicleOwnerRegion[i] = -1;
                _vehicleTripId[i] = 0u;
            }
        }

        public int GetVehicleOwnerRegion(int vehicleId)
        {
            if (vehicleId < 0 || vehicleId >= _vehicleOwnerRegion.Length)
                return -1;
            return _vehicleOwnerRegion[vehicleId];
        }

        public uint GetVehicleTripId(int vehicleId)
        {
            if (vehicleId < 0 || vehicleId >= _vehicleTripId.Length)
                return 0u;
            return _vehicleTripId[vehicleId];
        }

        public void SetVehicleOwnership(int vehicleId, uint tripId, int ownerRegionId)
        {
            _vehicleTripId[vehicleId] = tripId;
            _vehicleOwnerRegion[vehicleId] = ownerRegionId;
        }

        public void ClearVehicle(int vehicleId, uint replacementTripId)
        {
            _vehicleOwnerRegion[vehicleId] = -1;
            _vehicleTripId[vehicleId] = replacementTripId;
        }

        public int ResolveOwnerRegion(TrafficGraphData graph, in VehicleKinematics kin)
        {
            if (kin.TransitionIndex >= 0 && kin.TransitionIndex < graph.Transitions.Length)
            {
                return _regionMap.GetOwnerRegionForTransition(graph, kin.TransitionIndex);
            }

            return _regionMap.GetOwnerRegion(kin.LaneIndex, kin.DistanceAlongLane);
        }
    }
}
