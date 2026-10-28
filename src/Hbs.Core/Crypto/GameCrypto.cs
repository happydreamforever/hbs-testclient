using System;
using Hbs.Core.Crypto.Blake2B;
using Hbs.Core.Crypto.Sodium;
using Hbs.Core.Crypto.TweetNaCl;

namespace Hbs.Core.Crypto
{
    /// <summary>
    /// Facade over the copied server crypto (TweetNaCl/Sodium/Blake2B), wired to
    /// the exact byte conventions the HBS server uses on the wire:
    ///
    /// - PublicBox (login): box(clientSK, serverPK) both ways. Nonce for 10101 is
    ///   blake2b-24(clientPK ‖ serverPK); for 20104/20103 it is
    ///   blake2b-24(clientSNonce ‖ clientPK ‖ serverPK). Wire form: MAC(16) ‖ ciphertext.
    /// - SecretBox (post-login): key = the CLIENT's public key in both directions.
    ///   Wire form: MAC(16) ‖ ciphertext, nonces advanced +2 per frame.
    ///
    /// Kept as thin as possible so the copied primitives stay verbatim.
    /// </summary>
    public static class GameCrypto
    {
        public sealed class KeyPair
        {
            public byte[] PublicKey { get; internal set; }

            public byte[] PrivateKey { get; internal set; }
        }

        /// <summary>blake2b with the server's 24-byte default digest (Blake2BConfig.OutputSize = 24).</summary>
        public static byte[] Blake2B24(params byte[][] chunks)
        {
            Blake2BHasher hasher = new Blake2BHasher();
            for (int i = 0; i < chunks.Length; i++)
            {
                hasher.Update(chunks[i]);
            }
            return hasher.Finish();
        }

        /// <summary>Nonce used to box 10101: blake2b-24(clientPK ‖ serverPK).</summary>
        public static byte[] LoginNonce(byte[] clientPublicKey, byte[] serverPublicKey)
        {
            return Blake2B24(clientPublicKey, serverPublicKey);
        }

        /// <summary>Nonce used to unbox 20104/20103: blake2b-24(clientSNonce ‖ clientPK ‖ serverPK).</summary>
        public static byte[] AuthReplyNonce(byte[] clientSNonce, byte[] clientPublicKey, byte[] serverPublicKey)
        {
            return Blake2B24(clientSNonce, clientPublicKey, serverPublicKey);
        }

        /// <summary>Boxes plain with (senderSK, receiverPK). Returns MAC(16) ‖ ciphertext.</summary>
        public static byte[] PublicBoxEncrypt(byte[] plain, byte[] nonce, byte[] senderPrivateKey, byte[] receiverPublicKey)
        {
            return new PublicBox(senderPrivateKey, receiverPublicKey).Encrypt(plain, nonce);
        }

        /// <summary>
        /// Mirrors HBS PublicBox.Decrypt with (receiverSK, senderPK). The copied
        /// server primitive uses the encryption operation to recover plaintext;
        /// it does not verify the MAC. A successful return is not authentication.
        /// </summary>
        public static byte[] PublicBoxDecrypt(byte[] boxed, byte[] nonce, byte[] receiverPrivateKey, byte[] senderPublicKey)
        {
            return new PublicBox(receiverPrivateKey, senderPublicKey).Decrypt(boxed, nonce);
        }

        /// <summary>SecretBox-encrypts with the session key. Returns MAC(16) ‖ ciphertext.</summary>
        public static byte[] SecretBoxEncrypt(byte[] plain, byte[] nonce, byte[] sharedKey)
        {
            byte[] full = new SecretBox(sharedKey).Encrypt(plain, nonce);
            byte[] wire = new byte[full.Length - 16];
            Array.Copy(full, 16, wire, 0, wire.Length);
            return wire;
        }

        /// <summary>SecretBox-decrypts MAC(16) ‖ ciphertext; null on MAC failure (mirrors the server's null,
        /// which prepends the 16 box-zero bytes before calling the raw secretbox open).</summary>
        public static byte[] SecretBoxDecrypt(byte[] boxed, byte[] nonce, byte[] sharedKey)
        {
            byte[] padded = new byte[16 + boxed.Length];
            Array.Copy(boxed, 0, padded, 16, boxed.Length);
            return new SecretBox(sharedKey).Decrypt(padded, nonce);
        }

        /// <summary>X25519 basepoint multiplication: public key from a private key.</summary>
        public static byte[] PublicKeyFromPrivate(byte[] privateKey)
        {
            byte[] publicKey = new byte[32];
            curve25519.crypto_scalarmult_base(publicKey, privateKey);
            return publicKey;
        }

        /// <summary>X25519 shared secret (curve25519 ‖ hsalsa20), the beforenm key.</summary>
        public static byte[] SharedKey(byte[] privateKey, byte[] publicKey)
        {
            byte[] shared = new byte[32];
            curve25519xsalsa20poly1305.crypto_box_beforenm(shared, publicKey, privateKey);
            return shared;
        }

        /// <summary>
        /// Generates a keypair. random32 must fill a 32-byte buffer with entropy
        /// (injectable so tests can pin keys). Never produces the all-zero key.
        /// </summary>
        public static KeyPair GenerateKeyPair(Func<byte[], byte[]> random32)
        {
            byte[] privateKey = new byte[32];
            while (true)
            {
                random32(privateKey);
                bool allZero = true;
                for (int i = 0; i < 32; i++)
                {
                    if (privateKey[i] != 0)
                    {
                        allZero = false;
                        break;
                    }
                }
                if (!allZero)
                {
                    break;
                }
            }
            KeyPair pair = new KeyPair();
            pair.PrivateKey = privateKey;
            pair.PublicKey = PublicKeyFromPrivate(privateKey);
            return pair;
        }
    }
}
