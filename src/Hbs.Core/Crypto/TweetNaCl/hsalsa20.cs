namespace Hbs.Core.Crypto.TweetNaCl;

public class hsalsa20
{
	internal const int ROUNDS = 20;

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
		int num13;
		int num15;
		int num17;
		int num19;
		int num14;
		int num16;
		int num18;
		int num20;
		if (inv != null)
		{
			num13 = (num14 = load_littleendian(inv, 0));
			num15 = (num16 = load_littleendian(inv, 4));
			num17 = (num18 = load_littleendian(inv, 8));
			num19 = (num20 = load_littleendian(inv, 12));
		}
		else
		{
			num13 = (num14 = (num15 = (num16 = (num17 = (num18 = (num19 = (num20 = 0)))))));
		}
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
			num10 ^= rotate(num2 + num26, 7);
			num18 ^= rotate(num10 + num2, 9);
			num26 ^= rotate(num18 + num10, 13);
			num2 ^= rotate(num26 + num18, 18);
			num20 ^= rotate(num12 + num4, 7);
			num28 ^= rotate(num20 + num12, 9);
			num4 ^= rotate(num28 + num20, 13);
			num12 ^= rotate(num4 + num28, 18);
			num30 ^= rotate(num22 + num14, 7);
			num6 ^= rotate(num30 + num22, 9);
			num14 ^= rotate(num6 + num30, 13);
			num22 ^= rotate(num14 + num6, 18);
			num8 ^= rotate(num32 + num24, 7);
			num16 ^= rotate(num8 + num32, 9);
			num24 ^= rotate(num16 + num8, 13);
			num32 ^= rotate(num24 + num16, 18);
			num4 ^= rotate(num2 + num8, 7);
			num6 ^= rotate(num4 + num2, 9);
			num8 ^= rotate(num6 + num4, 13);
			num2 ^= rotate(num8 + num6, 18);
			num14 ^= rotate(num12 + num10, 7);
			num16 ^= rotate(num14 + num12, 9);
			num10 ^= rotate(num16 + num14, 13);
			num12 ^= rotate(num10 + num16, 18);
			num24 ^= rotate(num22 + num20, 7);
			num18 ^= rotate(num24 + num22, 9);
			num20 ^= rotate(num18 + num24, 13);
			num22 ^= rotate(num20 + num18, 18);
			num26 ^= rotate(num32 + num30, 7);
			num28 ^= rotate(num26 + num32, 9);
			num30 ^= rotate(num28 + num26, 13);
			num32 ^= rotate(num30 + num28, 18);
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
		num2 -= load_littleendian(c, 0);
		num12 -= load_littleendian(c, 4);
		num22 -= load_littleendian(c, 8);
		num32 -= load_littleendian(c, 12);
		if (inv != null)
		{
			num14 -= load_littleendian(inv, 0);
			num16 -= load_littleendian(inv, 4);
			num18 -= load_littleendian(inv, 8);
			num20 -= load_littleendian(inv, 12);
		}
		store_littleendian(outv, 0, num2);
		store_littleendian(outv, 4, num12);
		store_littleendian(outv, 8, num22);
		store_littleendian(outv, 12, num32);
		store_littleendian(outv, 16, num14);
		store_littleendian(outv, 20, num16);
		store_littleendian(outv, 24, num18);
		store_littleendian(outv, 28, num20);
		return 0;
	}

	internal static int load_littleendian(byte[] x, int offset)
	{
		return (x[offset] & 0xFF) | ((x[offset + 1] & 0xFF) << 8) | ((x[offset + 2] & 0xFF) << 16) | ((x[offset + 3] & 0xFF) << 24);
	}

	internal static int rotate(int u, int c)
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
