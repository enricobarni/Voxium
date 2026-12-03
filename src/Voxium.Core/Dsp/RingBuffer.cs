namespace Voxium.Core.Dsp;

/// <summary>Ring buffer de floats lock-free para 1 produtor e 1 consumidor (threads de áudio).</summary>
public sealed class RingBuffer
{
    private readonly float[] _data;
    private readonly int _mask;
    private long _write; // só o produtor escreve
    private long _read;  // só o consumidor escreve
    private long _overruns;

    public RingBuffer(int minCapacity)
    {
        int cap = 1;
        while (cap < minCapacity) cap <<= 1;
        _data = new float[cap];
        _mask = cap - 1;
    }

    public int Capacity => _data.Length;
    public int Count => (int)(Volatile.Read(ref _write) - Volatile.Read(ref _read));
    public long Overruns => Interlocked.Read(ref _overruns);

    /// <summary>Escreve; se não couber, descarta o excesso (conta overrun) — nunca bloqueia.</summary>
    public int Write(ReadOnlySpan<float> src)
    {
        long w = _write, r = Volatile.Read(ref _read);
        int free = _data.Length - (int)(w - r);
        int n = Math.Min(free, src.Length);
        if (n < src.Length) Interlocked.Increment(ref _overruns);
        for (int i = 0; i < n; i++) _data[(int)((w + i) & _mask)] = src[i];
        Volatile.Write(ref _write, w + n);
        return n;
    }

    public int Read(Span<float> dst)
    {
        long r = _read, w = Volatile.Read(ref _write);
        int n = Math.Min((int)(w - r), dst.Length);
        for (int i = 0; i < n; i++) dst[i] = _data[(int)((r + i) & _mask)];
        Volatile.Write(ref _read, r + n);
        return n;
    }

    /// <summary>Descarta amostras antigas (consumidor) — usado para limitar latência acumulada.</summary>
    public int Skip(int n)
    {
        long r = _read, w = Volatile.Read(ref _write);
        n = Math.Min(n, (int)(w - r));
        Volatile.Write(ref _read, r + n);
        return n;
    }
}
