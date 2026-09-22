namespace Hbs.Core.Crypto.Sodium;

internal class Sodium
{
	internal static byte[] Encrypt(byte[] Packet, byte[] Nonce, byte[] PrivateKey, byte[] PublicKey)
	{
		return new PublicBox(PrivateKey, PublicKey).Encrypt(Packet, Nonce);
	}

	internal static byte[] Encrypt(byte[] Packet, byte[] Nonce, byte[] SharedKey)
	{
		return new SecretBox(SharedKey).Encrypt(Packet, Nonce);
	}

	internal static KeyPairUCS GenerateKeyPair(byte[] PublicKey, byte[] PrivateKey)
	{
		return new KeyPairUCS(PublicKey, PrivateKey);
	}

	internal static byte[] Decrypt(byte[] Packet, byte[] Nonce, byte[] PrivateKey, byte[] PublicKey)
	{
		return new PublicBox(PrivateKey, PublicKey).Decrypt(Packet, Nonce);
	}

	internal static byte[] Decrypt(byte[] Packet, byte[] Nonce, byte[] SharedKey)
	{
		return new SecretBox(SharedKey).Decrypt(Packet, Nonce);
	}
}
