using System;
using Hbs.Core.Crypto.TweetNaCl;

namespace Hbs.Core.Crypto.Sodium;

public class SecretBox
{
	private const int SHAREDKEYLENGTH = 32;

	private readonly byte[] KnownSharedKey;

	public SecretBox(byte[] _S)
	{
		KnownSharedKey = _S;
	}

	public byte[] Decrypt(byte[] _Cipher, byte[] _Nonce)
	{
		int num = _Cipher.Length;
		byte[] array = new byte[num];
		if (xsalsa20poly1305.crypto_secretbox_open(array, _Cipher, num, _Nonce, KnownSharedKey) != 0)
		{
			return null;
		}
		byte[] array2 = new byte[array.Length - 32];
		Array.Copy(array, 32, array2, 0, array.Length - 32);
		return array2;
	}

	public byte[] Encrypt(byte[] _Plain, byte[] _Nonce)
	{
		int num = _Plain.Length;
		byte[] array = new byte[num + 32];
		Array.Copy(_Plain, 0, array, 32, num);
		byte[] array2 = new byte[array.Length];
		if (xsalsa20poly1305.crypto_secretbox(array2, array, array.Length, _Nonce, KnownSharedKey) != 0)
		{
			return null;
		}
		return array2;
	}
}
