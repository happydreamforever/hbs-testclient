namespace Hbs.Core.Crypto.Blake2B;

internal static class Blake2Builder
{
	private static readonly Blake2BTreeConfig SequentialTreeConfig = new Blake2BTreeConfig
	{
		IntermediateHashSize = 0,
		LeafSize = 0L,
		FanOut = 1,
		MaxHeight = 1
	};

	public static ulong[] ConfigB(Blake2BConfig config, Blake2BTreeConfig treeConfig)
	{
		if (treeConfig == null)
		{
			treeConfig = SequentialTreeConfig;
		}
		ulong[] array = new ulong[8];
		array[0] |= (uint)config.OutputSize;
		if (config.Key != null)
		{
			array[0] |= (uint)(config.Key.Length << 8);
		}
		array[0] |= (uint)(treeConfig.FanOut << 16);
		array[0] |= (uint)(treeConfig.MaxHeight << 24);
		array[0] |= (ulong)(uint)treeConfig.LeafSize << 32;
		array[2] |= (uint)(treeConfig.IntermediateHashSize << 8);
		if (config.Salt != null)
		{
			array[4] = Blake2BCore.BytesToUInt64(config.Salt, 0);
			array[5] = Blake2BCore.BytesToUInt64(config.Salt, 8);
		}
		if (config.Personalization != null)
		{
			array[6] = Blake2BCore.BytesToUInt64(config.Personalization, 0);
			array[7] = Blake2BCore.BytesToUInt64(config.Personalization, 8);
		}
		return array;
	}

	public static void ConfigBSetNode(ulong[] rawConfig, byte depth, ulong nodeOffset)
	{
		rawConfig[1] = nodeOffset;
		rawConfig[2] = (rawConfig[2] & 0xFFFFFFFFFFFFFF00uL) | depth;
	}
}
