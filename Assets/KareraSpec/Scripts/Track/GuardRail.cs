using UnityEngine;

namespace KareraSpec
{
    /// <summary>Marker for the invisible guardrail slide wall. The Vehicle
    /// collision response keeps the rail a slide surface (no hard ricochet,
    /// zero-friction PhysX material so the car never snags) but applies real
    /// guardrail friction: a Coulomb tangential impulse on impact
    /// (Jt &lt;= mu*Jn from the normal closing speed) plus continuous scrape
    /// deceleration (mu * normal contact pressure) while touching the rail.</summary>
    public class GuardRail : MonoBehaviour { }
}
