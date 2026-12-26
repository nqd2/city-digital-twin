namespace Project.Traffic
{
    /// <summary>Optional, read-only vehicle decision diagnostics. No simulation buffers are exposed.</summary>
    public interface IVehicleBrainRoleProvider
    {
        bool IsBrainTintRequested { get; }
        bool TryGetVehicleBrainId(int vehicleIndex, out string brainId);
    }
}
