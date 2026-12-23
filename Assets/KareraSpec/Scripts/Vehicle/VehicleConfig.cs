using System;
using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Per-vehicle tuning (Inspector-visible). Populated from the catalogue
    /// CarDef by VehicleController.ApplyDef, then freely tweakable per scene.
    /// Units are SI throughout: metres, m/s, kg, N, N·m, rad/s.
    /// </summary>
    [Serializable]
    public class VehicleConfig
    {
        [Header("Steering")]
        public float maxSteerLowDeg = 32f;
        public float maxSteerHighDeg = 4f;
        public float ackermann = 0.12f;          // inner wheel gets +12%, outer -12%
        public float steerResponseRate = 3.2f;   // input approach rate (1/s)
        public float steerReturnRate = 4.2f;     // input return-to-centre rate (1/s)

        [Header("Suspension (per wheel)")]
        public float suspensionDistance = 0.28f; // total travel, m: shorter = less full-droop dangling at speed/airborne (was 0.34)
        public float springTargetPosition = 0.62f; // rest travel ≈ (1-target)*suspensionDistance ≈ 0.11 m: wheels tucked closer to the body, lower stance
        public float springCompressionM = 0.06f;  // static compression beyond target at rest (stiff)
        public float damperRatio = 0.95f;         // slightly under critical: planted and settled over the road mesh without the dead, harsh feel of 1.40
        public float wheelDampingRate = 0.25f;    // Unity default
        public float forceAppPointDistance = 0.16f; // applied at wheel height x L: tames body roll / wobble while keeping tyres loaded
        public float frontWeightBias = 0.52f;     // static load fraction on front axle
        public float antiRollFront = 9000f;       // N per metre of left/right travel difference
        public float antiRollRear = 7000f;

        [Header("Tires & brakes")]
        public float peakSlipRad = 0.16f;         // sideways friction extremum slip
        public float cornerStiffness = 1.05f;     // sideways extremum value scale
        public float forwardGripScale = 1.0f;
        public float sidewaysGripScale = 1.0f;
        public float brakeDecel = 25f;            // m/s^2 demand at full pedal (before axle caps)
    }
}
