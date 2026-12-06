using System;
using System.Text;
using UnityEngine.Networking;

namespace SyncVerse.Voice {
    /// <summary>
    /// <c>POST {ApiUrl}/voice/token</c>. Body <c>{appId, ticket, playerId}</c> for the first token of a room (the
    /// ticket from CreateRoom / JoinRandomRoom, valid ~30 s), <c>{appId, session}</c> afterwards. Callbacks run on the
    /// main thread (UnityWebRequest completion). No cookies; the browser sends the page origin, which the project's
    /// allowed origins must include.
    /// </summary>
    public static class VoiceTokenClient {
        public const string DefaultApiUrl = "https://syncverse.aqaddoura.com/api";

        public static string BuildBody (string appId, string ticket, string session, ushort playerId) {
            return string.IsNullOrEmpty (session)
                ? VoiceJson.Write (("appId", appId), ("ticket", ticket), ("playerId", playerId == 0 ? null : (object) (int) playerId))
                : VoiceJson.Write (("appId", appId), ("session", session), ("playerId", playerId == 0 ? null : (object) (int) playerId));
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
                        onError (ProVoiceError.FromResponse (req.responseCode, text));
                    }
                } finally {
                    req.Dispose ();
                }
            };
            return req;
        }
    }
}
