#!/usr/bin/env python3
"""Regenerates src/Hbs.Harness/Vectors/vectors.json from authoritative sources.

Sources (do not hand-edit vectors.json — rerun this script instead):
  - X25519 §5.2: RFC 7748 text.
  - X25519 §6.1: RFC 7748 input scalars; public keys + shared secret recomputed
    here with the OpenSSL-backed `cryptography` package (not our own code).
  - secretbox: libsodium test/default/secretbox.{c,exp} (fetched, parsed).
  - blake2b-24: stdlib hashlib (the reference Blake2b implementation).

The C# harness selftest and `mockserver.py --selftest` must both pass every
vector; the two implementations share no code, so agreement is real evidence.
"""

import hashlib
import json
import os
import re

from cryptography.hazmat.primitives.asymmetric import x25519 as x25519_mod

TOOLS = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(TOOLS, "..", "src", "Hbs.Harness", "Vectors", "vectors.json")

# ---------------------------------------------------------------- X25519 (RFC 7748)
# §5.2 u-coordinates are stored with the RFC-required input mask already
# applied (u[31] &= 0x7f). X25519 is DEFINED to mask bit 255 of u; the
# server's TweetNaCl transcription relies on the caller for that, so storing
# masked inputs keeps every implementation variant comparable.


def _mask_u(hex_u):
    raw = bytearray(bytes.fromhex(hex_u))
    raw[31] &= 0x7F
    return raw.hex()


X25519 = [
    {
        "name": "rfc7748_5.2_1",
        "scalar": "a546e36bf0527c9d3b16154b82465edd62144c0ac1fc5a18506a2244ba449ac4",
        "u": _mask_u("e6db6867583030db3594c1a424b15f7c726624ec26b3353b10a903a6d0ab1c4c"),
        "expected": "c3da55379de9c6908e94ea4df28d084f32eccf03491c71f754b4075577a28552",
    },
    {
        "name": "rfc7748_5.2_2",
        "scalar": "4b66e9d4d1b4673c5ad22691957d6af5c11b6421e0ea01d42ca4169e7918ba0d",
        "u": _mask_u("e5210f12786811d3f4b7959d0538ae2c31dbe7106fc03c3efc4cd549c715a493"),
        "expected": "95cbde9476e8907d7aade45cb4b873f88b595a68799fa152e6f8f7647aac7957",
    },
]

# §6.1 inputs from the RFC; outputs computed with OpenSSL via `cryptography`.
ALICE_SK = "77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a"
BOB_SK = "5dab087e624a8a4b79e17f8b83800ee66f3bb1292618b6fd1c2f8b27ff88e0eb"

alice = x25519_mod.X25519PrivateKey.from_private_bytes(bytes.fromhex(ALICE_SK))
bob = x25519_mod.X25519PrivateKey.from_private_bytes(bytes.fromhex(BOB_SK))
alice_pub = alice.public_key().public_bytes_raw().hex()
bob_pub = bob.public_key().public_bytes_raw().hex()
shared = alice.exchange(x25519_mod.X25519PublicKey.from_public_bytes(bytes.fromhex(bob_pub))).hex()

X25519.append({
    "name": "rfc7748_6.1",
    "scalar": ALICE_SK,
    "u": bob_pub,
    "expected": shared,
    "alice_public": alice_pub,
    "bob_private": BOB_SK,
})

# ---------------------------------------------------------------- secretbox (libsodium)

SRC = "/tmp/secretbox.c"
EXP = "/tmp/secretbox.exp"


def grab_c(name, text):
    body = re.search(r"\b" + name + r"\[\d*\] = \{(.*?)\};", text, re.S).group(1)
    toks = re.findall(r"0x[0-9a-fA-F]{2}|\b0\b(?![x0-9a-f])", body)
    return bytes(int(t, 16) for t in toks)


src = open(SRC).read()
exp = open(EXP).read()
sb_key = grab_c("firstkey", src)
sb_nonce = grab_c("nonce", src)
sb_m = grab_c("m", src)
wire = bytes(int(x, 16) for x in re.findall(r"0x([0-9a-fA-F]{2})", exp)[:147])

SECRETBOX = {
    "name": "libsodium_secretbox",
    "key": sb_key.hex(),
    "nonce": sb_nonce.hex(),
    "plaintext": sb_m[32:].hex(),
    "boxed": wire.hex(),  # wire form MAC(16) || ciphertext
}

# ---------------------------------------------------------------- blake2b-24 (hashlib)

BLAKE2B24 = []
for msg in [b"", b"abc", b"HBS login nonce", bytes(range(256))]:
    BLAKE2B24.append({
        "message": msg.hex(),
        "digest": hashlib.blake2b(msg, digest_size=24).hexdigest(),
    })

DOC = {
    "_comment": "Known-answer tests shared by Hbs.Harness (C#) and tools/mockserver.py. Regenerate with tools/gen_vectors.py.",
    "x25519": X25519,
    "secretbox": SECRETBOX,
    "blake2b24": BLAKE2B24,
}

os.makedirs(os.path.dirname(OUT), exist_ok=True)
with open(OUT, "w") as f:
    json.dump(DOC, f, indent=2)
    f.write("\n")
print("wrote", os.path.normpath(OUT))
print("x25519 vectors:", len(X25519), "| shared:", shared)
print("secretbox boxed:", wire[:8].hex(), "...", wire[-8:].hex())
