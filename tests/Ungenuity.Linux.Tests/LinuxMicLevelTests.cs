using System.Buffers.Binary;
using Ungenuity.Audio.Linux;

namespace Ungenuity.Linux.Tests;

public sealed class LinuxMicLevelTests
{
    [Fact]
    public void SilenceReturnsZero()
    {
        byte[] buffer = new byte[4 * 256];
        Assert.Equal(0.0f, LinuxMicLevel.ComputeMeterLevel(buffer));
    }

    [Fact]
    public void FullScaleSineReturnsFullMeter()
    {
        byte[] buffer = BuildFloatBuffer(Enumerable.Range(0, 256).Select(i => MathF.Sin(i * 0.2f)));

        float level = LinuxMicLevel.ComputeMeterLevel(buffer);

        Assert.InRange(level, 0.99f, 1.0f);
    }

    [Fact]
    public void HalfScaleSineReturnsHighMeter()
    {
        byte[] buffer = BuildFloatBuffer(Enumerable.Range(0, 256).Select(i => 0.5f * MathF.Sin(i * 0.2f)));

        float level = LinuxMicLevel.ComputeMeterLevel(buffer);

        Assert.True(level > 0.65f, $"Expected high level for 0.5 amplitude, got {level}");
        Assert.True(level < 0.9f, $"Expected non-clipped level for 0.5 amplitude, got {level}");
    }

    [Fact]
    public void NonFiniteSamplesAreIgnored()
    {
        byte[] buffer = new byte[12];
        BinaryPrimitives.WriteSingleLittleEndian(buffer.AsSpan(0, 4), float.NaN);
        BinaryPrimitives.WriteSingleLittleEndian(buffer.AsSpan(4, 4), float.PositiveInfinity);
        BinaryPrimitives.WriteSingleLittleEndian(buffer.AsSpan(8, 4), 0.25f);

        float level = LinuxMicLevel.ComputeMeterLevel(buffer);

        Assert.True(level > 0.0f);
        Assert.True(level < 1.0f);
    }

    private static byte[] BuildFloatBuffer(IEnumerable<float> samples)
    {
        float[] sampleArray = samples.ToArray();
        byte[] buffer = new byte[sampleArray.Length * 4];
        for (int i = 0; i < sampleArray.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(buffer.AsSpan(i * 4, 4), sampleArray[i]);
        }

        return buffer;
    }
}
