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

        Vector3 _spawnPos;
        Quaternion _spawnRot;
        Vector3 _vel;
        float _groundOffset;
        float _cooldown;
        VehicleController _veh;
        Collider[] _ownColliders;

        void Awake()
        {
            _spawnPos = transform.position;
            _spawnRot = transform.rotation;
            _ownColliders = GetComponents<Collider>();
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
                if (h.point.y > best) best = h.point.y;
            }
            if (best == float.NegativeInfinity) return false;
            groundY = best;
            return true;
        }

        void Update()
        {
            _cooldown = Mathf.Max(0f, _cooldown - Time.deltaTime);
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
            float decel = isBig ? 9f : 5.5f;
            float speed = _vel.magnitude;
            float newSpeed = Mathf.Max(0f, speed - decel * Time.deltaTime);
            _vel = _vel.normalized * newSpeed;
            Vector3 step = _vel * Time.deltaTime;
            transform.position += step;
            if (TryGroundY(transform.position, out float gy))
                transform.position = new Vector3(transform.position.x, gy + _groundOffset, transform.position.z);
            // Gentle tumble while sliding (small rocks roll more, big ones mostly slide).
            float radius = Mathf.Max(0.2f, transform.localScale.y * 0.5f);
            float rollDeg = (newSpeed / radius) * Mathf.Rad2Deg * Time.deltaTime * (isBig ? 0.15f : 0.55f);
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

            _cooldown = 0.6f;
            _veh = veh;
            float carMass = Mathf.Max(veh.massKg, 1f);
            float ratio = carMass / (carMass + massKg);
            float rockSpeed = isBig
                ? Mathf.Min(impact * ratio * 0.55f, impact * 0.18f) // very heavy: grinds along slowly, car must shove it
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
            var veh = other.GetComponentInParent<VehicleController>();
            if (veh != null)
                ApplyHit(veh, other.transform.position);
        }
    }
}
