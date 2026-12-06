using System;
using System.Text;
using UnityEngine.Networking;

namespace SyncVerse.Voice {
    /// <summary>
    /// <c>POST {ApiUrl}/voice/token</c>. Exactly one credential per request: <c>{appId, grant}</c> for a new token
    /// (a node-signed voice grant from <c>SyncVerseRoom.RequestVoiceGrant</c>, SDK 0.3.0+), <c>{appId, ticket}</c> on
    /// older SDKs or servers (the room ticket, accepted only while the player who joined with it is still in the room),
    /// and <c>{appId, session}</c> to renew. No player id is sent: the API takes it from signed data. Callbacks run on
    /// the main thread (UnityWebRequest completion). No cookies; the browser sends the page origin, which the
    /// project's allowed origins must include.
    /// </summary>
    public static class VoiceTokenClient {
        public const string DefaultApiUrl = "https://syncverse.aqaddoura.com/api";

        /// <summary>The request body with one credential: the session if given, else the grant, else the ticket.</summary>
        public static string BuildBody (string appId, string ticket = null, string session = null, string grant = null) {
            if (!string.IsNullOrEmpty (session)) return VoiceJson.Write (("appId", appId), ("session", session));
            if (!string.IsNullOrEmpty (grant)) return VoiceJson.Write (("appId", appId), ("grant", grant));
            return VoiceJson.Write (("appId", appId), ("ticket", ticket));
        }

        [Obsolete ("The player id is no longer sent (the API reads it from signed data). Use BuildBody (appId, ticket, session, grant).")]
        public static string BuildBody (string appId, string ticket, string session, ushort playerId) {
            return BuildBody (appId, ticket, session, (string) null);
        }

        /// <summary>Sends the request. Exactly one of <paramref name="onToken"/> / <paramref name="onError"/> is called.</summary>
        public static UnityWebRequest Request (string apiUrl, string body, Action<ProVoiceToken> onToken, Action<ProVoiceError> onError) {
            var url = (string.IsNullOrEmpty (apiUrl) ? DefaultApiUrl : apiUrl).TrimEnd ('/') + "/voice/token";
            var req = new UnityWebRequest (url, "POST") {
                uploadHandler = new UploadHandlerRaw (Encoding.UTF8.GetBytes (body)),
                downloadHandler = new DownloadHandlerBuffer (),
                timeout = 10,
            };
            req.SetRequestHeader ("Content-Type", "application/json");
            var op = req.SendWebRequest ();
            op.completed += _ => {
                try {
                    var text = req.downloadHandler != null ? req.downloadHandler.text : null;
                    if (req.responseCode == 200) {
                        var token = ProVoiceToken.Parse (text);
                        if (token != null) onToken (token);
                        else onError (new ProVoiceError { Status = 200, Code = "bad_response", Message = "Token response could not be read" });
                    } else if (req.responseCode == 0) {
                        onError (new ProVoiceError { Status = 0, Code = "network", Message = req.error });
                    } else {
                        onError (ProVoiceError.FromResponse (req.responseCode, text, req.GetResponseHeader ("Retry-After")));
                    }
                } finally {
                    req.Dispose ();
                }
            };
            return req;
        }
    }
}
