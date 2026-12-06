using System.Collections.Generic;
using NUnit.Framework;

namespace SyncVerse.Voice.Tests {
    public class ProVoiceTokenTests {
        const string Body = "{\"url\":\"wss://voice.example.com\",\"token\":\"eyJ.a.b\",\"room\":\"app_1:room-9\",\"identity\":\"p:3\",\"playerId\":3," +
            "\"expiresAt\":1767225600,\"session\":\"sess.xyz\",\"sessionExpiresAt\":1767247200,\"maxRoomSize\":16}";

        [Test]
        public void ParsesTheTokenResponse () {
            var t = ProVoiceToken.Parse (Body);
            Assert.IsNotNull (t);
            Assert.AreEqual ("wss://voice.example.com", t.Url);
            Assert.AreEqual ("eyJ.a.b", t.Token);
            Assert.AreEqual ("app_1:room-9", t.Room);
            Assert.AreEqual ("p:3", t.Identity);
            Assert.AreEqual (3, t.PlayerId);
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
        public void TicketBodyHasNoPlayerId () {
            Assert.AreEqual ("{\"appId\":\"app_1\",\"ticket\":\"tk\\\"1\"}", VoiceTokenClient.BuildBody ("app_1", ticket: "tk\"1"));
        }

        [Test]
        public void GrantBodyReplacesTheTicket () {
            Assert.AreEqual ("{\"appId\":\"app_1\",\"grant\":\"vg1.e30.c2ln\"}", VoiceTokenClient.BuildBody ("app_1", ticket: "tk", grant: "vg1.e30.c2ln"));
        }

        [Test]
        public void SessionBodyWinsOverEverything () {
            Assert.AreEqual ("{\"appId\":\"app_1\",\"session\":\"s1\"}", VoiceTokenClient.BuildBody ("app_1", "tk", "s1", "vg1.x.y"));
        }

#pragma warning disable CS0618
        [Test]
        public void ObsoleteOverloadDropsThePlayerId () {
            Assert.AreEqual ("{\"appId\":\"a\",\"ticket\":\"t\"}", VoiceTokenClient.BuildBody ("a", "t", null, 7));
        }
#pragma warning restore CS0618

        [Test]
        public void WrittenBodyParsesBack () {
            var o = VoiceJson.ParseObject (VoiceTokenClient.BuildBody ("a\\b", ticket: "line\nbreak"));
            Assert.AreEqual ("a\\b", VoiceJson.Str (o, "appId"));
            Assert.AreEqual ("line\nbreak", VoiceJson.Str (o, "ticket"));
            Assert.IsFalse (o.ContainsKey ("playerId"));
        }
    }

    public class ProVoiceRetryTests {
        [Test]
        public void WindowDoublesFromOneSecondUpToThirty () {
            var p = new ProVoiceRetryPolicy ();
            Assert.AreEqual (1f, p.Window (0));
            Assert.AreEqual (2f, p.Window (1));
            Assert.AreEqual (4f, p.Window (2));
            Assert.AreEqual (16f, p.Window (4));
            Assert.AreEqual (30f, p.Window (5));
            Assert.AreEqual (30f, p.Window (40));
            Assert.AreEqual (6, p.MaxAttempts);
        }

        [Test]
        public void FullJitterStaysInsideTheWindow () {
            var p = new ProVoiceRetryPolicy ();
            var rng = new System.Random (1234);
            for (int attempt = 0; attempt < 8; attempt++) {
                float lo = float.MaxValue, hi = 0f;
                for (int i = 0; i < 2000; i++) {
                    float d = p.Delay (attempt, rng.NextDouble ());
                    Assert.GreaterOrEqual (d, 0f);
                    Assert.Less (d, p.Window (attempt));
                    lo = System.Math.Min (lo, d);
                    hi = System.Math.Max (hi, d);
                }
                // Full jitter uses the whole window, not a band around the middle.
                Assert.Less (lo, p.Window (attempt) * 0.05f, "attempt " + attempt);
                Assert.Greater (hi, p.Window (attempt) * 0.95f, "attempt " + attempt);
            }
        }

        [Test]
        public void RetryAfterIsAMinimum () {
            var p = new ProVoiceRetryPolicy ();
            Assert.AreEqual (12f, p.Delay (0, 0.5, 12f));
            Assert.AreEqual (15f, p.Delay (5, 0.5, 2f));
        }

        [TestCase ("7", 7f)]
        [TestCase (" 2.5 ", 2.5f)]
        [TestCase ("", 0f)]
        [TestCase (null, 0f)]
        [TestCase ("Wed, 21 Oct 2026 07:28:00 GMT", 0f)]
        [TestCase ("-3", 0f)]
        public void ParsesRetryAfter (string header, float seconds) {
            Assert.AreEqual (seconds, ProVoiceError.ParseRetryAfter (header));
        }

        [Test]
        public void ErrorCarriesRetryAfter () {
            var e = ProVoiceError.FromResponse (429, "{\"error\":{\"code\":\"rate_limited\",\"message\":\"slow down\"}}", "9");
            Assert.AreEqual ("rate_limited", e.Code);
            Assert.AreEqual (9f, e.RetryAfter);
            Assert.IsTrue (e.IsRetryable);
        }

        [TestCase ("http_502", true)]
        [TestCase ("http_504", true)]
        [TestCase ("http_404", false)]
        [TestCase ("not_in_room", false)]
        [TestCase ("room_gone", false)]
        [TestCase ("invalid_grant", false)]
        public void GatewayErrorsAreRetryable (string code, bool retryable) {
            Assert.AreEqual (retryable, new ProVoiceError { Code = code }.IsRetryable);
        }
    }

    public class ProVoiceControllerTests {
        static ProVoiceToken Token (string session = "sess") {
            return new ProVoiceToken { Url = "wss://h", Token = "t", Session = session };
        }

        /// <summary>Controller with a fixed jitter value (0.5 = the middle of every window).</summary>
        static ProVoiceController Started (bool fallback, out ProVoiceController.Action first, double random = 0.5) {
            var c = new ProVoiceController { FallbackToSimple = fallback, Random01 = () => random };
            c.Begin ();
            first = c.Next (ProVoiceState.Idle, 0f);
            return c;
        }

        static void Connect (ProVoiceController c, float now, string session = "s1") {
            c.TokenReceived (Token (session), now);
            Assert.AreEqual (ProVoiceController.Action.Connect, c.Next (ProVoiceState.Idle, now));
            c.Next (ProVoiceState.Connected, now + 0.5f);
            Assert.AreEqual (ProVoiceController.Phase.Connected, c.State);
        }

        [Test]
        public void HappyPath () {
            var c = Started (true, out var a);
            Assert.AreEqual (ProVoiceController.Action.RequestToken, a);
            Assert.AreEqual (ProVoiceController.Phase.Minting, c.State);
            Assert.IsFalse (c.UseSession, "first token uses a fresh grant / the ticket");

            c.TokenReceived (Token (), 1f);
            Assert.AreEqual (ProVoiceController.Action.Connect, c.Next (ProVoiceState.Idle, 1f));
            Assert.AreEqual (ProVoiceController.Phase.Connecting, c.State);
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Connecting, 5f));
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Connected, 6f));
            Assert.AreEqual (ProVoiceController.Phase.Connected, c.State);
            Assert.IsTrue (c.UseSession);
        }

        [Test]
        public void ConnectIsHandedOverEvenIfTheBackendStillReportsTheLastFailure () {
            var c = Started (true, out _);
            c.TokenReceived (Token (), 1f);
            Assert.AreEqual (ProVoiceController.Action.Connect, c.Next (ProVoiceState.Failed, 1f));
            Assert.AreEqual (ProVoiceController.Phase.Connecting, c.State);
        }

        [Test]
        public void NonRetryableRefusalFallsBackAtOnce () {
            var c = Started (true, out _);
            c.TokenFailed (new ProVoiceError { Status = 403, Code = "voice_disabled" }, 1f);
            Assert.AreEqual (ProVoiceController.Action.FallBack, c.Next (ProVoiceState.Idle, 1f));
            Assert.AreEqual (ProVoiceController.Phase.Failed, c.State);
            Assert.AreEqual ("voice_disabled", c.LastError.Code);
            Assert.AreEqual (0, c.Attempts);
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Idle, 2f), "falls back once");
        }

        [TestCase ("rate_limited")]
        [TestCase ("voice_ccu_full")]
        [TestCase ("voice_platform_full")]
        [TestCase ("voice_unavailable")]
        [TestCase ("network")]
        public void RetryableErrorsBackOffBeforeAnyFallback (string code) {
            var c = Started (true, out _);
            var policy = c.Retry;
            float now = 0f;
            for (int attempt = 0; attempt < policy.MaxAttempts; attempt++) {
                c.TokenFailed (new ProVoiceError { Code = code }, now);
                Assert.AreEqual (ProVoiceController.Phase.Waiting, c.State, "attempt " + attempt);
                float delay = c.RetryAt - now;
                Assert.AreEqual (policy.Window (attempt) * 0.5f, delay, 1e-4, "jittered delay of attempt " + attempt);
                Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Idle, c.RetryAt - 0.01f));
                now = c.RetryAt;
                Assert.AreEqual (ProVoiceController.Action.RequestToken, c.Next (ProVoiceState.Idle, now));
            }
            // Exhausted: now (and only now) fall back.
            c.TokenFailed (new ProVoiceError { Code = code }, now);
            Assert.AreEqual (ProVoiceController.Action.FallBack, c.Next (ProVoiceState.Idle, now));
            Assert.AreEqual (code, c.LastError.Code);
            Assert.Less (now, 61f, "gives up within about a minute");
        }

        [Test]
        public void RetryAfterIsHonoured () {
            var c = Started (true, out _, random: 0.0);
            c.TokenFailed (new ProVoiceError { Code = "rate_limited", RetryAfter = 20f }, 10f);
            Assert.AreEqual (30f, c.RetryAt, 1e-4);
        }

        [Test]
        public void ConnectTimeoutIsRetriedNotFallenBack () {
            var c = Started (true, out _);
            c.TokenReceived (Token (), 100f);
            c.Next (ProVoiceState.Idle, 100f);
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Connecting, 109.9f));
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Connecting, 110f));
            Assert.AreEqual (ProVoiceController.Phase.Waiting, c.State);
            Assert.AreEqual ("connect_timeout", c.LastError.Code);
            Assert.AreEqual (ProVoiceController.Action.RequestToken, c.Next (ProVoiceState.Idle, c.RetryAt));
            Assert.IsTrue (c.UseSession, "the retry renews with the session");
        }

        [Test]
        public void BackendFailureIsRetried () {
            var c = Started (true, out _);
            c.TokenReceived (Token (), 0f);
            c.Next (ProVoiceState.Idle, 0f);
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Failed, 2f));
            Assert.AreEqual (ProVoiceController.Phase.Waiting, c.State);
            Assert.AreEqual ("connect_failed", c.LastError.Code);
        }

        [Test]
        public void UnavailableFallsBackAtOnce () {
            var c = new ProVoiceController ();
            c.Unavailable ("pro_unsupported", "no backend");
            Assert.AreEqual (ProVoiceController.Action.FallBack, c.Next (ProVoiceState.Idle, 0f));
            Assert.AreEqual ("pro_unsupported", c.LastError.Code);
        }

        [TestCase ("invalid_grant")]
        [TestCase ("invalid_ticket")]
        public void BadCredentialGetsOneFreshGrantThenStops (string code) {
            var c = Started (false, out _);
            c.TokenFailed (new ProVoiceError { Code = code }, 1f);
            Assert.AreEqual (ProVoiceController.Action.RequestToken, c.Next (ProVoiceState.Idle, 1f), "one fresh grant");
            Assert.IsFalse (c.UseSession);
            c.TokenFailed (new ProVoiceError { Code = code }, 2f);
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Idle, 2f));
            Assert.AreEqual (ProVoiceController.Phase.Failed, c.State);
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Idle, 1000f), "no retry after that");
        }

        [Test]
        public void RefusedSessionFallsBackToAFreshGrantOnce () {
            var c = Started (false, out _);
            Connect (c, 0f);
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Disconnected, 10f, "SIGNAL_CLOSE"));
            Assert.AreEqual (ProVoiceController.Action.RequestToken, c.Next (ProVoiceState.Disconnected, c.RetryAt));
            Assert.IsTrue (c.UseSession);
            c.TokenFailed (new ProVoiceError { Code = "invalid_session" }, 20f);
            Assert.AreEqual (ProVoiceController.Action.RequestToken, c.Next (ProVoiceState.Disconnected, 20f));
            Assert.IsFalse (c.UseSession, "the session is dropped: a fresh grant next");
            c.TokenFailed (new ProVoiceError { Code = "invalid_session" }, 21f);
            Assert.AreEqual (ProVoiceController.Phase.Failed, c.State);
        }

        [TestCase ("not_in_room")]
        [TestCase ("room_gone")]
        [TestCase ("voice_minutes_exhausted")]
        [TestCase ("origin_not_allowed")]
        public void NonRetryableStopsWithoutRetrying (string code) {
            var c = Started (false, out _);
            c.TokenFailed (new ProVoiceError { Code = code }, 1f);
            Assert.AreEqual (ProVoiceController.Phase.Failed, c.State);
            Assert.AreEqual (0, c.Attempts);
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Idle, 1000f));
        }

        [Test]
        public void VoiceKickStopsWithoutFallback () {
            var c = Started (true, out _);
            c.TokenFailed (new ProVoiceError { Status = 403, Code = "voice_kicked" }, 1f);
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Idle, 1f));
            Assert.AreEqual (ProVoiceController.Phase.Stopped, c.State);
        }

        [TestCase ("DUPLICATE_IDENTITY")]
        [TestCase ("ROOM_DELETED")]
        [TestCase ("PARTICIPANT_REMOVED")]
        public void FinalDisconnectReasonsNeverReconnect (string reason) {
            var c = Started (true, out _);
            Connect (c, 0f);
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Disconnected, 5f, reason));
            Assert.AreEqual (ProVoiceController.Phase.Stopped, c.State);
            Assert.AreEqual ("disconnected", c.LastError.Code);
            Assert.AreEqual (reason, c.LastError.Message);
            Assert.AreEqual (reason, c.LastDisconnectReason);
            for (float t = 6f; t < 600f; t += 7f) Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Disconnected, t, reason), "no reconnect, no fallback");
        }

        [Test]
        public void DuplicateIdentityWhileConnectingAlsoStops () {
            var c = Started (true, out _);
            c.TokenReceived (Token (), 0f);
            c.Next (ProVoiceState.Idle, 0f);
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Disconnected, 1f, "DUPLICATE_IDENTITY"));
            Assert.AreEqual (ProVoiceController.Phase.Stopped, c.State);
        }

        [Test]
        public void DropWhileConnectingIsRetried () {
            var c = Started (true, out _);
            c.TokenReceived (Token (), 0f);
            c.Next (ProVoiceState.Idle, 0f);
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Disconnected, 1f, "SIGNAL_CLOSE"));
            Assert.AreEqual (ProVoiceController.Phase.Waiting, c.State);
            Assert.AreEqual ("connect_failed", c.LastError.Code);
        }

        [TestCase ("SIGNAL_CLOSE")]
        [TestCase ("SERVER_SHUTDOWN")]
        [TestCase ("JOIN_FAILURE")]
        [TestCase ("UNKNOWN_REASON")]
        [TestCase ("")]
        public void OtherDisconnectsReconnectWithTheSessionAfterJitter (string reason) {
            var c = Started (true, out _, random: 0.25);
            Connect (c, 0f);
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Disconnected, 50f, reason));
            Assert.AreEqual (ProVoiceController.Phase.Waiting, c.State);
            Assert.AreEqual (50f + 0.25f * c.ReconnectSpread, c.RetryAt, 1e-4);
            Assert.AreEqual (ProVoiceController.Action.None, c.Next (ProVoiceState.Disconnected, c.RetryAt - 0.01f, reason));
            Assert.AreEqual (ProVoiceController.Action.RequestToken, c.Next (ProVoiceState.Disconnected, c.RetryAt, reason));
            Assert.IsTrue (c.UseSession);
        }

        [Test]
        public void ReconnectsAfterARestartAreSpreadOut () {
            // Twenty clients lose the voice server at the same instant: their re-mints must not all land together.
            var rng = new System.Random (42);
            float min = float.MaxValue, max = 0f;
            for (int i = 0; i < 20; i++) {
                var c = new ProVoiceController { Random01 = rng.NextDouble };
                c.Begin ();
                c.Next (ProVoiceState.Idle, 0f);
                Connect (c, 0f);
                c.Next (ProVoiceState.Disconnected, 100f, "SIGNAL_CLOSE");
                Assert.GreaterOrEqual (c.RetryAt, 100f);
                Assert.Less (c.RetryAt, 100f + c.ReconnectSpread);
                min = System.Math.Min (min, c.RetryAt);
                max = System.Math.Max (max, c.RetryAt);
            }
            Assert.Greater (max - min, 1f, "spread over the window, not in lockstep");
        }

        [Test]
        public void ConnectedResetsTheAttemptCounter () {
            var c = Started (true, out _);
            c.TokenFailed (new ProVoiceError { Code = "voice_unavailable" }, 0f);
            c.TokenFailed (new ProVoiceError { Code = "voice_unavailable" }, 0f); // ignored: not minting
            Assert.AreEqual (1, c.Attempts);
            c.Next (ProVoiceState.Idle, c.RetryAt);
            Connect (c, 10f);
            Assert.AreEqual (0, c.Attempts);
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
        public void BeginStartsFreshFromANewCredential () {
            var c = Started (true, out _);
            c.TokenReceived (Token ("s1"), 0f);
            c.Begin ();
            Assert.IsFalse (c.UseSession);
            Assert.IsNull (c.Token);
        }
    }

    public class VoiceTierTests {
        sealed class FakeRoom { }

        [TestCase (VoiceTier.Simple, "pro", VoiceTier.Pro)]
        [TestCase (VoiceTier.Pro, "simple", VoiceTier.Simple)]
        [TestCase (VoiceTier.Pro, "PRO", VoiceTier.Pro)]
        [TestCase (VoiceTier.Pro, null, VoiceTier.Pro)]
        [TestCase (VoiceTier.Simple, "", VoiceTier.Simple)]
        [TestCase (VoiceTier.Simple, "garbage", VoiceTier.Simple)]
        public void TheRoomDecidesWhenItHasAValue (VoiceTier preferred, string roomValue, VoiceTier expected) {
            Assert.AreEqual (expected, VoiceTierSelector.Resolve (preferred, roomValue));
        }

        [Test]
        public void OnlyTheMasterPublishesAndOnlyWhenMissing () {
            Assert.IsTrue (VoiceTierSelector.ShouldPublish (true, null));
            Assert.IsTrue (VoiceTierSelector.ShouldPublish (true, "bogus"));
            Assert.IsFalse (VoiceTierSelector.ShouldPublish (true, "simple"));
            Assert.IsFalse (VoiceTierSelector.ShouldPublish (false, null));
            Assert.AreEqual ("pro", VoiceTierSelector.ToProperty (VoiceTier.Pro));
            Assert.AreEqual ("simple", VoiceTierSelector.ToProperty (VoiceTier.Simple));
            Assert.AreEqual ("sv.voice", VoiceTierSelector.RoomProperty);
        }

        [Test]
        public void FallbackLastsForThisRoomOnlyAndLeavesThePreferenceAlone () {
            var preferred = VoiceTier.Pro;
            var s = new VoiceTierSelector ();
            var a = new FakeRoom ();
            var b = new FakeRoom ();
            Assert.AreEqual (VoiceTier.Pro, s.Update (preferred, a, "pro"));
            s.FallBack (a);
            Assert.AreEqual (VoiceTier.Simple, s.Active);
            Assert.IsTrue (s.FellBack);
            Assert.AreEqual (VoiceTier.Simple, s.Update (preferred, a, "pro"), "stays Simple in this room");
            Assert.AreEqual (VoiceTier.Pro, preferred, "the preference is an input, never written");
            Assert.AreEqual (VoiceTier.Pro, s.Update (preferred, b, "pro"), "next room starts from the room's tier again");
            Assert.IsFalse (s.FellBack);
        }

        [Test]
        public void LeavingTheRoomForgetsTheFallback () {
            var s = new VoiceTierSelector ();
            var a = new FakeRoom ();
            s.Update (VoiceTier.Pro, a, null);
            s.FallBack (a);
            s.Update (VoiceTier.Pro, null, null);
            Assert.AreEqual (VoiceTier.Pro, s.Update (VoiceTier.Pro, a, null), "rejoining is a fresh start");
        }

        [Test]
        public void ASimpleRoomOverridesAProPreference () {
            var s = new VoiceTierSelector ();
            Assert.AreEqual (VoiceTier.Simple, s.Update (VoiceTier.Pro, new FakeRoom (), "simple"));
        }

        [Test]
        public void TheFirstValidRoomValueIsLockedForTheRoom () {
            var s = new VoiceTierSelector ();
            var a = new FakeRoom ();
            Assert.AreEqual (VoiceTier.Pro, s.Update (VoiceTier.Pro, a, null), "the preference while the room has none");
            Assert.IsFalse (s.Locked);
            Assert.AreEqual (VoiceTier.Simple, s.Update (VoiceTier.Pro, a, "simple"), "the first valid value wins");
            Assert.IsTrue (s.Locked);
            Assert.AreEqual (VoiceTier.Simple, s.LockedTier);
            Assert.IsFalse (s.TakeIgnoredChange (out _));
            Assert.AreEqual (VoiceTier.Simple, s.Update (VoiceTier.Pro, a, "pro"), "a later change is ignored");
            Assert.IsTrue (s.TakeIgnoredChange (out var ignored));
            Assert.AreEqual ("pro", ignored);
            Assert.IsFalse (s.TakeIgnoredChange (out _), "reported once");
            Assert.AreEqual (VoiceTier.Simple, s.Update (VoiceTier.Pro, a, ""), "deleting it is ignored too");
            Assert.AreEqual (VoiceTier.Simple, s.Update (VoiceTier.Pro, a, "garbage"));
            Assert.IsFalse (s.TakeIgnoredChange (out _), "still reported only once per room");
        }

        [Test]
        public void AHostileMasterFlippingTheTierCausesNoSwitches () {
            var s = new VoiceTierSelector ();
            var a = new FakeRoom ();
            var last = s.Update (VoiceTier.Pro, a, "pro");
            int switches = 0;
            for (int i = 0; i < 200; i++) {
                var t = s.Update (VoiceTier.Pro, a, (i % 2 == 0) ? "simple" : (i % 3 == 0 ? "" : "pro"));
                if (t != last) switches++;
                last = t;
            }
            Assert.AreEqual (0, switches);
            Assert.AreEqual (VoiceTier.Pro, s.Active);
        }

        [Test]
        public void TheLockIsPerRoom () {
            var s = new VoiceTierSelector ();
            var a = new FakeRoom ();
            var b = new FakeRoom ();
            s.Update (VoiceTier.Pro, a, "simple");
            Assert.AreEqual (VoiceTier.Pro, s.Update (VoiceTier.Pro, b, "pro"), "another room locks its own value");
            Assert.AreEqual (VoiceTier.Pro, s.Update (VoiceTier.Pro, b, "simple"));
            s.Update (VoiceTier.Pro, null, null);
            Assert.IsFalse (s.Locked, "leaving forgets the lock");
            Assert.AreEqual (VoiceTier.Simple, s.Update (VoiceTier.Pro, b, "simple"), "rejoining locks afresh");
        }

        [Test]
        public void TheFallbackStillAppliesUnderTheLock () {
            var s = new VoiceTierSelector ();
            var a = new FakeRoom ();
            s.Update (VoiceTier.Pro, a, "pro");
            s.FallBack (a);
            Assert.AreEqual (VoiceTier.Simple, s.Update (VoiceTier.Pro, a, "pro"));
            Assert.IsTrue (s.Locked);
            Assert.AreEqual (VoiceTier.Pro, s.LockedTier);
        }

        [Test]
        public void NotFollowingTheRoomUsesThePreference () {
            var s = new VoiceTierSelector ();
            var a = new FakeRoom ();
            Assert.AreEqual (VoiceTier.Pro, s.Update (VoiceTier.Pro, a, "simple", followRoom: false));
            Assert.IsFalse (s.Locked);
            Assert.AreEqual (VoiceTier.Simple, s.Update (VoiceTier.Simple, a, "pro", followRoom: false));
        }

        [Test]
        public void TheMasterPublishesItsPreferenceThenDefendsTheLockAtALimitedRate () {
            var s = new VoiceTierSelector { RepublishInterval = 10f };
            var a = new FakeRoom ();
            Assert.IsNull (s.PublishValue (false, a, null, VoiceTier.Pro, 0f), "only the master client writes");
            Assert.IsNull (s.PublishValue (true, null, null, VoiceTier.Pro, 0f), "only in a room");
            Assert.AreEqual ("pro", s.PublishValue (true, a, null, VoiceTier.Pro, 0f), "missing: write the preference");
            s.Update (VoiceTier.Pro, a, "pro");
            Assert.IsNull (s.PublishValue (true, a, "pro", VoiceTier.Simple, 1f), "matches the lock: nothing to write");
            Assert.IsNull (s.PublishValue (true, a, "simple", VoiceTier.Simple, 5f), "changed: rate-limited");
            Assert.AreEqual ("pro", s.PublishValue (true, a, "simple", VoiceTier.Simple, 11f), "changed: the locked value, not the preference");
            Assert.IsNull (s.PublishValue (true, a, "", VoiceTier.Simple, 12f));
            Assert.AreEqual ("pro", s.PublishValue (true, a, "", VoiceTier.Simple, 21.5f));
            var b = new FakeRoom ();
            Assert.IsNull (s.PublishValue (true, b, "simple", VoiceTier.Pro, 22f), "another room with a value: not ours to change");
        }

        [Test]
        public void TheComponentNeverAssignsTier () {
            // Static check on the source: the only assignment to the public Tier field is its declaration.
            var dir = FindRuntime ();
            if (dir == null) Assert.Ignore ("package sources not found");
            foreach (var file in System.IO.Directory.GetFiles (dir, "*.cs", System.IO.SearchOption.AllDirectories)) {
                foreach (var line in System.IO.File.ReadAllLines (file)) {
                    var t = line.Trim ();
                    if (t.StartsWith ("//") || t.StartsWith ("///") || t.StartsWith ("public VoiceTier Tier =")) continue;
                    Assert.IsFalse (System.Text.RegularExpressions.Regex.IsMatch (t, @"(^|[^.\w])Tier\s*=[^=]"), file + ": " + t);
                }
            }
        }

        static string FindRuntime () {
            var d = new System.IO.DirectoryInfo (System.AppContext.BaseDirectory);
            for (int i = 0; i < 8 && d != null; i++, d = d.Parent) {
                var candidate = System.IO.Path.Combine (d.FullName, "Runtime", "Pro", "SyncVerseVoice.Pro.cs");
                if (System.IO.File.Exists (candidate)) return System.IO.Path.Combine (d.FullName, "Runtime");
            }
            var cwd = System.IO.Path.Combine (System.IO.Directory.GetCurrentDirectory (), "Runtime");
            if (System.IO.File.Exists (System.IO.Path.Combine (cwd, "Pro", "SyncVerseVoice.Pro.cs"))) return cwd;
            var inPackage = System.IO.Path.GetFullPath ("Packages/com.syncverse.voice/Runtime");
            return System.IO.Directory.Exists (inPackage) ? inPackage : null;
        }
    }

    public class ProVoiceTrackGateTests {
        [Test]
        public void TheFirstMicrophoneOfAParticipantWins () {
            var g = new ProVoiceTrackGate ();
            Assert.IsTrue (g.Offer ("p:1", "TR_A"));
            Assert.IsFalse (g.Offer ("p:1", "TR_B"), "a second microphone of the same participant");
            Assert.IsFalse (g.Offer ("p:1", "TR_C"));
            Assert.IsTrue (g.Offer ("p:1", "TR_A"), "offering the chosen one again is fine");
            Assert.IsTrue (g.Offer ("p:2", "TR_B"), "other participants have their own slot");
            Assert.IsTrue (g.IsChosen ("p:1", "TR_A"));
            Assert.IsFalse (g.IsChosen ("p:1", "TR_B"));
            Assert.AreEqual (2, g.Count);
        }

        [Test]
        public void UnpublishingTheChosenOneFreesTheSlot () {
            var g = new ProVoiceTrackGate ();
            g.Offer ("p:1", "TR_A");
            Assert.IsFalse (g.Offer ("p:1", "TR_B"));
            Assert.IsFalse (g.Release ("p:1", "TR_B"), "an extra going away changes nothing");
            Assert.IsTrue (g.IsChosen ("p:1", "TR_A"));
            Assert.IsTrue (g.Release ("p:1", "TR_A"));
            Assert.IsTrue (g.Offer ("p:1", "TR_B"), "the next one takes its place");
            Assert.IsFalse (g.Offer ("p:1", "TR_C"));
        }

        [Test]
        public void LeavingAndClearingForget () {
            var g = new ProVoiceTrackGate ();
            g.Offer ("p:1", "TR_A");
            g.Offer ("p:2", "TR_B");
            g.Forget ("p:1");
            Assert.IsTrue (g.Offer ("p:1", "TR_Z"));
            g.Clear ();
            Assert.AreEqual (0, g.Count);
            Assert.IsTrue (g.Offer ("p:2", "TR_Y"));
        }

        [Test]
        public void MissingIdsAreNeverChosen () {
            var g = new ProVoiceTrackGate ();
            Assert.IsFalse (g.Offer (null, "TR_A"));
            Assert.IsFalse (g.Offer ("p:1", null));
            Assert.IsFalse (g.Offer ("p:1", ""));
            Assert.IsFalse (g.IsChosen ("p:1", null));
            Assert.AreEqual (0, g.Count);
            g.Forget (null);
        }
    }

    public class ProVoiceRulesTests {
        [TestCase ("p:7", "7", true, 7)]
        [TestCase ("p:65535", "65535", true, 65535)]
        [TestCase ("p:7", "8", false, 0)]
        [TestCase ("p:7", null, false, 0)]
        [TestCase ("p:7", "07", false, 0)]
        [TestCase ("p:07", "7", false, 0)]
        [TestCase ("p:0", "0", false, 0)]
        [TestCase ("p:65536", "65536", false, 0)]
        [TestCase ("u:7", "7", false, 0)]
        [TestCase ("g:abc", "7", false, 0)]
        [TestCase ("p_7", "7", false, 0)]
        [TestCase ("p:7x", "7", false, 0)]
        [TestCase ("", "7", false, 0)]
        [TestCase (null, "7", false, 0)]
        public void KnownPlayersComeFromTheMediaIdentity (string identity, string attribute, bool known, int id) {
            Assert.AreEqual (known, ProVoiceRules.TryParsePlayer (identity, attribute, out var playerId));
            Assert.AreEqual (id, (int) playerId);
        }

        [TestCase ("DUPLICATE_IDENTITY", true)]
        [TestCase ("ROOM_DELETED", true)]
        [TestCase ("PARTICIPANT_REMOVED", true)]
        [TestCase ("CLIENT_INITIATED", true)]
        [TestCase ("SIGNAL_CLOSE", false)]
        [TestCase ("SERVER_SHUTDOWN", false)]
        [TestCase ("", false)]
        [TestCase (null, false)]
        public void FinalDisconnects (string reason, bool final) {
            Assert.AreEqual (final, ProVoiceRules.IsFinalDisconnect (reason));
        }

        [TestCase (true, MicrophoneState.Running, true)]
        [TestCase (true, MicrophoneState.Failed, false)]
        [TestCase (true, MicrophoneState.Requesting, false)]
        [TestCase (true, MicrophoneState.Stopped, false)]
        [TestCase (false, MicrophoneState.Running, false)]
        public void TransmittingNeedsAGrantedLiveMicrophone (bool wanted, MicrophoneState state, bool transmitting) {
            Assert.AreEqual (transmitting, ProVoiceRules.IsTransmitting (wanted, state));
        }
    }
}
