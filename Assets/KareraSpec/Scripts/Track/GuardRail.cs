using UnityEngine;

namespace KareraSpec
{
    /// <summary>Marker for the invisible guardrail slide wall. Vehicle
    /// collision response treats it as a slide surface (no wall ricochet):
    /// the collider's zero-friction material lets the car scrape along.</summary>
    public class GuardRail : MonoBehaviour { }
}
