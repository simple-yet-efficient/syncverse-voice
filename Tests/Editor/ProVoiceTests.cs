using System.Collections.Generic;
using NUnit.Framework;

namespace SyncVerse.Voice.Tests {
    public class ProVoiceTokenTests {
        const string Body = "{\"url\":\"wss://voice.example.com\",\"token\":\"eyJ.a.b\",\"room\":\"app_1:room-9\",\"identity\":\"p_3_ab\"," +
            "\"expiresAt\":1767225600,\"session\":\"sess.xyz\",\"sessionExpiresAt\":1767247200,\"maxRoomSize\":16}";

        [Test]
        public void ParsesTheTokenResponse () {
            var t = ProVoiceToken.Parse (Body);
            Assert.IsNotNull (t);
            Assert.AreEqual ("wss://voice.example.com", t.Url);
            Assert.AreEqual ("eyJ.a.b", t.Token);
            Assert.AreEqual ("app_1:room-9", t.Room);
            Assert.AreEqual ("p_3_ab", t.Identity);
            Assert.AreEqual (1767225600L, t.ExpiresAt);
            Assert.AreEqual ("sess.xyz", t.Session);
            Assert.AreEqual (1767247200L, t.SessionExpiresAt);
            Assert.AreEqual (16, t.MaxRoomSize);
        }

        [Test]
        public void ToleratesWhitespaceUnknownFieldsAndEscapes () {
            var t = ProVoiceToken.Parse (" {\n \"extra\" : {\"a\":[1,2,{\"b\":null}],\"c\":true} ,\"url\":\"wss://h\\/x\",\"token\":\"t\\u0041\\\"q\", \"maxRoomSize\": 8.0 } ");
            Assert.IsNotNull (t);
            Assert.AreEqual ("wss://h/x", t.Url);
            Assert.AreEqual ("tA\"q", t.Token);
            Assert.AreEqual (8, t.MaxRoomSize);
            Assert.IsNull (t.Session);
        }

        [TestCase ("")]
        [TestCase ("not json")]
        [TestCase ("{\"url\":\"wss://h\"}")]
        [TestCase ("{\"token\":\"t\"}")]
        [TestCase ("{\"url\":\"wss://h\",\"token\":\"t\"")]
        [TestCase ("[1,2]")]
        public void RejectsBadBodies (string json) {
            Assert.IsNull (ProVoiceToken.Parse (json));
        }

        [Test]
        public void NullBodyIsRejected () {
            Assert.IsNull (ProVoiceToken.Parse (null));
        }
    }

    public class ProVoiceErrorTests {
        [Test]
        public void ReadsTheApiErrorShape () {
            var e = ProVoiceError.FromResponse (403, "{\"error\":{\"code\":\"voice_disabled\",\"message\":\"Voice Pro is off for this project\"}}");
            Assert.AreEqual (403L, e.Status);
            Assert.AreEqual ("voice_disabled", e.Code);
            Assert.AreEqual ("Voice Pro is off for this project", e.Message);
            Assert.IsFalse (e.IsRetryable);
        }

        [Test]
        public void FallsBackToTheHttpStatus () {
            var e = ProVoiceError.FromResponse (502, "<html>Bad gateway</html>");
            Assert.AreEqual ("http_502", e.Code);
        }

        [TestCase ("voice_unavailable", true)]
        [TestCase ("voice_platform_full", true)]
        [TestCase ("voice_ccu_full", true)]
        [TestCase ("rate_limited", true)]
        [TestCase ("connect_timeout", true)]
        [TestCase ("invalid_ticket", false)]
        [TestCase ("voice_minutes_exhausted", false)]
        [TestCase ("origin_not_allowed", false)]
        public void Retryable (string code, bool retryable) {
            Assert.AreEqual (retryable, new ProVoiceError { Code = code }.IsRetryable);
        }
    }

    public class VoiceTokenBodyTests {
        [Test]
        public void TicketBody () {
            Assert.AreEqual ("{\"appId\":\"app_1\",\"ticket\":\"tk\\\"1\",\"playerId\":7}", VoiceTokenClient.BuildBody ("app_1", "tk\"1", null, 7));
        }

        [Test]
        public void SessionBodyReplacesTheTicket () {
            Assert.AreEqual ("{\"appId\":\"app_1\",\"session\":\"s1\",\"playerId\":7}", VoiceTokenClient.BuildBody ("app_1", "tk", "s1", 7));
        }

        [Test]
        public void PlayerIdZeroIsLeftOut () {
            Assert.AreEqual ("{\"appId\":\"a\",\"ticket\":\"t\"}", VoiceTokenClient.BuildBody ("a", "t", null, 0));
        }

        [Test]
        public void WrittenBodyParsesBack () {
            var o = VoiceJson.ParseObject (VoiceTokenClient.BuildBody ("a\\b", "line\nbreak", null, 65535));
            Assert.AreEqual ("a\\b", VoiceJson.Str (o, "appId"));
            Assert.AreEqual ("line\nbreak", VoiceJson.Str (o, "ticket"));
            Assert.AreEqual (65535.0, VoiceJson.Num (o, "playerId"));
        }
    }

    public class ProVoiceControllerTests {
        static ProVoiceToken Token (string session = "sess") {
            return new ProVoiceToken { Url = "wss://h", Token = "t", Session = session };
        }

        static ProVoiceController Started (bool fallback, out ProVoiceController.Action first) {
            var c = new ProVoiceController { FallbackToSimple = fallback };
            c.Begin ();
            first = c.Next (ProVoiceState.Idle, 0f);
            return c;
        }

        [Test]
        public void HappyPath () {
            var c = Started (true, out var a);
            Assert.AreEqual (ProVoiceController.Action.RequestToken, a);
            Assert.AreEqual (ProVoiceController.Phase.Minting, c.State);
            Assert.IsFalse (c.UseSession, "first token uses the ticket");

            c.TokenReceived (Token (), 1f);
            Assert.AreEqual (ProVoiceController.Action.Connect, c.Next (ProVoiceState.Idle, 1f));
            Assert.AreEqual (ProVoiceController.Phase.Connecting, c.State);
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Connecting, 5f));
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Connected, 6f));
            Assert.AreEqual (ProVoiceController.Phase.Connected, c.State);
            Assert.IsTrue (c.UseSession);
        }

        [Test]
        public void RefusedTokenFallsBack () {
            var c = Started (true, out _);
            c.TokenFailed (new ProVoiceError { Status = 403, Code = "voice_disabled" }, 1f);
            Assert.AreEqual (ProVoiceController.Action.FallBack, c.Next (ProVoiceState.Idle, 1f));
            Assert.AreEqual (ProVoiceController.Phase.Failed, c.State);
            Assert.AreEqual ("voice_disabled", c.LastError.Code);
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Idle, 2f), "falls back once");
        }

        [Test]
        public void ConnectTimeoutAfterTenSecondsFallsBack () {
            var c = Started (true, out _);
            c.TokenReceived (Token (), 100f);
            c.Next (ProVoiceState.Idle, 100f);
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Connecting, 109.9f));
            Assert.AreEqual (ProVoiceController.Action.FallBack, c.Next (ProVoiceState.Connecting, 110f));
            Assert.AreEqual ("connect_timeout", c.LastError.Code);
        }

        [Test]
        public void BackendFailureFallsBack () {
            var c = Started (true, out _);
            c.TokenReceived (Token (), 0f);
            c.Next (ProVoiceState.Idle, 0f);
            Assert.AreEqual (ProVoiceController.Action.FallBack, c.Next (ProVoiceState.Failed, 2f));
            Assert.AreEqual ("connect_failed", c.LastError.Code);
        }

        [Test]
        public void UnavailableFallsBackAtOnce () {
            var c = new ProVoiceController ();
            c.Unavailable ("pro_unsupported", "no backend");
            Assert.AreEqual (ProVoiceController.Action.FallBack, c.Next (ProVoiceState.Idle, 0f));
            Assert.AreEqual ("pro_unsupported", c.LastError.Code);
        }

        [Test]
        public void WithoutFallbackARefusalStopsThere () {
            var c = Started (false, out _);
            c.TokenFailed (new ProVoiceError { Code = "invalid_ticket" }, 1f);
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Idle, 1f));
            Assert.AreEqual (ProVoiceController.Phase.Failed, c.State);
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Idle, 1000f));
        }

        [Test]
        public void WithoutFallbackADroppedConnectionRemintsWithTheSession () {
            var c = Started (false, out _);
            c.TokenReceived (Token ("s1"), 0f);
            c.Next (ProVoiceState.Idle, 0f);
            c.Next (ProVoiceState.Connected, 1f);
            Assert.AreEqual (ProVoiceController.Action.RequestToken, c.Next (ProVoiceState.Disconnected, 50f));
            Assert.AreEqual (ProVoiceController.Phase.Minting, c.State);
            Assert.IsTrue (c.UseSession);

            // Server busy: wait RetryDelay, then ask again with the session.
            c.TokenFailed (new ProVoiceError { Code = "voice_unavailable" }, 51f);
            Assert.AreEqual (ProVoiceController.Phase.Waiting, c.State);
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Idle, 51f + c.RetryDelay - 0.1f));
            Assert.AreEqual (ProVoiceController.Action.RequestToken, c.Next (ProVoiceState.Idle, 51f + c.RetryDelay));
            c.TokenReceived (Token ("s1"), 70f);
            Assert.AreEqual (ProVoiceController.Action.Connect, c.Next (ProVoiceState.Idle, 70f));
        }

        [Test]
        public void ResetIgnoresLateResponses () {
            var c = Started (true, out _);
            c.Reset ();
            c.TokenReceived (Token (), 1f);
            c.TokenFailed (new ProVoiceError { Code = "invalid_ticket" }, 1f);
            Assert.AreEqual (ProVoiceController.Phase.Idle, c.State);
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Idle, 1f));
        }

        [Test]
        public void BeginStartsFreshFromTheTicket () {
            var c = Started (true, out _);
            c.TokenReceived (Token ("s1"), 0f);
            c.Begin ();
            Assert.IsFalse (c.UseSession);
            Assert.IsNull (c.Token);
        }
    }
}
