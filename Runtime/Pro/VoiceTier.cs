using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SyncVerse.Voice {
    /// <summary>Which voice path <see cref="SyncVerseVoice"/> uses.</summary>
    public enum VoiceTier {
        /// <summary>Opus packets over the SyncVerse room socket (<see cref="RoomRelayTransport"/>). No extra server.</summary>
        Simple,
        /// <summary>WebRTC through the SyncVerse voice server (LiveKit), with a token from the SyncVerse API. The project must enable Voice Pro.</summary>
        Pro,
    }

    /// <summary>Answer of <c>POST {ApiUrl}/voice/token</c> (syncverse-cloud <c>VoiceTokenResponse</c>).</summary>
    public sealed class ProVoiceToken {
        /// <summary>Signalling URL (wss://...).</summary>
        public string Url;
        /// <summary>LiveKit access token for one room, microphone only.</summary>
        public string Token;
        public string Room;
        /// <summary>Media identity: <c>p:&lt;playerId&gt;</c> (one per player per room).</summary>
        public string Identity;
        /// <summary>The SyncVerse player id the API read from signed data (0 if absent).</summary>
        public int PlayerId;
        /// <summary>Token expiry, unix ms (bounds only the first connect).</summary>
        public long ExpiresAt;
        /// <summary>Gets new tokens for the same room without a ticket.</summary>
        public string Session;
        public long SessionExpiresAt;
        /// <summary>0 = unlimited.</summary>
        public int MaxRoomSize;

        /// <summary>Parses the JSON body; null if a required field is missing.</summary>
        public static ProVoiceToken Parse (string json) {
            var o = VoiceJson.ParseObject (json);
            if (o == null) return null;
            var t = new ProVoiceToken {
                Url = VoiceJson.Str (o, "url"),
                Token = VoiceJson.Str (o, "token"),
                Room = VoiceJson.Str (o, "room"),
                Identity = VoiceJson.Str (o, "identity"),
                PlayerId = (int) VoiceJson.Num (o, "playerId"),
                ExpiresAt = (long) VoiceJson.Num (o, "expiresAt"),
                Session = VoiceJson.Str (o, "session"),
                SessionExpiresAt = (long) VoiceJson.Num (o, "sessionExpiresAt"),
                MaxRoomSize = (int) VoiceJson.Num (o, "maxRoomSize"),
            };
            if (string.IsNullOrEmpty (t.Url) || string.IsNullOrEmpty (t.Token)) return null;
            return t;
        }
    }

    /// <summary>A refused or failed token request.</summary>
    public sealed class ProVoiceError {
        /// <summary>HTTP status; 0 for a network error.</summary>
        public long Status;
        /// <summary>syncverse-cloud <c>VoiceTokenErrorCode</c> (voice_disabled, invalid_grant, invalid_ticket, voice_ccu_full ...), or "network", "bad_response", "pro_unsupported", "no_ticket", "connect_failed", "connect_timeout", "disconnected" (the voice server ended the session; <see cref="Message"/> holds the LiveKit reason).</summary>
        public string Code;
        public string Message;
        /// <summary>Seconds from the <c>Retry-After</c> header (0 if none). A retry never comes sooner.</summary>
        public float RetryAfter;

        public override string ToString () { return Code + (string.IsNullOrEmpty (Message) ? "" : ": " + Message); }

        /// <summary>Worth asking again later (capacity, outages), as opposed to a configuration problem.</summary>
        public bool IsRetryable {
            get {
                switch (Code) {
                    case "voice_unavailable":
                    case "voice_platform_full":
                    case "voice_ccu_full":
                    case "rate_limited":
                    case "network":
                    case "connect_failed":
                    case "connect_timeout":
                        return true;
                    default:
                        // A proxy or gateway error without the API's JSON body (502 during a deploy, 504 ...).
                        return Code != null && Code.StartsWith ("http_5", StringComparison.Ordinal);
                }
            }
        }

        /// <summary>
        /// The voice server removed this client for good, or the request can never succeed for this player in this
        /// room: no retry and no fallback to Simple (falling back would undo a moderation decision).
        /// </summary>
        public bool IsFinal {
            get {
                switch (Code) {
                    case "voice_kicked":
                    case "disconnected":
                        return true;
                    default:
                        return false;
                }
            }
        }

        /// <summary>Parses a <c>Retry-After</c> header in seconds (HTTP dates are not used by the API); 0 if absent or bad.</summary>
        public static float ParseRetryAfter (string header) {
            if (string.IsNullOrEmpty (header)) return 0f;
            return float.TryParse (header.Trim (), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s > 0f && s < 3600f ? s : 0f;
        }

        /// <summary>Reads <c>{"error":{"code","message"}}</c>; falls back to the HTTP status.</summary>
        public static ProVoiceError FromResponse (long status, string body, string retryAfter = null) {
            var e = new ProVoiceError { Status = status, Code = "http_" + status, Message = "", RetryAfter = ParseRetryAfter (retryAfter) };
            var o = VoiceJson.ParseObject (body);
            if (o != null && o.TryGetValue ("error", out var inner) && inner is Dictionary<string, object> err) {
                var code = VoiceJson.Str (err, "code");
                if (!string.IsNullOrEmpty (code)) e.Code = code;
                e.Message = VoiceJson.Str (err, "message") ?? "";
            }
            return e;
        }
    }

    /// <summary>
    /// Minimal JSON for the token endpoint (flat objects of strings, numbers, booleans, nested objects). Kept here so the
    /// package needs no JSON dependency and the parse runs in tests outside the editor (JsonUtility is native).
    /// </summary>
    public static class VoiceJson {
        public static string Str (Dictionary<string, object> o, string key) {
            return o != null && o.TryGetValue (key, out var v) ? v as string : null;
        }

        public static double Num (Dictionary<string, object> o, string key) {
            return o != null && o.TryGetValue (key, out var v) && v is double d ? d : 0;
        }

        /// <summary>Builds <c>{"k":v,...}</c> from string / int / long / bool values; null values are left out.</summary>
        public static string Write (params (string key, object value)[] fields) {
            var sb = new StringBuilder ("{");
            bool first = true;
            foreach (var (key, value) in fields) {
                if (value == null) continue;
                if (!first) sb.Append (',');
                first = false;
                Quote (sb, key);
                sb.Append (':');
                switch (value) {
                    case string s: Quote (sb, s); break;
                    case bool b: sb.Append (b ? "true" : "false"); break;
                    case int i: sb.Append (i.ToString (CultureInfo.InvariantCulture)); break;
                    case long l: sb.Append (l.ToString (CultureInfo.InvariantCulture)); break;
                    case ushort u: sb.Append (u.ToString (CultureInfo.InvariantCulture)); break;
                    default: throw new ArgumentException ("unsupported JSON value " + value.GetType ());
                }
            }
            return sb.Append ('}').ToString ();
        }

        static void Quote (StringBuilder sb, string s) {
            sb.Append ('"');
            foreach (var c in s) {
                switch (c) {
                    case '"': sb.Append ("\\\""); break;
                    case '\\': sb.Append ("\\\\"); break;
                    case '\n': sb.Append ("\\n"); break;
                    case '\r': sb.Append ("\\r"); break;
                    case '\t': sb.Append ("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append ("\\u").Append (((int) c).ToString ("x4"));
                        else sb.Append (c);
                        break;
                }
            }
            sb.Append ('"');
        }

        /// <summary>Parses a JSON object; null on any syntax error. Arrays are parsed to List&lt;object&gt;.</summary>
        public static Dictionary<string, object> ParseObject (string json) {
            if (string.IsNullOrEmpty (json)) return null;
            int i = 0;
            try {
                var v = Value (json, ref i);
                Ws (json, ref i);
                return i == json.Length ? v as Dictionary<string, object> : null;
            } catch (FormatException) {
                return null;
            } catch (IndexOutOfRangeException) {
                return null;
            } catch (ArgumentOutOfRangeException) {
                return null;
            }
        }

        static void Ws (string s, ref int i) {
            while (i < s.Length && char.IsWhiteSpace (s[i])) i++;
        }

        static object Value (string s, ref int i) {
            Ws (s, ref i);
            char c = s[i];
            if (c == '{') {
                var o = new Dictionary<string, object> ();
                i++;
                Ws (s, ref i);
                if (s[i] == '}') { i++; return o; }
                while (true) {
                    Ws (s, ref i);
                    if (s[i] != '"') throw new FormatException ();
                    var key = String (s, ref i);
                    Ws (s, ref i);
                    if (s[i++] != ':') throw new FormatException ();
                    o[key] = Value (s, ref i);
                    Ws (s, ref i);
                    if (s[i] == ',') { i++; continue; }
                    if (s[i] == '}') { i++; return o; }
                    throw new FormatException ();
                }
            }
            if (c == '[') {
                var list = new List<object> ();
                i++;
                Ws (s, ref i);
                if (s[i] == ']') { i++; return list; }
                while (true) {
                    list.Add (Value (s, ref i));
                    Ws (s, ref i);
                    if (s[i] == ',') { i++; continue; }
                    if (s[i] == ']') { i++; return list; }
                    throw new FormatException ();
                }
            }
            if (c == '"') return String (s, ref i);
            if (s.Length - i >= 4 && string.CompareOrdinal (s, i, "true", 0, 4) == 0) { i += 4; return true; }
            if (s.Length - i >= 5 && string.CompareOrdinal (s, i, "false", 0, 5) == 0) { i += 5; return false; }
            if (s.Length - i >= 4 && string.CompareOrdinal (s, i, "null", 0, 4) == 0) { i += 4; return null; }
            int start = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf (s[i]) >= 0) i++;
            if (i == start) throw new FormatException ();
            return double.Parse (s.Substring (start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        static string String (string s, ref int i) {
            i++; // opening quote
            var sb = new StringBuilder ();
            while (true) {
                char c = s[i++];
                if (c == '"') return sb.ToString ();
                if (c != '\\') { sb.Append (c); continue; }
                char e = s[i++];
                switch (e) {
                    case '"': sb.Append ('"'); break;
                    case '\\': sb.Append ('\\'); break;
                    case '/': sb.Append ('/'); break;
                    case 'b': sb.Append ('\b'); break;
                    case 'f': sb.Append ('\f'); break;
                    case 'n': sb.Append ('\n'); break;
                    case 'r': sb.Append ('\r'); break;
                    case 't': sb.Append ('\t'); break;
                    case 'u':
                        sb.Append ((char) int.Parse (s.Substring (i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        i += 4;
                        break;
                    default: throw new FormatException ();
                }
            }
        }
    }
}
