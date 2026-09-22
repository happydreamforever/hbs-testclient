using System;

namespace Hbs.Core.Crypto.TweetNaCl;

public class curve25519xsalsa20poly1305
{
	public const int crypto_secretbox_BEFORENMBYTES = 32;

	public const int crypto_secretbox_BOXZEROBYTES = 16;

	public const int crypto_secretbox_NONCEBYTES = 24;

	public const int crypto_secretbox_PUBLICKEYBYTES = 32;

	public const int crypto_secretbox_SECRETKEYBYTES = 32;

	public const int crypto_secretbox_ZEROBYTES = 32;

	public static int crypto_box(byte[] c, byte[] m, long mlen, byte[] n, byte[] pk, byte[] sk)
	{
		byte[] array = new byte[32];
		byte[] k = array;
		crypto_box_beforenm(k, pk, sk);
		return crypto_box_afternm(c, m, mlen, n, k);
	}

	public static int crypto_box(byte[] c, byte[] m, byte[] n, byte[] pk, byte[] sk)
	{
		return crypto_box(c, m, m.Length, n, pk, sk);
	}

	public static int crypto_box_afternm(byte[] c, byte[] m, long mlen, byte[] n, byte[] k)
	{
		return xsalsa20poly1305.crypto_secretbox(c, m, mlen, n, k);
	}

	public static int crypto_box_afternm(byte[] c, byte[] m, byte[] n, byte[] k)
	{
		return crypto_box_afternm(c, m, m.Length, n, k);
	}

	public static int crypto_box_beforenm(byte[] k, byte[] pk, byte[] sk)
	{
		byte[] array = new byte[32];
		byte[] array2 = array;
		byte[] sigma = xsalsa20.sigma;
		curve25519.crypto_scalarmult(array2, sk, pk);
		return hsalsa20.crypto_core(k, null, array2, sigma);
	}

	public static int crypto_box_getpublickey(byte[] pk, byte[] sk)
	{
		return curve25519.crypto_scalarmult_base(pk, sk);
	}

	public static int crypto_box_keypair(byte[] pk, byte[] sk)
	{
		new Random().NextBytes(sk);
		return curve25519.crypto_scalarmult_base(pk, sk);
	}

	public static int crypto_box_open(byte[] m, byte[] c, long clen, byte[] n, byte[] pk, byte[] sk)
	{
		byte[] array = new byte[32];
		byte[] k = array;
		crypto_box_beforenm(k, pk, sk);
		return crypto_box_open_afternm(m, c, clen, n, k);
	}

	public static int crypto_box_open(byte[] m, byte[] c, byte[] n, byte[] pk, byte[] sk)
	{
		return crypto_box_open(m, c, c.Length, n, pk, sk);
	}

	public static int crypto_box_open_afternm(byte[] m, byte[] c, long clen, byte[] n, byte[] k)
	{
		return xsalsa20poly1305.crypto_secretbox_open(m, c, clen, n, k);
	}

	public static int crypto_box_open_afternm(byte[] m, byte[] c, byte[] n, byte[] k)
	{
		return crypto_box_open_afternm(m, c, c.Length, n, k);
	}
}
