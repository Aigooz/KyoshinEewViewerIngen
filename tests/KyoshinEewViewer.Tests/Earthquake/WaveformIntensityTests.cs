using KyoshinEewViewer.Series.KyoshinMonitor.Services;

namespace KyoshinEewViewer.Tests.Earthquake;

public sealed class WaveformIntensityTests
{
	[Theory]
	[InlineData(0.5)]
	[InlineData(1)]
	[InlineData(5)]
	[InlineData(10)]
	public void SteadySineAgreesWithJmaFrequencyResponse(double frequency)
	{
		const int rate = 100;
		var ns = Enumerable.Range(0, rate * 25).Select(i => (float)(100 * Math.Sin(2 * Math.PI * frequency * i / rate))).ToArray();
		var bins = WaveformIntensityCalculator.Calculate([ns, new float[ns.Length], new float[ns.Length]], rate);
		var expected = 2 * Math.Log10(100 * WaveformIntensityCalculator.FrequencyWeight(frequency)) + 0.94;
		Assert.InRange(bins[200], expected - 0.15, expected + 0.15);
	}

	[Fact]
	public void FutureSamplesNeverChangeEarlierReadingsAndWindowExpires()
	{
		const int rate = 100;
		var signal = Enumerable.Range(0, 3000).Select(i => i >= 500 && i < 700 ? (float)(100 * Math.Sin(2 * Math.PI * i / rate)) : 0).ToArray();
		var modified = signal.Select((value, i) => i >= 1500 ? value + 500 : value).ToArray();
		var original = WaveformIntensityCalculator.Calculate([signal, new float[3000], new float[3000]], rate);
		var future = WaveformIntensityCalculator.Calculate([modified, new float[3000], new float[3000]], rate);
		Assert.All(original.Take(22), value => Assert.True(float.IsNaN(value)));
		for (var i = 23; i < 150; i++)
			Assert.InRange(Math.Abs(original[i] - future[i]), 0, 0.0001);
		Assert.Equal(-3, original[40]);
		Assert.InRange(original[100], 4, 5.2f);
		Assert.Equal(-3, original[220]);
	}

	[Fact]
	public void ThreeComponentsAreCombinedAfterFilteringAndScalingIsLogarithmic()
	{
		var signal = Enumerable.Range(0, 2000).Select(i => (float)(10 * Math.Sin(2 * Math.PI * i / 100))).ToArray();
		var single = WaveformIntensityCalculator.Calculate([signal, new float[2000], new float[2000]], 100);
		var triple = WaveformIntensityCalculator.Calculate([signal, signal, signal], 100);
		var tenfold = signal.Select(x => x * 10).ToArray();
		var scaled = WaveformIntensityCalculator.Calculate([tenfold, new float[2000], new float[2000]], 100);
		Assert.InRange(triple[150] - single[150], Math.Log10(3) - 0.001, Math.Log10(3) + 0.001);
		Assert.InRange(scaled[150] - single[150], 1.999, 2.001);
	}
}
