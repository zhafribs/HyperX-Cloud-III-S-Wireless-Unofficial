using System.Buffers.Binary;

namespace Ungenuity.Audio.Linux;

/// <summary>
/// Converts raw float32 mono PCM chunks from <c>parec</c> into the same perceptual meter
/// scalar (0..1) that the Windows backend reports for the headset microphone.
/// </summary>
public static class LinuxMicLevel
{
    public static float ComputeMeterLevel(ReadOnlySpan<byte> float32LittleEndianBytes)
    {
        float peak = 0.0f;
        for (int offset = 0; offset + 4 <= float32LittleEndianBytes.Length; offset += 4)
        {
            float sample = BinaryPrimitives.ReadSingleLittleEndian(float32LittleEndianBytes.Slice(offset, 4));
            if (float.IsNaN(sample) || float.IsInfinity(sample))
            {
                continue;
            }

            float abs = MathF.Abs(sample);
            if (abs > peak)
            {
                peak = abs;
            }
        }

        return LinearToMeterScalar(peak);
    }

    public static float LinearToMeterScalar(float linearPeak)
    {
        if (float.IsNaN(linearPeak) || float.IsInfinity(linearPeak) || linearPeak <= 0.0015f)
        {
            return 0.0f;
        }

        float clamped = Math.Clamp(linearPeak, 0.0f, 1.0f);
        double db = 20.0 * Math.Log10(clamped);
        if (db <= -48.0)
        {
            return 0.0f;
        }

        if (db < -24.0)
        {
            return (float)(0.25 * ((db + 48.0) / 24.0));
        }

        if (db < -12.0)
        {
            return (float)(0.25 + 0.25 * ((db + 24.0) / 12.0));
        }

        if (db < -6.0)
        {
            return (float)(0.50 + 0.22 * ((db + 12.0) / 6.0));
        }

        if (db < -3.0)
        {
            return (float)(0.72 + 0.13 * ((db + 6.0) / 3.0));
        }

        return (float)Math.Clamp(0.85 + 0.15 * ((db + 3.0) / 3.0), 0.0, 1.0);
    }
}
