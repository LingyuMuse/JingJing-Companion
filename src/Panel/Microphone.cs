using System.IO;
using System.Runtime.InteropServices;

namespace Companion;

internal static class SpeechAudio
{
    internal const int Rate = 16000;
    internal const int Seconds = 15;
    internal const int MaxBytes = Rate * 2 * Seconds;

    // Reject taps and quiet rooms before either provider can be billed. Count active 20 ms frames.
    internal static byte[] Encode(ReadOnlySpan<byte> pcm)
    {
        if (pcm.Length < Rate / 2 || pcm.Length > MaxBytes || pcm.Length % 2 != 0)
            throw new Hint("请按住说话至少 0.25 秒，最长 15 秒。");
        var samples = MemoryMarshal.Cast<byte, short>(pcm);
        const int frame = Rate / 50;
        int active = 0, first = -1, end = 0;
        for (int i = 0; i + frame <= samples.Length; i += frame)
        {
            long energy = 0;
            foreach (long value in samples.Slice(i, frame)) energy += value * value;
            if (energy < 150L * 150 * frame) continue;
            if (first < 0) first = i;
            end = i + frame;
            active++;
        }
        if (active < 6) throw new Hint("没有检测到足够的声音，未发送。");
        int start = Math.Max(0, first - frame * 10);
        pcm = pcm[(start * 2)..(Math.Min(samples.Length, end + frame * 12) * 2)];
        byte[] wav = new byte[44 + pcm.Length];
        using var writer = new BinaryWriter(new MemoryStream(wav));
        writer.Write("RIFF"u8);
        writer.Write(pcm.Length + 36);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(Rate);
        writer.Write(Rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(pcm.Length);
        writer.Write(pcm);
        return wav;
    }
}

// One bounded WinMM buffer. No audio device is open while idle.
internal sealed class Microphone : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct Format
    {
        public ushort Tag, Channels;
        public uint Rate, BytesPerSec;
        public ushort Align, Bits, Extra;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Header
    {
        public nint Data;
        public uint Length, Recorded;
        public nuint User;
        public uint Flags, Loops;
        public nint Next, Reserved;
    }
    [DllImport("winmm.dll")] static extern uint waveInOpen(out nint device, uint id, ref Format format, nint cb, nint user, uint flags);
    [DllImport("winmm.dll")] static extern uint waveInPrepareHeader(nint device, nint header, uint size);
    [DllImport("winmm.dll")] static extern uint waveInAddBuffer(nint device, nint header, uint size);
    [DllImport("winmm.dll")] static extern uint waveInStart(nint device);
    [DllImport("winmm.dll")] static extern uint waveInStop(nint device);
    [DllImport("winmm.dll")] static extern uint waveInReset(nint device);
    [DllImport("winmm.dll")] static extern uint waveInUnprepareHeader(nint device, nint header, uint size);
    [DllImport("winmm.dll")] static extern uint waveInClose(nint device);

    static readonly uint Size = (uint)Marshal.SizeOf<Header>();
    nint device, header;
    readonly byte[] samples = new byte[SpeechAudio.MaxBytes];
    GCHandle pin;
    bool prepared;

    static void Check(uint status)
    {
        if (status != 0) throw new Hint($"麦克风不可用（{status}），请检查默认输入设备和桌面应用权限。");
    }

    internal Microphone()
    {
        var format = new Format { Tag = 1, Channels = 1, Rate = SpeechAudio.Rate, BytesPerSec = SpeechAudio.Rate * 2, Align = 2, Bits = 16 };
        Check(waveInOpen(out device, uint.MaxValue, ref format, 0, 0, 0));
        try
        {
            header = Marshal.AllocHGlobal((int)Size);
            pin = GCHandle.Alloc(samples, GCHandleType.Pinned);
            Marshal.StructureToPtr(new Header { Data = pin.AddrOfPinnedObject(), Length = (uint)samples.Length }, header, false);
            Check(waveInPrepareHeader(device, header, Size));
            prepared = true;
            Check(waveInAddBuffer(device, header, Size));
            Check(waveInStart(device));
        }
        catch { Dispose(); throw; }
    }

    internal byte[] Finish()
    {
        if (device == 0) throw new Hint("录音已取消。");
        try
        {
            Check(waveInStop(device));
            Check(waveInReset(device));
            int count = checked((int)Marshal.PtrToStructure<Header>(header).Recorded);
            return SpeechAudio.Encode(samples.AsSpan(0, count));
        }
        finally { Dispose(); }
    }

    public void Dispose()
    {
        if (device == 0) return;
        waveInReset(device);
        if (prepared && waveInUnprepareHeader(device, header, Size) != 0) return;
        waveInClose(device);
        device = 0;
        if (header != 0) Marshal.FreeHGlobal(header);
        if (pin.IsAllocated) pin.Free();
        Array.Clear(samples);
    }
}

