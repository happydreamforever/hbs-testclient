namespace Hbs.Core.Crypto.TweetNaCl;

public class salsa20
{
	internal const int ROUNDS = 20;

	internal readonly int crypto_core_salsa20_ref_CONSTBYTES = 16;

	internal readonly int crypto_core_salsa20_ref_INPUTBYTES = 16;

	internal readonly int crypto_core_salsa20_ref_KEYBYTES = 32;

	internal readonly int crypto_core_salsa20_ref_OUTPUTBYTES = 64;

	internal readonly int crypto_stream_salsa20_ref_KEYBYTES = 32;

	internal readonly int crypto_stream_salsa20_ref_NONCEBYTES = 8;

	public static int crypto_core(byte[] outv, byte[] inv, byte[] k, byte[] c)
	{
		int num2;
		int num = (num2 = load_littleendian(c, 0));
		int num4;
		int num3 = (num4 = load_littleendian(k, 0));
		int num6;
		int num5 = (num6 = load_littleendian(k, 4));
		int num8;
		int num7 = (num8 = load_littleendian(k, 8));
		int num10;
		int num9 = (num10 = load_littleendian(k, 12));
		int num12;
		int num11 = (num12 = load_littleendian(c, 4));
		int num14;
		int num13 = (num14 = load_littleendian(inv, 0));
		int num16;
		int num15 = (num16 = load_littleendian(inv, 4));
		int num18;
		int num17 = (num18 = load_littleendian(inv, 8));
		int num20;
		int num19 = (num20 = load_littleendian(inv, 12));
		int num22;
		int num21 = (num22 = load_littleendian(c, 8));
		int num24;
		int num23 = (num24 = load_littleendian(k, 16));
		int num26;
		int num25 = (num26 = load_littleendian(k, 20));
		int num28;
		int num27 = (num28 = load_littleendian(k, 24));
		int num30;
		int num29 = (num30 = load_littleendian(k, 28));
		int num32;
		int num31 = (num32 = load_littleendian(c, 12));
		for (int num33 = 20; num33 > 0; num33 -= 2)
		{
			num10 ^= (int)rotate(num2 + num26, 7);
			num18 ^= (int)rotate(num10 + num2, 9);
			num26 ^= (int)rotate(num18 + num10, 13);
			num2 ^= (int)rotate(num26 + num18, 18);
			num20 ^= (int)rotate(num12 + num4, 7);
			num28 ^= (int)rotate(num20 + num12, 9);
			num4 ^= (int)rotate(num28 + num20, 13);
			num12 ^= (int)rotate(num4 + num28, 18);
			num30 ^= (int)rotate(num22 + num14, 7);
			num6 ^= (int)rotate(num30 + num22, 9);
			num14 ^= (int)rotate(num6 + num30, 13);
			num22 ^= (int)rotate(num14 + num6, 18);
			num8 ^= (int)rotate(num32 + num24, 7);
			num16 ^= (int)rotate(num8 + num32, 9);
			num24 ^= (int)rotate(num16 + num8, 13);
			num32 ^= (int)rotate(num24 + num16, 18);
			num4 ^= (int)rotate(num2 + num8, 7);
			num6 ^= (int)rotate(num4 + num2, 9);
			num8 ^= (int)rotate(num6 + num4, 13);
			num2 ^= (int)rotate(num8 + num6, 18);
			num14 ^= (int)rotate(num12 + num10, 7);
			num16 ^= (int)rotate(num14 + num12, 9);
			num10 ^= (int)rotate(num16 + num14, 13);
			num12 ^= (int)rotate(num10 + num16, 18);
			num24 ^= (int)rotate(num22 + num20, 7);
			num18 ^= (int)rotate(num24 + num22, 9);
			num20 ^= (int)rotate(num18 + num24, 13);
			num22 ^= (int)rotate(num20 + num18, 18);
			num26 ^= (int)rotate(num32 + num30, 7);
			num28 ^= (int)rotate(num26 + num32, 9);
			num30 ^= (int)rotate(num28 + num26, 13);
			num32 ^= (int)rotate(num30 + num28, 18);
		}
		num2 += num;
		num4 += num3;
		num6 += num5;
		num8 += num7;
		num10 += num9;
		num12 += num11;
		num14 += num13;
		num16 += num15;
		num18 += num17;
		num20 += num19;
		num22 += num21;
		num24 += num23;
		num26 += num25;
		num28 += num27;
		num30 += num29;
		num32 += num31;
		store_littleendian(outv, 0, num2);
		store_littleendian(outv, 4, num4);
		store_littleendian(outv, 8, num6);
		store_littleendian(outv, 12, num8);
		store_littleendian(outv, 16, num10);
		store_littleendian(outv, 20, num12);
		store_littleendian(outv, 24, num14);
		store_littleendian(outv, 28, num16);
		store_littleendian(outv, 32, num18);
		store_littleendian(outv, 36, num20);
		store_littleendian(outv, 40, num22);
		store_littleendian(outv, 44, num24);
		store_littleendian(outv, 48, num26);
		store_littleendian(outv, 52, num28);
		store_littleendian(outv, 56, num30);
		store_littleendian(outv, 60, num32);
		return 0;
	}

	public static int crypto_stream(byte[] c, int clen, byte[] n, int noffset, byte[] k)
	{
		byte[] array = new byte[16];
		byte[] array2 = new byte[64];
		int num = 0;
		if (clen == 0)
		{
			return 0;
		}
		for (int i = 0; i < 8; i++)
		{
			array[i] = n[noffset + i];
		}
		for (int j = 8; j < 16; j++)
		{
			array[j] = 0;
		}
		while (clen >= 64)
		{
			crypto_core(c, array, k, xsalsa20.sigma);
			int num2 = 1;
			for (int l = 8; l < 16; l++)
			{
				num2 += array[l] & 0xFF;
				array[l] = (byte)num2;
				num2 >>>= 8;
			}
			clen -= 64;
			num += 64;
		}
		if (clen != 0)
		{
			crypto_core(array2, array, k, xsalsa20.sigma);
			for (int m = 0; m < clen; m++)
			{
				c[num + m] = array2[m];
			}
		}
		return 0;
	}

	public static int crypto_stream_xor(byte[] c, byte[] m, int mlen, byte[] n, int noffset, byte[] k)
	{
		byte[] array = new byte[16];
		byte[] array2 = new byte[64];
		int num = 0;
		int num2 = 0;
		if (mlen == 0)
		{
			return 0;
		}
		for (int i = 0; i < 8; i++)
		{
			array[i] = n[noffset + i];
		}
		for (int j = 8; j < 16; j++)
		{
			array[j] = 0;
		}
		while (mlen >= 64)
		{
			crypto_core(array2, array, k, xsalsa20.sigma);
			for (int l = 0; l < 64; l++)
			{
				c[num + l] = (byte)(m[num2 + l] ^ array2[l]);
			}
			int num3 = 1;
			for (int num4 = 8; num4 < 16; num4++)
			{
				num3 += array[num4] & 0xFF;
				array[num4] = (byte)num3;
				num3 >>>= 8;
			}
			mlen -= 64;
			num += 64;
			num2 += 64;
		}
		if (mlen != 0)
		{
			crypto_core(array2, array, k, xsalsa20.sigma);
			for (int num5 = 0; num5 < mlen; num5++)
			{
				c[num + num5] = (byte)(m[num2 + num5] ^ array2[num5]);
			}
		}
		return 0;
	}

	internal static int load_littleendian(byte[] x, int offset)
	{
		return (x[offset] & 0xFF) | ((x[offset + 1] & 0xFF) << 8) | ((x[offset + 2] & 0xFF) << 16) | ((x[offset + 3] & 0xFF) << 24);
	}

	internal static long rotate(int u, int c)
	{
		return (u << c) | (u >>> 32 - c);
	}

	internal static void store_littleendian(byte[] x, int offset, int u)
	{
		x[offset] = (byte)u;
		u >>>= 8;
		x[offset + 1] = (byte)u;
		u >>>= 8;
		x[offset + 2] = (byte)u;
		u >>>= 8;
		x[offset + 3] = (byte)u;
	}
}
