using System.Security.Cryptography;

namespace Hbs.Core.Crypto.Blake2B;

public abstract class Blake2BBase
{
	internal class HashAlgorithmAdapter : HashAlgorithm
	{
		private readonly Blake2BBase _hasher;

		public HashAlgorithmAdapter(Blake2BBase hasher)
		{
			_hasher = hasher;
		}

		public override void Initialize()
		{
			_hasher.Init();
		}

		protected override void HashCore(byte[] array, int ibStart, int cbSize)
		{
			_hasher.Update(array, ibStart, cbSize);
		}

		protected override byte[] HashFinal()
		{
			return _hasher.Finish();
		}
	}

	public HashAlgorithm AsHashAlgorithm()
	{
		return new HashAlgorithmAdapter(this);
	}

	public abstract byte[] Finish();

	public abstract void Init();

	public abstract void Update(byte[] _Data, int start, int count);

	public void Update(byte[] _Data)
	{
		Update(_Data, 0, _Data.Length);
	}
}
