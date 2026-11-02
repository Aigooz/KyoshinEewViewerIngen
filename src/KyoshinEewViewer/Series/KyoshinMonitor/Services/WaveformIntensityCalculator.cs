using MathNet.Numerics.IntegralTransforms;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace KyoshinEewViewer.Series.KyoshinMonitor.Services;

// Reference only: a causal, windowed FIR approximation of the JMA frequency filter.
// https://www.data.jma.go.jp/eqev/data/kyoshin/kaisetsu/calc_sindo.html
// The symmetric four-second kernel adds two seconds of delay. No future samples
// enter the trailing ten-second / 0.3-second exceedance statistic.
internal static class WaveformIntensityCalculator
{
	internal const double DelaySeconds = 2;
	internal const double WindowSeconds = 10;
	private static readonly ConcurrentDictionary<double, Complex[]> FrequencyKernels = new();

	internal static double FrequencyWeight(double frequency)
	{
		if (frequency <= 0)
			return 0;
		var y2 = Math.Pow(frequency / 10, 2);
		var high = 1 + y2 * (0.694 + y2 * (0.241 + y2 * (0.0557 + y2 * (0.009664 + y2 * (0.00134 + y2 * 0.000155)))));
		return Math.Sqrt((1 - Math.Exp(-Math.Pow(frequency / 0.5, 3))) / (frequency * high));
	}

	internal static float[] Calculate(IReadOnlyList<float>[] components, double rate)
	{
		var count = components[0].Count;
		var half = (int)Math.Round(rate * DelaySeconds);
		var length = half * 2 + 1;
		var fftSize = 1;
		while (fftSize < length * 2)
			fftSize *= 2;
		var kernel = FrequencyKernels.GetOrAdd(rate, static samplingRate => CreateKernel(samplingRate));
		var spectrumSize = kernel.Length;
		var squares = new double[count];
		var blockSize = spectrumSize - length + 1;
		foreach (var component in components)
		{
			var block = new Complex[spectrumSize];
			for (var offset = 0; offset < count; offset += blockSize)
			{
				for (var i = 0; i < spectrumSize; i++)
				{
					var index = offset + i - length + 1;
					block[i] = index >= 0 && index < count ? component[index] : 0;
				}
				Fourier.Forward(block, FourierOptions.Matlab);
				for (var i = 0; i < spectrumSize; i++)
					block[i] *= kernel[i];
				Fourier.Inverse(block, FourierOptions.Matlab);
				for (var i = 0; i < Math.Min(blockSize, count - offset); i++)
					squares[offset + i] += Math.Pow(block[i + length - 1].Real, 2);
			}
		}

		var bins = Enumerable.Repeat(float.NaN, (int)Math.Ceiling(count * 10 / rate)).ToArray();
		var top = new SortedSet<(double Value, int Index)>();
		var rest = new SortedSet<(double Value, int Index)>();
		var rank = (int)Math.Ceiling(rate * 0.3);
		var window = (int)Math.Ceiling(rate * WindowSeconds);
		for (var i = 0; i < count; i++)
		{
			top.Add((squares[i], i));
			if (top.Count > rank)
			{
				rest.Add(top.Min);
				top.Remove(top.Min);
			}
			if (i >= window)
			{
				var expired = (squares[i - window], i - window);
				if (!top.Remove(expired))
					rest.Remove(expired);
				if (top.Count < rank && rest.Count > 0)
				{
					top.Add(rest.Max);
					rest.Remove(rest.Max);
				}
			}
			var bin = (int)Math.Floor(i * 10 / rate);
			var nextBin = (int)Math.Floor((i + 1) * 10 / rate);
			if ((nextBin > bin || i == count - 1) && i + 1 >= half + rank)
				bins[bin] = (float)Math.Clamp(top.Min.Value > 1e-12 ? Math.Log10(top.Min.Value) + 0.94 : -3, -3, 9);
		}
		return bins;
	}

	private static Complex[] CreateKernel(double rate)
	{
		var half = (int)Math.Round(rate * DelaySeconds);
		var length = half * 2 + 1;
		var fftSize = 1;
		while (fftSize < length * 2)
			fftSize *= 2;
		var spectrum = new Complex[fftSize];
		for (var i = 0; i < fftSize; i++)
			spectrum[i] = FrequencyWeight(Math.Min(i, fftSize - i) * rate / fftSize);
		Fourier.Inverse(spectrum, FourierOptions.Matlab);
		var kernel = new Complex[fftSize];
		for (var i = 0; i < length; i++)
			kernel[i] = spectrum[(i - half + fftSize) % fftSize].Real * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (length - 1)));
		Fourier.Forward(kernel, FourierOptions.Matlab);
		return kernel;
	}
}
