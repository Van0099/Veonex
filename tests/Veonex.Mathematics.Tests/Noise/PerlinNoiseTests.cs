using System.Collections.Concurrent;
using Veonex.Mathematics;
using Xunit;

namespace Veonex.Mathematics.Tests;

[Collection(PerlinNoiseCollection.Name)]
public sealed class PerlinNoiseTests
{
    public PerlinNoiseTests()
    {
        PerlinNoise.Initialize(42);
    }

    [Fact]
    public void Noise2D_ReturnsZeroAtIntegerLatticePoints()
    {
        for (var x = -8; x <= 8; x++)
        for (var y = -8; y <= 8; y++)
            Assert.Equal(0.0, PerlinNoise.Noise2D(x, y));
    }

    [Fact]
    public void Noise3D_ReturnsZeroAtIntegerLatticePoints()
    {
        for (var x = -4; x <= 4; x++)
        for (var y = -4; y <= 4; y++)
        for (var z = -4; z <= 4; z++)
            Assert.Equal(0.0, PerlinNoise.Noise3D(x, y, z));
    }

    [Fact]
    public void Noise2D_IsFiniteAndVariesAcrossSpace()
    {
        var values = new HashSet<double>();
        for (var y = 0; y < 16; y++)
        for (var x = 0; x < 16; x++)
        {
            var value = PerlinNoise.Noise2D(x * 0.137 + 0.21, y * 0.193 + 0.17);
            Assert.True(double.IsFinite(value));
            values.Add(Math.Round(value, 10));
        }

        Assert.True(values.Count > 32, $"Expected varied samples, got {values.Count} distinct rounded values.");
    }

    [Fact]
    public void Noise3D_IsFiniteAndVariesAcrossSpace()
    {
        var values = new HashSet<double>();
        for (var z = 0; z < 8; z++)
        for (var y = 0; y < 8; y++)
        for (var x = 0; x < 8; x++)
        {
            var value = PerlinNoise.Noise3D(x * 0.173 + 0.11, y * 0.137 + 0.19, z * 0.197 + 0.23);
            Assert.True(double.IsFinite(value));
            values.Add(Math.Round(value, 10));
        }

        Assert.True(values.Count > 32, $"Expected varied samples, got {values.Count} distinct rounded values.");
    }

    [Fact]
    public void Noise_IsPeriodicAcrossPermutationPeriod()
    {
        var samples2D = new[] { (0.125, 0.75), (-12.375, 8.625), (255.25, -255.75), (1024.125, -2048.25) };
        foreach (var (x, y) in samples2D)
            MathTestHelpers.Near(PerlinNoise.Noise2D(x, y), PerlinNoise.Noise2D(x + 256.0, y - 512.0), 1e-10, 1e-10);

        var samples3D = new[] { (0.125, 0.75, -0.5), (-12.375, 8.625, 17.25), (255.25, -255.75, 31.5) };
        foreach (var (x, y, z) in samples3D)
            MathTestHelpers.Near(PerlinNoise.Noise3D(x, y, z), PerlinNoise.Noise3D(x + 256.0, y - 512.0, z + 768.0), 1e-10, 1e-10);
    }

    [Fact]
    public void Noise_IsContinuousAcrossLatticeBoundaries()
    {
        const double epsilon = 1e-7;
        var left2D = PerlinNoise.Noise2D(1.0 - epsilon, 0.37);
        var right2D = PerlinNoise.Noise2D(1.0 + epsilon, 0.37);
        Assert.True(Math.Abs(left2D - right2D) < 1e-5);

        var left3D = PerlinNoise.Noise3D(1.0 - epsilon, 0.37, -0.21);
        var right3D = PerlinNoise.Noise3D(1.0 + epsilon, 0.37, -0.21);
        Assert.True(Math.Abs(left3D - right3D) < 1e-5);
    }

    [Fact]
    public void Initialize_ReproducesSameSamplesForSameSeed()
    {
        PerlinNoise.Initialize(123456);
        var first2D = PerlinNoise.Noise2D(12.345, -67.89);
        var first3D = PerlinNoise.Noise3D(12.345, -67.89, 0.123);

        PerlinNoise.Initialize(123456);
        Assert.Equal(first2D, PerlinNoise.Noise2D(12.345, -67.89));
        Assert.Equal(first3D, PerlinNoise.Noise3D(12.345, -67.89, 0.123));
    }

    [Fact]
    public void Initialize_ChangesNoiseStateForDifferentSeeds()
    {
        PerlinNoise.Initialize(1);
        var first = PerlinNoise.Noise2D(0.271, 0.619);
        PerlinNoise.Initialize(2);
        var second = PerlinNoise.Noise2D(0.271, 0.619);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Noise_RejectsNonFiniteCoordinates()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PerlinNoise.Noise2D(double.NaN, 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PerlinNoise.Noise2D(0.0, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => PerlinNoise.Noise3D(0.0, double.NegativeInfinity, 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PerlinNoise.Noise3D(0.0, 0.0, double.NaN));
    }

    [Fact]
    public void Noise_HandlesVeryLargeFiniteCoordinates()
    {
        Assert.True(double.IsFinite(PerlinNoise.Noise2D(double.MaxValue, -double.MaxValue)));
        Assert.True(double.IsFinite(PerlinNoise.Noise3D(double.MaxValue, -double.MaxValue, 1e300)));
    }

    [Fact]
    public void FbmSingleOctave_EqualsBaseNoise()
    {
        const double x = 0.271;
        const double y = -0.619;
        const double z = 1.125;
        Assert.Equal(PerlinNoise.Noise2D(x, y), PerlinNoise.Fbm2D(x, y, 1));
        Assert.Equal(PerlinNoise.Noise3D(x, y, z), PerlinNoise.Fbm3D(x, y, z, 1));
    }

    [Fact]
    public void FbmZeroGain_EqualsBaseNoise()
    {
        const double x = 0.271;
        const double y = -0.619;
        const double z = 1.125;
        Assert.Equal(PerlinNoise.Noise2D(x, y), PerlinNoise.Fbm2D(x, y, 8, 2.0, 0.0));
        Assert.Equal(PerlinNoise.Noise3D(x, y, z), PerlinNoise.Fbm3D(x, y, z, 8, 2.0, 0.0));
    }

    [Fact]
    public void FbmUnitLacunarity_EqualsBaseNoiseForAnyPositiveGain()
    {
        const double x = 0.271;
        const double y = -0.619;
        MathTestHelpers.Near(PerlinNoise.Noise2D(x, y), PerlinNoise.Fbm2D(x, y, 8, 1.0, 0.5), 1e-14, 1e-12);
        MathTestHelpers.Near(PerlinNoise.Noise2D(x, y), PerlinNoise.Fbm2D(x, y, 8, 1.0, 2.0), 1e-14, 1e-12);
    }

    [Fact]
    public void Fbm_IsFiniteAndDeterministicAcrossDimensions()
    {
        var first2D = PerlinNoise.Fbm2D(0.13, 0.27, 6, 2.0, 0.5);
        var first3D = PerlinNoise.Fbm3D(0.13, 0.27, 0.39, 6, 2.0, 0.5);
        Assert.True(double.IsFinite(first2D));
        Assert.True(double.IsFinite(first3D));
        Assert.Equal(first2D, PerlinNoise.Fbm2D(0.13, 0.27, 6, 2.0, 0.5));
        Assert.Equal(first3D, PerlinNoise.Fbm3D(0.13, 0.27, 0.39, 6, 2.0, 0.5));
    }

    [Fact]
    public void Fbm_RejectsInvalidSettings()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PerlinNoise.Fbm2D(0.0, 0.0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PerlinNoise.Fbm3D(0.0, 0.0, 0.0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PerlinNoise.Fbm2D(0.0, 0.0, 2, 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PerlinNoise.Fbm2D(0.0, 0.0, 2, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => PerlinNoise.Fbm3D(0.0, 0.0, 0.0, 2, 2.0, -0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PerlinNoise.Fbm3D(0.0, 0.0, 0.0, 2, 2.0, double.PositiveInfinity));
    }

    [Fact]
    public void Fbm_RejectsNonFiniteCoordinatesAndOverflowingSamples()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PerlinNoise.Fbm2D(double.NaN, 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PerlinNoise.Fbm3D(0.0, 0.0, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => PerlinNoise.Fbm2D(1.0, 1.0, 3, double.MaxValue));
        Assert.Throws<ArgumentOutOfRangeException>(() => PerlinNoise.Fbm2D(1.0, 1.0, 3, 2.0, double.MaxValue));
    }

    [Fact]
    public void GenerateNoiseMap2D_ReturnsRequestedDimensionsAndNormalizedRange()
    {
        var map = PerlinNoise.GenerateNoiseMap2D(17, 11, 0.137, new DVector2(0.25, -0.5));
        Assert.Equal(17, map.GetLength(0));
        Assert.Equal(11, map.GetLength(1));
        var minimum = double.PositiveInfinity;
        var maximum = double.NegativeInfinity;
        foreach (var value in map)
        {
            Assert.True(double.IsFinite(value));
            minimum = Math.Min(minimum, value);
            maximum = Math.Max(maximum, value);
        }
        Assert.InRange(minimum, 0.0, 1.0);
        Assert.InRange(maximum, 0.0, 1.0);
        Assert.True(maximum > minimum);
    }

    [Fact]
    public void GenerateFbmMap2D_ReturnsRequestedDimensionsAndNormalizedRange()
    {
        var map = PerlinNoise.GenerateFbmMap2D(13, 9, 0.091, new DVector2(-0.2, 0.4), 5, 2.0, 0.45);
        Assert.Equal(13, map.GetLength(0));
        Assert.Equal(9, map.GetLength(1));
        foreach (var value in map)
        {
            Assert.True(double.IsFinite(value));
            Assert.InRange(value, 0.0, 1.0);
        }
    }

    [Fact]
    public void GenerateMaps_ZeroScaleProducesConstantMapWithoutDivisionByZero()
    {
        var noiseMap = PerlinNoise.GenerateNoiseMap2D(4, 3, 0.0);
        var fbmMap = PerlinNoise.GenerateFbmMap2D(4, 3, 0.0);
        foreach (var value in noiseMap)
            Assert.Equal(0.0, value);
        foreach (var value in fbmMap)
            Assert.Equal(0.0, value);
    }

    [Fact]
    public void GenerateMaps_RejectInvalidDimensionsScaleAndOffsets()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PerlinNoise.GenerateNoiseMap2D(0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PerlinNoise.GenerateNoiseMap2D(1, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PerlinNoise.GenerateNoiseMap2D(1, 1, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => PerlinNoise.GenerateNoiseMap2D(1, 1, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => PerlinNoise.GenerateNoiseMap2D(1, 1, 1.0, new DVector2(double.NaN, 0.0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => PerlinNoise.GenerateNoiseMap2D(1, 1, 1.0, new DVector2(0.0, double.PositiveInfinity)));
        Assert.Throws<ArgumentOutOfRangeException>(() => PerlinNoise.GenerateFbmMap2D(1, 1, 1.0, default, 0));
    }

    [Fact]
    public void InitializeAndSampling_AreSafeUnderConcurrentAccess()
    {
        var failures = new ConcurrentQueue<Exception>();
        Parallel.For(0, 8, worker =>
        {
            try
            {
                for (var i = 0; i < 64; i++)
                {
                    if (worker == 0 && i % 8 == 0)
                        PerlinNoise.Initialize(1000 + i);

                    var value2D = PerlinNoise.Noise2D(i * 0.013, worker * 0.071);
                    var value3D = PerlinNoise.Noise3D(i * 0.013, worker * 0.071, 0.37);
                    if (!double.IsFinite(value2D) || !double.IsFinite(value3D))
                        throw new InvalidOperationException("Noise sampling returned a non-finite value.");
                }
            }
            catch (Exception exception)
            {
                failures.Enqueue(exception);
            }
        });

        Assert.Empty(failures);
        PerlinNoise.Initialize(42);
    }
}
