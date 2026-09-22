namespace Hbs.Core.Crypto.Blake2B;

public sealed class Blake2BTreeConfig
{
	public int FanOut { get; set; }

	public int IntermediateHashSize { get; set; }

	public long LeafSize { get; set; }

	public int MaxHeight { get; set; }

	public Blake2BTreeConfig()
	{
		IntermediateHashSize = 64;
	}

	public static Blake2BTreeConfig CreateInterleaved(int _Parallel)
	{
		return new Blake2BTreeConfig
		{
			FanOut = _Parallel,
			MaxHeight = 2,
			IntermediateHashSize = 64
		};
	}
}
