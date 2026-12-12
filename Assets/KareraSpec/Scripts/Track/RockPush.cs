using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Pushable rock (Forza-style object physics): whether the rock budges and
    /// how much speed the car sheds scales with impact speed and the
    /// car-vs-rock mass ratio. Below ~20 mph nothing moves (the static mesh
    /// collider simply stops the car). Small rocks shove easily and shed a
    /// fixed 10 mph; big rocks are very heavy — they only slide meaningfully
    /// at speed and shed speed proportional to their mass share. Sliding
    /// follows the terrain; the rock respawns at its spawn point once the
    /// hitting vehicle is >150 m away.
    /// </summary>
    public class RockPush : MonoBehaviour
    {
        public bool isBig;
        public float massKg = 60f;
        public float pushThresholdMps = 9f; // ~20 mph, Forza-style break threshold
        public float respawnDistance = 150f;
        public float contactDistance = 2.6f; // car-centre distance at which dragging applies

        Vector3 _spawnPos;
        Quaternion _spawnRot;
        Vector3 _vel;
        float _groundOffset;
        float _cooldown;
        float _triggerRadiusWorld = 0.8f;
        float _rockRadiusWorld = 0.5f;
        VehicleController _veh;
        Collider[] _ownColliders;

        void Awake()
        {
            _spawnPos = transform.position;
            _spawnRot = transform.rotation;
            _ownColliders = GetComponents<Collider>();
            var trig = GetComponent<SphereCollider>();
            if (trig != null) _triggerRadiusWorld = trig.radius * transform.localScale.x;
            var mc = GetComponent<MeshCollider>();
            if (mc != null)
                _rockRadiusWorld = Mathf.Max(mc.bounds.extents.x, mc.bounds.extents.z);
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

        void FixedUpdate()
        {
            _cooldown = Mathf.Max(0f, _cooldown - Time.fixedDeltaTime);

            // Dragging: while the car stays in contact the rock moves WITH the
            // push every physics step (no wait-for-slide-animation, no inert
            // rock in front of the car). Discrete hits (slowdown/FX) still go
            // through ApplyHit on its cooldown. Movement runs in FixedUpdate
            // so the collider stays in step with physics (no pass-through).
            if (_veh != null)
            {
                Vector3 toRock = transform.position - _veh.transform.position;
                toRock.y = 0f;
                float dist = toRock.magnitude;
                if (dist > 0.01f && dist < contactDistance)
                {
                    Vector3 dir = toRock.normalized;
                    var rb = _veh.GetComponent<Rigidbody>();
                    float spd = rb != null ? Vector3.Dot(rb.linearVelocity, dir) : 0f;
                    if (spd > pushThresholdMps)
                    {
                        float carMass = Mathf.Max(_veh.massKg, 1f);
                        float ratio = carMass / (carMass + massKg);
                        float carSpeed = rb != null ? rb.linearVelocity.magnitude : 0f;
                        bool headOn = carSpeed > 0.1f && Vector3.Dot(rb.linearVelocity, dir) / carSpeed > 0.45f;
                        if (isBig)
                        {
                            // Big rocks: only drag when actually heading into
                            // them (a graze leaves the solid collider to block
                            // the car — no sideways teleport opening a gap).
                            // In deep contact match near car speed so the rock
                            // stays ahead of the bumper: shoved, never entered.
                            if (headOn)
                            {
                                float drag = Mathf.Clamp(spd * ratio * 3f, 0.7f, 5f);
                                float minDist = _rockRadiusWorld + 2.15f;
                                if (dist < minDist) drag = Mathf.Max(drag, spd * 0.9f);
                                _vel = dir * drag;
                            }
                        }
                        else
                        {
                            _vel = dir * (spd * 0.9f);
                        }
                        // Discrete hit (slowdown/FX) only at bumper-contact range,
                        // never from the wider drag zone (invisible hits).
                        if (_cooldown <= 0f && dist < _rockRadiusWorld + 2.15f)
                            ApplyHit(_veh, _veh.transform.position);
                    }
                    // Below the gate the rock does not move at all: its solid
                    // collider blocks the car (big rocks are never passable,
                    // and no creep lets slow cars grind through them).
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
            transform.position += step;
            if (TryGroundY(transform.position, out float gy))
                transform.position = new Vector3(transform.position.x, gy + _groundOffset, transform.position.z);
            // Gentle tumble while sliding (small rocks roll; big rocks slide
            // without rotating so their collider never sweeps through the car).
            float radius = Mathf.Max(0.2f, transform.localScale.y * 0.5f);
            float rollDeg = (newSpeed / radius) * Mathf.Rad2Deg * Time.fixedDeltaTime * (isBig ? 0f : 0.55f);
            if (rollDeg > 0.001f && _vel.sqrMagnitude > 0.01f)
            {
                Vector3 axis = Vector3.Cross(Vector3.up, _vel.normalized);
                transform.Rotate(axis, rollDeg, Space.World);
            }
        }

        void ApplyHit(VehicleController veh, Vector3 hitPos)
        {
            if (_cooldown > 0f || veh == null) return;
            var rb = veh.GetComponent<Rigidbody>();
            if (rb == null) return;
            Vector3 carVel = rb.linearVelocity;
            Vector3 away = transform.position - hitPos;
            away.y = 0f;
            if (away.sqrMagnitude < 0.01f) away = carVel;
            away.y = 0f;
            if (away.sqrMagnitude < 0.01f) return;
            Vector3 dir = away.normalized;
            float impact = Vector3.Dot(carVel, dir);
            if (impact < pushThresholdMps) return; // too slow: rock doesn't budge (Forza rule)

            _cooldown = 0.35f;
            _veh = veh;
            float carMass = Mathf.Max(veh.massKg, 1f);
            float ratio = carMass / (carMass + massKg);
            float rockSpeed = isBig
                ? Mathf.Clamp(impact * ratio * 3f, 0.7f, 5f) // very heavy: grinds along slowly, car must shove it
                : Mathf.Min(impact * ratio * 1.7f, impact * 0.95f);
            Vector3 desired = dir * rockSpeed;
            // Keep the stronger of existing slide vs new shove along dir.
            _vel = Vector3.Dot(_vel, dir) > rockSpeed ? _vel : desired;

            float shed = isBig
                ? Mathf.Clamp(impact * (massKg / (carMass + massKg)) * 0.55f, 2f, 14f)
                : 4.47f; // small rocks: fixed 10 mph shed
            veh.ApplySlowdown(shed, isBig ? 0.7f : 0.6f);
            veh.PlayImpactFX(transform.position + Vector3.up * 0.4f, -dir,
                Mathf.Clamp(impact / 16f, 0.3f, 1.4f));
        }

        void OnCollisionEnter(Collision col)
        {
            var veh = col.collider.GetComponentInParent<VehicleController>();
            if (veh != null && col.contacts.Length > 0)
                ApplyHit(veh, col.contacts[0].point);
        }

        void OnTriggerEnter(Collider other)
        {
            // Big rocks only react to solid contact (no early trigger shove that
            // would slide them aside and let the car slip through).
            if (isBig) return;
            var veh = other.GetComponentInParent<VehicleController>();
            if (veh != null)
                ApplyHit(veh, other.transform.position);
        }
    }
}
