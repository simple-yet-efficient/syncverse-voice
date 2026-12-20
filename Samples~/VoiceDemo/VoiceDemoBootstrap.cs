using SyncVerse;
using SyncVerse.Voice;
using UnityEngine;

/// <summary>
/// Voice demo in one component: connects (SyncVerseSettings asset, or a self-hosted URL), creates or joins a room,
/// spawns a capsule avatar per player (moved with WASD / arrows) and adds <see cref="SyncVerseVoice"/>. The overlay
/// shows the mic meter, transmit state, and a volume slider and mute toggle per remote player.
/// See README.md in this folder for the scene setup.
/// </summary>
public class VoiceDemoBootstrap : MonoBehaviour {
    [Tooltip ("Empty = use the Resources/SyncVerseSettings asset (Window > SyncVerse > Setup Wizard). Else e.g. ws://localhost:9000")]
    public string ServerUrl = "";
    public string RoomName = "voice-demo";
    [Tooltip ("Resources path of a prefab with a SyncVerseView + SyncTransform (the avatar). Empty = no avatar, voice plays non-spatially.")]
    public string AvatarPrefab = "";
    public float MoveSpeed = 4f;

    readonly SyncVerseMaster master = new SyncVerseMaster ();
    SyncVerseRoom room;
    SyncVerseVoice voice;
    GameObject avatar;
    string status = "connecting";

    void Start () {
        voice = FindVoice () ?? new GameObject ("SyncVerse Voice").AddComponent<SyncVerseVoice> ();
        if (string.IsNullOrEmpty (AvatarPrefab)) voice.SpatialBlend = 0f;

        master.OnConnectFailed += reason => status = "connect failed: " + reason;
        master.OnConnected += FindOrCreate;
        if (string.IsNullOrEmpty (ServerUrl)) master.Connect ();
        else master.Connect (ServerUrl);
    }

    // The first copy creates the room, later copies (a second editor or a build) find it by name and join.
    // Another player can create the room between our lookup and our create; look again, but not forever.
    int createAttempts;

    void FindOrCreate () {
        status = "finding room " + RoomName;
        master.GetRoomByName (RoomName, found => {
            if (found.Success && found.Room != null) { Enter (found.Room); return; }
            status = "creating room " + RoomName;
            master.CreateRoom (RoomName, new RoomOptions { MaxPlayers = 16 }, res => {
                if (res.Room != null) Enter (res.Room);
                else if (res.Status == CreateRoomResponseStatus.DuplicatedNameError && ++createAttempts < 3) FindOrCreate ();
                else status = "create failed: " + res.Status;
            });
        });
    }

    void Enter (RoomInfo info) {
        room = master.ConnectToRoom (info);
        room.OnConnected += () => room.Join ("Talker" + Random.Range (100, 999));
        room.OnJoined += () => {
            status = "joined as #" + room.LocalPlayer.Id;
            if (!string.IsNullOrEmpty (AvatarPrefab)) avatar = room.Instantiate (AvatarPrefab, Random.insideUnitSphere * 3f + Vector3.up, Quaternion.identity);
        };
        room.OnDisconnected += () => status = "disconnected";
    }

    static SyncVerseVoice FindVoice () {
#if UNITY_2023_1_OR_NEWER
        return FindFirstObjectByType<SyncVerseVoice> ();
#else
        return FindObjectOfType<SyncVerseVoice> ();
#endif
    }

    void Update () {
        if (avatar == null) return;
#if ENABLE_LEGACY_INPUT_MANAGER
        var move = new Vector3 (Input.GetAxis ("Horizontal"), 0f, Input.GetAxis ("Vertical"));
        avatar.transform.position += move * (MoveSpeed * Time.deltaTime);
#endif
    }

    void OnDestroy () {
        room?.Leave ();
    }

    void OnGUI () {
        GUILayout.BeginArea (new Rect (10, 10, 360, Screen.height - 20), GUI.skin.box);
        GUILayout.Label ("SyncVerse Voice demo: " + status);
        GUILayout.Label ("Live stats: Window > SyncVerse > Voice Diagnostics");
        if (voice != null) {
            GUILayout.Label ($"Mic: {voice.MicrophoneState}   level {voice.InputLevelDb:0} dBFS   {(voice.IsTransmitting ? "TRANSMITTING" : "quiet")}");
            GUILayout.HorizontalSlider (Mathf.InverseLerp (-70f, 0f, voice.InputLevelDb), 0f, 1f);
            voice.Mode = (TransmitMode) GUILayout.Toolbar ((int) voice.Mode, new[] { "Voice activity", "Push to talk", "Open mic" });
            if (voice.Mode == TransmitMode.PushToTalk) voice.PushToTalkHeld = GUILayout.RepeatButton ("Hold to talk");
            voice.MuteSelf = GUILayout.Toggle (voice.MuteSelf, "Mute myself");
            voice.Deafen = GUILayout.Toggle (voice.Deafen, "Deafen");
            GUILayout.Label ($"Packets sent {voice.PacketsSent}, received {voice.PacketsReceived}");
            if (room != null && room.IsJoined) {
                foreach (var player in room.Players.Values) {
                    if (player.IsLocal) continue;
                    bool speaking = voice.IsPlayerSpeaking (player.Id);
                    GUILayout.BeginHorizontal ();
                    GUILayout.Label ((speaking ? "* " : "  ") + player.NickName, GUILayout.Width (120));
                    float v = GUILayout.HorizontalSlider (voice.GetPlayerVolume (player.Id), 0f, 2f, GUILayout.Width (120));
                    if (!Mathf.Approximately (v, voice.GetPlayerVolume (player.Id))) voice.SetPlayerVolume (player.Id, v);
                    bool m = GUILayout.Toggle (voice.IsPlayerMuted (player.Id), "mute");
                    if (m != voice.IsPlayerMuted (player.Id)) voice.SetPlayerMuted (player.Id, m);
                    GUILayout.EndHorizontal ();
                    if (voice.Speakers.TryGetValue (player.Id, out var s) && s != null) {
                        var j = s.Jitter;
                        GUILayout.Label ($"    rx {j.Received}  lost {j.LostFrames}  late {j.Late}  underruns {j.Underruns}  skipped {j.Skipped}");
                    }
                }
            }
        }
        GUILayout.EndArea ();
    }
}
