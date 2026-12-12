using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// On a tree's trunk collider: a wide trigger zone detects the car before solid
    /// contact. On a firm hit the trunk collider is removed immediately (the car
    /// passes smoothly through where the tree was — no hard stop), the tree topples
    /// away from the car at 1.7× speed, and the car sheds up to 20 mph smoothly over
    /// ~0.7 s via VehicleController.ApplySlowdown. Once fallen and the player is
    /// far away (>150 m), the tree respawns upright with its collider restored.
    /// </summary>
    public class TreeFall : MonoBehaviour
    {
        public float treeHeight = 6f;
        public float fallSpeedPenaltyMph = 20f;
        public float respawnDistance = 150f;
        public float fallRateMultiplier = 3.67f; // 20% faster than the previous 3.06x

        Transform _root;
        Quaternion _baseRot;
        Vector3 _axis;
        CapsuleCollider _solid;
        VehicleController _veh;
        bool _captured;
        bool _triggered;
        bool _falling;
        float _angle;
        float _fallVel;

        void Awake()
        {
            _root = transform.parent;
            foreach (var c in GetComponents<CapsuleCollider>())
                if (!c.isTrigger) { _solid = c; break; }
        }

        void Update()
        {
            if (_root == null) return;
            if (!_captured)
            {
                _baseRot = _root.rotation;
                _captured = true;
            }
            if (_falling)
            {
                float dt = Time.deltaTime * fallRateMultiplier;
                if (dt > 0f)
                {
                    _fallVel += (9.81f / Mathf.Max(treeHeight, 1f)) * Mathf.Sin(Mathf.Max(_angle, 0.06f)) * dt * 1.7f + 0.4f * dt;
                    _angle += _fallVel * dt;
                    if (_angle >= 84f)
                    {
                        _angle = 84f;
                        _falling = false;
                    }
                    _root.rotation = Quaternion.AngleAxis(_angle, _axis) * _baseRot;
                }
                return;
            }
            // Respawn once fallen and the player is far away.
            if (_triggered && _veh != null && _root.position != null)
            {
                float dist = Vector3.Distance(_root.position, _veh.transform.position);
                if (dist > respawnDistance)
                {
                    _triggered = false;
                    _angle = 0f;
                    _fallVel = 0f;
                    _root.rotation = _baseRot;
                    if (_solid != null) _solid.enabled = true;
                    Debug.Log("Tree respawned (player far away)");
                }
            }
        }

        void TryTrigger(VehicleController veh, float impactSpeed, Vector3 hitPos)
        {
            if (_triggered || _root == null || veh == null) return;
            if (!_captured)
            {
                _baseRot = _root.rotation;
                _captured = true;
            }
            _triggered = true;
            _falling = true;
            _fallVel = 0.7f;
            _veh = veh;
            // Remove the solid trunk collider immediately: no hard stop from the falling tree.
            if (_solid != null) _solid.enabled = false;
            Vector3 away = _root.position - hitPos;
            away.y = 0f;
            if (away.sqrMagnitude < 0.01f) away = veh.transform.forward;
            away.Normalize();
            _axis = Vector3.Cross(Vector3.up, away).normalized;
            // Smooth decel: shed up to 20 mph over ~0.7 s instead of an instant cut.
            veh.ApplySlowdown(fallSpeedPenaltyMph * 0.44704f, 0.7f);
            veh.PlayImpactFX(_root.position + Vector3.up * 1.2f, -away, Mathf.Clamp(impactSpeed / 16f, 0.35f, 1.5f));
            Debug.Log($"Tree hit at {impactSpeed * 3.6f:0} km/h — tree falling ({fallRateMultiplier:0.##}x), smoothing slowdown");
        }

        void OnTriggerEnter(Collider other)
        {
            var veh = other.GetComponentInParent<VehicleController>();
            if (veh == null) return;
            var rb = veh.GetComponent<Rigidbody>();
            float speed = rb != null ? rb.linearVelocity.magnitude : 0f;
            if (speed < 1.5f) return;
            TryTrigger(veh, speed, other.transform.position);
        }

        void OnCollisionEnter(Collision col)
        {
            var veh = col.collider.GetComponentInParent<VehicleController>();
            if (veh == null) return;
            float impact = col.relativeVelocity.magnitude;
            if (impact < 1.5f) return;
            TryTrigger(veh, impact, col.collider.transform.position);
        }
    }
}
