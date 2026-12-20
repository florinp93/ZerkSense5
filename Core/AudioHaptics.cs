namespace ZerkSense5;

sealed class AudioHaptics : IHapticsSource
{
    const int Decimation = LoopbackCapture.SampleRate / HapticsMixer.Rate;
    const double CarrierHz = 90;
    const int RingSize = HapticsMixer.Rate / 5;
    const int TargetLatency = HapticsMixer.Rate * 30 / 1000;
    public const int MaxIntensity = 200;
    const double HitRelease = 30, HitAverage = 300, HitMargin = 1.15, HitBoost = 2.5;
    public const double FullRangeLow = 30, FullRangeHigh = 1300;
    const double ShapedGain = 6, FullRangeGain = 2, FullRangeRelease = 60;

    readonly Config _cfg;
    readonly HapticsMixer _mixer;
    readonly Biquad[] _lowL = [new(), new()], _lowR = [new(), new()];
    readonly Biquad[] _fullL = FullRangeChain(), _fullR = FullRangeChain();
    readonly Hits _hitsL = new(), _hitsR = new();
    double _envL, _envR, _carrier;
    int _decimate;
    float _cutoff;

    readonly float[] _ringL = new float[RingSize], _ringR = new float[RingSize];
    int _read, _write, _count;
    readonly object _lock = new();

    public AudioHaptics(Config cfg, HapticsMixer mixer)
    {
        _cfg = cfg;
        _mixer = mixer;
        mixer.Add(this);
    }

    public volatile bool Enabled;

    public volatile bool Suppressed;

    public float Level { get; private set; }

    public bool Active
    {
        get
        {
            if (!Enabled || Suppressed) return false;
            lock (_lock) return _count > 0;
        }
    }

    public void Feed(ReadOnlySpan<float> frames)
    {
        if (!Enabled) return;
        UpdateFilters();
        double attack = Coef(3), release = Coef(Math.Clamp(_cfg.Now.AudioHapticsSmoothness, 20, 400));
        double gate = _cfg.Now.AudioHapticsGate / 100.0 * 0.1;
        double intensity = _cfg.Now.AudioHapticsIntensity / 100.0;
        bool hitsOnly = _cfg.Now.AudioHapticsHitsOnly;
        int n = frames.Length / 2;
        float level;
        lock (_lock)
        {
            level = _cfg.Now.AudioHapticsFullRange
                ? FeedFullRange(frames, n, gate, intensity * FullRangeGain, attack, Coef(FullRangeRelease))
                : FeedShaped(frames, n, gate, intensity * ShapedGain, attack, release, hitsOnly);
            while (_count > TargetLatency * 2)
            {
                _read = (_read + 1) % RingSize;
                _count--;
            }
        }
        Level = level;
        if (level > 0) _mixer.Wake();
    }

    float FeedShaped(ReadOnlySpan<float> frames, int n, double gate, double gain, double attack, double release, bool hitsOnly)
    {
        double hitRelease = Coef(HitRelease), average = Coef(HitAverage);
        float level = 0;
        for (int i = 0; i < n; i++)
        {
            double l = Math.Abs(_lowL[1].Run(_lowL[0].Run(frames[i * 2])));
            double r = Math.Abs(_lowR[1].Run(_lowR[0].Run(frames[i * 2 + 1])));
            if (hitsOnly)
            {
                l = _hitsL.Run(l, attack, hitRelease, average);
                r = _hitsR.Run(r, attack, hitRelease, average);
            }
            _envL = Follow(_envL, l, attack, release);
            _envR = Follow(_envR, r, attack, release);
            if (++_decimate < Decimation) continue;
            _decimate = 0;

            double carrier = Math.Sin(_carrier);
            _carrier = (_carrier + 2 * Math.PI * CarrierHz / HapticsMixer.Rate) % (2 * Math.PI);
            float outL = (float)Math.Min(1.0, Gate(_envL, gate) * gain);
            float outR = (float)Math.Min(1.0, Gate(_envR, gate) * gain);
            level = Math.Max(level, Math.Max(outL, outR));
            Write((float)(outL * carrier), (float)(outR * carrier));
        }
        return level;
    }

    float FeedFullRange(ReadOnlySpan<float> frames, int n, double gate, double gain, double attack, double release)
    {
        float level = 0;
        for (int i = 0; i < n; i++)
        {
            double l = Band(_fullL, frames[i * 2]);
            double r = Band(_fullR, frames[i * 2 + 1]);
            _envL = Follow(_envL, Math.Abs(l), attack, release);
            _envR = Follow(_envR, Math.Abs(r), attack, release);
            if (++_decimate < Decimation) continue;
            _decimate = 0;

            float outL = (float)Math.Tanh(l * gain * Open(_envL, gate));
            float outR = (float)Math.Tanh(r * gain * Open(_envR, gate));
            level = Math.Max(level, Math.Max(Math.Abs(outL), Math.Abs(outR)));
            Write(outL, outR);
        }
        return level;
    }

    static double Band(Biquad[] chain, double x)
    {
        foreach (var b in chain) x = b.Run(x);
        return x;
    }

    static double Open(double env, double threshold) =>
        threshold <= 0 ? 1 : Math.Clamp((env - threshold) / threshold, 0, 1);

    static Biquad[] FullRangeChain()
    {
        var chain = new Biquad[] { new(), new(), new(), new(), new() };
        chain[0].HighPass(FullRangeLow, LoopbackCapture.SampleRate);
        for (int i = 1; i < chain.Length; i++) chain[i].LowPass(FullRangeHigh, LoopbackCapture.SampleRate);
        return chain;
    }

    static double Gate(double env, double threshold) => env <= threshold ? 0 : env - threshold;

    static double Follow(double env, double x, double attack, double release) =>
        x > env ? env + (x - env) * attack : env + (x - env) * release;

    static double Coef(double ms) => 1 - Math.Exp(-1000.0 / (ms * LoopbackCapture.SampleRate));

    void Write(float l, float r)
    {
        _ringL[_write] = l;
        _ringR[_write] = r;
        _write = (_write + 1) % RingSize;
        if (_count < RingSize) _count++;
        else _read = (_read + 1) % RingSize;
    }

    public void Render(Span<float> left, Span<float> right)
    {
        lock (_lock)
        {
            for (int i = 0; i < left.Length && _count > 0; i++)
            {
                left[i] += _ringL[_read];
                right[i] += _ringR[_read];
                _read = (_read + 1) % RingSize;
                _count--;
            }
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _count = _read = _write = 0;
            _envL = _envR = 0;
            _hitsL.Reset();
            _hitsR.Reset();
            foreach (var b in _lowL.Concat(_lowR).Concat(_fullL).Concat(_fullR)) b.Clear();
        }
        Level = 0;
    }

    internal sealed class Hits
    {
        double _fast, _slow;

        public double Run(double x, double attack, double release, double average)
        {
            _fast = Follow(_fast, x, attack, release);
            _slow += (_fast - _slow) * average;
            return Math.Max(0, _fast - _slow * HitMargin) * HitBoost;
        }

        public void Reset() => _fast = _slow = 0;
    }

    void UpdateFilters()
    {
        float cutoff = Math.Clamp(_cfg.Now.AudioHapticsCutoff, 30, 250);
        if (cutoff == _cutoff) return;
        _cutoff = cutoff;
        foreach (var b in _lowL.Concat(_lowR)) b.LowPass(cutoff, LoopbackCapture.SampleRate);
    }

    sealed class Biquad
    {
        double _b0, _b1, _b2, _a1, _a2, _z1, _z2;

        public void LowPass(double hz, double rate)
        {
            double w = 2 * Math.PI * hz / rate, cos = Math.Cos(w), alpha = Math.Sin(w) / (2 * Math.Sqrt(0.5));
            double a0 = 1 + alpha;
            _b0 = (1 - cos) / 2 / a0;
            _b1 = (1 - cos) / a0;
            _b2 = _b0;
            _a1 = -2 * cos / a0;
            _a2 = (1 - alpha) / a0;
        }

        public void HighPass(double hz, double rate)
        {
            double w = 2 * Math.PI * hz / rate, cos = Math.Cos(w), alpha = Math.Sin(w) / (2 * Math.Sqrt(0.5));
            double a0 = 1 + alpha;
            _b0 = (1 + cos) / 2 / a0;
            _b1 = -(1 + cos) / a0;
            _b2 = _b0;
            _a1 = -2 * cos / a0;
            _a2 = (1 - alpha) / a0;
        }

        public void Clear() => _z1 = _z2 = 0;

        public double Run(double x)
        {
            double y = _b0 * x + _z1;
            _z1 = _b1 * x - _a1 * y + _z2;
            _z2 = _b2 * x - _a2 * y;
            return y;
        }
    }
}
