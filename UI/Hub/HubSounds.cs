using System.Runtime.InteropServices;

namespace ZerkSense5.UI.Hub;

static class HubSounds
{
    [DllImport("winmm.dll", SetLastError = true)] static extern bool PlaySound(nint sound, nint module, uint flags);

    const uint SndAsync = 0x0001, SndNoDefault = 0x0002, SndMemory = 0x0004;
    const int Rate = 44100;

    public enum Cue { Move, Select, Back, Page }

    static readonly nint MoveSound = Pin(Build((1320, 0.018, 0.10)));
    static readonly nint SelectSound = Pin(Build((880, 0.035, 0.12), (1320, 0.05, 0.12)));
    static readonly nint BackSound = Pin(Build((1100, 0.035, 0.11), (740, 0.05, 0.11)));
    static readonly nint PageSound = Pin(Build((660, 0.04, 0.11)));

    static nint Pin(byte[] wave)
    {
        nint memory = Marshal.AllocHGlobal(wave.Length);
        Marshal.Copy(wave, 0, memory, wave.Length);
        return memory;
    }

    public static Func<bool> Enabled { get; set; } = () => true;

    public static void Play(Cue cue)
    {
        if (!Enabled()) return;
        PlaySound(cue switch
        {
            Cue.Select => SelectSound,
            Cue.Back => BackSound,
            Cue.Page => PageSound,
            _ => MoveSound,
        }, 0, SndAsync | SndMemory | SndNoDefault);
    }

    static byte[] Build(params (double Hz, double Seconds, double Volume)[] notes)
    {
        var samples = new List<short>();
        foreach (var (hz, seconds, volume) in notes)
        {
            int count = (int)(Rate * seconds);
            int attack = Math.Max(1, Rate / 1000);
            for (int i = 0; i < count; i++)
            {
                double t = (double)i / Rate;
                double envelope = Math.Min(1, (double)i / attack) * Math.Exp(-5.0 * i / count);
                double value = Math.Sin(2 * Math.PI * hz * t) * envelope * volume;
                samples.Add((short)(value * short.MaxValue));
            }
        }
        int dataBytes = samples.Count * 2;
        using var stream = new MemoryStream(44 + dataBytes);
        using var w = new BinaryWriter(stream);
        w.Write("RIFF"u8);
        w.Write(36 + dataBytes);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(Rate);
        w.Write(Rate * 2);
        w.Write((short)2);
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(dataBytes);
        foreach (var s in samples) w.Write(s);
        return stream.ToArray();
    }
}
