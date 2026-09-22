using System;

namespace Hbs.Core.Crypto.Blake2B;

internal class Blake2BHasher : Blake2BBase
{
	private readonly Blake2BConfig _Config = new Blake2BConfig();

	private readonly Blake2BCore _Core = new Blake2BCore();

	private readonly byte[] _Key;

	private readonly int _OutputSize;

	private readonly ulong[] _RawConfig;

	public Blake2BHasher()
	{
		_RawConfig = Blake2Builder.ConfigB(_Config, null);
		if (_Config.Key != null && _Config.Key.Length != 0)
		{
			_Key = new byte[24];
			Array.Copy(_Config.Key, _Key, _Config.Key.Length);
		}
		_OutputSize = _Config.OutputSize;
		Init();
	}

	public override byte[] Finish()
	{
		byte[] array = _Core.HashFinal();
		if (_OutputSize != array.Length)
		{
			byte[] array2 = new byte[_OutputSize];
			Array.Copy(array, array2, array2.Length);
			return array2;
		}
		return array;
	}

	public sealed override void Init()
	{
		_Core.Initialize(_RawConfig);
		if (_Key != null)
		{
			_Core.HashCore(_Key, 0, _Key.Length);
		}
	}

	public override void Update(byte[] _Data, int _Index, int _Count)
	{
		_Core.HashCore(_Data, _Index, _Count);
	}
}
