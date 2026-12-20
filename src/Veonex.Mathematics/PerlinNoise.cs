
using System.Runtime.CompilerServices;
using System.Threading;

namespace Veonex.Mathematics;

public static class PerlinNoise
{
	private sealed class NoiseState
	{
		public readonly int[] Permutation;
		public readonly DVector3[] Gradients;

		public NoiseState(int[] permutation, DVector3[] gradients)
		{
			Permutation = permutation;
			Gradients = gradients;
		}
	}

	private static readonly object InitializationLock = new();

	private static NoiseState _state = CreateState(42);

	public static void Initialize(int seed)
	{
		lock (InitializationLock)
		{
			var state = CreateState(seed);
			Volatile.Write(ref _state, state);
		}
	}

	private static NoiseState CreateState(int seed)
	{
		var random = new Random(seed);
		var gradients = new DVector3[256];

		for (int i = 0; i < gradients.Length; i++)
			gradients[i] = GenerateRandomGradient(random);

		var permutation = new int[512];
		var values = new int[256];

		for (int i = 0; i < values.Length; i++)
			values[i] = i;

		for (int i = values.Length - 1; i > 0; i--)
		{
			int j = random.Next(i + 1);
			(values[i], values[j]) = (values[j], values[i]);
		}

		for (int i = 0; i < permutation.Length; i++)
			permutation[i] = values[i & 255];

		return new NoiseState(permutation, gradients);
	}

	private static DVector3 GenerateRandomGradient(Random random)
	{
		double theta = random.NextDouble() * DMath.TwoPi;
		double phi = Math.Acos(2.0 * random.NextDouble() - 1.0);

		return new DVector3(
			Math.Sin(phi) * Math.Cos(theta),
			Math.Sin(phi) * Math.Sin(theta),
			Math.Cos(phi));
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static double Noise2D(double x, double y)
	{
		ValidateCoordinates(x, nameof(x));
		ValidateCoordinates(y, nameof(y));

		var state = Volatile.Read(ref _state);
		return Noise2D(state, x, y);
	}

	private static double Noise2D(NoiseState state, double x, double y)
	{
		var p = state.Permutation;

		int xi = GetLatticeIndex(x, out double xf);
		int yi = GetLatticeIndex(y, out double yf);

		double u = Fade(xf);
		double v = Fade(yf);

		int aa = p[p[xi] + yi];
		int ab = p[p[xi] + yi + 1];
		int ba = p[p[xi + 1] + yi];
		int bb = p[p[xi + 1] + yi + 1];

		double x1 = DMath.Lerp(
			Grad(state, aa, xf, yf, 0.0),
			Grad(state, ba, xf - 1.0, yf, 0.0),
			u);

		double x2 = DMath.Lerp(
			Grad(state, ab, xf, yf - 1.0, 0.0),
			Grad(state, bb, xf - 1.0, yf - 1.0, 0.0),
			u);

		return DMath.Lerp(x1, x2, v);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static double Noise3D(double x, double y, double z)
	{
		ValidateCoordinates(x, nameof(x));
		ValidateCoordinates(y, nameof(y));
		ValidateCoordinates(z, nameof(z));

		var state = Volatile.Read(ref _state);
		return Noise3D(state, x, y, z);
	}

	private static double Noise3D(
		NoiseState state,
		double x,
		double y,
		double z)
	{
		var p = state.Permutation;

		int xi = GetLatticeIndex(x, out double xf);
		int yi = GetLatticeIndex(y, out double yf);
		int zi = GetLatticeIndex(z, out double zf);

		double u = Fade(xf);
		double v = Fade(yf);
		double w = Fade(zf);

		int aaa = p[p[p[xi] + yi] + zi];
		int aba = p[p[p[xi] + yi + 1] + zi];
		int aab = p[p[p[xi + 1] + yi] + zi];
		int abb = p[p[p[xi + 1] + yi + 1] + zi];

		int baa = p[p[p[xi] + yi] + zi + 1];
		int bba = p[p[p[xi] + yi + 1] + zi + 1];
		int bab = p[p[p[xi + 1] + yi] + zi + 1];
		int bbb = p[p[p[xi + 1] + yi + 1] + zi + 1];

		double x1 = DMath.Lerp(
			Grad(state, aaa, xf, yf, zf),
			Grad(state, aab, xf - 1.0, yf, zf),
			u);

		double x2 = DMath.Lerp(
			Grad(state, aba, xf, yf - 1.0, zf),
			Grad(state, abb, xf - 1.0, yf - 1.0, zf),
			u);

		double x3 = DMath.Lerp(
			Grad(state, baa, xf, yf, zf - 1.0),
			Grad(state, bab, xf - 1.0, yf, zf - 1.0),
			u);

		double x4 = DMath.Lerp(
			Grad(state, bba, xf, yf - 1.0, zf - 1.0),
			Grad(state, bbb, xf - 1.0, yf - 1.0, zf - 1.0),
			u);

		double y1 = DMath.Lerp(x1, x2, v);
		double y2 = DMath.Lerp(x3, x4, v);

		return DMath.Lerp(y1, y2, w);
	}

	public static double Fbm2D(
		double x,
		double y,
		int octaves = 6,
		double lacunarity = 2.0,
		double gain = 0.5)
	{
		ValidateCoordinates(x, nameof(x));
		ValidateCoordinates(y, nameof(y));
		ValidateFbmSettings(octaves, lacunarity, gain);

		var state = Volatile.Read(ref _state);

		return Fbm2D(state, x, y, octaves, lacunarity, gain);
	}

	private static double Fbm2D(
		NoiseState state,
		double x,
		double y,
		int octaves,
		double lacunarity,
		double gain)
	{
		double value = 0.0;
		double amplitude = 1.0;
		double frequency = 1.0;
		double maxValue = 0.0;

		for (int i = 0; i < octaves; i++)
		{
			double sampleX = x * frequency;
			double sampleY = y * frequency;

			ValidateSampleCoordinate(sampleX, nameof(x));
			ValidateSampleCoordinate(sampleY, nameof(y));

			value += amplitude * Noise2D(state, sampleX, sampleY);
			maxValue += amplitude;

			if (!double.IsFinite(value) || !double.IsFinite(maxValue))
				throw new ArgumentOutOfRangeException(nameof(gain));

			if (i + 1 == octaves)
				break;

			amplitude *= gain;

			if (!double.IsFinite(amplitude))
				throw new ArgumentOutOfRangeException(nameof(gain));

			if (amplitude == 0.0)
				break;

			frequency *= lacunarity;

			if (!double.IsFinite(frequency))
				throw new ArgumentOutOfRangeException(nameof(lacunarity));
		}

		return value / maxValue;
	}

	public static double Fbm3D(
		double x,
		double y,
		double z,
		int octaves = 6,
		double lacunarity = 2.0,
		double gain = 0.5)
	{
		ValidateCoordinates(x, nameof(x));
		ValidateCoordinates(y, nameof(y));
		ValidateCoordinates(z, nameof(z));
		ValidateFbmSettings(octaves, lacunarity, gain);

		var state = Volatile.Read(ref _state);

		return Fbm3D(state, x, y, z, octaves, lacunarity, gain);
	}

	private static double Fbm3D(
		NoiseState state,
		double x,
		double y,
		double z,
		int octaves,
		double lacunarity,
		double gain)
	{
		double value = 0.0;
		double amplitude = 1.0;
		double frequency = 1.0;
		double maxValue = 0.0;

		for (int i = 0; i < octaves; i++)
		{
			double sampleX = x * frequency;
			double sampleY = y * frequency;
			double sampleZ = z * frequency;

			ValidateSampleCoordinate(sampleX, nameof(x));
			ValidateSampleCoordinate(sampleY, nameof(y));
			ValidateSampleCoordinate(sampleZ, nameof(z));

			value += amplitude * Noise3D(state, sampleX, sampleY, sampleZ);
			maxValue += amplitude;

			if (!double.IsFinite(value) || !double.IsFinite(maxValue))
				throw new ArgumentOutOfRangeException(nameof(gain));

			if (i + 1 == octaves)
				break;

			amplitude *= gain;

			if (!double.IsFinite(amplitude))
				throw new ArgumentOutOfRangeException(nameof(gain));

			if (amplitude == 0.0)
				break;

			frequency *= lacunarity;

			if (!double.IsFinite(frequency))
				throw new ArgumentOutOfRangeException(nameof(lacunarity));
		}

		return value / maxValue;
	}

	public static double[,] GenerateNoiseMap2D(
		int width,
		int height,
		double scale = 1.0,
		DVector2 offset = default)
	{
		ValidateMapSettings(width, height, scale, offset);

		var state = Volatile.Read(ref _state);
		var map = new double[width, height];

		double minValue = double.PositiveInfinity;
		double maxValue = double.NegativeInfinity;

		for (int y = 0; y < height; y++)
		{
			for (int x = 0; x < width; x++)
			{
				double nx = (x + offset.X) * scale;
				double ny = (y + offset.Y) * scale;

				ValidateSampleCoordinate(nx, nameof(scale));
				ValidateSampleCoordinate(ny, nameof(scale));

				double sample = Noise2D(state, nx, ny);

				map[x, y] = sample;

				minValue = Math.Min(minValue, sample);
				maxValue = Math.Max(maxValue, sample);
			}
		}

		NormalizeMap(map, width, height, minValue, maxValue);

		return map;
	}

	public static double[,] GenerateFbmMap2D(
		int width,
		int height,
		double scale = 1.0,
		DVector2 offset = default,
		int octaves = 6,
		double lacunarity = 2.0,
		double gain = 0.5)
	{
		ValidateMapSettings(width, height, scale, offset);
		ValidateFbmSettings(octaves, lacunarity, gain);

		var state = Volatile.Read(ref _state);
		var map = new double[width, height];

		double minValue = double.PositiveInfinity;
		double maxValue = double.NegativeInfinity;

		for (int y = 0; y < height; y++)
		{
			for (int x = 0; x < width; x++)
			{
				double nx = (x + offset.X) * scale;
				double ny = (y + offset.Y) * scale;

				ValidateSampleCoordinate(nx, nameof(scale));
				ValidateSampleCoordinate(ny, nameof(scale));

				double sample = Fbm2D(
					state,
					nx,
					ny,
					octaves,
					lacunarity,
					gain);

				map[x, y] = sample;

				minValue = Math.Min(minValue, sample);
				maxValue = Math.Max(maxValue, sample);
			}
		}

		NormalizeMap(map, width, height, minValue, maxValue);

		return map;
	}

	private static void NormalizeMap(
		double[,] map,
		int width,
		int height,
		double minValue,
		double maxValue)
	{
		double range = maxValue - minValue;

		if (range <= 0.0)
			return;

		for (int y = 0; y < height; y++)
		{
			for (int x = 0; x < width; x++)
				map[x, y] = (map[x, y] - minValue) / range;
		}
	}

	private static void ValidateMapSettings(
		int width,
		int height,
		double scale,
		in DVector2 offset)
	{
		if (width <= 0)
			throw new ArgumentOutOfRangeException(nameof(width));

		if (height <= 0)
			throw new ArgumentOutOfRangeException(nameof(height));

		if (!double.IsFinite(scale))
			throw new ArgumentOutOfRangeException(nameof(scale));

		if (!double.IsFinite(offset.X) || !double.IsFinite(offset.Y))
			throw new ArgumentOutOfRangeException(nameof(offset));
	}

	private static void ValidateFbmSettings(
		int octaves,
		double lacunarity,
		double gain)
	{
		if (octaves <= 0)
			throw new ArgumentOutOfRangeException(nameof(octaves));

		if (!double.IsFinite(lacunarity) || lacunarity <= 0.0)
			throw new ArgumentOutOfRangeException(nameof(lacunarity));

		if (!double.IsFinite(gain) || gain < 0.0)
			throw new ArgumentOutOfRangeException(nameof(gain));
	}

	private static void ValidateCoordinates(double value, string parameterName)
	{
		if (!double.IsFinite(value))
			throw new ArgumentOutOfRangeException(parameterName);
	}

	private static void ValidateSampleCoordinate(
		double value,
		string parameterName)
	{
		if (!double.IsFinite(value))
			throw new ArgumentOutOfRangeException(
				parameterName,
				"Noise sample coordinates must remain finite.");
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static int GetLatticeIndex(double value, out double fraction)
	{
		double floor = Math.Floor(value);

		fraction = value - floor;

		return ((int)(floor % 256.0)) & 255;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static double Fade(double t)
		=> t * t * t * (t * (t * 6.0 - 15.0) + 10.0);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static double Grad(
		NoiseState state,
		int hash,
		double x,
		double y,
		double z)
	{
		var gradient = state.Gradients[hash & 255];

		return gradient.X * x +
			   gradient.Y * y +
			   gradient.Z * z;
	}
}