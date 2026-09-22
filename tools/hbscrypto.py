"""Independent, spec-implemented crypto for the HBS mock server and test vectors.

Everything here is written from the published specs (RFC 7748 X25519, the Salsa20
family, the NaCl secretbox construction, Poly1305) and Python's stdlib hashlib —
it deliberately shares zero code with the C# side (a verbatim copy of the HBS
server's TweetNaCl transcription), so agreement between the two is real evidence.

Wire conventions (must match the server):
  - secretbox wire form is MAC(16) || ciphertext(plainlen)
  - nonces are 24 bytes; keys 32 bytes; MAC over the ciphertext body
"""

import hashlib

# ---------------------------------------------------------------- X25519 (RFC 7748)

_P = 2 ** 255 - 19
_A24 = 121665


def _cswap(swap, x2, x3):
    return (x3, x2) if swap else (x2, x3)


def x25519(scalar32, u32):
    """RFC 7748 scalar multiplication. Both inputs are raw 32-byte little-endian."""
    if len(scalar32) != 32 or len(u32) != 32:
        raise ValueError("x25519 inputs must be 32 bytes")
    k = bytearray(scalar32)
    k[0] &= 248
    k[31] &= 127
    k[31] |= 64
    kk = int.from_bytes(k, "little")
    x1 = int.from_bytes(u32, "little") & ((1 << 255) - 1)
    x2, z2, x3, z3 = 1, 0, x1, 1
    swap = 0
    for t in reversed(range(255)):
        k_t = (kk >> t) & 1
        swap ^= k_t
        x2, x3 = _cswap(swap, x2, x3)
        z2, z3 = _cswap(swap, z2, z3)
        swap = k_t
        a = (x2 + z2) % _P
        aa = a * a % _P
        b = (x2 - z2) % _P
        bb = b * b % _P
        e = (aa - bb) % _P
        c = (x3 + z3) % _P
        d = (x3 - z3) % _P
        da = d * a % _P
        cb = c * b % _P
        x3 = (da + cb) * (da + cb) % _P
        z3 = x1 * (da - cb) * (da - cb) % _P
        x2 = aa * bb % _P
        z2 = e * (aa + _A24 * e) % _P
    x2, x3 = _cswap(swap, x2, x3)
    z2, z3 = _cswap(swap, z2, z3)
    return ((x2 * pow(z2, _P - 2, _P)) % _P).to_bytes(32, "little")


def x25519_base(scalar32):
    return x25519(scalar32, (9).to_bytes(32, "little"))


def generate_keypair(rng=None):
    """Random X25519 keypair (clamped scalar, base-point public)."""
    import os
    raw = bytearray(os.urandom(32) if rng is None else rng(32))
    raw[0] &= 248
    raw[31] &= 127
    raw[31] |= 64
    sk = bytes(raw)
    return sk, x25519(sk, (9).to_bytes(32, "little"))


# ---------------------------------------------------------------- Salsa20 family

_SIGMA = b"expand 32-byte k"


def _rotl(v, n):
    return ((v << n) | (v >> (32 - n))) & 0xFFFFFFFF


def _sigma_words():
    return [_SIGMA[i] | (_SIGMA[i + 1] << 8) | (_SIGMA[i + 2] << 16) | (_SIGMA[i + 3] << 24) for i in (0, 4, 8, 12)]


def _quarter(y0, y1, y2, y3):
    m = 0xFFFFFFFF
    z1 = y1 ^ _rotl((y0 + y3) & m, 7)
    z2 = y2 ^ _rotl((z1 + y0) & m, 9)
    z3 = y3 ^ _rotl((z2 + z1) & m, 13)
    z0 = y0 ^ _rotl((z3 + z2) & m, 18)
    return z0, z1, z2, z3


def _salsa20_rounds(state_words, rounds=20):
    x = list(state_words)
    for _ in range(rounds // 2):
        # column round
        x[0], x[4], x[8], x[12] = _quarter(x[0], x[4], x[8], x[12])
        x[5], x[9], x[13], x[1] = _quarter(x[5], x[9], x[13], x[1])
        x[10], x[14], x[2], x[6] = _quarter(x[10], x[14], x[2], x[6])
        x[15], x[3], x[7], x[11] = _quarter(x[15], x[3], x[7], x[11])
        # row round
        x[0], x[1], x[2], x[3] = _quarter(x[0], x[1], x[2], x[3])
        x[5], x[6], x[7], x[4] = _quarter(x[5], x[6], x[7], x[4])
        x[10], x[11], x[8], x[9] = _quarter(x[10], x[11], x[8], x[9])
        x[15], x[12], x[13], x[14] = _quarter(x[15], x[12], x[13], x[14])
    return x


def hsalsa20(key32, n16):
    """HSalsa20 (spec diagonal layout: sigma at 0/5/10/15, key half at 1-4 and
    11-14, input at 6-9), rounds only, output words 0,5,10,15,6,7,8,9."""
    s = _sigma_words()
    k = [int.from_bytes(key32[i * 4:i * 4 + 4], "little") for i in range(8)]
    n = [int.from_bytes(n16[i * 4:i * 4 + 4], "little") for i in range(4)]
    state = [s[0], k[0], k[1], k[2], k[3], s[1], n[0], n[1], n[2], n[3], s[2], k[4], k[5], k[6], k[7], s[3]]
    z = _salsa20_rounds(state)
    out_words = [z[0], z[5], z[10], z[15], z[6], z[7], z[8], z[9]]
    return b"".join(w.to_bytes(4, "little") for w in out_words)


def _salsa20_block(subkey32, n8, block_index):
    """Salsa20 keystream block: input words are nonce(2) then 64-bit block counter."""
    s = _sigma_words()
    k = [int.from_bytes(subkey32[i * 4:i * 4 + 4], "little") for i in range(8)]
    state = [s[0], k[0], k[1], k[2], k[3], s[1],
             int.from_bytes(n8[0:4], "little"), int.from_bytes(n8[4:8], "little"),
             block_index & 0xFFFFFFFF, (block_index >> 32) & 0xFFFFFFFF,
             s[2], k[4], k[5], k[6], k[7], s[3]]
    z = _salsa20_rounds(state)
    return b"".join(((z[i] + state[i]) & 0xFFFFFFFF).to_bytes(4, "little") for i in range(16))


def _salsa20_stream(subkey32, n8, length, first_block=0):
    out = bytearray()
    block = first_block
    while len(out) < length:
        out += _salsa20_block(subkey32, n8, block)
        block += 1
    return bytes(out[:length])


# ---------------------------------------------------------------- Poly1305

def poly1305(msg, key32):
    r = int.from_bytes(key32[0:16], "little") & 0x0FFFFFFC0FFFFFFC0FFFFFFC0FFFFFFF
    s = int.from_bytes(key32[16:32], "little")
    p = (1 << 130) - 5
    h = 0
    for i in range(0, len(msg), 16):
        block = msg[i:i + 16]
        n = int.from_bytes(block, "little") + (1 << (8 * len(block)))
        h = ((h + n) * r) % p
    return ((h + s) & 0xFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF).to_bytes(16, "little")


# ---------------------------------------------------------------- secretbox / box

def secretbox(plain, nonce24, key32):
    """NaCl crypto_secretbox, wire form MAC(16) || ciphertext(len(plain))."""
    if len(nonce24) != 24 or len(key32) != 32:
        raise ValueError("bad secretbox input sizes")
    subkey = hsalsa20(key32, nonce24[:16])
    n8 = nonce24[16:24]
    padded = b"\x00" * 32 + plain
    nblocks = (len(padded) + 63) // 64
    stream = _salsa20_stream(subkey, n8, nblocks * 64)
    body = bytes(a ^ b for a, b in zip(padded[32:], stream[32:]))
    poly_key = stream[0:32]
    tag = poly1305(body, poly_key)
    return tag + body


def secretbox_open(boxed, nonce24, key32):
    """Inverse of secretbox; returns None on MAC failure."""
    if len(boxed) < 16:
        return None
    tag, body = boxed[:16], boxed[16:]
    subkey = hsalsa20(key32, nonce24[:16])
    n8 = nonce24[16:24]
    poly_key = _salsa20_stream(subkey, n8, 32)
    if poly1305(body, poly_key) != tag:
        return None
    padded_len = 32 + len(body)
    nblocks = (padded_len + 63) // 64
    stream = _salsa20_stream(subkey, n8, nblocks * 64)
    padded = bytes(a ^ b for a, b in zip(b"\x00" * 32 + body, stream))
    return padded[32:]


def box_beforenm(sk32, pk32):
    """crypto_box_beforenm: hsalsa20(x25519(sk, pk), zeros16)."""
    return hsalsa20(x25519(sk32, pk32), b"\x00" * 16)


def server_publicbox_open(boxed, nonce24, sk32, pk32):
    """PublicBox.Decrypt exactly as the HBS server's transcription behaves.

    UCS.Utilities.Sodium.PublicBox.Decrypt routes crypto_box_open_afternm to
    crypto_secretbox — the ENCRYPT direction — which recomputes a fresh MAC
    over the ciphertext body and DISCARDS the received one, then returns
    out[32:]. Authentic boxes decrypt correctly by keystream cancellation;
    tampered ones yield deterministic garbage; the call can never fail or
    signal rejection — exactly like the real server's login path.
    """
    key = box_beforenm(sk32, pk32)
    if len(boxed) < 16:
        return None
    subkey = hsalsa20(key, nonce24[:16])
    n8 = nonce24[16:24]
    padded = b"\x00" * 16 + boxed          # wire MAC||ct -> zeros||MAC||ct
    stream = _salsa20_stream(subkey, n8, len(padded))
    out = bytearray(a ^ b for a, b in zip(padded, stream))
    return bytes(out[32:])


def server_secretbox_open(boxed, nonce24, key32):
    """SecretBox.Decrypt as the HBS server does it: the MAC is checked with
    its crypto_verify_16 transcription, which compares only 15 bytes — the
    last tag byte is never tested. Corrupting MAC[15] is accepted; anything
    else (or a desynced keystream) fails like the real server."""
    if len(boxed) < 16:
        return None
    tag, body = boxed[:16], boxed[16:]
    subkey = hsalsa20(key32, nonce24[:16])
    n8 = nonce24[16:24]
    poly_key = _salsa20_stream(subkey, n8, 32)
    computed = poly1305(body, poly_key)
    if bytes(a ^ b for a, b in zip(computed[:15], tag[:15])) != b"\x00" * 15:
        return None
    padded_len = 32 + len(body)
    nblocks = (padded_len + 63) // 64
    stream = _salsa20_stream(subkey, n8, nblocks * 64)
    padded = bytes(a ^ b for a, b in zip(b"\x00" * 32 + body, stream))
    return padded[32:]


def box(plain, nonce24, sk32, pk32):
    return secretbox(plain, nonce24, box_beforenm(sk32, pk32))


def box_open(boxed, nonce24, sk32, pk32):
    return secretbox_open(boxed, nonce24, box_beforenm(sk32, pk32))


def blake2b24(*chunks):
    h = hashlib.blake2b(digest_size=24)
    for c in chunks:
        h.update(c)
    return h.digest()


def le_increment(nonce24, times=2):
    """+times little-endian ripple — mirrors the server's Utils.Increment."""
    n = bytearray(nonce24)
    for _ in range(times):
        carry = 1
        for i in range(len(n)):
            carry += n[i]
            n[i] = carry & 0xFF
            carry >>= 8
    return bytes(n)
