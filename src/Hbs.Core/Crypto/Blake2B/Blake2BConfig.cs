namespace Hbs.Core.Crypto.Blake2B;

public sealed class Blake2BConfig
{
	public byte[] Key { get; set; }

	public int OutputSize { get; set; }

	public int OutputSizeInBits
	{
		get
		{
			return OutputSize * 8;
		}
		set
		{
			OutputSize = value / 8;
		}
	}

	public byte[] Personalization { get; set; }

	public byte[] Salt { get; set; }

	public Blake2BConfig()
	{
		OutputSize = 24;
	}
}
