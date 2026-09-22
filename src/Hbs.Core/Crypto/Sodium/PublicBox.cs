using System;
using Hbs.Core.Crypto.TweetNaCl;

namespace Hbs.Core.Crypto.Sodium;

public class PublicBox
{
	private const int BEFORENMBYTES = 32;

	private const int BOXZEROBYTES = 16;

	private const int ZEROBYTES = 32;

	private readonly byte[] PrecomputedSharedKey = new byte[32];

	public PublicBox(byte[] _Privatekey, byte[] _Publickey)
	{
		curve25519xsalsa20poly1305.crypto_box_beforenm(PrecomputedSharedKey, _Publickey, _Privatekey);
	}

	public byte[] Decrypt(byte[] _Cipher, byte[] _Nonce)
	{
		int num = _Cipher.Length;
		byte[] array = new byte[num + 16];
		Array.Copy(_Cipher, 0, array, 16, num);
		if (curve25519xsalsa20poly1305.crypto_box_afternm(array, array, array.Length, _Nonce, PrecomputedSharedKey) != 0)
		{
			throw new Exception("PublicBox Decryption failed");
		}
		byte[] array2 = new byte[array.Length - 32];
		Array.Copy(array, 32, array2, 0, array2.Length);
		return array2;
	}

	public byte[] Encrypt(byte[] _Plain, byte[] _Nonce)
	{
		int num = _Plain.Length;
		byte[] array = new byte[num + 32];
		Array.Copy(_Plain, 0, array, 32, num);
		if (curve25519xsalsa20poly1305.crypto_box_afternm(array, array, array.Length, _Nonce, PrecomputedSharedKey) != 0)
		{
			throw new Exception("PublicBox Encryption failed");
		}
		byte[] array2 = new byte[num + 16];
		Array.Copy(array, 16, array2, 0, array2.Length);
		return array2;
	}
}
