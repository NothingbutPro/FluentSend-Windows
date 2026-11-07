using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FluentSend.Core.Voice;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace FluentSend.Desktop.Services;

internal sealed class WindowsMicrophoneCapture : IMicrophoneCapture
{
    private const int EndpointNotFound = unchecked((int)0x80070490);
    private const int AccessDenied = unchecked((int)0x80070005);
    private int _recording;

    public string? DefaultInputName()
    {
        try
        {
            using var devices = new MMDeviceEnumerator();
            using var device = devices.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
            return device.FriendlyName;
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public Task<VoiceClip> RecordAsync(Action<string> started, CancellationToken stop)
        => RecordAsync(started, null, stop);

    public async Task<VoiceClip> RecordAsync(Action<string> started, Action<ReadOnlySpan<byte>>? observePcm,
        CancellationToken stop)
    {
        if (Interlocked.CompareExchange(ref _recording, 1, 0) != 0)
            throw new VoiceCaptureException(VoiceFailure.DeviceUnavailable);
        try { return await Task.Run(() => Record(started, observePcm, stop), stop).ConfigureAwait(false); }
        finally { Volatile.Write(ref _recording, 0); }
    }

    private static VoiceClip Record(Action<string> started, Action<ReadOnlySpan<byte>>? observePcm, CancellationToken stop)
    {
        byte[]? samples = new byte[VoiceClip.MaxBytes];
        try
        {
            var length = Capture(samples, started, observePcm, stop);
            var clip = new VoiceClip(samples, length);
            samples = null;
            return clip;
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException)
        {
            throw new VoiceCaptureException(error.HResult switch
            {
                EndpointNotFound => VoiceFailure.NoDevice,
                AccessDenied => VoiceFailure.PermissionDenied,
                _ => VoiceFailure.DeviceUnavailable
            });
        }
        finally
        {
            if (samples is not null) CryptographicOperations.ZeroMemory(samples);
        }
    }

    private static int Capture(byte[] samples, Action<string> started, Action<ReadOnlySpan<byte>>? observePcm,
        CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        using var devices = new MMDeviceEnumerator();
        using var device = devices.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
        using var client = device.AudioClient;
        client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.AutoConvertPcm |
            AudioClientStreamFlags.SrcDefaultQuality, 1_000_000, 0,
            new WaveFormat(VoiceClip.SampleRate, 16, 1), Guid.Empty);
        var packets = client.AudioCaptureClient;
        var length = 0;
        var inputName = device.FriendlyName;
        stop.ThrowIfCancellationRequested();
        client.Start();
        try
        {
            started(inputName);
            while (!stop.IsCancellationRequested && length < samples.Length)
            {
                if (packets.GetNextPacketSize() == 0)
                {
                    stop.WaitHandle.WaitOne(20);
                    continue;
                }

                var previousLength = length;
                var packet = packets.GetBuffer(out var frames, out var flags);
                try
                {
                    var count = Math.Min(checked(frames * VoiceClip.BytesPerFrame), samples.Length - length);
                    if ((flags & AudioClientBufferFlags.Silent) == 0)
                        Marshal.Copy(packet, samples, length, count);
                    length += count;
                }
                finally
                {
                    packets.ReleaseBuffer(frames);
                }
                if (!stop.IsCancellationRequested)
                    observePcm?.Invoke(samples.AsSpan(previousLength, length - previousLength));
            }
        }
        finally
        {
            client.Stop();
        }

        return length;
    }
}
