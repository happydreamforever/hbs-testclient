using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Hbs.Core.Crypto;
using Hbs.Core.Game;
using Hbs.Core.Protocol;

namespace Hbs.Harness
{
    /// <summary>Forces a live frame to arrive while the auth reply drains parked frames.</summary>
    internal static class GameSessionOrderingTests
    {
        internal static bool Verify()
        {
            using (GameSession session = new GameSession())
            using (ManualResetEventSlim firstDelivered = new ManualResetEventSlim())
            using (ManualResetEventSlim releaseFirst = new ManualResetEventSlim())
            using (ManualResetEventSlim liveEntered = new ManualResetEventSlim())
            using (ManualResetEventSlim liveFinished = new ManualResetEventSlim())
            {
                Thread drain = null;
                Thread live = null;
                try
                {
                    byte[] key = Enumerable.Range(1, 32).Select(n => (byte)n).ToArray();
                    byte[] initialNonce = new byte[24];
                    initialNonce[0] = 20;
                    NonceCounter wireNonce = new NonceCounter(initialNonce);
                    List<int> delivered = new List<int>();
                    bool payloadsMatch = true;
                    Exception drainError = null, liveError = null;
                    SetField(session, "_clientPublicKey", key);
                    SetField(session, "_decryptPhase", true);
                    Frame[] frames = Enumerable.Range(1, 3).Select(n =>
                    {
                        wireNonce.Increment();
                        return new Frame(24500 + n,
                            GameCrypto.SecretBoxEncrypt(new[] { (byte)n }, wireNonce.ToArray(), key), 1);
                    }).ToArray();

                    session.FrameReceived += frame =>
                    {
                        lock (delivered)
                        {
                            delivered.Add(frame.Id);
                            payloadsMatch &= frame.Payload.SequenceEqual(new[] { (byte)(frame.Id - 24500) });
                        }
                        if (frame.Id == 24501)
                        {
                            firstDelivered.Set();
                            if (!releaseFirst.Wait(5000))
                                throw new TimeoutException("test did not release the first parked-frame callback");
                        }
                    };
                    // These two frames reached the receive pump before the login
                    // continuation had parsed 20104's RNonce.
                    Invoke(session, "DispatchFrame", frames[0]);
                    Invoke(session, "DispatchFrame", frames[1]);
                    drain = new Thread(() =>
                    {
                        try { Invoke(session, "SetRNonce", initialNonce); }
                        catch (Exception ex) { drainError = ex; }
                    }) { IsBackground = true };
                    drain.Start();
                    if (!firstDelivered.Wait(5000))
                        throw new TimeoutException("parked-frame drain did not reach its first callback");

                    live = new Thread(() =>
                    {
                        liveEntered.Set();
                        try { Invoke(session, "DispatchFrame", frames[2]); }
                        catch (Exception ex) { liveError = ex; }
                        finally { liveFinished.Set(); }
                    }) { IsBackground = true };
                    live.Start();
                    if (!liveEntered.Wait(5000))
                        throw new TimeoutException("live receive worker did not start");
                    // The old code publishes _rnonce before the drain completes:
                    // frame 3 consumes frame 2's nonce here, then frame 2 consumes
                    // frame 3's nonce. Both MACs fail. The fixed receive gate
                    // holds frame 3 until both parked callbacks finish.
                    bool overtookDrain = liveFinished.Wait(250);
                    releaseFirst.Set();
                    if (!drain.Join(5000) || !live.Join(5000))
                        throw new TimeoutException("receive workers did not complete");
                    if (drainError != null) throw drainError;
                    if (liveError != null) throw liveError;
                    if (overtookDrain || session.CryptoFailures != 0 || !payloadsMatch
                        || !delivered.SequenceEqual(new[] { 24501, 24502, 24503 })
                        || session.RNonceHex != wireNonce.ToString())
                        throw new InvalidOperationException("live receive overtook parked auth frames: overtook="
                            + overtookDrain + ", MAC failures=" + session.CryptoFailures
                            + ", delivered=" + string.Join(",", delivered));
                    return true;
                }
                catch (Exception ex)
                {
                    Console.WriteLine("  FAIL session/auth-burst-ordering: " + ex.GetType().Name + ": " + ex.Message);
                    return false;
                }
                finally
                {
                    releaseFirst.Set();
                    if (drain != null) drain.Join(5000);
                    if (live != null) live.Join(5000);
                }
            }
        }

        private static void SetField(object owner, string name, object value)
        {
            owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(owner, value);
        }

        private static void Invoke(object owner, string name, object argument)
        {
            owner.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(owner, new[] { argument });
        }
    }
}
