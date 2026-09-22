using Hbs.Core.Crypto.TweetNaCl;

namespace Hbs.Core.Crypto.Sodium;

internal class KeyPair
{
	public byte[] PublicKey { get; } = new byte[32];

	public byte[] SecretKey { get; } = new byte[32];

	public KeyPair()
	{
		curve25519xsalsa20poly1305.crypto_box_keypair(PublicKey, SecretKey);
	}
}
