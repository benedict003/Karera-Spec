using UnityEngine;

namespace KareraSpec
{
    /// <summary>Procedural engine loop: a 55 Hz sawtooth clip, pitch/volume follow RPM + throttle.</summary>
    [RequireComponent(typeof(AudioSource))]
    public class EngineAudio : MonoBehaviour
    {
        public VehicleController controller;
        public bool active;

        AudioSource _src;

        void Awake()
        {
            _src = GetComponent<AudioSource>();
            _src.clip = MakeLoop();
            _src.loop = true;
            _src.playOnAwake = false;
            _src.volume = 0f;
            _src.Play();
        }

        void Update()
        {
            if (_src == null) return;
            if (!active || controller == null)
            {
                _src.volume = Mathf.Lerp(_src.volume, 0f, Time.unscaledDeltaTime * 4f);
                return;
            }
            float rpm = controller.Rpm01;
            float thr = controller.ThrottleInput;
            _src.pitch = 0.55f + rpm * 1.9f + thr * 0.15f;
            float targetVol = 0.10f + thr * 0.22f + rpm * 0.06f;
            _src.volume = Mathf.Lerp(_src.volume, targetVol, Time.unscaledDeltaTime * 6f);
        }

        static AudioClip MakeLoop()
        {
            const int rate = 22050;
            const int seconds = 1;
            var data = new float[rate * seconds];
            const float fundamental = 55f; // integer cycles per loop -> seamless
            for (int i = 0; i < data.Length; i++)
            {
                float phase = (i * fundamental / rate) % 1f;
                float saw = phase * 2f - 1f;
                float body = Mathf.Sin(phase * Mathf.PI * 2f) * 0.55f + Mathf.Sin(phase * Mathf.PI * 4f) * 0.18f;
                data[i] = Mathf.Clamp((saw * 0.55f + body) * 0.6f, -1f, 1f);
            }
            var clip = AudioClip.Create("EngineLoop", data.Length, 1, rate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
