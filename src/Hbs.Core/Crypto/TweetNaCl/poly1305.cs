namespace Hbs.Core.Crypto.TweetNaCl;

public class poly1305
{
	internal static readonly int[] minusp = new int[17]
	{
		5, 0, 0, 0, 0, 0, 0, 0, 0, 0,
		0, 0, 0, 0, 0, 0, 252
	};

	internal readonly int CRYPTO_BYTES = 16;

	internal readonly int CRYPTO_KEYBYTES = 32;

	public static int crypto_onetimeauth(byte[] outv, int outvoffset, byte[] inv, int invoffset, long inlen, byte[] k)
	{
		int[] array = new int[17];
		int[] array2 = new int[17];
		int[] array3 = new int[17];
		array[0] = k[0] & 0xFF;
		array[1] = k[1] & 0xFF;
		array[2] = k[2] & 0xFF;
		array[3] = k[3] & 0xF;
		array[4] = k[4] & 0xFC;
		array[5] = k[5] & 0xFF;
		array[6] = k[6] & 0xFF;
		array[7] = k[7] & 0xF;
		array[8] = k[8] & 0xFC;
		array[9] = k[9] & 0xFF;
		array[10] = k[10] & 0xFF;
		array[11] = k[11] & 0xF;
		array[12] = k[12] & 0xFC;
		array[13] = k[13] & 0xFF;
		array[14] = k[14] & 0xFF;
		array[15] = k[15] & 0xF;
		array[16] = 0;
		for (int i = 0; i < 17; i++)
		{
			array2[i] = 0;
		}
		while (inlen > 0)
		{
			int i;
			for (i = 0; i < 17; i++)
			{
				array3[i] = 0;
			}
			for (i = 0; i < 16 && i < inlen; i++)
			{
				array3[i] = inv[invoffset + i] & 0xFF;
			}
			array3[i] = 1;
			invoffset += i;
			inlen -= i;
			add(array2, array3);
			mulmod(array2, array);
		}
		freeze(array2);
		for (int i = 0; i < 16; i++)
		{
			array3[i] = k[i + 16] & 0xFF;
		}
		array3[16] = 0;
		add(array2, array3);
		for (int i = 0; i < 16; i++)
		{
			outv[i + outvoffset] = (byte)array2[i];
		}
		return 0;
	}

	public static int crypto_onetimeauth_verify(byte[] h, int hoffset, byte[] inv, int invoffset, long inlen, byte[] k)
	{
		byte[] array = new byte[16];
		crypto_onetimeauth(array, 0, inv, invoffset, inlen, k);
		return verify_16.crypto_verify(h, hoffset, array);
	}

	internal static void add(int[] h, int[] c)
	{
		int num = 0;
		for (int i = 0; i < 17; i++)
		{
			num += h[i] + c[i];
			h[i] = num & 0xFF;
			num >>>= 8;
		}
	}

	internal static void freeze(int[] h)
	{
		int[] array = new int[17];
		for (int i = 0; i < 17; i++)
		{
			array[i] = h[i];
		}
		add(h, minusp);
		int num = -(h[16] >>> 7);
		for (int j = 0; j < 17; j++)
		{
			h[j] ^= num & (array[j] ^ h[j]);
		}
	}

	internal static void mulmod(int[] h, int[] r)
	{
		int[] array = new int[17];
		for (int i = 0; i < 17; i++)
		{
			int num = 0;
			for (int j = 0; j <= i; j++)
			{
				num += h[j] * r[i - j];
			}
			for (int k = i + 1; k < 17; k++)
			{
				num += 320 * h[k] * r[i + 17 - k];
			}
			array[i] = num;
		}
		for (int l = 0; l < 17; l++)
		{
			h[l] = array[l];
		}
		squeeze(h);
	}

	internal static void squeeze(int[] h)
	{
		int num = 0;
		for (int i = 0; i < 16; i++)
		{
			num += h[i];
			h[i] = num & 0xFF;
			num >>>= 8;
		}
		num += h[16];
		h[16] = num & 3;
		num = 5 * (num >>> 2);
		for (int j = 0; j < 16; j++)
		{
			num += h[j];
			h[j] = num & 0xFF;
			num >>>= 8;
		}
		num += h[16];
		h[16] = num;
	}
}
