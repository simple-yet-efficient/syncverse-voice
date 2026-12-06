using System;

namespace SyncVerse.Voice {
    /// <summary>
    /// The Pro tier's decisions, without Unity or network code so they can be tested: when to ask for a token (a fresh
    /// grant or ticket first, the voice session afterwards), the connect timeout, retries with backoff and jitter, when
    /// to stop for good and when to give up and fall back to Simple. <see cref="SyncVerseVoice"/> feeds it events and
    /// acts on <see cref="Next"/>.
    /// </summary>
    public sealed class ProVoiceController {
        public enum Phase {
            /// <summary>Not in a joined room, or not started.</summary>
            Idle,
            /// <summary>Waiting for a voice grant and <c>POST /voice/token</c>.</summary>
            Minting,
            /// <summary>Token received; the backend is connecting.</summary>
            Connecting,
            Connected,
            /// <summary>Waiting until <see cref="RetryAt"/> before asking again (retryable failure, or a dropped connection).</summary>
            Waiting,
            /// <summary>Gave up (non-retryable error, or retries exhausted). With <see cref="FallbackToSimple"/> the component switches to Simple for this room.</summary>
            Failed,
            /// <summary>The voice server ended this client's session for good (duplicate identity, removed, room deleted, kicked): no reconnect and no fallback.</summary>
            Stopped,
        }

        public enum Action {
            None,
            /// <summary>Request a token: with the voice session when <see cref="UseSession"/>, else with a fresh grant (or the room ticket).</summary>
            RequestToken,
            /// <summary>Hand <see cref="Token"/> to the backend.</summary>
            Connect,
            /// <summary>Switch to Simple for this room.</summary>
            FallBack,
        }

        /// <summary>Seconds from token to Connected before it counts as failed (retryable).</summary>
        public float ConnectTimeout = 10f;
        /// <summary>A dropped connection re-mints after a random delay in [0, ReconnectSpread) s, so a voice server restart does not get every client back in the same instant.</summary>
        public float ReconnectSpread = 3f;
        public ProVoiceRetryPolicy Retry = new ProVoiceRetryPolicy ();
        public bool FallbackToSimple = true;
        /// <summary>Uniform random in [0, 1) for the jitter. Replace in tests.</summary>
        public Func<double> Random01 = DefaultRandom;

        public Phase State { get; private set; }
        public ProVoiceToken Token { get; private set; }
        public ProVoiceError LastError { get; private set; }
        /// <summary>The next token request uses the voice session instead of a fresh grant / the ticket.</summary>
        public bool UseSession => Token != null && !string.IsNullOrEmpty (Token.Session);
        public float RetryAt { get; private set; }
        /// <summary>Retryable failures since the last successful connect.</summary>
        public int Attempts { get; private set; }
        /// <summary>The LiveKit reason of the last disconnect, if the backend reported one.</summary>
        public string LastDisconnectReason { get; private set; }

        float deadline;
        Action pending;
        bool freshCredentialRetried;
        bool sessionRefused;

        static readonly Random shared = new Random ();
        static double DefaultRandom () {
            lock (shared) return shared.NextDouble ();
        }

        /// <summary>The local player joined a room: start from a fresh credential.</summary>
        public void Begin () {
            Token = null;
            LastError = null;
            LastDisconnectReason = null;
            Attempts = 0;
            freshCredentialRetried = false;
            sessionRefused = false;
            State = Phase.Minting;
            pending = Action.RequestToken;
        }

        /// <summary>Left the room, or the tier changed.</summary>
        public void Reset () {
            Token = null;
            Attempts = 0;
            State = Phase.Idle;
            pending = Action.None;
        }

        /// <summary>No backend on this platform, no credential, etc.: give up at once.</summary>
        public void Unavailable (string code, string message) {
            GiveUp (new ProVoiceError { Code = code, Message = message });
        }

        public void TokenReceived (ProVoiceToken token, float now) {
            if (State != Phase.Minting) return;
            Token = token;
            State = Phase.Connecting;
            deadline = now + ConnectTimeout;
            pending = Action.Connect;
        }

        public void TokenFailed (ProVoiceError error, float now) {
            if (State != Phase.Minting) return;
            LastError = error;
            switch (error.Code) {
                case "invalid_session":
                    // The session is gone (expired, or the player left and came back): one fresh grant, then stop.
                    Token = null;
                    if (!sessionRefused) {
                        sessionRefused = true;
                        AskAgain ();
                        return;
                    }
                    GiveUp (error);
                    return;
                case "invalid_grant":
                case "invalid_ticket":
                    // Grants are single use and short lived; one more fresh one, then stop.
                    if (!freshCredentialRetried) {
                        freshCredentialRetried = true;
                        AskAgain ();
                        return;
                    }
                    GiveUp (error);
                    return;
            }
            if (error.IsFinal) Stop (error);
            else if (error.IsRetryable) RetryLater (error, now);
            else GiveUp (error);
        }

        /// <summary>
        /// Called every frame with the backend state (and its last disconnect reason). Returns what to do now.
        /// </summary>
        public Action Next (ProVoiceState backend, float now, string disconnectReason = null) {
            if (pending != Action.None) {
                // Act first: the backend state still describes the previous connection until Connect runs.
                var p = pending;
                pending = Action.None;
                return p;
            }
            switch (State) {
                case Phase.Connecting:
                    if (backend == ProVoiceState.Connected) {
                        State = Phase.Connected;
                        LastError = null;
                        Attempts = 0;
                        freshCredentialRetried = false;
                        sessionRefused = false;
                    } else if (backend == ProVoiceState.Disconnected && ProVoiceRules.IsFinalDisconnect (disconnectReason)) {
                        LastDisconnectReason = disconnectReason;
                        Stop (new ProVoiceError { Code = "disconnected", Message = disconnectReason });
                    } else if (backend == ProVoiceState.Failed || backend == ProVoiceState.Disconnected) {
                        LastDisconnectReason = disconnectReason;
                        RetryLater (new ProVoiceError { Code = "connect_failed", Message = disconnectReason }, now);
                    }
                    else if (now >= deadline) RetryLater (new ProVoiceError { Code = "connect_timeout", Message = ConnectTimeout + " s" }, now);
                    break;
                case Phase.Connected:
                    if (backend == ProVoiceState.Disconnected || backend == ProVoiceState.Failed) {
                        LastDisconnectReason = disconnectReason;
                        if (ProVoiceRules.IsFinalDisconnect (disconnectReason)) {
                            Stop (new ProVoiceError { Code = "disconnected", Message = disconnectReason });
                        } else {
                            // The client library did not recover the connection: a new token with the session, after a
                            // random delay so a server restart does not produce a stampede.
                            State = Phase.Waiting;
                            RetryAt = now + (float) (Clamp01 (Random01 ()) * Math.Max (0f, ReconnectSpread));
                        }
                    }
                    break;
                case Phase.Waiting:
                    if (now >= RetryAt) AskAgain ();
                    break;
            }
            var a = pending;
            pending = Action.None;
            return a;
        }

        void AskAgain () {
            State = Phase.Minting;
            pending = Action.RequestToken;
        }

        void RetryLater (ProVoiceError error, float now) {
            LastError = error;
            if (Attempts >= Retry.MaxAttempts) {
                GiveUp (error);
                return;
            }
            float delay = Retry.Delay (Attempts, Clamp01 (Random01 ()), error.RetryAfter);
            Attempts++;
            State = Phase.Waiting;
            RetryAt = now + delay;
            pending = Action.None;
        }

        void GiveUp (ProVoiceError error) {
            LastError = error;
            State = Phase.Failed;
            pending = FallbackToSimple ? Action.FallBack : Action.None;
        }

        void Stop (ProVoiceError error) {
            LastError = error;
            State = Phase.Stopped;
            pending = Action.None;
        }

        static double Clamp01 (double v) {
            return v < 0 ? 0 : v >= 1 ? 0.999999 : v;
        }
    }
}
