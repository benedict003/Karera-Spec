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
        AudioSource _wind;
        AudioLowPassFilter _windFilter;

        void Awake()
        {
            _src = GetComponent<AudioSource>();
            _src.clip = MakeLoop();
            _src.loop = true;
            _src.playOnAwake = false;
            _src.volume = 0f;
            _src.Play();
            // Wind rush (sense of speed): separate child object so its
            // lowpass filter does not muffle the engine source.
            var windGo = new GameObject("WindAudio");
            windGo.transform.SetParent(transform, false);
            _wind = windGo.AddComponent<AudioSource>();
            _wind.clip = MakeWindLoop();
            _wind.loop = true;
            _wind.playOnAwake = false;
            _wind.volume = 0f;
            _wind.spatialBlend = 0f;
            _wind.Play();
            _windFilter = windGo.AddComponent<AudioLowPassFilter>();
            _windFilter.cutoffFrequency = 500f;
        }

        void Update()
        {
            if (_src == null) return;
            if (!active || controller == null)
            {
                _src.volume = Mathf.Lerp(_src.volume, 0f, Time.unscaledDeltaTime * 4f);
                if (_wind != null) _wind.volume = Mathf.Lerp(_wind.volume, 0f, Time.unscaledDeltaTime * 4f);
                return;
            }
            float rpm = controller.Rpm01;
            float thr = controller.ThrottleInput;
            _src.pitch = 0.55f + rpm * 1.9f + thr * 0.15f;
            float targetVol = 0.10f + thr * 0.22f + rpm * 0.06f;
            _src.volume = Mathf.Lerp(_src.volume, targetVol, Time.unscaledDeltaTime * 6f);
            // Wind rush: felt from ~60 km/h, strong by ~110 km/h (80 km/h
            // already audible) — volume, pitch and brightness all rise
            // with speed, like air over the car in real life.
            if (_wind != null)
            {
                // Two-tier wind: onset stays 80 km/h for every car. Base tier
                // rises 80->130 km/h and caps at 55% (all cars); the strongest
                // tier develops 100->200 km/h ONLY for faster cars (catalogue
                // top speed >=200 km/h — Trueno at 195 never gets it).
                // Nitro adds +8 m/s effective speed within the car's tier.
                float effSpd = controller.SpeedMs + (controller.NitroActive ? 8f : 0f);
                float tBase = Mathf.Clamp01((effSpd - 22.2f) / 13.9f);
                float wind01 = tBase * tBase * (3f - 2f * tBase) * 0.55f;
                if (controller.BaseTopSpeedMs >= 55.6f)
                {
                    float tBoost = Mathf.Clamp01((effSpd - 27.8f) / 27.8f);
                    wind01 += tBoost * tBoost * (3f - 2f * tBoost) * 0.45f;
                }
                wind01 = Mathf.Clamp01(wind01);
                float windVol = 0.39f * Mathf.Pow(wind01, 1.5f); // -40% wind volume
                _wind.volume = Mathf.Lerp(_wind.volume, windVol, Time.unscaledDeltaTime * 3f);
                _wind.pitch = 0.75f + 0.8f * wind01;
                if (_windFilter != null) _windFilter.cutoffFrequency = 500f + 2200f * wind01;
            }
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

        static AudioClip MakeWindLoop()
        {
            const int rate = 22050;
            const int seconds = 3;
            int len = rate * seconds;
            var white = new float[len];
            var rnd = new System.Random(12345);
            for (int i = 0; i < len; i++) white[i] = (float)(rnd.NextDouble() * 2.0 - 1.0);
            // Circular one-pole lowpass passes -> seamless loop for wind.
            var data = new float[len];
            float state = 0f;
            for (int pass = 0; pass < 6; pass++)
            {
                state = data[len - 1];
                for (int i = 0; i < len; i++)
                {
                    state = 0.72f * state + 0.28f * white[i];
                    data[i] = state;
                }
            }
            for (int i = 0; i < len; i++) data[i] = Mathf.Clamp(data[i] * 2.2f, -1f, 1f);
            var clip = AudioClip.Create("WindLoop", data.Length, 1, rate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
