namespace Hbs.Core.Crypto.TweetNaCl;

public class verify_16
{
	internal readonly int crypto_verify_16_ref_BYTES = 16;

	public static int crypto_verify(byte[] x, int xoffset, byte[] y)
	{
		int num = 0;
		for (int i = 0; i < 15; i++)
		{
			num |= (x[xoffset + i] ^ y[i]) & 0xFF;
		}
		return (1 & (num - 1 >>> 8)) - 1;
	}
}
