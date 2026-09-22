namespace Hbs.Core.Crypto.TweetNaCl;

public class curve25519
{
	internal static byte[] basev;

	internal static int[] minusp;

	internal readonly int CRYPTO_BYTES = 32;

	internal readonly int CRYPTO_SCALARBYTES = 32;

	public static int crypto_scalarmult(byte[] q, byte[] n, byte[] p)
	{
		int[] array = new int[96];
		byte[] array2 = new byte[32];
		for (int i = 0; i < 32; i++)
		{
			array2[i] = n[i];
		}
		array2[0] &= 248;
		array2[31] &= 127;
		array2[31] |= 64;
		for (int j = 0; j < 32; j++)
		{
			array[j] = p[j] & 0xFF;
		}
		mainloop(array, array2);
		recip(array, 32, array, 32);
		mult(array, 64, array, 0, array, 32);
		freeze(array, 64);
		for (int k = 0; k < 32; k++)
		{
			q[k] = (byte)array[64 + k];
		}
		return 0;
	}

	public static int crypto_scalarmult_base(byte[] q, byte[] n)
	{
		byte[] p = basev;
		return crypto_scalarmult(q, n, p);
	}

	internal static void add(int[] outv, int outvoffset, int[] a, int aoffset, int[] b, int boffset)
	{
		int num = 0;
		for (int i = 0; i < 31; i++)
		{
			num += a[aoffset + i] + b[boffset + i];
			outv[outvoffset + i] = num & 0xFF;
			num >>>= 8;
		}
		num += a[aoffset + 31] + b[boffset + 31];
		outv[outvoffset + 31] = num;
	}

	internal static void freeze(int[] a, int aoffset)
	{
		int[] array = new int[32];
		for (int i = 0; i < 32; i++)
		{
			array[i] = a[aoffset + i];
		}
		int[] b = minusp;
		add(a, 0, a, 0, b, 0);
		int num = -((a[aoffset + 31] >>> 7) & 1);
		for (int j = 0; j < 32; j++)
		{
			a[aoffset + j] ^= num & (array[j] ^ a[aoffset + j]);
		}
	}

	internal static void mainloop(int[] work, byte[] e)
	{
		int[] array = new int[64];
		int[] array2 = new int[64];
		int[] array3 = new int[64];
		int[] array4 = new int[64];
		int[] array5 = new int[64];
		int[] array6 = new int[64];
		int[] array7 = new int[64];
		int[] array8 = new int[64];
		int[] array9 = new int[64];
		int[] array10 = new int[64];
		int[] array11 = new int[64];
		int[] array12 = new int[32];
		int[] array13 = new int[32];
		int[] array14 = new int[32];
		int[] array15 = new int[32];
		for (int i = 0; i < 32; i++)
		{
			array[i] = work[i];
		}
		array[32] = 1;
		for (int j = 33; j < 64; j++)
		{
			array[j] = 0;
		}
		array2[0] = 1;
		for (int k = 1; k < 64; k++)
		{
			array2[k] = 0;
		}
		int[] b = array3;
		int[] array16 = array7;
		int[] b2 = array4;
		int[] array17 = array8;
		int[] array18 = array9;
		int[] array19 = array10;
		int[] array20 = array11;
		int[] outv = array5;
		int[] b3 = array15;
		int[] outv2 = array6;
		int[] array21 = array13;
		int[] array22 = array12;
		for (int num = 254; num >= 0; num--)
		{
			int num2 = (e[num / 8] & 0xFF) >>> (num & 7);
			num2 &= 1;
			select(array3, array4, array2, array, num2);
			add(array7, 0, array3, 0, b, 32);
			sub(array16, 32, array3, 0, b, 32);
			add(array8, 0, array4, 0, b2, 32);
			sub(array17, 32, array4, 0, b2, 32);
			square(array18, 0, array16, 0);
			square(array18, 32, array16, 32);
			mult(array19, 0, array17, 0, array16, 32);
			mult(array19, 32, array17, 32, array16, 0);
			add(array11, 0, array10, 0, array19, 32);
			sub(array20, 32, array10, 0, array19, 32);
			square(array22, 0, array20, 32);
			sub(array21, 0, array9, 0, array18, 32);
			mult121665(array14, array13);
			add(array15, 0, array14, 0, array18, 0);
			mult(outv, 0, array18, 0, array18, 32);
			mult(outv, 32, array21, 0, b3, 0);
			square(outv2, 0, array20, 0);
			mult(outv2, 32, array22, 0, work, 0);
			select(array2, array, array5, array6, num2);
		}
		for (int l = 0; l < 64; l++)
		{
			work[l] = array2[l];
		}
	}

	internal static void mult(int[] outv, int outvoffset, int[] a, int aoffset, int[] b, int boffset)
	{
		for (int i = 0; i < 32; i++)
		{
			int num = 0;
			for (int j = 0; j <= i; j++)
			{
				num += a[aoffset + j] * b[boffset + i - j];
			}
			for (int j = i + 1; j < 32; j++)
			{
				num += 38 * a[aoffset + j] * b[boffset + i + 32 - j];
			}
			outv[outvoffset + i] = num;
		}
		squeeze(outv, outvoffset);
	}

	internal static void mult121665(int[] outv, int[] a)
	{
		int num = 0;
		int i;
		for (i = 0; i < 31; i++)
		{
			num += 121665 * a[i];
			outv[i] = num & 0xFF;
			num >>>= 8;
		}
		num += 121665 * a[31];
		outv[31] = num & 0x7F;
		num = 19 * (num >>> 7);
		for (i = 0; i < 31; i++)
		{
			num += outv[i];
			outv[i] = num & 0xFF;
			num >>>= 8;
		}
		num += outv[i];
		outv[i] = num;
	}

	internal static void recip(int[] outv, int outvoffset, int[] z, int zoffset)
	{
		int[] array = new int[32];
		int[] array2 = new int[32];
		int[] array3 = new int[32];
		int[] array4 = new int[32];
		int[] array5 = new int[32];
		int[] array6 = new int[32];
		int[] array7 = new int[32];
		int[] array8 = new int[32];
		int[] array9 = new int[32];
		int[] array10 = new int[32];
		int[] outv2 = array;
		square(outv2, 0, z, zoffset);
		square(array10, 0, array, 0);
		square(array9, 0, array10, 0);
		int[] outv3 = array2;
		int[] a = array9;
		mult(outv3, 0, a, 0, z, zoffset);
		mult(array3, 0, array2, 0, array, 0);
		square(array9, 0, array3, 0);
		mult(array4, 0, array9, 0, array2, 0);
		square(array9, 0, array4, 0);
		square(array10, 0, array9, 0);
		square(array9, 0, array10, 0);
		square(array10, 0, array9, 0);
		square(array9, 0, array10, 0);
		mult(array5, 0, array9, 0, array4, 0);
		square(array9, 0, array5, 0);
		square(array10, 0, array9, 0);
		for (int i = 2; i < 10; i += 2)
		{
			square(array9, 0, array10, 0);
			square(array10, 0, array9, 0);
		}
		mult(array6, 0, array10, 0, array5, 0);
		square(array9, 0, array6, 0);
		square(array10, 0, array9, 0);
		for (int j = 2; j < 20; j += 2)
		{
			square(array9, 0, array10, 0);
			square(array10, 0, array9, 0);
		}
		mult(array9, 0, array10, 0, array6, 0);
		square(array10, 0, array9, 0);
		square(array9, 0, array10, 0);
		for (int k = 2; k < 10; k += 2)
		{
			square(array10, 0, array9, 0);
			square(array9, 0, array10, 0);
		}
		mult(array7, 0, array9, 0, array5, 0);
		square(array9, 0, array7, 0);
		square(array10, 0, array9, 0);
		for (int l = 2; l < 50; l += 2)
		{
			square(array9, 0, array10, 0);
			square(array10, 0, array9, 0);
		}
		mult(array8, 0, array10, 0, array7, 0);
		square(array10, 0, array8, 0);
		square(array9, 0, array10, 0);
		for (int m = 2; m < 100; m += 2)
		{
			square(array10, 0, array9, 0);
			square(array9, 0, array10, 0);
		}
		mult(array10, 0, array9, 0, array8, 0);
		square(array9, 0, array10, 0);
		square(array10, 0, array9, 0);
		for (int n = 2; n < 50; n += 2)
		{
			square(array9, 0, array10, 0);
			square(array10, 0, array9, 0);
		}
		mult(array9, 0, array10, 0, array7, 0);
		square(array10, 0, array9, 0);
		square(array9, 0, array10, 0);
		square(array10, 0, array9, 0);
		square(array9, 0, array10, 0);
		square(array10, 0, array9, 0);
		int[] a2 = array10;
		int[] b = array3;
		mult(outv, outvoffset, a2, 0, b, 0);
	}

	internal static void select(int[] p, int[] q, int[] r, int[] s, int b)
	{
		int num = b - 1;
		for (int i = 0; i < 64; i++)
		{
			int num2 = num & (r[i] ^ s[i]);
			p[i] = s[i] ^ num2;
			q[i] = r[i] ^ num2;
		}
	}

	internal static void square(int[] outv, int outvoffset, int[] a, int aoffset)
	{
		for (int i = 0; i < 32; i++)
		{
			int num = 0;
			for (int j = 0; j < i - j; j++)
			{
				num += a[aoffset + j] * a[aoffset + i - j];
			}
			for (int j = i + 1; j < i + 32 - j; j++)
			{
				num += 38 * a[aoffset + j] * a[aoffset + i + 32 - j];
			}
			num *= 2;
			if ((i & 1) == 0)
			{
				num += a[aoffset + i / 2] * a[aoffset + i / 2];
				num += 38 * a[aoffset + i / 2 + 16] * a[aoffset + i / 2 + 16];
			}
			outv[outvoffset + i] = num;
		}
		squeeze(outv, outvoffset);
	}

	internal static void squeeze(int[] a, int aoffset)
	{
		int num = 0;
		for (int i = 0; i < 31; i++)
		{
			num += a[aoffset + i];
			a[aoffset + i] = num & 0xFF;
			num >>>= 8;
		}
		num += a[aoffset + 31];
		a[aoffset + 31] = num & 0x7F;
		num = 19 * (num >>> 7);
		for (int j = 0; j < 31; j++)
		{
			num += a[aoffset + j];
			a[aoffset + j] = num & 0xFF;
			num >>>= 8;
		}
		num += a[aoffset + 31];
		a[aoffset + 31] = num;
	}

	internal static void sub(int[] outv, int outvoffset, int[] a, int aoffset, int[] b, int boffset)
	{
		int num = 218;
		for (int i = 0; i < 31; i++)
		{
			num += a[aoffset + i] + 65280 - b[boffset + i];
			outv[outvoffset + i] = num & 0xFF;
			num >>>= 8;
		}
		num += a[aoffset + 31] - b[boffset + 31];
		outv[outvoffset + 31] = num;
	}

	static curve25519()
	{
		byte[] array = new byte[32];
		array[0] = 9;
		basev = array;
		int[] array2 = new int[32];
		array2[0] = 19;
		array2[31] = 128;
		minusp = array2;
	}
}
