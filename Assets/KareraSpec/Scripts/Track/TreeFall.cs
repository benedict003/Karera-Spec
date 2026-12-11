using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Sits on a tree's trunk collider. When the car hits the trunk hard enough,
    /// the tree topples away from the car (rotating about its base) and the car
    /// loses up to 20 mph (≈8.9 m/s) of speed from the impact. Once fallen, the
    /// trunk collider stays as a low log obstacle.
    /// </summary>
    public class TreeFall : MonoBehaviour
    {
        public float treeHeight = 6f;
        public float fallSpeedPenaltyMph = 20f;

        Transform _root;
        Quaternion _baseRot;
        Vector3 _axis;
        bool _captured;
        bool _triggered;
        bool _falling;
        float _angle;
        float _fallVel;

        void Awake()
        {
            _root = transform.parent;
        }

        void Update()
        {
            if (_root == null) return;
            if (!_captured)
            {
                _baseRot = _root.rotation;
                _captured = true;
            }
            if (!_falling) return;
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            _fallVel += (9.81f / Mathf.Max(treeHeight, 1f)) * Mathf.Sin(Mathf.Max(_angle, 0.06f)) * dt * 1.7f + 0.4f * dt;
            _angle += _fallVel * dt;
            if (_angle >= 84f)
            {
                _angle = 84f;
                _falling = false;
            }
            _root.rotation = Quaternion.AngleAxis(_angle, _axis) * _baseRot;
        }

        void OnCollisionEnter(Collision col)
        {
            if (_triggered || _root == null) return;
            var veh = col.collider.GetComponentInParent<VehicleController>();
            if (veh == null) return;
            float impact = col.relativeVelocity.magnitude;
            if (impact < 1.5f) return;

            _triggered = true;
            _falling = true;
            _fallVel = 0.7f;
            if (!_captured)
            {
                _baseRot = _root.rotation;
                _captured = true;
            }
            Vector3 away = _root.position - col.collider.transform.position;
            away.y = 0f;
            if (away.sqrMagnitude < 0.01f) away = veh.transform.forward;
            away.Normalize();
            _axis = Vector3.Cross(Vector3.up, away).normalized;

            var rb = veh.GetComponent<Rigidbody>();
            if (rb != null)
            {
                Vector3 v = rb.linearVelocity;
                float sp = v.magnitude;
                float cut = Mathf.Min(fallSpeedPenaltyMph * 0.44704f, sp * 0.92f);
                if (sp > 0.01f) rb.linearVelocity = v - v.normalized * cut;
                rb.angularVelocity *= 0.55f;
            }
            Debug.Log($"Tree hit at {impact * 3.6f:0} km/h — tree falling, car slowed by up to {fallSpeedPenaltyMph:0} mph");
        }
    }
}
