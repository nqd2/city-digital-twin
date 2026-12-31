using System.Collections.Generic;
using Project.Geometry.Core.Common;
using UnityEngine;

namespace Project.Geometry.Core.Environment
{
    public enum StreetDressingKind
    {
        Tree = 0,
        ArterialPole = 1,
        AlleyPole = 2,
        PlanterBox = 3,
        ScooterA = 4,
        ScooterB = 5,
        UmbrellaStall = 6,
        PlasticStools = 7,
        TrashBin = 8,
        TrafficSign = 9
    }

    public struct StreetDressingPlacement
    {
        public Vector3 Position;
        public Vector3 Forward;
        public float Scale;
        public StreetDressingKind Kind;
        public int VariantIndex;
    }

    public enum PedestrianPlacementRole
    {
        Idle = 0,
        WalkSidewalk = 1,
        SitTeaStall = 2,
        StandTalk = 3,
        TrafficPolice = 4
    }

    public struct PedestrianPlacement
    {
        public Vector3 Position;
        public Vector3 Forward;
        public Vector3 WalkEnd;
        public float WalkSpeed;
        public float InitialPhaseSeconds;
        public PedestrianPlacementRole Role;
        public int CharacterIndex;
    }

    public sealed class StreetDressingPlan
    {
        public readonly List<StreetDressingPlacement> Items = new List<StreetDressingPlacement>(64);
        public readonly List<PedestrianPlacement> Pedestrians = new List<PedestrianPlacement>(16);
        public MeshBlueprint Powerlines;
    }
}
