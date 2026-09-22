namespace Hbs.Core.Crypto.Sodium;

public class KeyPairUCS
{
	public byte[] PrivateKey { get; set; }

	public byte[] PublicKey { get; set; }

	public KeyPairUCS(byte[] _PublicKey, byte[] _PrivateKey)
	{
		PublicKey = _PublicKey;
		PrivateKey = _PrivateKey;
	}
}
