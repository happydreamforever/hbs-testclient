namespace Hbs.Core.Crypto.TweetNaCl;

public class xsalsa20
{
	public static readonly byte[] sigma = new byte[16]
	{
		101, 120, 112, 97, 110, 100, 32, 51, 50, 45,
		98, 121, 116, 101, 32, 107
	};

	internal readonly int crypto_stream_xsalsa20_ref_KEYBYTES = 32;

	internal readonly int crypto_stream_xsalsa20_ref_NONCEBYTES = 24;

	public static int crypto_stream(byte[] c, int clen, byte[] n, byte[] k)
	{
		byte[] array = new byte[32];
		hsalsa20.crypto_core(array, n, k, sigma);
		return salsa20.crypto_stream(c, clen, n, 16, array);
	}

	public static int crypto_stream_xor(byte[] c, byte[] m, long mlen, byte[] n, byte[] k)
	{
		byte[] array = new byte[32];
		hsalsa20.crypto_core(array, n, k, sigma);
		return salsa20.crypto_stream_xor(c, m, (int)mlen, n, 16, array);
	}
}
