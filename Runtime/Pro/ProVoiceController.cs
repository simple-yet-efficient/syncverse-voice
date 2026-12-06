namespace SyncVerse.Voice {
    /// <summary>
    /// The Pro tier's decisions, without Unity or network code so they can be tested: when to ask for a token (ticket
    /// first, session afterwards), the connect timeout, when to retry, and when to give up and fall back to Simple.
    /// <see cref="SyncVerseVoice"/> feeds it events and acts on <see cref="Next"/>.
    /// </summary>
    public sealed class ProVoiceController {
        public enum Phase {
            /// <summary>Not in a joined room, or not started.</summary>
            Idle,
            /// <summary>Waiting for <c>POST /voice/token</c>.</summary>
            Minting,
            /// <summary>Token received; the backend is connecting.</summary>
            Connecting,
            Connected,
            /// <summary>Failed; waiting until <see cref="RetryAt"/> (session available and the error is retryable).</summary>
            Waiting,
            /// <summary>Gave up. With <see cref="FallbackToSimple"/> the component switches to Simple.</summary>
            Failed,
        }

        public enum Action {
            None,
            /// <summary>Request a token with <see cref="UseSession"/> (session) or the room ticket.</summary>
            RequestToken,
            /// <summary>Hand <see cref="Token"/> to the backend.</summary>
            Connect,
            /// <summary>Switch to Simple (raise OnTierChanged).</summary>
            FallBack,
        }

        /// <summary>Seconds from token to Connected before it counts as failed.</summary>
        public float ConnectTimeout = 10f;
        /// <summary>Seconds before asking again after a retryable failure (when not falling back).</summary>
        public float RetryDelay = 15f;
        public bool FallbackToSimple = true;

        public Phase State { get; private set; }
        public ProVoiceToken Token { get; private set; }
        public ProVoiceError LastError { get; private set; }
        /// <summary>The next token request uses the voice session instead of the room ticket.</summary>
        public bool UseSession => Token != null && !string.IsNullOrEmpty (Token.Session);
        public float RetryAt { get; private set; }

        float deadline;
        Action pending;

        /// <summary>The local player joined a room: start from a fresh ticket.</summary>
        public void Begin () {
            Token = null;
            LastError = null;
            State = Phase.Minting;
            pending = Action.RequestToken;
        }

        /// <summary>Left the room, or the tier changed.</summary>
        public void Reset () {
            Token = null;
            State = Phase.Idle;
            pending = Action.None;
        }

        /// <summary>No backend on this platform, no ticket, etc.: fail at once.</summary>
        public void Unavailable (string code, string message) {
            Fail (new ProVoiceError { Code = code, Message = message }, 0f, allowRetry: false);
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
            Fail (error, now, allowRetry: true);
        }

        /// <summary>Called every frame with the backend state. Returns what to do now.</summary>
        public Action Next (ProVoiceState backend, float now) {
            switch (State) {
                case Phase.Connecting:
                    if (backend == ProVoiceState.Connected) { State = Phase.Connected; LastError = null; }
                    else if (backend == ProVoiceState.Failed) Fail (new ProVoiceError { Code = "connect_failed" }, now, allowRetry: true);
                    else if (now >= deadline) Fail (new ProVoiceError { Code = "connect_timeout", Message = ConnectTimeout + " s" }, now, allowRetry: true);
                    break;
                case Phase.Connected:
                    // A dropped connection that the client library did not recover: get a fresh token with the session.
                    if (backend == ProVoiceState.Disconnected || backend == ProVoiceState.Failed) {
                        State = Phase.Minting;
                        pending = Action.RequestToken;
                    }
                    break;
                case Phase.Waiting:
                    if (now >= RetryAt) {
                        State = Phase.Minting;
                        pending = Action.RequestToken;
                    }
                    break;
            }
            var a = pending;
            pending = Action.None;
            return a;
        }

        void Fail (ProVoiceError error, float now, bool allowRetry) {
            LastError = error;
            if (FallbackToSimple) {
                State = Phase.Failed;
                pending = Action.FallBack;
                return;
            }
            if (allowRetry && error.IsRetryable && UseSession) {
                State = Phase.Waiting;
                RetryAt = now + RetryDelay;
                pending = Action.None;
                return;
            }
            State = Phase.Failed;
            pending = Action.None;
        }
    }
}
