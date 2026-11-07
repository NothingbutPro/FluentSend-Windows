using System.Buffers.Binary;

namespace FluentSend.Core.Voice;

internal sealed class VoiceWaveform
{
    internal const int BarCount = 24;
    private const int FramesPerBar = VoiceClip.SampleRate / 50; // 20 ms
    private readonly Lock _gate = new();
    private readonly float[] _levels = new float[BarCount];
    private int _nextBar;
    private int _frames;
    private int _peak;

    internal void Observe(ReadOnlySpan<byte> pcm)
    {
        lock (_gate)
        {
            for (var offset = 0; offset + VoiceClip.BytesPerFrame <= pcm.Length; offset += VoiceClip.BytesPerFrame)
            {
                var sample = BinaryPrimitives.ReadInt16LittleEndian(pcm[offset..]);
                _peak = Math.Max(_peak, Math.Abs((int)sample));
                if (++_frames < FramesPerBar) continue;

                _levels[_nextBar] = _peak / 32768f;
                _nextBar = (_nextBar + 1) % BarCount;
                _frames = 0;
                _peak = 0;
            }
        }
    }

    internal void CopyLevels(Span<float> destination)
    {
        lock (_gate)
        {
            var count = Math.Min(destination.Length, BarCount);
            var oldest = (_nextBar + BarCount - count) % BarCount;
            var latest = destination[^count..];
            for (var index = 0; index < count; index++)
                latest[index] = _levels[(oldest + index) % BarCount];
        }
    }
}
