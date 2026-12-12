using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Pushable rock (Forza-style object physics): whether the rock budges and
    /// how much speed the car sheds scales with impact speed and the
    /// car-vs-rock mass ratio. Contact is measured from the actual car/rock
    /// extents along the approach direction (plus a small margin), so hits
    /// register at bumper contact — never in mid-air — and a car can shove a
    /// rock at any speed: ram it for a knock-on slide, or grind against it
    /// with the throttle and the rock creeps ahead of the bumper. Impact
    /// speed comes from Collision.relativeVelocity (pre-solver approach
    /// speed); reading Rigidbody.velocity inside the collision callback
    /// under-reads badly because speculative contacts have already absorbed
    /// most of it. Sliding follows the terrain; the rock respawns at its
    /// spawn point once the hitting vehicle is >150 m away.
    /// </summary>
    public class RockPush : MonoBehaviour
    {
        public bool isBig;
        public float massKg = 60f;
        public float pushThresholdMps = 3f; // min approach speed along the hit dir for FX/slowdown registration
        public float respawnDistance = 150f;
        public float contactDistance = 3.2f; // fallback centre distance when no vehicle is known
        public float radiusWorld = 0f; // horizontal rock radius (set by builder; bounds fallback in Awake)

        Vector3 _spawnPos;
        Quaternion _spawnRot;
        Vector3 _vel;
        float _groundOffset;
        float _cooldown;
        float _boundsRadius = 0.5f;
        VehicleController _veh;
        Collider[] _ownColliders;
        static readonly Collider[] _overlapBuf = new Collider[8];

        float RockRadius => radiusWorld > 0f ? radiusWorld : _boundsRadius;

        void Awake()
        {
            _spawnPos = transform.position;
            _spawnRot = transform.rotation;
            _ownColliders = GetComponents<Collider>();
            var mc = GetComponent<MeshCollider>();
            if (mc != null)
                _boundsRadius = Mathf.Max(mc.bounds.extents.x, mc.bounds.extents.z);
            _groundOffset = -0.05f;
            if (TryGroundY(transform.position, out float gy))
                _groundOffset = transform.position.y - gy;
        }

        bool TryGroundY(Vector3 pos, out float groundY)
        {
            groundY = 0f;
            var hits = Physics.RaycastAll(pos + Vector3.up * 3f, Vector3.down, 7f);
            float best = float.NegativeInfinity;
            foreach (var h in hits)
            {
                bool own = false;
                foreach (var c in _ownColliders)
                    if (h.collider == c) { own = true; break; }
                if (own) continue;
                if (h.collider.GetComponentInParent<VehicleController>() != null) continue;
                if (h.collider.GetComponentInParent<RockPush>() != null) continue;
                if (h.collider.GetComponentInParent<TreeFall>() != null) continue;
                if (h.point.y > best) best = h.point.y;
            }
            if (best == float.NegativeInfinity) return false;
            groundY = best;
            return true;
        }

        // Car half-extents projected on the horizontal approach direction:
        // touching distance = rock radius + this (+ margin). Car body box is
        // ~1.8 m wide x ~4.4 m long, so the extent varies 0.9 (side) .. 2.2
        // (nose) with approach angle — a fixed centre-distance gate either
        // fires ~1 m before bumper contact from the side or never fires at
        // all head-on.
        static float CarExtentAlong(VehicleController veh, Vector3 dir)
        {
            Vector3 fwd = veh.transform.forward; fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-4f) return 2.25f;
            fwd.Normalize();
            Vector3 right = veh.transform.right; right.y = 0f;
            if (right.sqrMagnitude < 1e-4f) right = Vector3.Cross(Vector3.up, fwd);
            right.Normalize();
            return Mathf.Abs(Vector3.Dot(dir, fwd)) * 2.25f + Mathf.Abs(Vector3.Dot(dir, right)) * 0.95f;
        }

        void FixedUpdate()
        {
            _cooldown = Mathf.Max(0f, _cooldown - Time.fixedDeltaTime);

            // Dragging: while the car stays in contact the rock moves WITH the
            // push every physics step (no wait-for-slide-animation, no inert
            // rock in front of the car). The contact gate uses the true
            // bumper-contact centre distance for the approach angle (plus a
            // small margin), so shoves start at contact, not before. A car
            // grinding on the throttle against the rock (toward-speed ~0
            // because the rock blocks it) still creeps the rock ahead —
            // otherwise car and rock deadlock each other forever.
            if (_veh != null)
            {
                Vector3 toRock = transform.position - _veh.transform.position;
                toRock.y = 0f;
                float dist = toRock.magnitude;
                float radius = RockRadius;
                if (dist > 0.01f)
                {
                    Vector3 dir = toRock / dist;
                    float extent = CarExtentAlong(_veh, dir);
                    float contactDist = radius + extent + 0.12f; // at the bumper, not before it
                    if (dist < contactDist)
                    {
                        var rb = _veh.GetComponent<Rigidbody>();
                        float toward = rb != null ? Vector3.Dot(rb.linearVelocity, dir) : 0f;
                        float throttleInto = 0f;
                        if (_veh.ThrottleInput > 0.15f && Vector3.Dot(_veh.transform.forward, dir) > 0.3f)
                            throttleInto = _veh.ThrottleInput;
                        else if (_veh.IsReversing && Vector3.Dot(_veh.transform.forward, dir) < -0.3f)
                            throttleInto = 0.5f;
                        bool touching = dist < radius + extent + 0.12f;
                        bool pushing = toward > 0.35f || (throttleInto > 0f && touching);
                        if (pushing)
                        {
                            // Weight-with-size pushing (one rule for every rock):
                            // rock speed follows momentum transfer — the heavier
                            // the rock vs the car, the slower it gets shoved.
                            // Small rocks fly ahead near car speed; big ones grind.
                            float carMass = Mathf.Max(_veh.massKg, 1f);
                            float ratio = carMass / (carMass + massKg);
                            float creep = Mathf.Clamp(1.8f * ratio, 0.25f, 1.6f);
                            float rs = Mathf.Clamp(toward * ratio * 2.2f, creep, toward * 0.95f + 0.5f);
                            // In touching range keep the rock moving ahead of the
                            // bumper (mass-scaled), or the car would burrow into
                            // the mesh between physics steps.
                            if (touching) rs = Mathf.Max(rs, toward * Mathf.Clamp(ratio * 2.2f, 0.35f, 0.92f));
                            _vel = dir * rs;
                        }
                    }
                }
            }

            bool displaced = Vector3.Distance(transform.position, _spawnPos) > 0.3f;
            if (displaced && (_veh == null || Vector3.Distance(transform.position, _veh.transform.position) > respawnDistance))
            {
                transform.position = _spawnPos;
                transform.rotation = _spawnRot;
                _vel = Vector3.zero;
                return;
            }
            if (_vel.sqrMagnitude < 0.04f) { _vel = Vector3.zero; return; }

            // Slide with Coulomb friction, following terrain height below.
            float decel = isBig ? 7f : 5.5f;
            float speed = _vel.magnitude;
            float newSpeed = Mathf.Max(0f, speed - decel * Time.fixedDeltaTime);
            _vel = _vel.normalized * newSpeed;
            Vector3 step = _vel * Time.fixedDeltaTime;
            // Sliding is scripted, so respect solid obstacles ourselves:
            // never slide through a tree trunk or another rock (that layered
            // overlap is what made big rocks beside trees passable/unhittable).
            Vector3 candidate = transform.position + step;
            int hitCount = Physics.OverlapSphereNonAlloc(candidate + Vector3.up * 0.4f,
                RockRadius * 0.9f, _overlapBuf, ~0, QueryTriggerInteraction.Ignore);
            bool blocked = false;
            Vector3 blockNormal = Vector3.zero;
            for (int i = 0; i < hitCount; i++)
            {
                var h = _overlapBuf[i];
                bool own = false;
                foreach (var c in _ownColliders)
                    if (h == c) { own = true; break; }
                if (own) continue;
                if (h.GetComponentInParent<TreeFall>() == null && h.GetComponentInParent<RockPush>() == null)
                    continue;
                Vector3 closest = h.ClosestPoint(candidate + Vector3.up * 0.4f);
                blockNormal = candidate - closest;
                blockNormal.y = 0f;
                if (blockNormal.sqrMagnitude < 1e-4f) blockNormal = -_vel.normalized;
                blockNormal.Normalize();
                blocked = true;
                break;
            }
            if (!blocked)
            {
                transform.position = candidate;
            }
            else
            {
                Vector3 tangent = step - blockNormal * Vector3.Dot(step, blockNormal);
                transform.position += tangent;
                if (tangent.magnitude < step.magnitude * 0.3f) _vel = Vector3.zero;
            }
            if (TryGroundY(transform.position, out float gy))
                transform.position = new Vector3(transform.position.x, gy + _groundOffset, transform.position.z);
            // Gentle tumble while sliding, scaled by mass ratio (light rocks
            // roll freely; heavy ones barely rotate so their collider never
            // sweeps through the car).
            float radiusRoll = Mathf.Max(0.2f, transform.localScale.y * 0.5f);
            float refMass = _veh != null ? Mathf.Max(_veh.massKg, 1f) : 900f;
            float rollFactor = Mathf.Clamp(refMass / (refMass + massKg) * 0.75f, 0f, 0.55f);
            float rollDeg = (newSpeed / radiusRoll) * Mathf.Rad2Deg * Time.fixedDeltaTime * rollFactor;
            if (rollDeg > 0.001f && _vel.sqrMagnitude > 0.01f)
            {
                Vector3 axis = Vector3.Cross(Vector3.up, _vel.normalized);
                transform.Rotate(axis, rollDeg, Space.World);
            }
        }

        void ApplyHit(VehicleController veh, Vector3 hitPoint, Vector3 hitDir, float impactAlong)
        {
            if (veh == null) return;
            _veh = veh;
            if (_cooldown > 0f) return;
            if (impactAlong < pushThresholdMps) return; // gentle touch: drag/creep can still shove it, no FX/slowdown

            _cooldown = 0.35f;
            float carMass = Mathf.Max(veh.massKg, 1f);
            float massShare = massKg / (carMass + massKg);
            float ratio = carMass / (carMass + massKg);
            // Elastic momentum transfer, mass-dependent for every rock size.
            float rockSpeed = Mathf.Clamp(impactAlong * ratio * 2f, 0.7f, impactAlong * 0.95f + 0.5f);
            Vector3 desired = hitDir * rockSpeed;
            // Keep the stronger of existing slide vs new shove along dir.
            _vel = Vector3.Dot(_vel, hitDir) > rockSpeed ? _vel : desired;

            float shed = isBig
                ? Mathf.Clamp(impactAlong * massShare * 0.55f, 1.2f, 13f)
                : Mathf.Min(4.47f, impactAlong * 0.75f + 0.5f); // small rocks: ~10 mph shed, capped by approach speed
            veh.ApplySlowdown(shed, isBig ? 0.7f : 0.6f);
            veh.PlayImpactFX(transform.position + Vector3.up * 0.4f, -hitDir,
                Mathf.Clamp(impactAlong / 16f, 0.3f, 1.4f));
        }

        void OnCollisionEnter(Collision col)
        {
            var veh = col.collider.GetComponentInParent<VehicleController>();
            if (veh == null || col.contacts.Length == 0) return;
            _veh = veh;
            Vector3 dir = transform.position - col.contacts[0].point;
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.01f) dir = col.relativeVelocity;
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.01f) return;
            dir.Normalize();
            // relativeVelocity is the pre-solver approach speed of the car
            // (rock is static) — unlike rb.linearVelocity inside this
            // callback, which speculative contacts have already damped.
            float impactAlong = Vector3.Dot(col.relativeVelocity, dir);
            ApplyHit(veh, col.contacts[0].point, dir, impactAlong);
        }

        void OnCollisionStay(Collision col)
        {
            var veh = col.collider.GetComponentInParent<VehicleController>();
            if (veh != null) _veh = veh;
        }
    }
}
