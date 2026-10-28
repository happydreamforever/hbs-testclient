using System;
using System.Drawing;
using System.Windows.Forms;

namespace Hbs.TestClient
{
    /// <summary>
    /// The field guide: every server behaviour this client was built around,
    /// all of them verified against the actual server code (and, where noted,
    /// against the mock's independent implementation in tools/mockserver.py).
    /// </summary>
    public class QuirksPanel : Panel, IUiTick
    {
        public QuirksPanel(Action<string> log)
        {
            DoubleBuffered = true;

            TextBox doc = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                BackColor = Color.FromArgb(16, 16, 22),
                ForeColor = Color.FromArgb(210, 210, 210),
                Font = new Font(FontFamily.GenericMonospace, 9f),
                Text = Doc
            };
            Controls.Add(doc);
        }

        public void UiTick()
        {
        }

        private const string Doc = @"
SERVER QUIRKS — HBS private server, as verified in source + vs the mock

FRAMING (TCP 9339: u16 id | u24 len | u16 version, big-endian)
 1. Partial tails are retained: Device.Process consumes complete frames and
    Token.KeepTail keeps every incomplete header/payload, including 1-6 bytes.
    Garbage trailers can poison the next frame; use valid fragmentation probes.
 2. The receive path uses a 2048-byte SAEA buffer: a frame bigger than ~2042
    bytes needs segment accumulation. Probe: oversized 2100-byte 10108.
 3. Unknown message ids are consumed and their recv nonce advances anyway.

LOGIN CRYPTO (X25519 + XSalsa20-Poly1305, keys from the stock client)
 4. 10101 box nonce = blake2b(clientPK||serverPK) truncated to 24 bytes.
 5. 20104/20103 are boxed with blake2b(SNonce||clientPK||serverPK) — the
    server's Authentication_OK nonce, NOT the login nonce. The plaintext is
    RNonce(24) || clientPK(32) || body, so parsers must read at offset 56.
 6. 20103 (auth failed) IS encrypted even though the failure path 'skips'
    crypto: the Authentication constructor already set State.LOGIN before
    CheckClient runs. A version-gate rejection arrives boxed.
 7. Post-login SecretBox key = the CLIENT public key, both directions, and
    BOTH nonce counters step +2 (little-endian) per frame, not +1.

CRYPTO IMPLEMENTATION ODDITIES (tests in mockserver --selftest)
 8. verify_16 compares only 15 of 16 MAC bytes — flipping the LAST Poly1305
    byte of a frame still authenticates. Flipping the first is rejected.
 9. PublicBox.Decrypt never fails: it routes to crypto_secretbox in the
    ENCRYPT direction (recomputes the MAC, ignores the received one) and
    returns payload[32:]. Garbage decrypts to garbage, always.
10. crypto_stream_xor always applies hsalsa20(k, nonce[:16]) — the box path
    is therefore double-hsalsa20'd (beforenm, then the secretbox subkey).

ACCOUNT / PAIRING BEHAVIOUR (the useful ones)
11. WebAPI /api/login seeds an IP-pairing cache (~120 s): the NEXT game login
    from the same IP is force-paired to that account — submitted UserID and
    UserToken are overridden. This is how the WebAPI tab and Connection tab
    chain together.
12. UserID <= 0 OR empty UserToken => the server CREATES a new account
    (NewUser path). The stress tab therefore defaults to a FIXED positive
    id + token; per-session account creation is an explicit opt-in checkbox.
13. A positive UserID with ANY token logs in — GetPlayer does not validate
    the token. 'Wrong password' only exists on the WebAPI side.
14. SAEA pool exhaustion shows up as a TCP-accepted connection that never
    answers 10100 — counted as HUNG in the stress summary, separate from
    transport failures. Pool size is MaxOnlinePlayers + 1.

WEB API (HTTP 8088, JSON)
15. Rate limiter: 10 requests / minute / IP; overflows answer 429 and the
    stress tools count them separately. webstress --pace paces to the limit.
16. Keep-alive: the server speaks HTTP/1.1 — request bodies must be drained
    before an early 429 or the next pipelined request 501s.

PROBES THIS CLIENT SHIPS (Stress tab checkboxes / harness flags)
    oversized   10108 with a 2100-byte payload (crosses the 2048 buffer)
    coalesced   two 10108 frames in ONE TCP write (nonce desync detector)
    fragmented  a valid encrypted frame split across two writes (E2E)
                (TCP may coalesce writes; parser contracts test exact cuts)
    raw trailer intentionally malformed bytes; may stall later frames until close
";
    }
}
