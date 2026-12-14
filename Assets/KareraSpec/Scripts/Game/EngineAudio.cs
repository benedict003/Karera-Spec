using UnityEngine;

namespace KareraSpec
{
    /// <summary>
    /// Engine + wind audio.
    /// Trueno AE86: seven loop layers cut from a real under-hood 5MT AE86
    /// recording (Resources/Audio/ae86_idle/low/mid/midhigh/high/high2/top.wav),
    /// each baked at its own measured RPM root (1,020 / 1,479 / 2,779 / 3,720
    /// / 4,524 / 5,272 / 6,210 rpm). Each loop was pitched-stabilized,
    /// level-smoothed and fundamental phase-aligned offline. At any RPM only the
    /// two neighbouring layers play,
    /// crossfaded on a log-RPM scale with equal-power gains and pitch-clamped
    /// to +/-~30% of their root, so the timbre is real at every rev instead of
    /// tape-style speed-up. Throttle drives a load gain + engine-bus low-pass
    /// (dark coast, open WOT), plus rev-limiter flutter, a gear-shift cut and
    /// the crank-to-idle start one-shot.
    /// All other cars keep the lightweight procedural sawtooth loop.
    /// </summary>
    [RequireComponent(typeof(AudioSource))]
    public class EngineAudio : MonoBehaviour
    {
        public VehicleController controller;
        public bool active;

        static readonly string[] LayerClips =
        {
            "Audio/ae86_idle", "Audio/ae86_low", "Audio/ae86_mid",
            "Audio/ae86_midhigh", "Audio/ae86_high", "Audio/ae86_high2", "Audio/ae86_top"
        };
        // Roots = measured firing frequency x30 of the stabilized clips
        // (1,020 / 1,479 / 2,779 / 3,720 / 4,524 / 5,272 / 6,210 rpm).
        static readonly float[] LayerRoots = { 1020f, 1479f, 2779f, 3720f, 4524f, 5272f, 6210f };
        const int LayerCount = 7;

        AudioSource _src;      // procedural engine (non-Trueno) / fallback
        AudioSource _wind;
        AudioLowPassFilter _windFilter;

        // Trueno AE86 recorded layers.
        AudioSource[] _layer = new AudioSource[LayerCount];
        float[] _layerVol = new float[LayerCount];
        float[] _layerPitch = new float[LayerCount];
        AudioSource _whine, _mechSrc, _induction, _popSrc;
        AudioClip _whineClip, _clunkClip, _inductionClip, _popClip;
        float _whineVol, _whinePitch = 1f;
        float _inductionVol, _inductionPitch = 1f;
        float _prevThr, _popT, _popNext;
        int _popCount;
        AudioLowPassFilter _engineFilter;
        AudioClip _clipStart;
        bool _truenoMode;
        float _startT = -1f;   // >= 0 while the crank/idle one-shot is running
        int _lastGear;
        float _shiftCut;
        float _smoothRpm, _load, _cutoff = 2200f;
        const float StartCatch = 1.6f;   // one-shot catches and settles to idle here
        const float StartFadeEnd = 2.8f; // loop layers fully take over here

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

            // Recorded AE86 clips (missing -> procedural loop stays in use).
            _clipStart = Resources.Load<AudioClip>("Audio/trueno_start");
            bool allLayers = true;
            var busGo = new GameObject("TruenoBus");
            busGo.transform.SetParent(transform, false);
            // Filters require an AudioSource on their own GameObject; this
            // silent source hosts the filter and the layer sources are its
            // children so the load low-pass applies to all of them.
            var busSrc = busGo.AddComponent<AudioSource>();
            busSrc.playOnAwake = false;
            busSrc.volume = 0f;
            busSrc.spatialBlend = 0f;
            _engineFilter = busGo.AddComponent<AudioLowPassFilter>();
            _engineFilter.cutoffFrequency = 2200f;
            for (int i = 0; i < LayerCount; i++)
            {
                var clip = Resources.Load<AudioClip>(LayerClips[i]);
                if (clip == null) { allLayers = false; continue; }
                var go = new GameObject("Layer_" + i);
                go.transform.SetParent(busGo.transform, false);
                var s = go.AddComponent<AudioSource>();
                s.clip = clip;
                s.loop = true;
                s.playOnAwake = false;
                s.spatialBlend = 0f;
                s.volume = 0f;
                s.pitch = 1f;
                _layer[i] = s;
            }
            if (!allLayers) _layer = new AudioSource[LayerCount];

            // Transmission: gear-mesh whine loop + mechanical shift clunk.
            if (allLayers)
            {
                _whineClip = MakeGearWhineClip();
                _clunkClip = MakeShiftClunkClip();
                var whineGo = new GameObject("TruenoGearWhine");
                whineGo.transform.SetParent(transform, false);
                _whine = whineGo.AddComponent<AudioSource>();
                _whine.clip = _whineClip;
                _whine.loop = true;
                _whine.playOnAwake = false;
                _whine.spatialBlend = 0f;
                _whine.volume = 0f;
                _whine.pitch = 1f;
                var mechGo = new GameObject("TruenoShiftClunk");
                mechGo.transform.SetParent(transform, false);
                _mechSrc = mechGo.AddComponent<AudioSource>();
                _mechSrc.clip = _clunkClip;
                _mechSrc.loop = false;
                _mechSrc.playOnAwake = false;
                _mechSrc.spatialBlend = 0f;
                _mechSrc.volume = 1f;

                // 4A-GE twin-cam induction honk (resonant intake-noise loop).
                _inductionClip = MakeInductionClip();
                var indGo = new GameObject("TruenoInduction");
                indGo.transform.SetParent(transform, false);
                _induction = indGo.AddComponent<AudioSource>();
                _induction.clip = _inductionClip;
                _induction.loop = true;
                _induction.playOnAwake = false;
                _induction.spatialBlend = 0f;
                _induction.volume = 0f;
                _induction.pitch = 1f;

                // Subtle exhaust overrun pops on throttle lift.
                _popClip = MakePopClip();
                var popGo = new GameObject("TruenoExhaustPop");
                popGo.transform.SetParent(transform, false);
                _popSrc = popGo.AddComponent<AudioSource>();
                _popSrc.clip = _popClip;
                _popSrc.loop = false;
                _popSrc.playOnAwake = false;
                _popSrc.spatialBlend = 0f;
                _popSrc.volume = 1f;
            }
        }

        void SyncMode(bool trueno)
        {
            _truenoMode = trueno;
            if (trueno)
            {
                if (_src.isPlaying) _src.Stop();
                _src.volume = 0f;
                for (int i = 0; i < LayerCount; i++)
                {
                    if (_layer[i] != null && !_layer[i].isPlaying) _layer[i].Play();
                    _layerVol[i] = 0f;
                    _layerPitch[i] = 1f;
                }
                _smoothRpm = 0f;
                _load = 0f;
                _cutoff = 2200f;
                _lastGear = 0;
                _shiftCut = 0f;
                _whineVol = 0f;
                _whinePitch = 1f;
                _inductionVol = 0f;
                _inductionPitch = 1f;
                _prevThr = 0f;
                _popT = 0f;
                _popCount = 0;
                if (_whine != null && !_whine.isPlaying) _whine.Play();
                if (_induction != null && !_induction.isPlaying) _induction.Play();
            }
            else
            {
                for (int i = 0; i < LayerCount; i++)
                    if (_layer[i] != null && _layer[i].isPlaying) _layer[i].Stop();
                if (_whine != null && _whine.isPlaying) _whine.Stop();
                if (_induction != null && _induction.isPlaying) _induction.Stop();
                if (_startSrc != null)
                {
                    if (_startSrc.isPlaying) _startSrc.Stop();
                    _startT = -1f;
                }
                if (_src != null && _src.clip != null)
                {
                    _src.loop = true;
                    if (!_src.isPlaying) _src.Play();
                }
            }
        }

        AudioSource _startSrc;
        void EnsureStartSource()
        {
            if (_startSrc != null || _clipStart == null) return;
            var go = new GameObject("TruenoStart");
            go.transform.SetParent(transform, false);
            _startSrc = go.AddComponent<AudioSource>();
            _startSrc.clip = _clipStart;
            _startSrc.loop = false;
            _startSrc.playOnAwake = false;
            _startSrc.spatialBlend = 0f;
            _startSrc.volume = 0f;
        }

        /// <summary>Starts the crank-to-idle ignition one-shot (Trueno only).
        /// Called when a race enters the countdown, so the engine is running at
        /// idle by the time the lights go green.</summary>
        public void PlayStart()
        {
            if (controller == null || controller.CarId != "trueno") return;
            if (_layer[0] == null || _clipStart == null) return;
            EnsureStartSource();
            if (_startSrc == null) return;
            if (!_truenoMode) SyncMode(true);
            _startT = 0f;
            _startSrc.volume = 0.95f;
            _startSrc.pitch = 1f;
            _startSrc.time = 0f;
            _startSrc.Play();
        }

        static float SmoothStep01(float x)
        {
            x = Mathf.Clamp01(x);
            return x * x * (3f - 2f * x);
        }

        void Update()
        {
            if (_src == null) return;
            float udt = Time.unscaledDeltaTime;
            bool trueno = controller != null && controller.CarId == "trueno" && _layer[0] != null;
            if (trueno != _truenoMode) SyncMode(trueno);

            if (!active || controller == null)
            {
                _src.volume = Mathf.Lerp(_src.volume, 0f, udt * 4f);
                if (_truenoMode)
                {
                    float k = 1f - Mathf.Exp(-8f * udt);
                    for (int i = 0; i < LayerCount; i++)
                    {
                        _layerVol[i] = Mathf.Lerp(_layerVol[i], 0f, k);
                        if (_layer[i] != null) _layer[i].volume = _layerVol[i];
                    }
                    _whineVol = Mathf.Lerp(_whineVol, 0f, k);
                    if (_whine != null) _whine.volume = _whineVol;
                    _inductionVol = Mathf.Lerp(_inductionVol, 0f, k);
                    if (_induction != null) _induction.volume = _inductionVol;
                }
                if (_startSrc != null && _startT >= 0f)
                {
                    _startT = -1f;
                    _startSrc.Stop();
                }
                if (_wind != null) _wind.volume = Mathf.Lerp(_wind.volume, 0f, udt * 4f);
                return;
            }

            float thr = Mathf.Clamp01(controller.ThrottleInput);
            if (_truenoMode) UpdateTrueno(udt, thr);
            else UpdateProcedural(udt, thr);
            UpdateWind(udt);
        }

        void UpdateProcedural(float udt, float thr)
        {
            float rpm = controller.Rpm01;
            _src.pitch = 0.55f + rpm * 1.9f + thr * 0.15f;
            float targetVol = 0.10f + thr * 0.22f + rpm * 0.06f;
            _src.volume = Mathf.Lerp(_src.volume, targetVol, udt * 6f);
        }

        void UpdateTrueno(float udt, float thr)
        {
            float idleRpm = controller.IdleRpm;
            float maxRpm = controller.RedlineRpm;
            float rpm01 = Mathf.Max(controller.Rpm01, idleRpm / Mathf.Max(maxRpm, 1f)); // countdown -> idle
            float targetRpm = rpm01 * maxRpm;

            // Smooth pitch (~60 ms) and load (gentle tip-in/release) so the
            // note never wobbles with physics/input steps.
            _smoothRpm = _smoothRpm <= 0f ? targetRpm : Mathf.Lerp(_smoothRpm, targetRpm, 1f - Mathf.Exp(-16f * udt));
            _load = Mathf.Lerp(_load, thr, 1f - Mathf.Exp(-(thr > _load ? 12f : 6f) * udt));

            // Crank / idle one-shot envelope + loop layer hand-over.
            float loopIn = 1f;
            if (_startT >= 0f && _startSrc != null)
            {
                _startT += Time.deltaTime;
                float sv = _startT < StartCatch
                    ? 0.95f
                    : Mathf.Lerp(0.95f, 0f, Mathf.Clamp01((_startT - StartCatch) / (StartFadeEnd - StartCatch)));
                _startSrc.volume = sv;
                loopIn = SmoothStep01((_startT - StartCatch) / (StartFadeEnd - StartCatch));
                if (_startT >= StartFadeEnd)
                {
                    _startT = -1f;
                    _startSrc.Stop();
                    loopIn = 1f;
                }
            }

            // Gear-shift cut (brief torque-break dip in the engine note) +
            // mechanical gearbox clunk.
            int gear = controller.GearIndex;
            if (_lastGear != 0 && gear != _lastGear)
            {
                _shiftCut = 0.10f;
                PlayShiftClunk(gear > _lastGear ? 0.55f : 0.45f);
            }
            _lastGear = gear;
            if (_shiftCut > 0f) _shiftCut = Mathf.Max(0f, _shiftCut - udt);

            // Rev-limiter flutter when pinned against the redline (volume
            // chop + slight pitch bounce like the fuel-cut hitting).
            float limiter = 1f, limiterPitch = 1f;
            if (rpm01 > 0.965f)
            {
                float f = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 2f * Mathf.PI * 12f);
                limiter = 0.78f + 0.22f * f;
                limiterPitch = 0.985f + 0.015f * f;
            }

            float rpmNorm = Mathf.Clamp01((_smoothRpm - idleRpm) / Mathf.Max(maxRpm - idleRpm, 1f));
            float master = (0.13f + 0.21f * _load + 0.055f * rpmNorm) * loopIn * limiter
                           * (1f - 0.4f * Mathf.Clamp01(_shiftCut / 0.10f));

            // Log-RPM equal-power crossfade between the two neighbouring roots.
            float[] g = _gains;
            for (int i = 0; i < LayerCount; i++) g[i] = 0f;
            float rpm = _smoothRpm;
            if (rpm <= LayerRoots[0]) g[0] = 1f;
            else if (rpm >= LayerRoots[LayerCount - 1]) g[LayerCount - 1] = 1f;
            else
            {
                int i = 0;
                while (i < LayerCount - 2 && rpm >= LayerRoots[i + 1]) i++;
                float u = Mathf.Log(rpm / LayerRoots[i]) / Mathf.Log(LayerRoots[i + 1] / LayerRoots[i]);
                // Narrow crossfade window (40% of the interval) + LINEAR gains:
                // each loop's fundamental is phase-aligned to zero, so a linear
                // blend stays coherent without equal-power swelling; for most
                // of the rev range one real layer plays alone.
                const float w = 0.40f;
                float t = SmoothStep01((u - (0.5f - w * 0.5f)) / w);
                g[i] = 1f - t;
                g[i + 1] = t;
            }

            float vk = 1f - Mathf.Exp(-14f * udt);
            for (int i = 0; i < LayerCount; i++)
            {
                _layerVol[i] = Mathf.Lerp(_layerVol[i], master * g[i], vk);
                float targetPitch = Mathf.Clamp(rpm / LayerRoots[i], 0.70f, 1.45f) * limiterPitch;
                _layerPitch[i] = Mathf.Lerp(_layerPitch[i], targetPitch, vk);
                if (_layer[i] != null)
                {
                    _layer[i].volume = _layerVol[i];
                    _layer[i].pitch = _layerPitch[i];
                }
            }

            // Load low-pass: softer dark-coast to open-WOT bloom (compressed
            // range + slow smoothing so throttle taps never pump the volume).
            float targetCut = Mathf.Clamp(2800f * Mathf.Pow(4f, _load) * (0.90f + 0.20f * rpmNorm), 1800f, 15000f);
            _cutoff = Mathf.Lerp(_cutoff, targetCut, 1f - Mathf.Exp(-8f * udt));
            if (_engineFilter != null) _engineFilter.cutoffFrequency = _cutoff;

            // Transmission gear-mesh whine: pitch follows engine speed with a
            // gear-dependent mesh factor; loudest in the low gears and on
            // overrun (engine braking), extra loud in reverse (straight-cut).
            if (_whine != null)
            {
                float gearK = 18f + Mathf.Clamp(gear, 1, 5) * 2f; // 20..28
                if (controller.IsReversing) gearK *= 1.3f;
                float whineHz = (_smoothRpm / 60f) * gearK;
                float pitchTarget = Mathf.Clamp(whineHz / 1100f, 0.35f, 2.95f) * limiterPitch;
                float gearLoad = gear <= 1 ? 1f : gear == 2 ? 0.85f : gear == 3 ? 0.68f : gear == 4 ? 0.54f : 0.42f;
                float overrun = thr < 0.1f ? 0.85f : (0.45f + 0.55f * _load);
                float whineTarget = 0.038f * gearLoad * overrun
                                    * (0.25f + 0.75f * Mathf.Pow(rpmNorm, 0.7f)) * loopIn;
                if (controller.IsReversing) whineTarget *= 1.4f;
                float wk = 1f - Mathf.Exp(-10f * udt);
                _whineVol = Mathf.Lerp(_whineVol, whineTarget, wk);
                _whinePitch = Mathf.Lerp(_whinePitch, pitchTarget, wk);
                _whine.volume = _whineVol;
                _whine.pitch = _whinePitch;
            }

            // 4A-GE induction honk: resonant intake noise that swells with
            // throttle and revs (the twin-cam "bark").
            if (_induction != null)
            {
                float ramp = Mathf.Clamp01(_smoothRpm / Mathf.Max(maxRpm, 1f));
                float indTarget = 0.045f * Mathf.Pow(_load, 1.3f) * Mathf.Pow(ramp, 0.8f) * loopIn;
                float ik = 1f - Mathf.Exp(-9f * udt);
                _inductionVol = Mathf.Lerp(_inductionVol, indTarget, ik);
                _inductionPitch = Mathf.Lerp(_inductionPitch, 0.85f + 0.45f * ramp, ik);
                _induction.volume = _inductionVol;
                _induction.pitch = _inductionPitch;
            }

            // Subtle exhaust overrun crackle when lifting off at speed.
            if (_popSrc != null && _popClip != null)
            {
                if (_prevThr > 0.5f && thr < 0.2f && rpm01 > 0.50f && _smoothRpm > maxRpm * 0.45f)
                {
                    _popT = 0.55f;
                    _popCount = 0;
                    _popNext = 0.06f;
                }
                if (_popT > 0f)
                {
                    _popT -= udt;
                    _popNext -= udt;
                    if (_popNext <= 0f && _popCount < 3)
                    {
                        _popSrc.pitch = Random.Range(0.80f, 1.15f);
                        _popSrc.PlayOneShot(_popClip, Random.Range(0.08f, 0.15f));
                        _popCount++;
                        _popNext = Random.Range(0.07f, 0.16f);
                    }
                }
                _prevThr = thr;
            }
        }

        // 2 s seamless resonant intake-noise loop: white noise shaped by two
        // band-passes (520 Hz honk + 1.45 kHz bite) and a low-pass, generated
        // circularly (two periods, take the second) so the loop is steady.
        static AudioClip MakeInductionClip()
        {
            const int rate = 48000;
            const int len = rate * 2;
            var rnd = new System.Random(90210);
            // Biquad band-pass 520 Hz Q0.9, band-pass 1450 Hz Q1.6, low-pass 3200 Hz Q0.7
            void CoeffBand(float f0, float q, out float b0, out float b1, out float b2, out float a1, out float a2)
            {
                float w0 = 2f * Mathf.PI * f0 / rate;
                float alpha = Mathf.Sin(w0) / (2f * q);
                float a0 = 1f + alpha;
                b0 = alpha / a0; b1 = 0f; b2 = -alpha / a0;
                a1 = -2f * Mathf.Cos(w0) / a0; a2 = (1f - alpha) / a0;
            }
            CoeffBand(520f, 0.9f, out float b0a, out float b1a, out float b2a, out float a1a, out float a2a);
            CoeffBand(1450f, 1.6f, out float b0b, out float b1b, out float b2b, out float a1b, out float a2b);
            float w0l = 2f * Mathf.PI * 3200f / rate;
            float al = Mathf.Sin(w0l) / (2f * 0.7f);
            float a0l = 1f + al;
            float b0l = (1f - Mathf.Cos(w0l)) * 0.5f / a0l, b1l = (1f - Mathf.Cos(w0l)) / a0l, b2l = b0l;
            float a1l = -2f * Mathf.Cos(w0l) / a0l, a2l = (1f - al) / a0l;

            var data = new float[len];
            float za1 = 0, za2 = 0, xa1 = 0, xa2 = 0;
            float zb1 = 0, zb2 = 0, xb1 = 0, xb2 = 0;
            float zl1 = 0, zl2 = 0, xl1 = 0, xl2 = 0;
            for (int pass = 0; pass < 2; pass++)
            {
                var noise = new float[len];
                var lrnd = new System.Random(90210);
                for (int i = 0; i < len; i++) noise[i] = (float)(lrnd.NextDouble() * 2.0 - 1.0);
                for (int i = 0; i < len; i++)
                {
                    float x = noise[i];
                    // bandpass A (transposed direct form II)
                    float ya = b0a * x + za1;
                    za1 = b1a * x - a1a * ya + za2;
                    za2 = b2a * x - a2a * ya;
                    // bandpass B
                    float yb = b0b * x + zb1;
                    zb1 = b1b * x - a1b * yb + zb2;
                    zb2 = b2b * x - a2b * yb;
                    // lowpass on combined
                    float xl = ya + 0.55f * yb;
                    float yl = b0l * xl + zl1;
                    zl1 = b1l * xl - a1l * yl + zl2;
                    zl2 = b2l * xl - a2l * yl;
                    if (pass == 1) data[i] = yl;
                }
            }
            // normalize to rms 0.25
            float rms = 0; for (int i = 0; i < len; i++) rms += data[i] * data[i];
            rms = Mathf.Sqrt(rms / len);
            float g = rms > 1e-5f ? 0.25f / rms : 1f;
            for (int i = 0; i < len; i++) data[i] = Mathf.Clamp(data[i] * g, -1f, 1f);
            var clip = AudioClip.Create("InductionHonk", len, 1, rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        // Short exhaust pop for overrun crackle.
        static AudioClip MakePopClip()
        {
            const int rate = 48000;
            const int len = (int)(0.14f * rate);
            var data = new float[len];
            var rnd = new System.Random(777);
            float lp = 0f, phase = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = i / (float)rate;
                float white = (float)(rnd.NextDouble() * 2.0 - 1.0);
                lp = 0.35f * lp + 0.65f * white;
                float burst = lp * Mathf.Exp(-t * 55f);
                float f = 165f - 500f * t; if (f < 60f) f = 60f;
                phase += 2f * Mathf.PI * f / rate;
                float thump = Mathf.Sin(phase) * Mathf.Exp(-t * 40f);
                data[i] = Mathf.Clamp((burst * 0.7f + thump * 0.5f) * 0.6f, -1f, 1f);
            }
            var clip = AudioClip.Create("ExhaustPop", len, 1, rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        void PlayShiftClunk(float vol)
        {
            if (_mechSrc == null || _clunkClip == null) return;
            _mechSrc.pitch = Random.Range(0.92f, 1.08f);
            _mechSrc.PlayOneShot(_clunkClip, vol);
        }

        // 1 s seamless narrow-band gear whine (fundamental 1100 Hz = integer
        // cycles per loop, plus harmonics and a 37 Hz roughness AM), pitched
        // at runtime to the gear-mesh frequency.
        static AudioClip MakeGearWhineClip()
        {
            const int rate = 48000;
            const int len = rate;
            var data = new float[len];
            for (int i = 0; i < len; i++)
            {
                float t = i / (float)rate;
                float w = 2f * Mathf.PI * t;
                float s = Mathf.Sin(w * 1100f) * 0.55f
                        + Mathf.Sin(w * 2200f + 0.3f) * 0.26f
                        + Mathf.Sin(w * 3300f + 1.1f) * 0.11f
                        + Mathf.Sin(w * 4400f + 2.0f) * 0.05f;
                s *= 1f + 0.16f * Mathf.Sin(w * 37f);
                data[i] = Mathf.Clamp(s * 0.5f, -1f, 1f);
            }
            var clip = AudioClip.Create("GearWhine", len, 1, rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        // Short mechanical shift clunk: decaying low thump + gear-tooth click
        // with a second smaller engagement tap ~50 ms later.
        static AudioClip MakeShiftClunkClip()
        {
            const int rate = 48000;
            const int len = (int)(0.20f * rate);
            var data = new float[len];
            var rnd = new System.Random(4242);
            float phase = 0f, lp = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = i / (float)rate;
                float f = 115f - 320f * t;
                if (f < 48f) f = 48f;
                phase += 2f * Mathf.PI * f / rate;
                float env = Mathf.Exp(-t * 34f);
                float thump = Mathf.Sin(phase) * env;
                float white = (float)(rnd.NextDouble() * 2.0 - 1.0);
                lp = 0.55f * lp + 0.45f * white;
                float click = lp * Mathf.Exp(-t * 140f) * 0.8f;
                float tap = 0f;
                if (t > 0.05f)
                {
                    float dt = t - 0.05f;
                    tap = (Mathf.Sin(2f * Mathf.PI * 420f * dt) * 0.35f + lp * 0.5f) * Mathf.Exp(-dt * 90f);
                }
                data[i] = Mathf.Clamp((thump * 0.85f + click * 0.55f + tap * 0.5f) * 0.55f, -1f, 1f);
            }
            var clip = AudioClip.Create("ShiftClunk", len, 1, rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        readonly float[] _gains = new float[LayerCount];

        void UpdateWind(float udt)
        {
            if (_wind == null) return;
            // Wind rush: felt from ~60 km/h, strong by ~110 km/h (80 km/h
            // already audible) — volume, pitch and brightness all rise
            // with speed, like air over the car in real life.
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
            _wind.volume = Mathf.Lerp(_wind.volume, windVol, udt * 3f);
            _wind.pitch = 0.75f + 0.8f * wind01;
            if (_windFilter != null) _windFilter.cutoffFrequency = 500f + 2200f * wind01;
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
